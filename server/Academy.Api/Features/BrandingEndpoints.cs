using Academy.Api.Data;
using Academy.Api.Domain;
using Academy.Api.Infrastructure.Auth;
using Academy.Api.Infrastructure.Email;
using Academy.Api.Infrastructure.Tenancy;
using Academy.Api.Infrastructure.Web;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Features;

/// <summary>
/// An academy's logo and tagline. The Super Admin sets them from the academy, the platform owner from the console;
/// both go through <see cref="BrandingStore"/>. The logo is served publicly so the sign-in and admission pages can show it.
/// </summary>
public static class BrandingEndpoints
{
    public const int MaxTaglineLength = 120;

    public sealed record BrandingRequest(string? Tagline);
    public sealed record LogoRequest(string? DataUrl);
    public sealed record EmailIdentityRequest(string? SenderName, string? ReplyTo);
    public sealed record WebsiteRequest(string? Url);
    public const int MaxWebsiteLength = 300;
    public sealed record ContactRequest(string? Address, string? Phone);
    public const int MaxShortAddressLength = 80;
    public const int MaxPublicPhoneLength = 32;
    public sealed record TestEmailRequest(string? To);

    public static string? LogoUrl(Guid tenantId, int? version) =>
        version is { } v ? $"/api/public/academies/{tenantId}/logo?v={v}" : null;

    /// <summary>Academy side: the Super Admin's own branding.</summary>
    public static void MapBrandingEndpoints(this RouteGroupBuilder academy)
    {
        var group = academy.MapGroup("/branding").RequirePermission(Permissions.BrandingManage);
        group.MapGet("", (AcademyDbContext db, ICurrentUser user, CancellationToken ct) => Get(db, user.TenantId!.Value, ct));
        group.MapPut("", (BrandingRequest request, AcademyDbContext db, TenantAccessService access, ICurrentUser user, CancellationToken ct) =>
            BrandingStore.SetTaglineAsync(db, access, user.TenantId!.Value, request.Tagline, ct));
        group.MapPut("/logo", async (LogoRequest request, AcademyDbContext db, TenantAccessService access, ICurrentUser user, CancellationToken ct) =>
            await BrandingStore.SetLogoAsync(db, access, user.TenantId!.Value, request.DataUrl, ct));
        group.MapDelete("/logo", (AcademyDbContext db, TenantAccessService access, ICurrentUser user, CancellationToken ct) =>
            BrandingStore.RemoveLogoAsync(db, access, user.TenantId!.Value, ct));
        group.MapPut("/website", (WebsiteRequest request, AcademyDbContext db, ICurrentUser user, CancellationToken ct) =>
            BrandingStore.SetWebsiteAsync(db, user.TenantId!.Value, request.Url, ct));
        group.MapPut("/contact", (ContactRequest request, AcademyDbContext db, TenantAccessService access, ICurrentUser user, CancellationToken ct) =>
            BrandingStore.SetContactAsync(db, access, user.TenantId!.Value, request, ct));
        group.MapPut("/email", (EmailIdentityRequest request, AcademyDbContext db, ICurrentUser user, CancellationToken ct) =>
            BrandingStore.SetEmailIdentityAsync(db, user.TenantId!.Value, request, ct));
        group.MapPost("/test-email", (TestEmailRequest request, AcademyDbContext db, IEmailTransport transport, ICurrentUser user, ILoggerFactory loggers, CancellationToken ct) =>
            BrandingStore.SendTestAsync(db, transport, user.TenantId!.Value, request.To, loggers, ct));
    }

