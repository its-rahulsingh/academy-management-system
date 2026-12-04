using Academy.Api.Data;
using Academy.Api.Domain;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Academy.Api.Infrastructure.Email;

public sealed class EmailOptions
{
    public const string Section = "Email";

    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "Ojas";
    /// <summary>Where replies to Ojas's own mail (invoices, plan changes) go. Academies' mail uses the academy's own reply-to.</summary>
    public string ReplyTo { get; set; } = "info.ojasedu@gmail.com";

    /// <summary>Mail from Ojas to an academy rather than from the academy: sent under the Ojas name, replies to Ojas.</summary>
    public static bool IsPlatformMail(string category) => category == "Invoice";
    /// <summary>
    /// Brevo's API key. When set, mail goes through Brevo's web API over HTTPS instead of SMTP, which also works on hosts
    /// that block outgoing mail ports (such as Render's free plan). Host/Username/Password are then not needed.
    /// </summary>
    public string BrevoApiKey { get; set; } = "";
    /// <summary>Resend's API key ("re_…"). Like Brevo, mail goes over HTTPS. Takes precedence over Brevo and SMTP.</summary>
    public string ResendApiKey { get; set; } = "";

    public bool UsesResend => !string.IsNullOrWhiteSpace(ResendApiKey);
    public bool UsesBrevo => !UsesResend && !string.IsNullOrWhiteSpace(BrevoApiKey);

    /// <summary>What sends the mail, for the owner's email status page.</summary>
    public string ServiceName => UsesResend ? "Resend API" : UsesBrevo ? "Brevo API" : $"{Host}:{Port}";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(FromAddress) && (UsesResend || UsesBrevo || !string.IsNullOrWhiteSpace(Host));
}

/// <summary>
/// Who a message appears to come from. Mail is always sent from the platform's own verified address, but an academy's
/// message carries the academy's name, and replies go to the academy's own inbox.
/// </summary>
public sealed record EmailSender(string FromName, string? ReplyTo)
{
    public const int MaxNameLength = 80;

    /// <summary>The sender for each academy among the given ids; platform mail (no academy) uses the platform name.</summary>
    public static async Task<Dictionary<Guid, EmailSender>> ForTenantsAsync(AcademyDbContext db, IEnumerable<Guid> tenantIds, CancellationToken ct)
    {
        var ids = tenantIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var rows = await db.Tenants.AsNoTracking().Where(t => ids.Contains(t.Id))
            .Select(t => new { t.Id, t.Name, t.EmailSenderName, t.ReplyToEmail })
            .ToListAsync(ct);
        return rows.ToDictionary(t => t.Id, t => new EmailSender(
            Clean(string.IsNullOrWhiteSpace(t.EmailSenderName) ? t.Name : t.EmailSenderName),
            string.IsNullOrWhiteSpace(t.ReplyToEmail) ? null : t.ReplyToEmail));
    }

    /// <summary>
    /// An academy's own mail carries the academy's name and reply-to. Ojas's mail (invoices and plan changes sent to an
    /// academy, or mail with no academy) carries the Ojas name and Ojas's reply-to.
    /// </summary>
    public static EmailSender Choose(Guid? tenantId, string category, IReadOnlyDictionary<Guid, EmailSender> academies, EmailSender platform) =>
        tenantId is { } id && !EmailOptions.IsPlatformMail(category) && academies.TryGetValue(id, out var academy) ? academy : platform;

    /// <summary>Display names go into a mail header: no line breaks, no quotes, kept short.</summary>
    public static string Clean(string name)
    {
        var text = new string(name.Where(c => !char.IsControl(c) && c != '"' && c != '<' && c != '>').ToArray()).Trim();
        return text.Length > MaxNameLength ? text[..MaxNameLength] : text;
    }
}

public sealed class AppOptions
{
    public const string Section = "App";

    /// <summary>Public address of the site, used to build links in emails. Example: https://app.example.com</summary>
    public string PublicBaseUrl { get; set; } = "";
}

