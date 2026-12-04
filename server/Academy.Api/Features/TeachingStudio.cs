using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Academy.Api.Data;
using Academy.Api.Domain;
using Academy.Api.Infrastructure.Ai;
using Academy.Api.Infrastructure.Auth;
using Academy.Api.Infrastructure.Tenancy;
using Academy.Api.Infrastructure.Usage;
using Academy.Api.Infrastructure.Web;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Features;

/// <summary>One slide: a question as it is written on the board, with the teacher's private answer.</summary>
public sealed record TeachingSlide(
    string Type,
    string Question,
    List<string>? Options = null,
    string Answer = "",
    string Space = "medium");

/// <summary>
/// Teaching Studio: a teacher pastes or uploads chapter notes and gets classroom slides, one question per slide,
/// in the academy's style. The AI converter (Claude) handles any notes, PDFs and photos; built-in rules handle
/// neatly numbered notes and take over when AI is not set up, is over the month's allowance, or fails.
/// The PowerPoint itself is drawn in the browser.
/// </summary>
public static class TeachingStudio
{
    public const int MaxFileBytes = 10 * 1024 * 1024;
    public const int MaxNotesChars = 120_000;
    public const int MaxSlides = 150;

    public static readonly string[] SlideTypes = ["title", "question", "mcq", "numerical", "derivation", "concept", "diagram", "blank"];
    public static readonly string[] Spaces = ["small", "medium", "large"];
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public sealed record ConvertRequest(
        string? Title, string? Subject, string? ClassName, string? Notes, string? FileName, string? FileDataUrl, bool UseAi = true,
        string? Tier = null);

    public sealed record SaveRequest(
        string? Title, string? Subject, string? ClassName, string? Pattern, string? Accent, string? Theme, List<TeachingSlide>? Slides);

    public sealed record PublishRequest(List<Guid>? CourseIds, bool ShareAnswers);

    /// <summary>What the teacher is about to convert, to price it before uploading.</summary>
    public sealed record EstimateRequest(int Chars, int PdfPages, bool Photo);

    /// <summary>The academy's AI choices, set by its Super Admins and Admins.</summary>
    public sealed record AiSettingsRequest(string? DefaultTier, int? TeacherMonthlyCap);

    public static void MapTeachingStudioEndpoints(this RouteGroupBuilder academy)
    {
        var group = academy.MapGroup("/teaching").RequirePermission(Permissions.TeachingStudio);
        group.MapGet("/status", Status);
        group.MapPost("/estimate", Estimate);
        group.MapPut("/ai-settings", SaveAiSettings);
        group.MapGet("/decks", List);
        group.MapGet("/decks/{id:guid}", Get);
        group.MapPost("/decks", Convert).WithMetadata(new RequestSizeLimitAttribute(16_000_000));
        group.MapPut("/decks/{id:guid}", Save);
        group.MapPost("/decks/{id:guid}/duplicate", Duplicate);
        group.MapDelete("/decks/{id:guid}", Delete);
        group.MapGet("/courses", Courses);
        group.MapPut("/decks/{id:guid}/publish", Publish);
        group.MapTeachingLiveEndpoints();

        // Students read the decks published to their course: questions always, answers only when the teacher shares them.
        var notes = academy.MapGroup("/me/student/notes").RequirePermission(Permissions.StudentPortal);
        notes.MapGet("", StudentNotes);
        notes.MapGet("/{id:guid}", StudentNote);
        group.MapTeachingSessionEndpoints(notes);
    }

    /// <summary>Each subject's default look: the label on its slides and its accent colour.</summary>
    public static (string Pattern, string Accent) DefaultStyle(string subject) => subject.Trim().ToLowerInvariant() switch
    {
        var s when s.Contains("math") => ("SOLVE", "#79dfb8"),
        var s when s.Contains("chem") => ("REACTION / CONCEPT", "#c5a5ff"),
        var s when s.Contains("bio") => ("CONCEPT CHECK", "#a1e38e"),
        var s when s.Contains("phys") => ("QUESTION", "#f3c86b"),
        var s when s.Contains("account") || s.Contains("commerce") || s.Contains("econom") => ("PROBLEM", "#7cc4ff"),
        var s when s.Contains("english") || s.Contains("hindi") || s.Contains("language") => ("PRACTICE", "#ffb38a"),
        _ => ("QUESTION", "#f3c86b")
    };

