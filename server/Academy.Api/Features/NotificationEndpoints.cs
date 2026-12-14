using Academy.Api.Data;
using Academy.Api.Domain;
using Academy.Api.Infrastructure.Auth;
using Academy.Api.Infrastructure.Push;
using Academy.Api.Infrastructure.Tenancy;
using Academy.Api.Infrastructure.Web;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Features;

/// <summary>
/// The bell (every login's own notifications), phones registering for push, and notices the office sends to a group.
/// </summary>
public static class NotificationEndpoints
{
    public sealed record DeviceRequest(string? Token, string? Platform);
    public sealed record NoticeRequest(string? Audience, Guid? CourseId, Guid? SectionId, string? Title, string? Body);

    private const int MaxDevicesPerLogin = 10;
    private const int MaxNoticeRecipients = 10_000;

    public static void MapNotificationEndpoints(this RouteGroupBuilder academy)
    {
        var bell = academy.MapGroup("/notifications");
        bell.MapGet("", List);
        bell.MapPost("/{id:guid}/read", Read);
        bell.MapPost("/read-all", ReadAll);
        bell.MapPost("/test", Test);

        academy.MapPut("/push/devices", Register);
        academy.MapPost("/push/devices/remove", Unregister);

        var notices = academy.MapGroup("/notices");
        notices.MapGet("", Notices).RequirePermission(Permissions.RemindersSend);
        notices.MapPost("", SendNotice).RequirePermission(Permissions.RemindersSend);
    }

    private static async Task<IResult> List(AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var mine = db.Notifications.AsNoTracking().Where(n => n.UserId == user.UserId);
        var items = await mine.OrderByDescending(n => n.CreatedAtUtc).Take(40)
            .Select(n => new { n.Id, n.Kind, n.Title, n.Body, n.Link, n.StudentId, n.CreatedAtUtc, read = n.ReadAtUtc != null })
            .ToListAsync(ct);
        var unread = await mine.CountAsync(n => n.ReadAtUtc == null, ct);
        return Results.Ok(new { unread, items });
    }