/// <summary>Queues an email as part of the caller's unit of work. Nothing is sent until the caller saves.</summary>
public sealed class EmailQueue(AcademyDbContext db)
{
    /// <param name="html">The formatted content; when omitted it is made from the plain text.</param>
    public void Enqueue(Guid? tenantId, string to, string subject, string body, string category, string? html = null)
    {
        db.EmailMessages.Add(new EmailMessage
        {
            TenantId = tenantId,
            ToAddress = to.Trim(),
            Subject = subject,
            Body = body,
            HtmlBody = html ?? EmailHtml.FromText(body),
            Category = category
        });
        // Once the caller saves, wake the sender rather than leaving the mail for the next quarter-hour check.
        db.SavedChanges -= WakeSender;
        db.SavedChanges += WakeSender;
    }

    private static void WakeSender(object? sender, Microsoft.EntityFrameworkCore.SavedChangesEventArgs e) => EmailWakeUp.Notify();
}

public interface IEmailTransport
{
    /// <summary>False for the stand-in used before SMTP is set up: it only writes the message to the log.</summary>
    bool IsConfigured { get; }

    Task SendAsync(EmailMessage message, EmailSender? sender, CancellationToken ct);
}

public sealed class SmtpEmailTransport(IOptions<EmailOptions> options) : IEmailTransport
{
    public bool IsConfigured => true;

    public async Task SendAsync(EmailMessage message, EmailSender? sender, CancellationToken ct)
    {
        var settings = options.Value;
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(sender?.FromName ?? settings.FromName, settings.FromAddress));
        if (sender?.ReplyTo is { } replyTo) mime.ReplyTo.Add(MailboxAddress.Parse(replyTo));
        mime.To.Add(MailboxAddress.Parse(message.ToAddress));
        mime.Subject = message.Subject;
        var parts = new BodyBuilder { TextBody = message.Body };
        if (message.HtmlBody is { } html) parts.HtmlBody = EmailHtml.Page(sender?.FromName ?? settings.FromName, message.Subject, html);
        mime.Body = parts.ToMessageBody();

        using var client = new SmtpClient();
        await client.ConnectAsync(settings.Host, settings.Port, SecureSocketOptions.Auto, ct);
        if (!string.IsNullOrEmpty(settings.Username))
            await client.AuthenticateAsync(settings.Username, settings.Password, ct);
        await client.SendAsync(mime, ct);
        await client.DisconnectAsync(true, ct);
    }
}

/// <summary>Sends through Resend's email API over HTTPS (https://resend.com/docs/api-reference/emails/send-email).</summary>
public sealed class ResendEmailTransport(HttpClient http, IOptions<EmailOptions> options) : IEmailTransport
{
    public const string Endpoint = "https://api.resend.com/emails";

    public bool IsConfigured => true;

    public async Task SendAsync(EmailMessage message, EmailSender? sender, CancellationToken ct)
    {
        var settings = options.Value;
        var payload = new Dictionary<string, object?>
        {
            ["from"] = new MailboxAddress(sender?.FromName ?? settings.FromName, settings.FromAddress).ToString(),
            ["to"] = new[] { message.ToAddress },
            ["subject"] = message.Subject,
            ["text"] = message.Body
        };
        if (message.HtmlBody is { } html) payload["html"] = EmailHtml.Page(sender?.FromName ?? settings.FromName, message.Subject, html);
        if (sender?.ReplyTo is { } replyTo) payload["reply_to"] = replyTo;

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = JsonContent.Create(payload) };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", settings.ResendApiKey);
        // The queue's row id, so a retry after a timeout cannot send the same email twice.
        if (message.Id != Guid.Empty) request.Headers.Add("Idempotency-Key", message.Id.ToString());
        using var response = await http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return;

        // Resend explains refusals in JSON, e.g. {"statusCode":403,"message":"The domain is not verified…"}.
        var body = await response.Content.ReadAsStringAsync(ct);
        string? reason = null;
        try { reason = JsonDocument.Parse(body).RootElement.GetProperty("message").GetString(); } catch (Exception) { /* not JSON */ }
        throw new InvalidOperationException($"Resend refused the message ({(int)response.StatusCode}): {reason ?? body}");
    }
}