    private static async Task<IResult> Status(NotesAi ai, AiCreditService credits, AiCatalog catalog, ICurrentUser user, CancellationToken ct)
    {
        var b = await credits.BalanceAsync(user.UserId, ct);
        return Results.Ok(new
        {
            aiEnabled = ai.Enabled,
            credits = new
            {
                monthly = b.Monthly, monthlyUsed = Round(b.MonthlyUsed), topUp = Round(b.TopUp), debt = Round(b.Debt), held = Round(b.Held),
                available = b.Available is { } a ? Round(a) : (decimal?)null,
                teacherCap = b.TeacherCap, teacherUsed = Round(b.TeacherUsed), topUpCredits = b.TopUpCredits
            },
            defaultTier = b.DefaultTier,
            tiers = AiCatalog.Tiers.Select(t => new { t.Key, t.Label, t.Blurb, allowed = b.Tiers.Contains(t.Key), typical = Typical(catalog, t) }),
            canManage = CanManage(user),
            maxFileMb = MaxFileBytes / (1024 * 1024),
            maxSlides = MaxSlides
        });
    }

    private static decimal Round(decimal credits) => decimal.Round(credits, 1, MidpointRounding.AwayFromZero);

    /// <summary>What a typical 20-question typed chapter (about 6,000 characters) costs on a model, for the picker.</summary>
    private static decimal Typical(AiCatalog catalog, AiTier tier)
    {
        var (input, output) = AiCatalog.EstimateTokens(6_000, 0, false);
        return Round(catalog.Credits(tier, input, output));
    }

    private static bool CanManage(ICurrentUser user) => user.Role is Roles.SuperAdmin or Roles.Admin;

    /// <summary>About how many credits the notes will use on each model, before the teacher converts.</summary>
    private static IResult Estimate(EstimateRequest request, AiCatalog catalog)
    {
        var (input, output) = AiCatalog.EstimateTokens(Math.Clamp(request.Chars, 0, MaxNotesChars), Math.Clamp(request.PdfPages, 0, 2_000), request.Photo);
        return Results.Ok(AiCatalog.Tiers.ToDictionary(t => t.Key, t => Round(catalog.Credits(t, input, output))));
    }