    private static async Task<IResult> Read(Guid id, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        await db.Notifications.Where(n => n.Id == id && n.UserId == user.UserId && n.ReadAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAtUtc, DateTime.UtcNow), ct);
        return Results.Ok(new { success = true });
    }

    private static async Task<IResult> ReadAll(AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var marked = await db.Notifications.Where(n => n.UserId == user.UserId && n.ReadAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAtUtc, DateTime.UtcNow), ct);
        return Results.Ok(new { marked });
    }

    /// <summary>Sends the signed-in login a notification, to check that their phone receives them.</summary>
    private static async Task<IResult> Test(AcademyDbContext db, Notifier notifier, ICurrentUser user, CancellationToken ct)
    {
        var phones = await db.PushDevices.CountAsync(d => d.UserId == user.UserId, ct);
        notifier.Send([new Recipient(user.UserId!.Value)], "Notice", "Test notification",
            "Notifications are working. You will see school updates here.", null);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { phones });
    }

    /// <summary>The phone app calls this after sign-in with the address it was given for push messages.</summary>
    private static async Task<IResult> Register(DeviceRequest request, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var token = (request.Token ?? "").Trim();
        var platform = (request.Platform ?? "").Trim().ToLowerInvariant();
        if (token.Length is 0 or > NotificationLimits.MaxToken) return ApiResults.Bad("Missing or invalid device token.");
        if (platform is not ("android" or "ios")) return ApiResults.Bad("Platform must be android or ios.");

        // A phone signs in as one login at a time: the newest sign-in takes the phone over.
        var device = await db.PushDevices.FirstOrDefaultAsync(d => d.Token == token, ct);
        if (device is null) db.PushDevices.Add(device = new PushDevice { Token = token });
        device.UserId = user.UserId!.Value;
        device.TenantId = user.TenantId;
        device.Platform = platform;
        device.LastSeenAtUtc = DateTime.UtcNow;

        var older = await db.PushDevices.Where(d => d.UserId == user.UserId && d.Token != token)
            .OrderByDescending(d => d.LastSeenAtUtc).Skip(MaxDevicesPerLogin - 1).ToListAsync(ct);
        db.PushDevices.RemoveRange(older);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return ApiResults.Conflict("This phone was just registered. Try again.");
        }
        return Results.Ok(new { success = true });
    }

    /// <summary>On sign-out the app stops this phone receiving the login's notifications.</summary>
    private static async Task<IResult> Unregister(DeviceRequest request, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var token = (request.Token ?? "").Trim();
        var removed = await db.PushDevices.Where(d => d.Token == token && d.UserId == user.UserId).ExecuteDeleteAsync(ct);
        return Results.Ok(new { removed });
    }

    private static async Task<IResult> Notices(AcademyDbContext db, CancellationToken ct) =>
        Results.Ok(await db.Notices.AsNoTracking().OrderByDescending(n => n.CreatedAtUtc).Take(50)
            .Select(n => new { n.Id, n.AudienceLabel, n.Title, n.Body, n.Recipients, n.SentByName, n.CreatedAtUtc })
            .ToListAsync(ct));

    /// <summary>
    /// Audiences: everyone; students; class (one course's students); teachers (faculty); office (the office logins).
    /// </summary>
    private static async Task<IResult> SendNotice(NoticeRequest request, AcademyDbContext db, Notifier notifier, AcademicYearScope years, ICurrentUser user, CancellationToken ct)
    {
        if (!Validate.Name(request.Title, NotificationLimits.MaxTitle)) return ApiResults.Bad("Enter a short title for the notice.");
        if (!Validate.Name(request.Body, NotificationLimits.MaxBody)) return ApiResults.Bad($"Enter the message, up to {NotificationLimits.MaxBody} characters.");

        var year = await years.GetAsync(ct);
        var students = db.Students.AsNoTracking().Where(s => s.Active).InYear(year);
        var audience = (request.Audience ?? "").Trim().ToLowerInvariant();
        List<Recipient> to;
        string label;
        switch (audience)
        {
            case "everyone":
                to = await db.Users.AsNoTracking().Where(u => u.Active).Select(u => new Recipient(u.Id, null)).ToListAsync(ct);
                to = [.. to.Where(r => r.UserId != user.UserId), .. await notifier.StudentsAndParentsAsync(await students.Select(s => s.Id).ToListAsync(ct), ct)];
                label = "Everyone";
                break;
            case "students":
                to = await notifier.StudentsAndParentsAsync(await students.Select(s => s.Id).ToListAsync(ct), ct);
                label = StudentsLabel;
                break;
            case "class":
                if (request.CourseId is not { } courseId || !await db.Courses.AnyAsync(c => c.Id == courseId, ct)) return ApiResults.Bad("Choose the course.");
                label = await db.Courses.Where(c => c.Id == courseId).Select(c => c.Name).FirstAsync(ct);
                to = await notifier.StudentsAndParentsAsync(await students.Where(s => s.CourseId == courseId).Select(s => s.Id).ToListAsync(ct), ct);
                label = $"{StudentsLabel} of {label}";
                break;
            case "teachers":
                to = await db.Users.AsNoTracking().Where(u => u.Active && u.FacultyId != null).Select(u => new Recipient(u.Id, null)).ToListAsync(ct);
                label = TeachersLabel;
                break;
            case "office":
                to = await db.Users.AsNoTracking().Where(u => u.Active && Roles.Tenant.Contains(u.Role) && u.Id != user.UserId)
                    .Select(u => new Recipient(u.Id, null)).ToListAsync(ct);
                label = "Office staff";
                break;
            default:
                return ApiResults.Bad("Choose who the notice is for.");
        }
        to = [.. to.GroupBy(r => r.UserId).Select(g => g.First())];
        if (to.Count == 0) return ApiResults.Bad("Nobody in that group has a login yet, so there is nobody to notify.");
        if (to.Count > MaxNoticeRecipients) return ApiResults.Bad($"A notice can go to at most {MaxNoticeRecipients:N0} logins.");

        var title = request.Title!.Trim();
        var body = request.Body!.Trim();
        notifier.Send(to, "Notice", title, body, null);
        var sender = await db.Users.Where(u => u.Id == user.UserId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct) ?? user.UserName;
        db.Notices.Add(new Notice { Audience = audience, AudienceLabel = label, Title = title, Body = body, Recipients = to.Count, SentByName = sender });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { recipients = to.Count });
    }

    private const string StudentsLabel = "Students";
    private const string TeachersLabel = "Faculty";
}
