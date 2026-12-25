using System.Text;
using System.Text.RegularExpressions;
using Academy.Api.Data;
using Academy.Api.Domain;
using Academy.Api.Infrastructure.Auth;
using Academy.Api.Infrastructure.Email;
using Academy.Api.Infrastructure.Tenancy;
using Academy.Api.Infrastructure.Web;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Infrastructure.Ai;

/// <summary>
/// A choice of AI model teachers see. Prices are Anthropic's, in US dollars per million tokens; a cached read costs
/// <see cref="CacheReadFactor"/> of the input price.
/// </summary>
public sealed record AiTier(
    string Key, string Label, string Blurb, string DefaultModel,
    decimal InputUsd, decimal OutputUsd, decimal LongInputUsd, decimal LongOutputUsd, decimal CacheReadFactor = 0.1m);

/// <summary>
/// Tokens one request read and wrote, as Claude reported them. <see cref="InputTokens"/> excludes the cached input:
/// <see cref="CacheWriteTokens"/> were written to the cache (at 1.25× the input price) and <see cref="CacheReadTokens"/>
/// read from it (at the tier's cache-read price).
/// </summary>
public sealed record AiUsage(string Model, long InputTokens, long OutputTokens, long CacheWriteTokens = 0, long CacheReadTokens = 0)
{
    public long AllInputTokens => InputTokens + CacheWriteTokens + CacheReadTokens;
}

/// <summary>
/// The three AI models on offer and what they cost. 1 credit is ₹1 of real AI cost, at the dollar rate in
/// <c>Teaching:InrPerUsd</c> (default 88). The model behind each choice can be changed with
/// <c>Teaching:Models:quick|balanced|best</c> without touching the code.
/// </summary>
public sealed partial class AiCatalog(IConfiguration config)
{
    /// <summary>Haiku costs more per token once one prompt passes this many input tokens.</summary>
    public const long LongPromptTokens = 100_000;
    public const long MaxOutputTokens = 16_000;

    public static readonly AiTier[] Tiers =
    [
        new("quick", "Quick", "Fastest and cheapest. Good for neatly typed notes.", "claude-haiku-5-5", 0.10m, 0.50m, 0.50m, 2.50m),
        new("balanced", "Balanced", "Good for most chapters, PDFs and photos.", "claude-sonnet-5-5", 2m, 10m, 2m, 10m, 0.05m),
        new("best", "Best", "Most careful with hard maths, diagrams and messy scans.", "claude-opus-5-5", 4m, 20m, 4m, 20m, 0.05m),
    ];

    public static readonly string AllKeys = string.Join(",", Tiers.Select(t => t.Key));

    public static AiTier? Find(string? key) => Tiers.FirstOrDefault(t => t.Key == key?.Trim().ToLowerInvariant());