    private static async Task<IResult> SaveAiSettings(AiSettingsRequest request, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (!CanManage(user)) return ApiResults.Error(StatusCodes.Status403Forbidden, "Only Super Admins and Admins can change the AI settings.");
        if (AiCatalog.Find(request.DefaultTier) is not { } tier) return ApiResults.Bad("Pick the model to start with.");
        if (request.TeacherMonthlyCap is < 0 or > 1_000_000) return ApiResults.Bad("Enter a monthly limit per teacher, or leave it blank for none.");
        var tenant = await db.Tenants.FirstAsync(t => t.Id == user.TenantId, ct);
        tenant.AiDefaultTier = tier.Key;
        tenant.AiTeacherMonthlyCap = request.TeacherMonthlyCap;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { success = true });
    }

    /// <summary>Super Admins and Admins see every deck in the academy; anyone else sees their own.</summary>
    internal static IQueryable<TeachingDeck> Visible(AcademyDbContext db, ICurrentUser user) =>
        user.Role is Roles.SuperAdmin or Roles.Admin ? db.TeachingDecks : db.TeachingDecks.Where(d => d.CreatedByUserId == user.UserId);

    private static async Task<IResult> List(AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var users = db.Users.AsNoTracking();
        var decks = await Visible(db, user).AsNoTracking().OrderByDescending(d => d.UpdatedAtUtc)
            .Select(d => new
            {
                d.Id, d.Title, d.Subject, d.ClassName, d.Pattern, d.Accent, d.Theme, d.ConvertedBy, d.UpdatedAtUtc, d.SlidesJson,
                d.PublishedAtUtc, Courses = db.TeachingDeckCourses.Count(c => c.DeckId == d.Id),
                Owner = users.Where(u => u.Id == d.CreatedByUserId).Select(u => u.DisplayName).FirstOrDefault() ?? ""
            })
            .Take(500).ToListAsync(ct);
        return Results.Ok(decks.Select(d => new
        {
            d.Id, d.Title, d.Subject, d.ClassName, d.Pattern, d.Accent, d.Theme, d.ConvertedBy, d.UpdatedAtUtc, d.Owner,
            publishedCourses = d.PublishedAtUtc is null ? 0 : d.Courses,
            slideCount = Slides(d.SlidesJson).Count
        }));
    }

    internal static List<TeachingSlide> Slides(string json)
    {
        try { return JsonSerializer.Deserialize<List<TeachingSlide>>(json, Json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static async Task<object> ShapeAsync(AcademyDbContext db, TeachingDeck d, CancellationToken ct)
    {
        var courseIds = await db.TeachingDeckCourses.Where(c => c.DeckId == d.Id).Select(c => c.CourseId).ToListAsync(ct);
        return new
        {
            d.Id, d.Title, d.Subject, d.ClassName, d.Pattern, d.Accent, d.Theme, d.ConvertedBy, d.Notes, d.UpdatedAtUtc, d.CreatedAtUtc,
            d.PublishedAtUtc, d.ShareAnswers, courseIds,
            slides = Slides(d.SlidesJson)
        };
    }

    private static async Task<IResult> Get(Guid id, AcademyDbContext db, ICurrentUser user, CancellationToken ct) =>
        await Visible(db, user).AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct) is { } deck
            ? Results.Ok(await ShapeAsync(db, deck, ct))
            : Results.NotFound();

    private static async Task<IResult> Convert(
        ConvertRequest request, AcademyDbContext db, NotesAi ai, AiCatalog catalog, AiCreditService credits, ICurrentUser user,
        HttpContext http, ILogger<NotesAi> logger, CancellationToken ct)
    {
        if (!Validate.Name(request.Title, 200)) return ApiResults.Bad("Enter the chapter name.");
        if (!Validate.Name(request.Subject, 80)) return ApiResults.Bad("Enter the subject.");

        NotesFile? file = null;
        if (!string.IsNullOrWhiteSpace(request.FileDataUrl))
        {
            if (!NotesFile.TryRead(request.FileName, request.FileDataUrl, out file, out var error)) return ApiResults.Bad(error);
        }
        var text = ((request.Notes ?? "").Trim() + "\n\n" + (file?.Text ?? "")).Trim();
        if (text.Length > MaxNotesChars) return ApiResults.Bad($"The notes are too long for one chapter ({text.Length:N0} characters). Split them into parts of up to {MaxNotesChars:N0}.");
        if (text.Length == 0 && file?.Binary is null) return ApiResults.Bad("Paste the chapter notes or upload a file.");

        // AI when it is set up, wanted, in the plan and paid for with credits; the built-in rules otherwise.
        string? note = null;
        List<TeachingSlide>? slides = null;
        var by = "Rules";
        decimal? charged = null;
        if (request.UseAi && ai.Enabled)
        {
            var balance = await credits.BalanceAsync(user.UserId, ct);
            var tier = AiCatalog.Find(request.Tier ?? balance.DefaultTier);
            if (tier is null || !balance.Tiers.Contains(tier.Key))
                return ApiResults.Bad("Pick one of the AI models in the academy's plan.");

            if (balance.NoAi)
            {
                note = "The academy's plan does not include AI conversion, so the built-in rules made these slides. Upgrading the plan adds AI slides.";
            }
            else
            {
                var pages = file?.MediaType == "application/pdf" ? AiCatalog.PdfPages(file.Binary!) : 0;
                var (inTokens, outTokens) = AiCatalog.EstimateTokens(text.Length, pages, file?.Binary is not null && pages == 0);
                var estimate = catalog.Credits(tier, inTokens, outTokens);
                var hold = await credits.HoldAsync(tier, estimate, request.Title!.Trim(), ct);
                if (!hold.Ok) return NotEnough(hold, estimate, tier, catalog, inTokens, outTokens, balance);

                UsageTracker.Tag(http, "Teaching studio (AI)");
                try
                {
                    var (made, usage) = await ai.ConvertAsync(catalog.Model(tier), request.Subject!.Trim(), request.ClassName?.Trim() ?? "", request.Title!.Trim(), text, file, ct);
                    charged = await credits.ChargeAsync(hold.HoldId!.Value, tier, usage, catalog, CancellationToken.None);
                    slides = made;
                    by = "AI";
                }
                catch (NotesAiException ex)
                {
                    note = ex.Message;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "AI notes conversion failed");
                    note = "The AI converter could not be reached, so the built-in rules made these slides. Try again later for AI slides.";
                }
                finally
                {
                    // Nothing is charged when the AI did not make the slides.
                    if (charged is null) await credits.RefundAsync(hold.HoldId!.Value, "AI did not finish", CancellationToken.None);
                }
                if (note is not null) note += " No AI credits were used.";
            }
        }

        if (slides is null)
        {
            if (text.Length == 0)
                return ApiResults.Bad(ai.Enabled
                    ? note ?? "This file needs the AI converter. Try again, or paste the notes as text."
                    : "PDFs and photos need the AI converter, which is not set up yet. Paste the notes as text or upload a Word file.");
            slides = NotesRules.Convert(text);
        }
        if (slides.Count == 0) return ApiResults.Bad("No questions or content were found in these notes.");

        var (pattern, accent) = DefaultStyle(request.Subject!);
        var deck = new TeachingDeck
        {
            Title = request.Title!.Trim(),
            Subject = request.Subject!.Trim(),
            ClassName = Validate.Text(request.ClassName, 80),
            Pattern = pattern,
            Accent = accent,
            Notes = text,
            SlidesJson = JsonSerializer.Serialize(slides.Take(MaxSlides).ToList(), Json),
            ConvertedBy = by
        };
        db.TeachingDecks.Add(deck);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { deck = await ShapeAsync(db, deck, ct), note, credits = charged is { } c ? Round(c) : (decimal?)null });
    }

    /// <summary>
    /// 409 with what the teacher can do instead: a cheaper model that fits what is left, the built-in rules (free),
    /// or asking an admin for more credits. Notes too big for even the cheapest model are best split in two.
    /// </summary>
    private static IResult NotEnough(AiHold hold, decimal estimate, AiTier tier, AiCatalog catalog, long inTokens, long outTokens, AiBalance balance)
    {
        var left = hold.Available ?? 0;
        var cheaper = AiCatalog.Tiers
            .Where(t => t.Key != tier.Key && balance.Tiers.Contains(t.Key))
            .Select(t => new { t.Key, t.Label, credits = Round(catalog.Credits(t, inTokens, outTokens)) })
            .Where(t => t.credits <= left)
            .OrderByDescending(t => t.credits)
            .FirstOrDefault();
        var cheapest = balance.Tiers.Select(k => catalog.Credits(AiCatalog.Find(k)!, inTokens, outTokens)).DefaultIfEmpty(estimate).Min();
        return Results.Json(new
        {
            error = hold.Message,
            code = hold.Code,
            estimate = Round(estimate),
            available = Round(left),
            cheaper,
            // Even the cheapest model needs more than the academy's whole month: smaller parts will fit better.
            split = balance.Monthly is { } m && m > 0 && cheapest > m / 2m,
            canTopUp = balance.TopUpCredits > 0
        }, statusCode: StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> Save(Guid id, SaveRequest request, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var deck = await Visible(db, user).FirstOrDefaultAsync(d => d.Id == id, ct);
        if (deck is null) return Results.NotFound();
        if (!Validate.Name(request.Title, 200)) return ApiResults.Bad("Enter the chapter name.");
        if (!Validate.Name(request.Subject, 80)) return ApiResults.Bad("Enter the subject.");
        if (request.Accent is { } a && !Regex.IsMatch(a, "^#[0-9a-fA-F]{6}$")) return ApiResults.Bad("Pick an accent colour.");
        var slides = request.Slides ?? [];
        if (slides.Count > MaxSlides) return ApiResults.Bad($"A presentation can have at most {MaxSlides} slides.");

        deck.Title = request.Title!.Trim();
        deck.Subject = request.Subject!.Trim();
        deck.ClassName = Validate.Text(request.ClassName, 80);
        deck.Pattern = string.IsNullOrWhiteSpace(request.Pattern) ? deck.Pattern : request.Pattern.Trim()[..Math.Min(40, request.Pattern.Trim().Length)];
        deck.Accent = request.Accent ?? deck.Accent;
        deck.Theme = request.Theme == "Light" ? "Light" : "Dark";
        deck.SlidesJson = JsonSerializer.Serialize(slides.Select(Clean).ToList(), Json);
        deck.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Results.Ok(await ShapeAsync(db, deck, ct));
    }

    private static async Task<IResult> Duplicate(Guid id, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var source = await Visible(db, user).AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (source is null) return Results.NotFound();
        var copy = new TeachingDeck
        {
            Title = (source.Title + " (copy)")[..Math.Min(200, source.Title.Length + 7)],
            Subject = source.Subject, ClassName = source.ClassName, Pattern = source.Pattern, Accent = source.Accent,
            Theme = source.Theme, Notes = source.Notes, SlidesJson = source.SlidesJson, ConvertedBy = source.ConvertedBy
        };
        db.TeachingDecks.Add(copy);
        await db.SaveChangesAsync(ct);
        return Results.Ok(await ShapeAsync(db, copy, ct));
    }

    /// <summary>The academy's active courses, to publish a deck to.</summary>
    private static async Task<IResult> Courses(AcademyDbContext db, CancellationToken ct) =>
        Results.Ok(await db.Courses.AsNoTracking().Where(c => c.Active).OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct));

    /// <summary>
    /// Publishes the deck to the students of the chosen courses (an empty list makes it private again). Students
    /// always read the latest saved version; answers are shown to them only when <see cref="PublishRequest.ShareAnswers"/> is on.
    /// </summary>
    private static async Task<IResult> Publish(Guid id, PublishRequest request, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var deck = await Visible(db, user).FirstOrDefaultAsync(d => d.Id == id, ct);
        if (deck is null) return Results.NotFound();
        var wanted = (request.CourseIds ?? []).Distinct().ToList();
        if (wanted.Count > 0 && await db.Courses.CountAsync(c => wanted.Contains(c.Id) && c.Active, ct) != wanted.Count)
            return ApiResults.Bad("Pick courses from the list.");

        var existing = await db.TeachingDeckCourses.Where(c => c.DeckId == id).ToListAsync(ct);
        db.TeachingDeckCourses.RemoveRange(existing.Where(c => !wanted.Contains(c.CourseId)));
        foreach (var courseId in wanted.Where(w => existing.All(c => c.CourseId != w)))
            db.TeachingDeckCourses.Add(new TeachingDeckCourse { DeckId = id, CourseId = courseId });
        deck.ShareAnswers = request.ShareAnswers;
        deck.PublishedAtUtc = wanted.Count > 0 ? DateTime.UtcNow : null;
        await db.SaveChangesAsync(ct);
        return Results.Ok(await ShapeAsync(db, deck, ct));
    }

    // ---- The student portal ----

    private static async Task<Guid?> StudentCourseAsync(AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var studentId = await db.Users.Where(u => u.Id == user.UserId).Select(u => u.StudentId).FirstOrDefaultAsync(ct);
        if (studentId is null) return null;
        return await db.Students.Where(s => s.Id == studentId).Select(s => (Guid?)s.CourseId).FirstOrDefaultAsync(ct);
    }

    private static IQueryable<TeachingDeck> PublishedTo(AcademyDbContext db, Guid courseId) =>
        db.TeachingDecks.Where(d => d.PublishedAtUtc != null && db.TeachingDeckCourses.Any(c => c.DeckId == d.Id && c.CourseId == courseId));

    private static IResult NotLinked() =>
        ApiResults.Error(StatusCodes.Status403Forbidden, "This login is not linked to a student record. Ask the academy to check it.");

    private static async Task<IResult> StudentNotes(AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (await StudentCourseAsync(db, user, ct) is not { } courseId) return NotLinked();
        var users = db.Users.AsNoTracking();
        var decks = await PublishedTo(db, courseId).AsNoTracking().OrderByDescending(d => d.PublishedAtUtc)
            .Select(d => new
            {
                d.Id, d.Title, d.Subject, d.ClassName, d.Accent, d.Theme, d.Pattern, d.ShareAnswers, d.PublishedAtUtc, d.UpdatedAtUtc, d.SlidesJson,
                Teacher = users.Where(u => u.Id == d.CreatedByUserId).Select(u => u.DisplayName).FirstOrDefault() ?? ""
            })
            .Take(300).ToListAsync(ct);
        return Results.Ok(decks.Select(d => new
        {
            d.Id, d.Title, d.Subject, d.ClassName, d.Accent, d.Theme, d.Pattern, d.ShareAnswers, d.PublishedAtUtc, d.UpdatedAtUtc, d.Teacher,
            slideCount = Slides(d.SlidesJson).Count
        }));
    }

    private static async Task<IResult> StudentNote(Guid id, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (await StudentCourseAsync(db, user, ct) is not { } courseId) return NotLinked();
        var d = await PublishedTo(db, courseId).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return Results.NotFound();
        var slides = Slides(d.SlidesJson);
        var classes = await TeachingSessions.SharedClassesAsync(db, d.Id, ct);
        return Results.Ok(new
        {
            d.Id, d.Title, d.Subject, d.ClassName, d.Pattern, d.Accent, d.Theme, d.ShareAnswers, d.PublishedAtUtc, d.UpdatedAtUtc,
            // The teacher's answers stay private unless they chose to share them.
            slides = d.ShareAnswers ? slides : slides.Select(s => s with { Answer = "" }).ToList(),
            // Classes the teacher shared: the slides as taught, with what they wrote on them.
            classes
        });
    }

    /// <summary>A deck published to the signed-in student's course, or null.</summary>
    internal static async Task<TeachingDeck?> StudentDeckAsync(AcademyDbContext db, ICurrentUser user, Guid deckId, CancellationToken ct) =>
        await StudentCourseAsync(db, user, ct) is { } courseId
            ? await PublishedTo(db, courseId).AsNoTracking().FirstOrDefaultAsync(d => d.Id == deckId, ct)
            : null;

    private static async Task<IResult> Delete(Guid id, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var deck = await Visible(db, user).FirstOrDefaultAsync(d => d.Id == id, ct);
        if (deck is null) return Results.NotFound();
        db.TeachingDecks.Remove(deck);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { success = true });
    }

    /// <summary>Keeps a slide within known types and sensible lengths.</summary>
    public static TeachingSlide Clean(TeachingSlide s) => new(
        SlideTypes.Contains(s.Type) ? s.Type : "question",
        Cut(s.Question, 2000),
        s.Options is { Count: > 0 } o ? o.Where(x => !string.IsNullOrWhiteSpace(x)).Take(6).Select(x => Cut(x, 300)).ToList() : null,
        Cut(s.Answer, 4000),
        Spaces.Contains(s.Space) ? s.Space : "medium");

    private static string Cut(string? text, int max) { var t = (text ?? "").Trim(); return t.Length > max ? t[..max] : t; }
}

