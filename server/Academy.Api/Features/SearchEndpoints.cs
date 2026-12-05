using Academy.Api.Data;
using Academy.Api.Domain;
using Academy.Api.Infrastructure.Auth;
using Academy.Api.Infrastructure.Tenancy;
using Academy.Api.Infrastructure.Web;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Features;

/// <summary>
/// The search box in the top bar (Ctrl+K): a few matches of each kind of record. Every group checks the same
/// permission as the screen it opens, and the academy's query filter keeps results inside the caller's own academy.
/// Pages and actions ("add student", "branding") are matched in the browser, so they need no call here.
/// </summary>
public static class SearchEndpoints
{
    public const int MinLength = 2;
    private const int MaxLength = 60;
    private const int PerGroup = 5;

    public sealed record SearchItem(string Id, string Title, string Subtitle, string Url);
    public sealed record SearchGroup(string Key, string Title, IReadOnlyList<SearchItem> Items);
    public sealed record SearchResponse(IReadOnlyList<SearchGroup> Groups);

    public static void MapSearchEndpoints(this RouteGroupBuilder academy) => academy.MapGet("/search", Search);

    public static void MapPlatformSearchEndpoints(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/platform/search", PlatformSearch).RequireAuthorization(Policies.Owner);

    private static string? Clean(string? q)
    {
        var text = (q ?? "").Trim();
        if (text.Length < MinLength) return null;
        return text.Length > MaxLength ? text[..MaxLength] : text;
    }

    private static async Task<IResult> Search(
        string? q, AcademyDbContext db, ICurrentUser user, AcademicYearScope years, CancellationToken ct)
    {
        if (Clean(q) is not { } text) return Results.Ok(new SearchResponse([]));
        var like = QueryExtensions.Like(text);
        var role = user.Role;
        bool Can(string permission) => RolePermissions.Has(role, permission);
        var groups = new List<SearchGroup>();
        void Add(string key, string title, List<SearchItem> items)
        {
            if (items.Count > 0) groups.Add(new SearchGroup(key, title, items));
        }

        if (Can(Permissions.StudentsRead))
        {
            // Every year, so last year's record of a student who still owes money turns up too; the selected year first.
            var yearId = (await years.GetAsync(ct))?.Id;
            var rows = await db.Students.AsNoTracking()
                .Where(s => EF.Functions.ILike(s.FullName, like) || EF.Functions.ILike(s.Email, like) || EF.Functions.ILike(s.Phone, like))
                .OrderBy(s => s.AcademicYearId == yearId ? 0 : 1).ThenByDescending(s => s.Active).ThenBy(s => s.FullName)
                .Take(PerGroup)
                .Select(s => new { s.Id, s.FullName, Course = s.Course.Name, Year = s.AcademicYear.Name, s.Phone, s.Active })
                .ToListAsync(ct);
            Add("students", "Students", rows.Select(s => new SearchItem(s.Id.ToString(), s.FullName,
                Join(s.Course, s.Year, s.Phone, s.Active ? "" : "inactive"), $"/app/students?open={s.Id}")).ToList());
        }

        if (Can(Permissions.FacultyRead))
        {
            var rows = await db.Faculty.AsNoTracking()
                .Where(f => EF.Functions.ILike(f.FullName, like) || EF.Functions.ILike(f.Email, like) || EF.Functions.ILike(f.Phone, like)
                            || EF.Functions.ILike(f.Specialization, like))
                .OrderByDescending(f => f.Active).ThenBy(f => f.FullName)
                .Take(PerGroup)
                .Select(f => new { f.Id, f.FullName, f.Specialization, f.Phone, f.Active })
                .ToListAsync(ct);
            Add("faculty", "Faculty", rows.Select(f => new SearchItem(f.Id.ToString(), f.FullName,
                Join(f.Specialization, f.Phone, f.Active ? "" : "inactive"), $"/app/faculty?q={Uri.EscapeDataString(f.FullName)}")).ToList());
        }

        if (Can(Permissions.AdmissionsManage))
        {
            var rows = await db.AdmissionApplications.AsNoTracking()
                .Where(a => EF.Functions.ILike(a.FullName, like) || EF.Functions.ILike(a.Email, like) || EF.Functions.ILike(a.Phone, like))
                .OrderBy(a => a.Status == AdmissionStatus.Pending ? 0 : 1).ThenByDescending(a => a.CreatedAtUtc)
                .Take(PerGroup)
                .Select(a => new { a.Id, a.FullName, Course = a.Course.Name, a.Status, a.Phone })
                .ToListAsync(ct);
            Add("admissions", "Admission applications", rows.Select(a => new SearchItem(a.Id.ToString(), a.FullName,
                Join(a.Course, a.Status.ToString(), a.Phone), $"/app/admissions?status={a.Status}")).ToList());
        }

        if (Can(Permissions.PaymentsRead))
        {
            // A receipt number (RCP-000123, 000123 or 123) finds that receipt; anything else finds the student's payments, newest first.
            var payments = db.StudentPayments.AsNoTracking();
            payments = ReceiptNumber(text) is { } receipt
                ? payments.Where(p => p.ReceiptNumber == receipt)
                : payments.Where(p => EF.Functions.ILike(p.Student.FullName, like) || EF.Functions.ILike(p.Notes, like));
            var rows = await payments
                .OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.ReceiptNumber)
                .Take(PerGroup)
                .Select(p => new { p.Id, p.ReceiptNumber, p.Amount, p.Kind, p.PaidOn, p.Status, Student = p.Student.FullName })
                .ToListAsync(ct);
            Add("payments", "Payments", rows.Select(p => new SearchItem(p.Id.ToString(),
                $"{(p.Kind == PaymentKind.Refund ? "Refund" : "Receipt")} {StudentLedger.ReceiptLabel(p.ReceiptNumber)} · ₹{p.Amount:#,0.##}",
                Join(p.Student, p.PaidOn.ToString("d MMM yyyy"), p.Status == LedgerStatus.Voided ? "voided" : ""),
                $"/app/payments/{p.Id}/receipt")).ToList());
        }

        if (Can(Permissions.ExpensesRead))
        {
            var rows = await db.Expenses.AsNoTracking()
                .Where(e => EF.Functions.ILike(e.Title, like) || EF.Functions.ILike(e.Notes, like) || EF.Functions.ILike(e.Category, like))
                .OrderByDescending(e => e.SpentOn)
                .Take(PerGroup)
                .Select(e => new { e.Id, e.Title, e.Amount, e.Category, e.SpentOn })
                .ToListAsync(ct);
            Add("expenses", "Expenses", rows.Select(e => new SearchItem(e.Id.ToString(), e.Title,
                Join($"₹{e.Amount:#,0.##}", e.Category, e.SpentOn.ToString("d MMM yyyy")), $"/app/expenses?q={Uri.EscapeDataString(e.Title)}")).ToList());
        }

        if (Can(Permissions.CoursesRead))
        {
            var courses = await db.Courses.AsNoTracking()
                .Where(c => EF.Functions.ILike(c.Name, like))
                .OrderByDescending(c => c.Active).ThenBy(c => c.Name).Take(PerGroup)
                .Select(c => new { c.Id, c.Name, c.Active })
                .ToListAsync(ct);
            var subjects = await db.Subjects.AsNoTracking()
                .Where(s => EF.Functions.ILike(s.Name, like) || EF.Functions.ILike(s.Code, like))
                .OrderByDescending(s => s.Active).ThenBy(s => s.Name).Take(PerGroup)
                .Select(s => new { s.Id, s.Name, s.Code, s.Active })
                .ToListAsync(ct);
            Add("courses", "Courses and subjects", [
                .. courses.Select(c => new SearchItem(c.Id.ToString(), c.Name, Join("Course", c.Active ? "" : "inactive"), "/app/courses")),
                .. subjects.Select(s => new SearchItem(s.Id.ToString(), s.Name, Join("Subject", s.Code, s.Active ? "" : "inactive"), "/app/subjects")),
            ]);
        }

        if (Can(Permissions.TestsRead))
        {
            var rows = await db.Tests.AsNoTracking()
                .Where(t => EF.Functions.ILike(t.Title, like))
                .OrderByDescending(t => t.TestDate).Take(PerGroup)
                .Select(t => new { t.Id, t.Title, Course = t.Course.Name, Subject = t.Subject.Name, t.TestDate })
                .ToListAsync(ct);
            Add("tests", "Tests", rows.Select(t => new SearchItem(t.Id.ToString(), t.Title,
                Join(t.Course, t.Subject, t.TestDate.ToString("d MMM yyyy")), "/app/tests")).ToList());
        }

        if (Can(Permissions.TeachingStudio)
            && (await TeachingStudio.AccessAsync(db, user, ct)).Level != TeachingAccess.None)
        {
            // The same slides the studio's library would show this login.
            var studio = role == Roles.Faculty ? "/teacher/teaching" : "/app/teaching";
            var rows = await TeachingStudio.Visible(db, user).AsNoTracking()
                .Where(d => EF.Functions.ILike(d.Title, like) || EF.Functions.ILike(d.Subject, like) || EF.Functions.ILike(d.ClassName, like))
                .OrderByDescending(d => d.UpdatedAtUtc).Take(PerGroup)
                .Select(d => new { d.Id, d.Title, d.Subject, d.ClassName })
                .ToListAsync(ct);
            Add("slides", "Slides", rows.Select(d => new SearchItem(d.Id.ToString(), d.Title,
                Join(d.Subject, d.ClassName), $"{studio}?deck={d.Id}")).ToList());
        }

        return Results.Ok(new SearchResponse(groups));
    }