    /// <summary>The tiers in a plan's comma-separated list, in catalogue order.</summary>
    public static List<string> Allowed(string? csv)
    {
        var keys = (csv ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return Tiers.Where(t => keys.Contains(t.Key)).Select(t => t.Key).ToList();
    }

    public decimal InrPerUsd => config.GetValue("Teaching:InrPerUsd", 88m);

    public string Model(AiTier tier) => config[$"Teaching:Models:{tier.Key}"] is { Length: > 0 } model ? model : tier.DefaultModel;

    public decimal CostUsd(AiTier tier, long input, long output)
    {
        var long_ = input > LongPromptTokens;
        var usd = (input * (long_ ? tier.LongInputUsd : tier.InputUsd) + output * (long_ ? tier.LongOutputUsd : tier.OutputUsd)) / 1_000_000m;
        return decimal.Round(usd, 6);
    }

    /// <summary>
    /// What the requests of one conversion cost together. Each request is priced on its own, because the long-prompt
    /// price depends on the size of each prompt, not of the whole chapter.
    /// </summary>
    public decimal CostUsd(AiTier tier, IEnumerable<AiUsage> usages)
    {
        decimal usd = 0;
        foreach (var u in usages)
        {
            var long_ = u.AllInputTokens > LongPromptTokens;
            var input = long_ ? tier.LongInputUsd : tier.InputUsd;
            var output = long_ ? tier.LongOutputUsd : tier.OutputUsd;
            usd += (u.InputTokens * input + u.CacheWriteTokens * input * 1.25m + u.CacheReadTokens * input * tier.CacheReadFactor
                    + u.OutputTokens * output) / 1_000_000m;
        }
        return decimal.Round(usd, 6);
    }

    /// <summary>Credits for a cost, rounded up to the paisa so a conversion is never free.</summary>
    public decimal Credits(decimal costUsd) => Math.Max(0.01m, Math.Ceiling(costUsd * InrPerUsd * 100m) / 100m);

    public decimal Credits(AiTier tier, long input, long output) => Credits(CostUsd(tier, input, output));

    /// <summary>
    /// A fair guess at a conversion's tokens before it runs: the instructions, the notes (about 3 characters a token
    /// for English, fewer for Hindi), each PDF page read as text and picture, a photo, and slides about as long as the notes.
    /// Long notes are sent in parts (<see cref="NotesSplitter"/>): each part repeats the instructions and may write up
    /// to <see cref="MaxOutputTokens"/>. A big PDF is sent whole with every part and cached after the first, so later
    /// parts read it at about a tenth of the price; the input given here counts those reads at that price.
    /// </summary>
    /// <param name="draw">The AI also draws diagrams: about 2,500 more output tokens for each one, one for every few slides.</param>
    /// <summary>
    /// Tokens for a change to a deck: the prompt's characters (the slides and the instructions) read, and one slide
    /// or the whole deck written back, with room for a drawing when the teacher asked for one.
    /// </summary>
    public static (long Input, long Output) EstimateChangeTokens(int promptChars, bool wholeDeck, bool drawing)
    {
        var input = 3_000 + promptChars / 3;
        var output = wholeDeck ? Math.Min(NotesAi.MaxDeckEditTokens, 600 + promptChars * 2 / 5) : 900;
        if (drawing) output += 2_500;
        return (input, output);
    }

    public static (long Input, long Output) EstimateTokens(int chars, int pdfPages, bool photo, bool draw = false)
    {
        var notes = (long)Math.Ceiling(chars / 3.0);
        var textParts = NotesSplitter.TextParts(chars);
        var pdfParts = NotesSplitter.PdfParts(pdfPages);
        var parts = Math.Max(1, chars <= NotesSplitter.PartChars && pdfPages <= NotesSplitter.PagesPerPart ? 1 : textParts + pdfParts + (photo ? 1 : 0));
        var pdf = pdfPages * 2_200L;
        var pdfInput = pdfParts <= 1 ? pdf : (long)Math.Ceiling(pdf * (1.25m + (pdfParts - 1) * 0.1m));
        var input = 1_500L * parts + notes + pdfInput + (photo ? 1_600 : 0);
        var output = Math.Min(MaxOutputTokens * parts, 600L * parts + notes * 7 / 10 + pdfPages * 700L + (photo ? 700 : 0));
        if (draw)
        {
            // Roughly one diagram for every 1,500 characters or 2 pages of notes, at least 2.
            var drawings = Math.Max(2, chars / 1_500 + pdfPages / 2 + (photo ? 1 : 0));
            input += 900L * parts;
            output += drawings * 2_500L;
        }
        return (input, output);
    }

    /// <summary>Pages in a PDF, counted from its page objects; a rough size-based guess when they are compressed away.</summary>
    public static int PdfPages(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var count = PageObject().Matches(text).Count;
        return Math.Max(1, count > 0 ? count : pdf.Length / 60_000);
    }

    /// <summary>The page objects found in the file, or null when they are packed where they cannot be counted.</summary>
    public static int? CountedPdfPages(byte[] pdf)
    {
        var count = PageObject().Matches(Encoding.Latin1.GetString(pdf)).Count;
        return count > 0 ? count : null;
    }

    [GeneratedRegex(@"/Type\s*/Page(?![a-zA-Z])")]
    private static partial Regex PageObject();
}

/// <summary>An academy's AI credits right now. <see cref="Available"/> is null on an unlimited plan.</summary>
public sealed record AiBalance(
    int? Monthly, decimal MonthlyUsed, decimal TopUp, decimal Debt, decimal Held,
    int? TeacherCap, decimal TeacherUsed, List<string> Tiers, string DefaultTier, int TopUpCredits, decimal TopUpPrice)
{
    public decimal? Available => Monthly is { } m ? Math.Max(0, m - MonthlyUsed) + TopUp - Debt - Held : null;
    public bool NoAi => Monthly == 0 && TopUp <= 0;
}

/// <summary>Why a conversion could not hold its credits, for the teacher.</summary>
public sealed record AiHold(Guid? HoldId, string? Code = null, string? Message = null, decimal? Available = null)
{
    public bool Ok => HoldId is not null;
}

/// <summary>
/// The AI credit ledger. A conversion first holds its estimated credits (under a row lock, so teachers converting
/// at the same moment cannot spend the same credits), then is charged what Claude actually used, or refunded when
/// the AI fails. The last conversion that fits its estimate may cost a little more than is left: the difference is
/// carried into next month rather than cutting the teacher off half way.
/// </summary>
public sealed class AiCreditService(AcademyDbContext db, ICurrentUser user, EmailQueue email, IConfiguration config)
{
    /// <summary>An open hold older than this is from a request that never finished; it stops counting.</summary>
    public static readonly TimeSpan HoldLifetime = TimeSpan.FromMinutes(20);