/// <summary>An uploaded notes file: its text (TXT, Markdown, Word), or its bytes for the AI to read (PDF, photo).</summary>
public sealed class NotesFile
{
    public string Name { get; private init; } = "";
    public string Text { get; private init; } = "";
    public byte[]? Binary { get; private init; }
    /// <summary>application/pdf, image/png, image/jpeg or image/webp, for <see cref="Binary"/>.</summary>
    public string MediaType { get; private init; } = "";

    public static bool TryRead(string? fileName, string? dataUrl, out NotesFile? file, out string error)
    {
        file = null;
        error = "Upload a TXT, Word (.docx), PDF or photo of the notes.";
        var comma = (dataUrl ?? "").IndexOf(',');
        if (comma < 0) return false;
        byte[] bytes;
        try { bytes = System.Convert.FromBase64String(dataUrl![(comma + 1)..]); }
        catch (FormatException) { return false; }
        if (bytes.Length == 0) return false;
        if (bytes.Length > TeachingStudio.MaxFileBytes) { error = $"The file is larger than {TeachingStudio.MaxFileBytes / (1024 * 1024)} MB."; return false; }
        var name = Path.GetFileName(fileName ?? "notes");
        var ext = Path.GetExtension(name).ToLowerInvariant();

        if (bytes.AsSpan().StartsWith("%PDF-"u8)) { file = new() { Name = name, Binary = bytes, MediaType = "application/pdf" }; return true; }
        if (bytes.AsSpan().StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47])) { file = new() { Name = name, Binary = bytes, MediaType = "image/png" }; return true; }
        if (bytes.AsSpan().StartsWith((byte[])[0xFF, 0xD8, 0xFF])) { file = new() { Name = name, Binary = bytes, MediaType = "image/jpeg" }; return true; }
        if (bytes.Length > 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8))
        { file = new() { Name = name, Binary = bytes, MediaType = "image/webp" }; return true; }
        if (bytes.AsSpan().StartsWith("PK"u8))
        {
            if (ReadDocx(bytes) is not { } docx) { error = "This file could not be read. Save it as a Word (.docx) file and try again."; return false; }
            file = new() { Name = name, Text = docx };
            return true;
        }
        if (ext is ".txt" or ".md" or ".text" or "")
        {
            file = new() { Name = name, Text = Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n").Trim('﻿') };
            return true;
        }
        if (ext == ".doc") error = "Old Word (.doc) files cannot be read. Save it as .docx and upload again.";
        return false;
    }

    /// <summary>
    /// The text of a Word file, paragraph by paragraph. Numbered and bulleted list items keep a marker
    /// ("Q." for numbered), since Word stores the numbers separately from the text.
    /// </summary>
    private static string? ReadDocx(byte[] bytes)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var entry = zip.GetEntry("word/document.xml");
            if (entry is null) return null;
            using var stream = entry.Open();
            var doc = XDocument.Load(stream);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            var lines = new List<string>();
            foreach (var p in doc.Descendants(w + "p"))
            {
                var sb = new StringBuilder();
                foreach (var node in p.Descendants())
                {
                    if (node.Name == w + "t") sb.Append(node.Value);
                    else if (node.Name == w + "tab") sb.Append(' ');
                    else if (node.Name == w + "br") sb.Append('\n');
                }
                var text = sb.ToString().Trim();
                if (text.Length == 0) { lines.Add(""); continue; }
                var numbered = p.Descendants(w + "numPr").Any();
                lines.Add(numbered && !NotesRules.StartsQuestion(text) ? "Q. " + text : text);
            }
            return string.Join("\n", lines).Trim();
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException) { return null; }
    }
}