    /// <summary>Platform side: the owner sets branding for any academy.</summary>
    public static void MapPlatformBrandingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/platform/tenants/{id:guid}/branding").RequireAuthorization(Policies.Owner);
        group.MapGet("", (Guid id, AcademyDbContext db, CancellationToken ct) => Get(db, id, ct));
        group.MapPut("", (Guid id, BrandingRequest request, AcademyDbContext db, TenantAccessService access, CancellationToken ct) =>
            BrandingStore.SetTaglineAsync(db, access, id, request.Tagline, ct));
        group.MapPut("/logo", (Guid id, LogoRequest request, AcademyDbContext db, TenantAccessService access, CancellationToken ct) =>
            BrandingStore.SetLogoAsync(db, access, id, request.DataUrl, ct));
        group.MapDelete("/logo", (Guid id, AcademyDbContext db, TenantAccessService access, CancellationToken ct) =>
            BrandingStore.RemoveLogoAsync(db, access, id, ct));
        group.MapPut("/website", (Guid id, WebsiteRequest request, AcademyDbContext db, CancellationToken ct) =>
            BrandingStore.SetWebsiteAsync(db, id, request.Url, ct));
        group.MapPut("/contact", (Guid id, ContactRequest request, AcademyDbContext db, TenantAccessService access, CancellationToken ct) =>
            BrandingStore.SetContactAsync(db, access, id, request, ct));
        group.MapPut("/email", (Guid id, EmailIdentityRequest request, AcademyDbContext db, CancellationToken ct) =>
            BrandingStore.SetEmailIdentityAsync(db, id, request, ct));
        group.MapPost("/test-email", (Guid id, TestEmailRequest request, AcademyDbContext db, IEmailTransport transport, ILoggerFactory loggers, CancellationToken ct) =>
            BrandingStore.SendTestAsync(db, transport, id, request.To, loggers, ct));
    }

    /// <summary>Anonymous: what the sign-in page shows once an academy code is typed, and the logo image itself.</summary>
    public static void MapPublicBrandingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/public/academies");
        group.MapGet("/{code}", PublicProfile).RequireRateLimiting(PublicRateLimitPolicy);
        group.MapGet("/{tenantId:guid}/logo", Logo);
    }

    public const string PublicRateLimitPolicy = "public";

    private static async Task<IResult> Get(AcademyDbContext db, Guid tenantId, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking()
            .Where(t => t.Id == tenantId)
            .Select(t => new
            {
                t.Id, t.Code, t.Name, t.Tagline, t.LogoVersion, t.EmailSenderName, t.ReplyToEmail, t.WebsiteUrl, t.ShortAddress, t.PublicPhone
            })
            .FirstOrDefaultAsync(ct);
        return tenant is null
            ? Results.NotFound()
            : Results.Ok(new
            {
                tenant.Id, tenant.Code, tenant.Name, tenant.Tagline, logoUrl = LogoUrl(tenant.Id, tenant.LogoVersion),
                emailSenderName = tenant.EmailSenderName, replyToEmail = tenant.ReplyToEmail, websiteUrl = tenant.WebsiteUrl,
                shortAddress = tenant.ShortAddress, publicPhone = tenant.PublicPhone
            });
    }

    private static async Task<IResult> PublicProfile(string code, AcademyDbContext db, CancellationToken ct)
    {
        var normalized = code.Trim().ToLowerInvariant();
        var tenant = await db.Tenants.AsNoTracking()
            .Where(t => t.Code == normalized && t.Status == TenantStatus.Active)
            .Select(t => new
            {
                t.Id, t.Name, t.Tagline, t.LogoVersion
            })
            .FirstOrDefaultAsync(ct);
        return tenant is null
            ? Results.NotFound()
            : Results.Ok(new { tenant.Name, tenant.Tagline, logoUrl = LogoUrl(tenant.Id, tenant.LogoVersion) });
    }

    private static async Task<IResult> Logo(Guid tenantId, int? v, AcademyDbContext db, HttpContext http, CancellationToken ct)
    {
        var logo = await db.TenantLogos.IgnoreQueryFilters().AsNoTracking()
            .Where(l => l.TenantId == tenantId)
            .Select(l => new { l.ContentType, l.Data })
            .FirstOrDefaultAsync(ct);
        if (logo is null) return Results.NotFound();

        // The URL changes with every new logo, so a versioned request can be cached for good.
        http.Response.Headers.CacheControl = v is null ? "public, max-age=300" : "public, max-age=31536000, immutable";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'";
        return Results.File(logo.Data, logo.ContentType);
    }
}