    public const string LowCode = "ai_credits_low";
    public const string CapCode = "ai_teacher_cap";

    private Guid TenantId => user.TenantId ?? throw new InvalidOperationException("AI credits belong to an academy.");

    /// <summary>The academy's balance; this teacher's use when <paramref name="teacher"/> is given.</summary>
    public async Task<AiBalance> BalanceAsync(Guid? teacher, CancellationToken ct)
    {
        var account = await db.AiCreditAccounts.AsNoTracking().FirstOrDefaultAsync(ct) ?? new AiCreditAccount();
        return await BuildAsync(account, teacher, ct);
    }

    private async Task<AiBalance> BuildAsync(AiCreditAccount account, Guid? teacher, CancellationToken ct)
    {
        var plan = await db.Subscriptions.AsNoTracking()
            .Select(s => new { s.Plan.AiCreditsPerMonth, s.Plan.AiTiers, s.Plan.AiTopUpCredits, s.Plan.AiTopUpPrice })
            .FirstOrDefaultAsync(ct);
        var tenant = await db.Tenants.AsNoTracking().Where(t => t.Id == TenantId)
            .Select(t => new { t.AiDefaultTier, t.AiTeacherMonthlyCap }).FirstAsync(ct);
        var monthly = plan is null ? config.GetValue<int?>("Teaching:MonthlyAiCredits", 1000) : plan.AiCreditsPerMonth;
        var tiers = AiCatalog.Allowed(plan?.AiTiers ?? AiCatalog.AllKeys);

        // A month that has not been opened yet: last month's use is gone, any debt comes off this month.
        var month = PlanLimits.MonthStartUtc();
        var (used, debt) = account.MonthStartUtc == month ? (account.MonthlyUsed, account.Debt) : Rollover(account.Debt, monthly);

        var since = DateTime.UtcNow - HoldLifetime;
        var holds = db.AiCreditEntries.AsNoTracking().Where(e => e.Kind == AiCreditKind.Hold && e.Open && e.CreatedAtUtc > since);
        var held = await holds.SumAsync(e => (decimal?)e.Credits, ct) ?? 0;
        decimal teacherUsed = 0;
        if (teacher is { } id)
        {
            teacherUsed = await db.AiCreditEntries.AsNoTracking()
                .Where(e => e.Kind == AiCreditKind.Charge && e.CreatedByUserId == id && e.CreatedAtUtc >= month)
                .SumAsync(e => (decimal?)e.Credits, ct) ?? 0;
            teacherUsed += await holds.Where(e => e.CreatedByUserId == id).SumAsync(e => (decimal?)e.Credits, ct) ?? 0;
        }
        var defaultTier = tiers.Contains(tenant.AiDefaultTier) ? tenant.AiDefaultTier : tiers.FirstOrDefault() ?? "balanced";
        return new AiBalance(monthly, used, account.TopUpBalance, debt, held, tenant.AiTeacherMonthlyCap, teacherUsed,
            tiers, defaultTier, plan?.AiTopUpCredits ?? 0, plan?.AiTopUpPrice ?? 0);
    }