/// <summary>Sends through Brevo's transactional email API over HTTPS (https://developers.brevo.com).</summary>
public sealed class BrevoEmailTransport(HttpClient http, IOptions<EmailOptions> options) : IEmailTransport
{
    public const string Endpoint = "https://api.brevo.com/v3/smtp/email";

    public bool IsConfigured => true;

    public async Task SendAsync(EmailMessage message, EmailSender? sender, CancellationToken ct)
    {
        var settings = options.Value;
        var payload = new Dictionary<string, object?>
        {
            ["sender"] = new { name = sender?.FromName ?? settings.FromName, email = settings.FromAddress },
            ["to"] = new[] { new { email = message.ToAddress } },
            ["subject"] = message.Subject,
            ["textContent"] = message.Body
        };
        if (message.HtmlBody is { } html) payload["htmlContent"] = EmailHtml.Page(sender?.FromName ?? settings.FromName, message.Subject, html);
        if (sender?.ReplyTo is { } replyTo) payload["replyTo"] = new { email = replyTo, name = sender.FromName };

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = JsonContent.Create(payload) };
        request.Headers.Add("api-key", settings.BrevoApiKey);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return;

        // Brevo explains refusals in JSON, e.g. {"code":"unauthorized","message":"Key not found"}.
        var body = await response.Content.ReadAsStringAsync(ct);
        string? reason = null;
        try { reason = JsonDocument.Parse(body).RootElement.GetProperty("message").GetString(); } catch (Exception) { /* not JSON */ }
        throw new InvalidOperationException($"Brevo refused the message ({(int)response.StatusCode}): {reason ?? body}");
    }
}

/// <summary>Stand-in used until email is configured: the message is written to the server log instead of sent.</summary>
public sealed class LogEmailTransport(ILogger<LogEmailTransport> logger) : IEmailTransport
{
    public bool IsConfigured => false;

    public Task SendAsync(EmailMessage message, EmailSender? sender, CancellationToken ct)
    {
        logger.LogWarning("Email not configured. Would send [{Category}] as {From} to {To}: {Subject}\n{Body}",
            message.Category, sender?.FromName, message.ToAddress, message.Subject, message.Body);
        return Task.CompletedTask;
    }
}

/// <summary>Delivers queued email with exponential back-off. Safe to run on several servers at once.</summary>
public sealed class EmailDispatchService(IServiceScopeFactory scopes, ILogger<EmailDispatchService> logger) : BackgroundService
{
    private const int BatchSize = 20;
    private const int MaxAttempts = 5;
    public const string NotConfiguredError = "Not delivered: email is not configured, so the message was only written to the server log.";
    /// <summary>
    /// Sends the queue once at start-up (mail queued while the server slept), then whenever new mail is saved, and
    /// otherwise only on the quarter hour (for retries), so an idle academy does not keep the database awake.
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var woken = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // The request that queued the mail may still be finishing its transaction; give it a moment.
                if (woken) await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                var sent = await DrainAsync(stoppingToken);
                if (woken && sent == 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                    await DrainAsync(stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Email dispatch failed");
            }
            woken = await EmailWakeUp.WaitAsync(QuietSchedule.UntilNext(QuietSchedule.Slot, DateTime.UtcNow), stoppingToken);
        }
    }

    /// <summary>Sends batches until the queue has nothing due. Returns how many messages were handled.</summary>
    private async Task<int> DrainAsync(CancellationToken ct)
    {
        int total = 0, handled;
        do
        {
            await using var scope = scopes.CreateAsyncScope();
            handled = await DispatchBatchAsync(scope.ServiceProvider, ct);
            total += handled;
        } while (handled == BatchSize);
        return total;
    }

    public static async Task<int> DispatchBatchAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AcademyDbContext>();
        var transport = services.GetRequiredService<IEmailTransport>();
        var options = services.GetRequiredService<IOptions<EmailOptions>>().Value;
        var platform = new EmailSender(EmailSender.Clean(options.FromName),
            string.IsNullOrWhiteSpace(options.ReplyTo) ? null : options.ReplyTo.Trim());

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // SKIP LOCKED lets several servers drain the queue without sending the same message twice.
            var batch = await db.EmailMessages
                .FromSql($"""
                    select * from email_outbox
                    where status = 'Pending' and next_attempt_at_utc <= now()
                    order by next_attempt_at_utc
                    limit {BatchSize}
                    for update skip locked
                    """)
                .ToListAsync(ct);
            var senders = await EmailSender.ForTenantsAsync(db, batch.Where(m => m.TenantId != null).Select(m => m.TenantId!.Value), ct);

            foreach (var message in batch)
            {
                message.Attempts++;
                var sender = EmailSender.Choose(message.TenantId, message.Category, senders, platform);
                if (!transport.IsConfigured)
                {
                    // Write it to the log so a developer can still read reset links, but never report it as sent.
                    await transport.SendAsync(message, sender, ct);
                    message.Status = EmailStatus.Failed;
                    message.LastError = NotConfiguredError;
                    continue;
                }

                try
                {
                    await transport.SendAsync(message, sender, ct);
                    message.Status = EmailStatus.Sent;
                    message.SentAtUtc = DateTime.UtcNow;
                    message.LastError = null;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    message.LastError = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
                    message.Status = message.Attempts >= MaxAttempts ? EmailStatus.Failed : EmailStatus.Pending;
                    message.NextAttemptAtUtc = DateTime.UtcNow.AddMinutes(Math.Pow(2, message.Attempts));
                }
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return batch.Count;
        });
    }
}