/// <summary>Validation and storage shared by the academy and platform branding endpoints.</summary>
public static class BrandingStore
{
    /// <summary>The name an academy's emails show, and where replies go. The mail itself always leaves from the platform's address.</summary>
    public static async Task<IResult> SetEmailIdentityAsync(
        AcademyDbContext db, Guid tenantId, BrandingEndpoints.EmailIdentityRequest request, CancellationToken ct)
    {
        var name = EmailSender.Clean(request.SenderName ?? "");
        if ((request.SenderName ?? "").Trim().Length > EmailSender.MaxNameLength)
            return ApiResults.Bad($"Keep the sender name to {EmailSender.MaxNameLength} characters.");
        var replyTo = (request.ReplyTo ?? "").Trim().ToLowerInvariant();
        if (replyTo.Length > 0 && !Validate.Email(replyTo)) return ApiResults.Bad("Enter a valid reply-to email address, or leave it blank.");

        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null) return Results.NotFound();
        tenant.EmailSenderName = name;
        tenant.ReplyToEmail = replyTo;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { emailSenderName = tenant.EmailSenderName, replyToEmail = tenant.ReplyToEmail });
    }

    /// <summary>
    /// Saves the academy's website. "gravitoacademy.com" becomes "https://gravitoacademy.com"; only http and https
    /// addresses with a real host are kept, so an email never carries a script or a broken link. Empty clears it.
    /// </summary>
    public static async Task<IResult> SetWebsiteAsync(AcademyDbContext db, Guid tenantId, string? url, CancellationToken ct)
    {
        if (!TryCleanWebsite(url, out var website))
            return ApiResults.Bad("Enter your website address, such as https://youracademy.com, or leave it blank.");

        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null) return Results.NotFound();
        tenant.WebsiteUrl = website;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { websiteUrl = tenant.WebsiteUrl });
    }

    /// <summary>The short address and phone printed in the footer of the academy's slides and PDFs.</summary>
    public static async Task<IResult> SetContactAsync(
        AcademyDbContext db, TenantAccessService access, Guid tenantId, BrandingEndpoints.ContactRequest request, CancellationToken ct)
    {
        var address = string.Join(' ', (request.Address ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var phone = (request.Phone ?? "").Trim();
        if (address.Length > BrandingEndpoints.MaxShortAddressLength)
            return ApiResults.Bad($"Keep the address short: up to {BrandingEndpoints.MaxShortAddressLength} characters, such as the area name.");
        if (phone.Length > BrandingEndpoints.MaxPublicPhoneLength || (phone.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(phone, @"^\+?[0-9][0-9 ()\-/,]{5,}$")))
            return ApiResults.Bad("Enter a phone number with digits only (spaces, +, - and brackets are fine), or leave it blank.");

        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null) return Results.NotFound();
        tenant.ShortAddress = address;
        tenant.PublicPhone = phone;
        await db.SaveChangesAsync(ct);
        access.Invalidate(tenantId);
        return Results.Ok(new { shortAddress = tenant.ShortAddress, publicPhone = tenant.PublicPhone });
    }

    public static bool TryCleanWebsite(string? url, out string website)
    {
        website = "";
        var text = (url ?? "").Trim();
        if (text.Length == 0) return true;
        if (text.Length > BrandingEndpoints.MaxWebsiteLength || text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return false;
        if (!text.Contains("://")) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || !uri.Host.Contains('.') || uri.UserInfo.Length > 0) return false;
        website = uri.AbsolutePath == "/" && uri.Query.Length == 0 && uri.Fragment.Length == 0
            ? uri.GetLeftPart(UriPartial.Authority)
            : uri.AbsoluteUri;
        return website.Length <= BrandingEndpoints.MaxWebsiteLength;
    }

    /// <summary>Sends one message straight away, as the academy, so the result (or the mail service's error) is seen at once.</summary>
    public static async Task<IResult> SendTestAsync(
        AcademyDbContext db, IEmailTransport transport, Guid tenantId, string? to, ILoggerFactory loggers, CancellationToken ct)
    {
        if (!Validate.Email(to)) return ApiResults.Bad("Enter the email address to send the test to.");
        if (!transport.IsConfigured)
            return ApiResults.Bad("Email sending is not set up on the platform yet. Ask the platform owner to configure it.");

        var senders = await EmailSender.ForTenantsAsync(db, [tenantId], ct);
        if (!senders.TryGetValue(tenantId, out var sender)) return Results.NotFound();
        var message = new EmailMessage
        {
            TenantId = tenantId,
            ToAddress = to!.Trim(),
            Subject = $"Test email from {sender.FromName}",
            Body = $"This is a test message from {sender.FromName}.\n\n"
                   + (sender.ReplyTo is { } r ? $"Replies to this email go to {r}.\n" : "No reply-to address is set, so replies are not delivered to the academy.\n"),
            Category = "Test"
        };
        try
        {
            await transport.SendAsync(message, sender, ct);
            return Results.Ok(new { sent = true, from = sender.FromName, replyTo = sender.ReplyTo });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            loggers.CreateLogger(typeof(BrandingStore)).LogWarning(ex, "Academy test email to {To} failed", message.ToAddress);
            return ApiResults.Error(StatusCodes.Status502BadGateway, $"The email service refused the message: {ex.Message}");
        }
    }

    public static async Task<IResult> SetTaglineAsync(
        AcademyDbContext db, TenantAccessService access, Guid tenantId, string? tagline, CancellationToken ct)
    {
        var text = (tagline ?? "").Trim();
        if (text.Length > BrandingEndpoints.MaxTaglineLength)
            return ApiResults.Bad($"Keep the tagline to {BrandingEndpoints.MaxTaglineLength} characters.");

        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null) return Results.NotFound();
        tenant.Tagline = text;
        await db.SaveChangesAsync(ct);
        access.Invalidate(tenantId);
        return Results.Ok(new { tenant.Tagline });
    }

    public static async Task<IResult> SetLogoAsync(
        AcademyDbContext db, TenantAccessService access, Guid tenantId, string? dataUrl, CancellationToken ct)
    {
        if (!TryDecode(dataUrl, out var bytes, out var contentType, out var error)) return ApiResults.Bad(error);

        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null) return Results.NotFound();

        var logo = await db.TenantLogos.IgnoreQueryFilters().FirstOrDefaultAsync(l => l.TenantId == tenantId, ct);
        if (logo is null)
        {
            logo = new TenantLogo { TenantId = tenantId };
            db.TenantLogos.Add(logo);
        }
        logo.ContentType = contentType;
        logo.Data = bytes;
        logo.UpdatedAtUtc = DateTime.UtcNow;
        tenant.LogoVersion = (tenant.LogoVersion ?? 0) + 1;

        await db.SaveChangesAsync(ct);
        access.Invalidate(tenantId);
        return Results.Ok(new { logoUrl = BrandingEndpoints.LogoUrl(tenantId, tenant.LogoVersion) });
    }

    public static async Task<IResult> RemoveLogoAsync(AcademyDbContext db, TenantAccessService access, Guid tenantId, CancellationToken ct)
    {
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null) return Results.NotFound();

        // One SaveChanges, so the image and the version that points at it go together.
        if (await db.TenantLogos.IgnoreQueryFilters().FirstOrDefaultAsync(l => l.TenantId == tenantId, ct) is { } logo)
            db.TenantLogos.Remove(logo);
        tenant.LogoVersion = null;
        await db.SaveChangesAsync(ct);
        access.Invalidate(tenantId);
        return Results.Ok(new { success = true });
    }

    /// <summary>
    /// Accepts a base64 data URL of a PNG, JPEG or WebP image. The type is read from the file's own bytes,
    /// never from what the browser claims, so nothing but those three formats is ever served back.
    /// SVG is refused: it can carry script.
    /// </summary>
    public static bool TryDecode(string? dataUrl, out byte[] bytes, out string contentType, out string error)
    {
        bytes = [];
        contentType = "";
        error = "Choose a PNG, JPEG or WebP image.";

        var comma = (dataUrl ?? "").IndexOf(',');
        if (comma < 0 || !dataUrl![..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return false;

        var payload = dataUrl.AsSpan(comma + 1);
        if (payload.Length > TenantLogo.MaxBytes * 4 / 3 + 4)
        {
            error = $"The image is too large. Use one under {TenantLogo.MaxBytes / 1024} KB.";
            return false;
        }

        var buffer = new byte[payload.Length * 3 / 4 + 3];
        if (!Convert.TryFromBase64Chars(payload, buffer, out var length)) return false;
        bytes = buffer[..length];
        if (bytes.Length is 0 or > TenantLogo.MaxBytes)
        {
            error = $"The image is too large. Use one under {TenantLogo.MaxBytes / 1024} KB.";
            return false;
        }

        contentType = Sniff(bytes) ?? "";
        return contentType.Length > 0;
    }

    private static string? Sniff(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return "image/png";
        if (data.StartsWith((byte[])[0xFF, 0xD8, 0xFF])) return "image/jpeg";
        if (data.Length > 12 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }
}