    /// <summary>Opening a new month: whatever was owed comes out of the new allowance first.</summary>
    private static (decimal Used, decimal Debt) Rollover(decimal debt, int? monthly)
    {
        if (monthly is not { } m) return (0, 0);
        var paid = Math.Min(debt, m);
        return (paid, debt - paid);
    }

    /// <summary>Locks the academy's account row for the rest of the transaction, creating it the first time.</summary>
    private async Task<AiCreditAccount> LockAsync(Guid tenantId, int? monthly, CancellationToken ct)
    {
        var month = PlanLimits.MonthStartUtc();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"insert into ai_credit_accounts (tenant_id, month_start_utc, monthly_used, top_up_balance, debt) values ({tenantId}, {month}, 0, 0, 0) on conflict do nothing", ct);
        var account = await db.AiCreditAccounts.FromSqlInterpolated($"select * from ai_credit_accounts where tenant_id = {tenantId} for update")
            .IgnoreQueryFilters().FirstAsync(ct);
        if (account.MonthStartUtc != month)
        {
            (account.MonthlyUsed, account.Debt) = Rollover(account.Debt, monthly);
            account.MonthStartUtc = month;
        }
        return account;
    }

    /// <summary>
    /// Reserves the estimated credits for one conversion. Refused when the academy (or this teacher's monthly cap)
    /// has less left than the estimate; the caller then offers a cheaper model or the built-in rules.
    /// </summary>
    public Task<AiHold> HoldAsync(AiTier tier, decimal estimate, string title, CancellationToken ct) =>
        db.InTransactionAsync(async () =>
        {
            var balance = await BalanceAsync(user.UserId, ct);
            var account = await LockAsync(TenantId, balance.Monthly, ct);
            balance = await BuildAsync(account, user.UserId, ct);

            if (balance.TeacherCap is { } cap && balance.TeacherUsed + estimate > cap)
                return new AiHold(null, CapCode,
                    $"This needs about {Show(estimate)} credits, and you have {Show(Math.Max(0, cap - balance.TeacherUsed))} of your {cap} monthly credits left. Ask an admin to raise your limit.",
                    Math.Max(0, cap - balance.TeacherUsed));
            if (balance.Available is { } left && estimate > left)
                return new AiHold(null, LowCode,
                    left <= 0
                        ? "The academy has used all its AI credits for this month."
                        : $"This needs about {Show(estimate)} AI credits, but the academy has {Show(left)} left this month.",
                    Math.Max(0, left));

            var hold = new AiCreditEntry
            {
                TenantId = TenantId, Kind = AiCreditKind.Hold, Credits = estimate, Tier = tier.Key, Title = Validate.Text(title, 200), Open = true
            };
            db.AiCreditEntries.Add(hold);
            await db.SaveChangesAsync(ct);
            return new AiHold(hold.Id);
        }, ct);

    /// <summary>Closes the hold and charges what Claude actually used, taking the monthly credits first, then top-ups.</summary>
    public Task<decimal> ChargeAsync(Guid holdId, AiTier tier, AiUsage usage, AiCatalog catalog, CancellationToken ct) =>
        ChargeAsync(holdId, tier, [usage], catalog, ct);