public static class EmailTemplates
{
    public static (string Subject, string Body) PasswordReset(string name, string link) => (
        "Reset your Ojas password",
        $"Hello {name},\n\nUse the link below to choose a new password. It works once and expires in 60 minutes.\n\n{link}\n\nIf you did not ask for this, you can ignore this email.\n");

    public static (string Subject, string Body) Welcome(
        string name, string academy, string code, string email, string password, string link, string purpose) => (
        $"Your account at {academy}",
        $"Hello {name},\n\nAn account has been created for you at {academy}.{(purpose.Length > 0 ? " " + purpose : "")}\n\n"
        + $"Sign in at: {link}\nAcademy code: {code}\nEmail: {email}\nStarting password: {password}\n\n"
        + "When you first sign in you must choose a new password of your own. The starting password then stops working.\n"
        + "Please do not share this email with anyone.\n");

    public static (string Subject, string Body) PasswordSet(string name, string academy, string code, string email, string password, string link) => (
        $"Your password at {academy} was reset",
        $"Hello {name},\n\nAn administrator at {academy} has set a new password for your account.\n\n"
        + $"Sign in at: {link}\nAcademy code: {code}\nEmail: {email}\nNew password: {password}\n\n"
        + "When you sign in you must choose a new password of your own. If you did not expect this, contact your academy.\n");

    /// <summary>
    /// What a student is emailed when money is received, refunded, or a receipt is cancelled. It shows this payment,
    /// what has been paid so far and what is still due; never the agreed fee or any discount.
    /// </summary>
    public static (string Subject, string Text, string Html) Receipt(
        string kind, string student, string course, string receipt, string amount, DateOnly date, string method,
        string paidToDate, string balanceDue, string? note = null)
    {
        var (subject, heading, lead) = kind switch
        {
            "Refund" => ($"Refund issued ({receipt})", "Refund", $"We have refunded {amount} to you."),
            "Cancelled" => ($"Receipt {receipt} cancelled", "Receipt cancelled", $"Receipt {receipt} for {amount} has been cancelled and no longer counts towards your fees."),
            _ => ($"Payment received ({receipt})", "Payment receipt", $"We have received {amount}. Thank you.")
        };
        var rows = new List<(string Label, string Value, bool Strong)>
        {
            ("Receipt no.", receipt, false),
            ("Date", date.ToString("dd MMM yyyy"), false),
            ("Student", student, false),
            ("Course", course, false),
            (kind == "Refund" ? "Amount refunded" : "Amount", amount, true),
            ("Method", method, false),
            ("Paid to date", paidToDate, false),
            ("Balance due", balanceDue, true)
        };
        var text = $"Dear {student},\n\n{lead}\n\n"
                   + string.Join("\n", rows.Select(r => $"{r.Label}: {r.Value}"))
                   + (note is null ? "" : $"\n\n{note}")
                   + "\n\nIf anything looks wrong, reply to this email.\n";
        var html = $"<h2 style=\"margin:0 0 6px;font-size:20px;color:#1f2238\">{EmailHtml.Encode(heading)}</h2>"
                   + $"<p style=\"margin:0 0 14px;line-height:1.55\">Dear {EmailHtml.Encode(student)},<br>{EmailHtml.Encode(lead)}</p>"
                   + EmailHtml.Table(rows)
                   + (note is null ? "" : $"<p style=\"margin:0 0 14px;line-height:1.55\">{EmailHtml.Encode(note)}</p>")
                   + "<p style=\"margin:0 0 14px;color:#6d7186;font-size:12px\">If anything looks wrong, simply reply to this email.</p>";
        return (subject, text, html);
    }