    private static async Task<IResult> PlatformSearch(string? q, AcademyDbContext db, CancellationToken ct)
    {
        if (Clean(q) is not { } text) return Results.Ok(new SearchResponse([]));
        var like = QueryExtensions.Like(text);
        var rows = await db.Tenants.AsNoTracking()
            .Where(t => EF.Functions.ILike(t.Name, like) || EF.Functions.ILike(t.Code, like)
                        || EF.Functions.ILike(t.ContactName, like) || EF.Functions.ILike(t.ContactEmail, like) || EF.Functions.ILike(t.ContactPhone, like))
            .OrderBy(t => t.Name).Take(PerGroup * 2)
            .Select(t => new { t.Id, t.Name, t.Code, t.ContactName, t.Status })
            .ToListAsync(ct);
        var items = rows.Select(t => new SearchItem(t.Id.ToString(), t.Name,
            Join(t.Code, t.ContactName, t.Status == TenantStatus.Active ? "" : t.Status.ToString().ToLowerInvariant()), $"/platform/academies/{t.Id}")).ToList();
        return Results.Ok(new SearchResponse(items.Count > 0 ? [new SearchGroup("academies", "Academies", items)] : []));
    }

    private static long? ReceiptNumber(string text)
    {
        var digits = text.Trim().TrimStart('#');
        if (digits.StartsWith("RCP", StringComparison.OrdinalIgnoreCase)) digits = digits[3..].TrimStart('-', ' ');
        return digits.Length is > 0 and <= 12 && digits.All(char.IsAsciiDigit) ? long.Parse(digits) : null;
    }

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
}