    /// <summary>Charges a conversion made in several requests (long notes sent in parts) as one ledger line.</summary>
    public Task<decimal> ChargeAsync(Guid holdId, AiTier tier, IReadOnlyList<AiUsage> usages, AiCatalog catalog, CancellationToken ct) =>
        db.InTransactionAsync(async () =>
        {
            var monthly = (await BalanceAsync(null, ct)).Monthly;
            var account = await LockAsync(TenantId, monthly, ct);
            var hold = await db.AiCreditEntries.FirstAsync(e => e.Id == holdId, ct);
            hold.Open = false;

            var cost = catalog.CostUsd(tier, usages);
            var credits = catalog.Credits(cost);
            db.AiCreditEntries.Add(new AiCreditEntry
            {
                TenantId = TenantId, Kind = AiCreditKind.Charge, Credits = credits, Tier = tier.Key, Model = usages[0].Model,
                InputTokens = usages.Sum(u => u.AllInputTokens), OutputTokens = usages.Sum(u => u.OutputTokens), CostUsd = cost,
                Title = hold.Title, HoldId = holdId
            });

            var rest = credits;
            if (monthly is { } m)
            {
                var fromMonth = Math.Min(rest, Math.Max(0, m - account.MonthlyUsed));
                account.MonthlyUsed += fromMonth;
                rest -= fromMonth;
                var fromTopUp = Math.Min(rest, Math.Max(0, account.TopUpBalance));
                account.TopUpBalance -= fromTopUp;
                account.Debt += rest - fromTopUp;
                await WarnIfLowAsync(account, m, ct);
            }
            else account.MonthlyUsed += credits;

            await db.SaveChangesAsync(ct);
            return credits;
        }, ct);

    /// <summary>Gives a hold back in full: the AI failed and the built-in rules made the slides.</summary>
    public Task RefundAsync(Guid holdId, string reason, CancellationToken ct) =>
        db.InTransactionAsync(async () =>
        {
            var hold = await db.AiCreditEntries.FirstAsync(e => e.Id == holdId, ct);
            if (!hold.Open) return 0;
            hold.Open = false;
            db.AiCreditEntries.Add(new AiCreditEntry
            {
                TenantId = TenantId, Kind = AiCreditKind.Refund, Credits = hold.Credits, Tier = hold.Tier,
                Title = Validate.Text($"{hold.Title} — {reason}", 200), HoldId = holdId
            });
            await db.SaveChangesAsync(ct);
            return 0;
        }, ct);

    /// <summary>
    /// Adds bought or granted credits to an academy (any academy: used by the owner and by payments). Debt is paid
    /// off first. One SQL statement, so it is safe beside conversions running at the same time. The ledger line is
    /// added to the context; the caller saves it in the same transaction.
    /// </summary>
    public static async Task AddCreditsAsync(AcademyDbContext db, Guid tenantId, AiCreditKind kind, int credits, string title, CancellationToken ct)
    {
        db.AiCreditEntries.Add(new AiCreditEntry { TenantId = tenantId, Kind = kind, Credits = credits, Title = Validate.Text(title, 200) });
        var month = PlanLimits.MonthStartUtc();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"insert into ai_credit_accounts (tenant_id, month_start_utc, monthly_used, top_up_balance, debt) values ({tenantId}, {month}, 0, 0, 0) on conflict do nothing", ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"update ai_credit_accounts set debt = greatest(0, debt - {(decimal)credits}), top_up_balance = top_up_balance + greatest(0, {(decimal)credits} - debt) where tenant_id = {tenantId}", ct);
    }

    /// <summary>Emails the academy's Super Admins once a month when less than a fifth of the month's credits is left.</summary>
    private async Task WarnIfLowAsync(AiCreditAccount account, int monthly, CancellationToken ct)
    {
        if (monthly <= 0 || account.WarnedMonthStartUtc == account.MonthStartUtc) return;
        var left = Math.Max(0, monthly - account.MonthlyUsed) + account.TopUpBalance - account.Debt;
        if (left > monthly * 0.2m) return;
        account.WarnedMonthStartUtc = account.MonthStartUtc;

        var academy = await db.Tenants.AsNoTracking().Where(t => t.Id == TenantId).Select(t => t.Name).FirstAsync(ct);
        var admins = await db.Users.AsNoTracking().Where(u => u.Role == Roles.SuperAdmin && u.Active).Select(u => u.Email).ToListAsync(ct);
        var (subject, body) = EmailTemplates.AiCreditsLow(academy, Show(Math.Max(0, left)), monthly);
        foreach (var address in admins) email.Enqueue(TenantId, address, subject, body, "AiCredits");
    }

    /// <summary>Credits as people read them: whole numbers when large, one decimal place when small.</summary>
    public static string Show(decimal credits) => credits >= 100 ? Math.Ceiling(credits).ToString("N0") : (Math.Ceiling(credits * 10) / 10).ToString("0.#");
}