/// <summary>
/// The built-in converter: finds questions in notes written the usual way (numbered lines, "Q1", "Example",
/// "Exercise", options a–d, "Ans:" or "Solution:"). Notes without such markers become one slide per paragraph.
/// </summary>
public static partial class NotesRules
{
    [GeneratedRegex(@"^\s*(?:Q(?:ue(?:stion)?|ues)?\s*\.?\s*\d*\s*[.:)\-]|Q\s*\d+|\d{1,3}\s*[.)]|(?:Ex(?:ample|ercise)?|Problem|Illustration)\s*\.?\s*\d*\s*[.:)\-]|प्रश्न\s*\d*\s*[.:)\-]?)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex QuestionStart();

    [GeneratedRegex(@"^\s*(?:Ans(?:wer)?|Sol(?:ution|n)?|Hint|Explanation|उत्तर|हल)\s*[.:)\-]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex AnswerStart();

    [GeneratedRegex(@"^\s*\(?([a-dA-D])[).]\s+(.*)$")]
    private static partial Regex OptionLine();

    [GeneratedRegex(@"^\s*#{1,6}\s+(.*)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"\b(find|calculate|compute|evaluate|how much|how many|determine|solve|kg|m/s|km|cm|°|%|ज्ञात)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NumericalWords();

    [GeneratedRegex(@"\b(derive|prove|show that|deduce|सिद्ध)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DerivationWords();

    [GeneratedRegex(@"\b(define|what is|what are|explain|describe|state|differentiate|why|परिभाषा|समझाइए)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ConceptWords();

    [GeneratedRegex(@"\b(diagram|draw|label|sketch|चित्र)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DiagramWords();

    public static bool StartsQuestion(string line) => QuestionStart().IsMatch(line);

    public static List<TeachingSlide> Convert(string notes)
    {
        var lines = notes.Replace("\r\n", "\n").Split('\n');
        var hasQuestions = lines.Count(l => QuestionStart().IsMatch(l)) >= 2;
        return hasQuestions ? ByQuestions(lines) : ByParagraphs(lines);
    }

    private sealed class Draft
    {
        public StringBuilder Question { get; } = new();
        public StringBuilder Answer { get; } = new();
        public List<string> Options { get; } = [];
        public bool InAnswer { get; set; }
        public bool IsTitle { get; set; }
    }

    private static List<TeachingSlide> ByQuestions(string[] lines)
    {
        var drafts = new List<Draft>();
        Draft? current = null;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.Trim().Length == 0) continue;
            if (Heading().Match(line) is { Success: true } h)
            {
                drafts.Add(current = new Draft { IsTitle = true });
                current.Question.Append(h.Groups[1].Value.Trim());
                current = null;
                continue;
            }
            if (QuestionStart().IsMatch(line))
            {
                drafts.Add(current = new Draft());
                current.Question.Append(QuestionStart().Replace(line, "", 1).Trim());
                continue;
            }
            if (current is null) continue; // introduction before the first question
            if (AnswerStart().IsMatch(line))
            {
                current.InAnswer = true;
                Append(current.Answer, AnswerStart().Replace(line, "", 1));
                continue;
            }
            if (!current.InAnswer && OptionLine().Match(line) is { Success: true } o)
            {
                current.Options.Add(o.Groups[2].Value.Trim());
                continue;
            }
            Append(current.InAnswer ? current.Answer : current.Question, line.Trim());
        }
        return drafts.Where(d => d.Question.Length > 0).Select(Finish).Take(TeachingStudio.MaxSlides).ToList();
    }

    private static List<TeachingSlide> ByParagraphs(string[] lines)
    {
        var slides = new List<TeachingSlide>();
        var paragraph = new StringBuilder();
        void Flush()
        {
            var text = paragraph.ToString().Trim();
            paragraph.Clear();
            if (text.Length == 0) return;
            // Long paragraphs are split at sentence ends so each slide stays readable on a board.
            foreach (var part in SplitLong(text, 420))
                slides.Add(new TeachingSlide(TypeOf(part), part, null, "", SpaceOf(TypeOf(part))));
        }
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) { Flush(); continue; }
            if (Heading().Match(line) is { Success: true } h)
            {
                Flush();
                slides.Add(new TeachingSlide("title", h.Groups[1].Value.Trim(), null, "", "small"));
                continue;
            }
            Append(paragraph, line);
        }
        Flush();
        return slides.Take(TeachingStudio.MaxSlides).ToList();
    }

    private static TeachingSlide Finish(Draft d)
    {
        var question = d.Question.ToString().Trim();
        if (d.IsTitle) return new TeachingSlide("title", question, null, "", "small");
        var type = d.Options.Count >= 2 ? "mcq" : TypeOf(question);
        return new TeachingSlide(type, question, d.Options.Count >= 2 ? d.Options : null, d.Answer.ToString().Trim(), SpaceOf(type));
    }

    private static string TypeOf(string text) =>
        DiagramWords().IsMatch(text) ? "diagram"
        : DerivationWords().IsMatch(text) ? "derivation"
        : NumericalWords().IsMatch(text) || Regex.IsMatch(text, @"\d+\s*(?:[a-zA-Z]{1,3}\b|°)") ? "numerical"
        : ConceptWords().IsMatch(text) ? "concept"
        : "question";

    private static string SpaceOf(string type) => type switch
    {
        "numerical" or "derivation" or "diagram" => "large",
        "mcq" or "title" => "small",
        _ => "medium"
    };

    private static void Append(StringBuilder sb, string text)
    {
        if (text.Length == 0) return;
        if (sb.Length > 0) sb.Append('\n');
        sb.Append(text);
    }

    private static IEnumerable<string> SplitLong(string text, int max)
    {
        if (text.Length <= max) { yield return text; yield break; }
        var sentences = Regex.Split(text, @"(?<=[.!?।])\s+");
        var sb = new StringBuilder();
        foreach (var s in sentences)
        {
            if (sb.Length > 0 && sb.Length + s.Length > max) { yield return sb.ToString().Trim(); sb.Clear(); }
            sb.Append(s).Append(' ');
        }
        if (sb.Length > 0) yield return sb.ToString().Trim();
    }
}