    public static (string Subject, string Body) FeeReminder(string student, string academy, string course, string pending) => (
        $"Fee reminder from {academy}",
        $"Dear {student},\n\nThis is a reminder that {pending} is outstanding towards your fee for {course} at {academy}.\n\nPlease arrange payment at the earliest. If you have already paid, kindly ignore this message.\n\nRegards,\n{academy}\n");

    public static (string Subject, string Body) InvoiceIssued(string academy, string number, string amount, DateOnly dueOn, DateOnly from, DateOnly to) => (
        $"Ojas invoice {number} for {academy}",
        $"Hello,\n\nInvoice {number} for {amount} has been raised for {academy}.\nPeriod: {from:dd MMM yyyy} to {to:dd MMM yyyy}\nDue on: {dueOn:dd MMM yyyy}\n\nSign in and open Subscription to pay it.\n");

    public static (string Subject, string Body) MovedToFree(string academy, string why, Plan free)
    {
        static string Limit(int? n, string what) => n is { } v ? $"{v} {what}" : $"unlimited {what}";
        return (
            $"{academy} is now on the Ojas Free plan",
            $"Hello,\n\n{why}, so {academy} has moved to the Free plan. Nothing has been deleted and you can keep using Ojas.\n\n"
            + $"The Free plan includes {Limit(free.MaxStudents, "active students")}, {Limit(free.MaxFaculty, "faculty")}, "
            + $"{Limit(free.MaxUsers, "staff logins")} and {Limit(free.MaxReceiptEmailsPerMonth, "emailed receipts a month")}.\n"
            + "If you already have more than that, everything stays; you just cannot add more until you upgrade.\n\n"
            + "To upgrade, sign in and open Subscription, or reply to this email.\n");
    }

    public static (string Subject, string Body) AiCreditsLow(string academy, string left, int monthly) => (
        $"{academy} is running low on AI credits",
        $"Hello,\n\n{academy} has about {left} AI credits left this month, out of the {monthly} in its plan. Teaching Studio uses them each time a teacher converts notes into slides with AI.\n\n"
        + "When they run out, teachers can still make slides with the built-in rules, and the monthly credits start again on the 1st. "
        + "To keep using AI before then, sign in and open Subscription to buy more credits, or choose the Quick model, which uses far fewer.\n");

    public static (string Subject, string Body) AiCreditsPaid(string academy, string number, string amount, int credits) => (
        $"Payment received for invoice {number}",
        $"Hello,\n\nWe received {amount} for invoice {number}. {credits:N0} AI credits have been added to {academy}. They stay until they are used.\n\nThank you.\n");

    public static (string Subject, string Body) InvoicePaid(string academy, string number, string amount, DateOnly paidThrough) => (
        $"Payment received for invoice {number}",
        $"Hello,\n\nWe received {amount} for invoice {number}. The subscription for {academy} is now active through {paidThrough:dd MMM yyyy}.\n\nThank you.\n");
}
