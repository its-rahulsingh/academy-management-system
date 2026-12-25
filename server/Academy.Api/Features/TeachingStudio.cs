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
/// <param name="Show">
/// Where the answer appears: <c>hidden</c> (only the teacher's notes and phone; the slide keeps space to work on the
/// board), <c>click</c> (on the slide after a click) or <c>always</c> (on the slide from the start, no board space).
/// </param>
/// <param name="Figure">Where the AI found this slide's figure in the uploaded PDF or photo; the browser cuts it out into <see cref="Image"/>.</param>
/// <param name="Drawing">A diagram the AI drew as SVG, when the teacher asked for drawings; the browser turns it into <see cref="Image"/>.</param>
public sealed record TeachingSlide(
    string Type,
    string Question,
    List<string>? Options = null,
    string Answer = "",
    string Space = "medium",
    string? Image = null,
    string Show = "hidden",
    SlideFigure? Figure = null,
    string? Drawing = null);

/// <summary>A figure on a page of the uploaded notes: the page (1 = first; always 1 for a photo) and its box as fractions of the page.</summary>
public sealed record SlideFigure(int Page, double Left, double Top, double Width, double Height);

/// <summary>
/// Teaching Studio: a teacher pastes or uploads chapter notes and gets classroom slides, one question per slide,
/// in the academy's style. The AI converter (Claude) handles any notes, PDFs and photos; built-in rules handle
/// neatly numbered notes and take over when AI is not set up, is over the month's allowance, or fails.
/// The PowerPoint itself is drawn in the browser.
/// </summary>
public static class TeachingStudio
{
    /// <summary>
    /// An uploaded notes file. The browser makes photos and large PDFs smaller first; this keeps one AI request
    /// (the file in base64 plus the prompt) under Claude's 32 MB limit.
    /// </summary>
    public const int MaxFileBytes = 20 * 1024 * 1024;
    /// <summary>Most PDF pages Claude reads in one request.</summary>
    public const int MaxPdfPages = 100;
    public const int MaxNotesChars = 120_000;
    public const int MaxSlides = 150;
    /// <summary>A picture on a slide (a diagram, a figure), as a data URL resized in the browser.</summary>
    public const int MaxImageChars = 900_000;
    /// <summary>All of a deck's slides together, pictures included.</summary>
    public const int MaxDeckChars = 12_000_000;

    public static readonly string[] SlideTypes = ["title", "question", "mcq", "numerical", "derivation", "concept", "diagram", "points", "blank"];
    public static readonly string[] Spaces = ["small", "medium", "large"];
    public static readonly string[] Shows = ["hidden", "click", "always"];

    /// <summary>
    /// The slides for students when the teacher keeps answers private: explanations printed on the slide ("always")
    /// stay, since they are part of what was taught; the rest are removed.
    /// </summary>
    public static List<TeachingSlide> WithoutPrivateAnswers(IEnumerable<TeachingSlide> slides) =>
        slides.Select(s => s.Show == "always" ? s : s with { Answer = "" }).ToList();
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public sealed record ConvertRequest(
        string? Title, string? Subject, string? ClassName, string? Notes, string? FileName, string? FileDataUrl, bool UseAi = true,
        string? Tier = null, Guid? CourseId = null, Guid? SubjectId = null, Guid? ChapterId = null, string? Style = null,
        string? Theme = null, string? Accent = null, bool Draw = false, string? Instructions = null);

    public sealed record SaveRequest(
        string? Title, string? Subject, string? ClassName, string? Pattern, string? Accent, string? Theme, List<TeachingSlide>? Slides,
        Guid? SubjectId = null, Guid? ChapterId = null, string? Instructions = null);

    /// <summary>A change for the AI to make: to slide <see cref="Slide"/> (0 = first), or to the whole deck when it is null.</summary>
    public sealed record AiChangeRequest(string? Change, int? Slide, string? Tier);
    public const int MaxChangeLength = 1000;

    /// <summary>Who sees the deck: <c>Draft</c>, <c>Teachers</c> or <c>Students</c>, and the courses it belongs to.</summary>
    public sealed record PublishRequest(List<Guid>? CourseIds, bool ShareAnswers, string? Visibility = null);

    /// <summary>What the signed-in user may do in the studio. Super Admins and Admins manage every deck.</summary>
    internal sealed record StudioAccess(TeachingAccess Level, bool Manager)
    {
        public bool CanCreate => Level == TeachingAccess.Create;
    }

    private const string AccessKey = "teaching.access";

    /// <summary>What the teacher is about to convert, to price it before uploading.</summary>
    public sealed record EstimateRequest(int Chars, int PdfPages, bool Photo, bool Draw = false);

    /// <summary>The academy's AI choices, set by its Super Admins and Admins.</summary>
    public sealed record AiSettingsRequest(string? DefaultTier, int? TeacherMonthlyCap);

    public static void MapTeachingStudioEndpoints(this RouteGroupBuilder academy)
    {
        // The status says what this login may do, so it is open to every teacher; the rest needs studio access.
        academy.MapGroup("/teaching").RequirePermission(Permissions.TeachingStudio).MapGet("/status", Status);
        var group = academy.MapGroup("/teaching").RequirePermission(Permissions.TeachingStudio);
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var access = await AccessAsync(http.RequestServices.GetRequiredService<AcademyDbContext>(),
                http.RequestServices.GetRequiredService<ICurrentUser>(), http.RequestAborted);
            if (access.Level == TeachingAccess.None)
                return ApiResults.Error(StatusCodes.Status403Forbidden, "The academy has not given you access to the teaching studio. Ask an admin.");
            http.Items[AccessKey] = access;
            return await next(context);
        });
        group.MapPost("/estimate", Estimate);
        group.MapGet("/options", Options);
        group.MapGet("/chapters", Chapters);
        group.MapGet("/library", Library);
        group.MapPut("/ai-settings", SaveAiSettings);
        group.MapGet("/decks", List);
        group.MapGet("/decks/{id:guid}", Get);
        group.MapPost("/decks", Convert).WithMetadata(new RequestSizeLimitAttribute(30_000_000));
        group.MapPut("/decks/{id:guid}", Save);
        group.MapPost("/decks/{id:guid}/ai-change", AiChange);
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

    /// <summary>The studio right of the signed-in user: Super Admins and Admins create; a teacher has what their faculty record says.</summary>
    internal static async Task<StudioAccess> AccessAsync(AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (CanManage(user)) return new(TeachingAccess.Create, true);
        var facultyId = await db.Users.Where(u => u.Id == user.UserId).Select(u => u.FacultyId).FirstOrDefaultAsync(ct);
        if (facultyId is null) return new(TeachingAccess.None, false);
        var level = await db.Faculty.Where(f => f.Id == facultyId && f.Active).Select(f => (TeachingAccess?)f.TeachingAccess).FirstOrDefaultAsync(ct);
        return new(level ?? TeachingAccess.None, false);
    }

    private static StudioAccess Access(HttpContext http) => (StudioAccess)http.Items[AccessKey]!;

    private static IResult ViewOnly() =>
        ApiResults.Error(StatusCodes.Status403Forbidden, "You can open and present the slides shared with you, but not make or change slides. Ask an admin for create access.");

    private static async Task<IResult> Status(
        NotesAi ai, AiCreditService credits, AiCatalog catalog, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var access = await AccessAsync(db, user, ct);
        var b = await credits.BalanceAsync(user.UserId, ct);
        return Results.Ok(new
        {
            access = access.Level.ToString(),
            canCreate = access.CanCreate,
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
            maxSlides = MaxSlides,
            partChars = NotesSplitter.PartChars,
            pagesPerPart = NotesSplitter.PagesPerPart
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
    private static IResult Estimate(EstimateRequest request, AiCatalog catalog, HttpContext http)
    {
        if (!Access(http).CanCreate) return ViewOnly();
        var (input, output) = AiCatalog.EstimateTokens(Math.Clamp(request.Chars, 0, MaxNotesChars), Math.Clamp(request.PdfPages, 0, 2_000), request.Photo, request.Draw);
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

    /// <summary>
    /// Decks this login can open. Super Admins and Admins see every deck. A teacher sees their own, and the decks
    /// shared with teachers or students in the subjects they teach (all shared decks when no subject is linked to them).
    /// </summary>
    internal static IQueryable<TeachingDeck> Visible(AcademyDbContext db, ICurrentUser user)
    {
        if (CanManage(user)) return db.TeachingDecks;
        var mine = db.Users.Where(u => u.Id == user.UserId && u.FacultyId != null).Select(u => u.FacultyId!.Value);
        var subjects = db.FacultySubjects.Where(fs => mine.Contains(fs.FacultyId)).Select(fs => fs.SubjectId);
        return db.TeachingDecks.Where(d => d.CreatedByUserId == user.UserId
            || (d.Visibility != DeckVisibility.Draft && (d.SubjectId == null || !subjects.Any() || subjects.Contains(d.SubjectId.Value))));
    }

    /// <summary>Decks this login may change: Super Admins and Admins any, a teacher with create access only their own.</summary>
    private static IQueryable<TeachingDeck> Editable(AcademyDbContext db, ICurrentUser user) =>
        CanManage(user) ? db.TeachingDecks : db.TeachingDecks.Where(d => d.CreatedByUserId == user.UserId);

    private static bool CanEdit(TeachingDeck d, ICurrentUser user) => CanManage(user) || d.CreatedByUserId == user.UserId;

    private static async Task<IResult> List(AcademyDbContext db, ICurrentUser user, HttpContext http, CancellationToken ct)
    {
        var users = db.Users.AsNoTracking();
        var create = Access(http).CanCreate;
        var decks = await Visible(db, user).AsNoTracking().OrderByDescending(d => d.UpdatedAtUtc)
            .Select(d => new
            {
                d.Id, d.Title, d.Subject, d.SubjectId, d.ChapterId, d.ClassName, d.Pattern, d.Accent, d.Theme, d.ConvertedBy, d.UpdatedAtUtc, d.SlidesJson,
                d.PublishedAtUtc, d.Visibility, d.CreatedByUserId, Courses = db.TeachingDeckCourses.Count(c => c.DeckId == d.Id),
                Chapter = db.SyllabusChapters.Where(c => c.Id == d.ChapterId).Select(c => c.Title).FirstOrDefault(),
                Owner = users.Where(u => u.Id == d.CreatedByUserId).Select(u => u.DisplayName).FirstOrDefault() ?? ""
            })
            .Take(500).ToListAsync(ct);
        return Results.Ok(decks.Select(d => new
        {
            d.Id, d.Title, d.Subject, d.SubjectId, d.ChapterId, chapter = d.Chapter ?? "", d.ClassName, d.Pattern, d.Accent, d.Theme, d.ConvertedBy,
            d.UpdatedAtUtc, d.Owner, visibility = d.Visibility.ToString(),
            publishedCourses = d.Visibility == DeckVisibility.Students ? d.Courses : 0,
            courses = d.Courses,
            mine = d.CreatedByUserId == user.UserId,
            canEdit = create && (CanManage(user) || d.CreatedByUserId == user.UserId),
            slideCount = Slides(d.SlidesJson).Count
        }));
    }

    /// <summary>Courses with their subjects, and every active subject with its slide format: for linking a deck.</summary>
    private static async Task<IResult> Options(AcademyDbContext db, CancellationToken ct)
    {
        var courses = await db.Courses.AsNoTracking().Where(c => c.Active).OrderBy(c => c.Name).Select(c => new
        {
            c.Id, c.Name,
            SubjectIds = db.CourseSubjects.Where(l => l.CourseId == c.Id).Select(l => l.SubjectId).ToList()
        }).ToListAsync(ct);
        var subjects = await db.Subjects.AsNoTracking().Where(s => s.Active).OrderBy(s => s.Name)
            .Select(s => new { s.Id, s.Name, s.SlideFormat, s.DeckStyle }).ToListAsync(ct);
        return Results.Ok(new { courses, subjects });
    }

    /// <summary>A course's syllabus chapters in one subject, in order.</summary>
    private static async Task<IResult> Chapters(Guid courseId, Guid subjectId, AcademyDbContext db, CancellationToken ct) =>
        Results.Ok(await db.SyllabusChapters.AsNoTracking().Where(c => c.CourseId == courseId && c.SubjectId == subjectId)
            .OrderBy(c => c.Position).Select(c => new { c.Id, c.Title, done = c.DoneOn != null }).ToListAsync(ct));

    /// <summary>
    /// The library of one course: its subjects, each subject's syllabus chapters with the decks for that chapter, and
    /// decks not tied to a chapter. A deck made for the same chapter in another course shows under the chapter with that name.
    /// </summary>
    private static async Task<IResult> Library(Guid? courseId, AcademyDbContext db, ICurrentUser user, HttpContext http, CancellationToken ct)
    {
        var courses = await db.Courses.AsNoTracking().Where(c => c.Active).OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        var course = courses.FirstOrDefault(c => c.Id == courseId) ?? courses.FirstOrDefault();
        if (course is null) return Results.Ok(new { courses, courseId = (Guid?)null, subjects = Array.Empty<object>(), general = Array.Empty<object>() });

        var create = Access(http).CanCreate;
        var users = db.Users.AsNoTracking();
        var decks = (await Visible(db, user).AsNoTracking()
            .Where(d => db.TeachingDeckCourses.Any(c => c.DeckId == d.Id && c.CourseId == course.Id))
            .OrderBy(d => d.Title)
            .Select(d => new
            {
                d.Id, d.Title, d.SubjectId, d.ChapterId, d.Accent, d.Theme, d.Visibility, d.UpdatedAtUtc, d.SlidesJson, d.CreatedByUserId,
                ChapterTitle = db.SyllabusChapters.Where(c => c.Id == d.ChapterId).Select(c => c.Title).FirstOrDefault(),
                Owner = users.Where(u => u.Id == d.CreatedByUserId).Select(u => u.DisplayName).FirstOrDefault() ?? ""
            }).ToListAsync(ct))
            .Select(d => new
            {
                d.Id, d.Title, d.SubjectId, d.ChapterId, ChapterTitle = d.ChapterTitle ?? "", d.Accent, d.Theme, visibility = d.Visibility.ToString(),
                d.UpdatedAtUtc, d.Owner, mine = d.CreatedByUserId == user.UserId,
                canEdit = create && (CanManage(user) || d.CreatedByUserId == user.UserId),
                slideCount = Slides(d.SlidesJson).Count
            }).ToList();

        var subjects = await db.CourseSubjects.AsNoTracking().Where(l => l.CourseId == course.Id)
            .Select(l => new { l.Subject.Id, l.Subject.Name, l.Subject.SlideFormat }).OrderBy(s => s.Name).ToListAsync(ct);
        var chapters = await db.SyllabusChapters.AsNoTracking().Where(c => c.CourseId == course.Id).OrderBy(c => c.Position)
            .Select(c => new { c.Id, c.SubjectId, c.Title, done = c.DoneOn != null }).ToListAsync(ct);

        static string Key(string title) => title.Trim().ToLowerInvariant();
        var placed = new HashSet<Guid>();
        var tree = subjects.Select(s =>
        {
            var inSubject = decks.Where(d => d.SubjectId == s.Id).ToList();
            var list = chapters.Where(c => c.SubjectId == s.Id).Select(c =>
            {
                var here = inSubject.Where(d => d.ChapterId == c.Id || (d.ChapterId != null && Key(d.ChapterTitle) == Key(c.Title))).ToList();
                placed.UnionWith(here.Select(d => d.Id));
                return new { c.Id, c.Title, c.done, decks = here };
            }).ToList();
            var other = inSubject.Where(d => !placed.Contains(d.Id)).ToList();
            placed.UnionWith(other.Select(d => d.Id));
            return new { s.Id, s.Name, format = s.SlideFormat, chapters = list, other };
        }).ToList();
        var general = decks.Where(d => !placed.Contains(d.Id)).ToList();
        return Results.Ok(new { courses, courseId = course.Id, subjects = tree, general });
    }

    internal static List<TeachingSlide> Slides(string json)
    {
        // Decks saved before key-point slides were repaired get their points back on the slide when read.
        try { return (JsonSerializer.Deserialize<List<TeachingSlide>>(json, Json) ?? []).Select(PointsOnSlide).ToList(); }
        catch (JsonException) { return []; }
    }

    private static async Task<object> ShapeAsync(AcademyDbContext db, TeachingDeck d, ICurrentUser user, bool canCreate, CancellationToken ct)
    {
        var courseIds = await db.TeachingDeckCourses.Where(c => c.DeckId == d.Id).Select(c => c.CourseId).ToListAsync(ct);
        var chapter = d.ChapterId is { } cid ? await db.SyllabusChapters.Where(c => c.Id == cid).Select(c => c.Title).FirstOrDefaultAsync(ct) : null;
        var owner = await db.Users.Where(u => u.Id == d.CreatedByUserId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct) ?? "";
        var format = d.SubjectId is { } sid
            ? await db.Subjects.Where(s => s.Id == sid).Select(s => s.SlideFormat).FirstOrDefaultAsync(ct) ?? SlideFormats.Guess(d.Subject)
            : SlideFormats.Guess(d.Subject);
        return new
        {
            d.Id, d.Title, d.Subject, d.SubjectId, d.ChapterId, chapter = chapter ?? "", format, d.ClassName, d.Pattern, d.Accent, d.Theme,
            d.ConvertedBy, d.Notes, d.Instructions, d.UpdatedAtUtc, d.CreatedAtUtc, d.PublishedAtUtc, d.ShareAnswers, courseIds,
            visibility = d.Visibility.ToString(), owner, mine = d.CreatedByUserId == user.UserId,
            canEdit = canCreate && CanEdit(d, user),
            slides = Slides(d.SlidesJson)
        };
    }

    private static async Task<IResult> Get(Guid id, AcademyDbContext db, ICurrentUser user, HttpContext http, CancellationToken ct) =>
        await Visible(db, user).AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct) is { } deck
            ? Results.Ok(await ShapeAsync(db, deck, user, Access(http).CanCreate, ct))
            : Results.NotFound();

    /// <summary>Checks a deck's subject, chapter and course; the chapter must be in that subject.</summary>
    private static async Task<(Subject? Subject, SyllabusChapter? Chapter, string? Error)> LinksAsync(
        AcademyDbContext db, Guid? subjectId, Guid? chapterId, Guid? courseId, CancellationToken ct)
    {
        Subject? subject = null;
        SyllabusChapter? chapter = null;
        if (subjectId is { } sid && (subject = await db.Subjects.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sid, ct)) is null)
            return (null, null, "Pick the subject from the list.");
        if (chapterId is { } cid)
        {
            chapter = await db.SyllabusChapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid, ct);
            if (chapter is null || (subject is not null && chapter.SubjectId != subject.Id) || (courseId is { } co && chapter.CourseId != co))
                return (null, null, "Pick the chapter from the course's syllabus.");
            subject ??= await db.Subjects.AsNoTracking().FirstAsync(s => s.Id == chapter.SubjectId, ct);
        }
        if (courseId is { } course && !await db.Courses.AnyAsync(c => c.Id == course && c.Active, ct))
            return (null, null, "Pick the course from the list.");
        return (subject, chapter, null);
    }

    private static async Task<IResult> Convert(
        ConvertRequest request, AcademyDbContext db, NotesAi ai, AiCatalog catalog, AiCreditService credits, ICurrentUser user,
        HttpContext http, ILogger<NotesAi> logger, CancellationToken ct)
    {
        if (!Access(http).CanCreate) return ViewOnly();
        var (linkedSubject, linkedChapter, linkError) = await LinksAsync(db, request.SubjectId, request.ChapterId, request.CourseId, ct);
        if (linkError is not null) return ApiResults.Bad(linkError);
        // A chapter picked from the syllabus names the deck when no other name is given; a picked subject names the subject.
        if (string.IsNullOrWhiteSpace(request.Title) && linkedChapter is not null) request = request with { Title = linkedChapter.Title };
        if (linkedSubject is not null) request = request with { Subject = linkedSubject.Name };
        if (!Validate.Name(request.Title, 200)) return ApiResults.Bad("Enter the chapter name.");
        if (!Validate.Name(request.Subject, 80)) return ApiResults.Bad("Enter the subject.");
        var format = linkedSubject?.SlideFormat ?? SlideFormats.Guess(request.Subject!);
        var guide = linkedSubject?.SlideGuide ?? "";
        if (request.Style is { } chosen && !DeckStyles.All.Contains(chosen)) return ApiResults.Bad("Choose how the slides should teach.");
        var style = request.Style ?? linkedSubject?.DeckStyle ?? DeckStyles.Mixed;
        var instructions = (request.Instructions ?? "").Trim();
        if (instructions.Length > TeachingDeck.MaxInstructionsLength)
            return ApiResults.Bad($"Keep the instructions for the AI under {TeachingDeck.MaxInstructionsLength:N0} characters.");

        NotesFile? file = null;
        if (!string.IsNullOrWhiteSpace(request.FileDataUrl))
        {
            if (!NotesFile.TryRead(request.FileName, request.FileDataUrl, out file, out var error)) return ApiResults.Bad(error);
            if (file!.MediaType == "application/pdf" && AiCatalog.CountedPdfPages(file.Binary!) is > MaxPdfPages and var pages)
                return ApiResults.Bad($"This PDF has {pages} pages. The AI reads up to {MaxPdfPages} pages at a time: split the chapter into smaller PDFs.");
        }
        var text = ((request.Notes ?? "").Trim() + "\n\n" + (file?.Text ?? "")).Trim();
        if (text.Length > MaxNotesChars) return ApiResults.Bad($"The notes are too long for one chapter ({text.Length:N0} characters). Split them into parts of up to {MaxNotesChars:N0}.");
        if (text.Length == 0 && file?.Binary is null) return ApiResults.Bad("Paste the chapter notes or upload a file.");

        // AI when it is set up, wanted, in the plan and paid for with credits; the built-in rules otherwise.
        string? note = null;
        List<TeachingSlide>? slides = null;
        var by = "Rules";
        decimal? charged = null;
        var parts = 1;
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
                var (inTokens, outTokens) = AiCatalog.EstimateTokens(text.Length, pages, file?.Binary is not null && pages == 0, request.Draw);
                var estimate = catalog.Credits(tier, inTokens, outTokens);
                var hold = await credits.HoldAsync(tier, estimate, request.Title!.Trim(), ct);
                if (!hold.Ok) return NotEnough(hold, estimate, tier, catalog, inTokens, outTokens, balance);

                UsageTracker.Tag(http, "Teaching studio (AI)");
                try
                {
                    var made = await ai.ConvertAsync(catalog.Model(tier), request.Subject!.Trim(), request.ClassName?.Trim() ?? "", request.Title!.Trim(), text, file, format, guide, style, ct, request.Draw, instructions);
                    charged = await credits.ChargeAsync(hold.HoldId!.Value, tier, made.Usage, catalog, CancellationToken.None);
                    slides = made.Slides;
                    parts = made.Parts;
                    // Some parts made by the rules, or slides left out: say so, though the AI made the rest.
                    note = made.Note;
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
                if (note is not null && charged is null) note += " No AI credits were used.";
            }
        }

        if (slides is null)
        {
            if (text.Length == 0)
                return ApiResults.Bad(ai.Enabled
                    ? note ?? "This file needs the AI converter. Try again, or paste the notes as text."
                    : "PDFs and photos need the AI converter, which is not set up yet. Paste the notes as text or upload a Word file.");
            slides = NotesRules.Convert(text, format, style);
        }
        if (slides.Count == 0) return ApiResults.Bad("No questions or content were found in these notes.");

        var (pattern, accent) = DefaultStyle(request.Subject!);
        var deck = new TeachingDeck
        {
            Title = request.Title!.Trim(),
            Subject = request.Subject!.Trim(),
            ClassName = Validate.Text(request.ClassName, 80),
            Pattern = pattern,
            Accent = request.Accent is { } chosenAccent && Regex.IsMatch(chosenAccent, "^#[0-9a-fA-F]{6}$") ? chosenAccent.ToLowerInvariant() : accent,
            Theme = request.Theme is { } chosenTheme && Themes.Contains(chosenTheme) ? chosenTheme : "Dark",
            Notes = text,
            Instructions = instructions,
            SlidesJson = JsonSerializer.Serialize(slides.Take(MaxSlides).ToList(), Json),
            ConvertedBy = by,
            SubjectId = linkedSubject?.Id,
            ChapterId = linkedChapter?.Id
        };
        db.TeachingDecks.Add(deck);
        var courseId = request.CourseId ?? linkedChapter?.CourseId;
        if (courseId is { } co) db.TeachingDeckCourses.Add(new TeachingDeckCourse { DeckId = deck.Id, CourseId = co });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { deck = await ShapeAsync(db, deck, user, true, ct), note, parts, credits = charged is { } c ? Round(c) : (decimal?)null });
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

    private static async Task<IResult> Save(Guid id, SaveRequest request, AcademyDbContext db, ICurrentUser user, HttpContext http, CancellationToken ct)
    {
        if (!Access(http).CanCreate) return ViewOnly();
        var deck = await Editable(db, user).FirstOrDefaultAsync(d => d.Id == id, ct);
        if (deck is null) return await Visible(db, user).AnyAsync(d => d.Id == id, ct) ? NotYours() : Results.NotFound();
        var (linkedSubject, linkedChapter, linkError) = await LinksAsync(db, request.SubjectId, request.ChapterId, null, ct);
        if (linkError is not null) return ApiResults.Bad(linkError);
        if (linkedSubject is not null) request = request with { Subject = linkedSubject.Name };
        if (!Validate.Name(request.Title, 200)) return ApiResults.Bad("Enter the chapter name.");
        if (!Validate.Name(request.Subject, 80)) return ApiResults.Bad("Enter the subject.");
        if (request.Accent is { } a && !Regex.IsMatch(a, "^#[0-9a-fA-F]{6}$")) return ApiResults.Bad("Pick an accent colour.");
        if (request.Instructions is { Length: > TeachingDeck.MaxInstructionsLength })
            return ApiResults.Bad($"Keep the instructions for the AI under {TeachingDeck.MaxInstructionsLength:N0} characters.");
        var slides = request.Slides ?? [];
        if (slides.Count > MaxSlides) return ApiResults.Bad($"A presentation can have at most {MaxSlides} slides.");
        if (slides.Any(s => s.Image is { Length: > MaxImageChars })) return ApiResults.Bad("A picture is too large. Use a smaller picture.");
        var json = JsonSerializer.Serialize(slides.Select(Clean).ToList(), Json);
        if (json.Length > MaxDeckChars) return ApiResults.Bad("The pictures in this presentation are too large together. Remove some, or split the chapter.");

        deck.Title = request.Title!.Trim();
        deck.Subject = request.Subject!.Trim();
        deck.SubjectId = linkedSubject?.Id;
        deck.ChapterId = linkedChapter?.Id;
        deck.ClassName = Validate.Text(request.ClassName, 80);
        deck.Pattern = string.IsNullOrWhiteSpace(request.Pattern) ? deck.Pattern : request.Pattern.Trim()[..Math.Min(40, request.Pattern.Trim().Length)];
        deck.Accent = request.Accent ?? deck.Accent;
        if (request.Theme is { } theme) deck.Theme = Themes.Contains(theme) ? theme : "Dark";
        if (request.Instructions is { } instructions) deck.Instructions = instructions.Trim();
        deck.SlidesJson = json;
        deck.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Results.Ok(await ShapeAsync(db, deck, user, true, ct));
    }

    /// <summary>
    /// The AI changes one slide or the whole deck as the teacher asks. Nothing is saved: the changed slides come back
    /// with a mark for each ("new", "changed", "same") for the teacher to keep (by saving) or undo. Credits are held
    /// before and charged for what the AI used; nothing is charged when it fails.
    /// </summary>
    private static async Task<IResult> AiChange(
        Guid id, AiChangeRequest request, AcademyDbContext db, NotesAi ai, AiCatalog catalog, AiCreditService credits, ICurrentUser user,
        HttpContext http, ILogger<NotesAi> logger, CancellationToken ct)
    {
        if (!Access(http).CanCreate) return ViewOnly();
        var deck = await Editable(db, user).AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (deck is null) return await Visible(db, user).AnyAsync(d => d.Id == id, ct) ? NotYours() : Results.NotFound();
        var change = (request.Change ?? "").Trim();
        if (change.Length == 0) return ApiResults.Bad("Write what the AI should change.");
        if (change.Length > MaxChangeLength) return ApiResults.Bad($"Keep the request under {MaxChangeLength:N0} characters.");
        var slides = Slides(deck.SlidesJson);
        if (request.Slide is { } at && (at < 0 || at >= slides.Count)) return ApiResults.Bad("Pick a slide of this presentation.");
        if (!ai.Enabled) return ApiResults.Bad("The AI is not set up, so it cannot change slides. Change them by hand.");

        var balance = await credits.BalanceAsync(user.UserId, ct);
        if (balance.NoAi) return ApiResults.Bad("The academy's plan does not include AI. Change the slides by hand, or upgrade the plan.");
        var tier = AiCatalog.Find(request.Tier ?? balance.DefaultTier);
        if (tier is null || !balance.Tiers.Contains(tier.Key)) return ApiResults.Bad("Pick one of the AI models in the academy's plan.");

        var subject = deck.SubjectId is { } sid ? await db.Subjects.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sid, ct) : null;
        var format = subject?.SlideFormat ?? SlideFormats.Guess(deck.Subject);
        var edit = new EditRequest(catalog.Model(tier), deck.Subject, deck.ClassName, deck.Title, format, subject?.SlideGuide ?? "",
            deck.Instructions, subject?.DeckStyle ?? DeckStyles.Mixed, slides, request.Slide, change);
        var (inTokens, outTokens) = AiCatalog.EstimateChangeTokens(NotesAi.EditPrompt(edit).Length, request.Slide is null, Drawing(change));
        var estimate = catalog.Credits(tier, inTokens, outTokens);
        var what = request.Slide is { } n ? $"{deck.Title}: change slide {n + 1}" : $"{deck.Title}: change all slides";
        var hold = await credits.HoldAsync(tier, estimate, what, ct);
        if (!hold.Ok) return NotEnough(hold, estimate, tier, catalog, inTokens, outTokens, balance);

        UsageTracker.Tag(http, "Teaching studio (AI change)");
        decimal? charged = null;
        try
        {
            var answer = await ai.EditAsync(edit, ct);
            var applied = ApplyEdit(slides, request.Slide, answer.Slides);
            if (applied.Slides.Count == 0) throw new NotesAiException("The AI returned no slides. Try again, or ask differently.");
            charged = await credits.ChargeAsync(hold.HoldId!.Value, tier, answer.Usage, catalog, CancellationToken.None);
            return Results.Ok(new
            {
                slides = applied.Slides, marks = applied.Marks, removed = applied.Removed,
                credits = Round(charged.Value),
            });
        }
        catch (NotesAiException ex)
        {
            return ApiResults.Bad(ex.Message + " No AI credits were used.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "AI slide change failed");
            return ApiResults.Error(StatusCodes.Status502BadGateway, "The AI could not be reached. Try again in a minute. No AI credits were used.");
        }
        finally
        {
            if (charged is null) await credits.RefundAsync(hold.HoldId!.Value, "AI change did not finish", CancellationToken.None);
        }
    }

    /// <summary>Whether the teacher's request asks for a diagram, which costs more to write.</summary>
    private static bool Drawing(string change) =>
        Regex.IsMatch(change, @"\b(draw|drawing|diagram|figure|picture|sketch|graph)", RegexOptions.IgnoreCase);

    /// <summary>
    /// Puts the AI's slides for a change into the deck. For one slide (<paramref name="index"/>) they replace that
    /// slide; for the whole deck they are the new deck. A slide keeps the picture of the slide it came from unless the
    /// AI drew a new one; slides from nowhere are new. Returns the deck, a mark per slide and how many slides went.
    /// </summary>
    public static (List<TeachingSlide> Slides, List<string> Marks, int Removed) ApplyEdit(
        IReadOnlyList<TeachingSlide> original, int? index, IReadOnlyList<EditedSlide> edited)
    {
        var used = new HashSet<int>();
        var made = new List<(TeachingSlide Slide, string Mark)>();
        foreach (var e in edited)
        {
            var from = index is { } at ? (e.From == at ? at : -1) : (e.From >= 0 && e.From < original.Count && !used.Contains(e.From) ? e.From : -1);
            var basis = from >= 0 ? original[from] : null;
            if (from >= 0) used.Add(from);
            var drawing = CleanDrawing(e.Slide.Drawing);
            var slide = Clean(e.Slide with { Image = drawing is null ? basis?.Image : null, Figure = null, Drawing = drawing });
            if (slide.Question.Length == 0 && slide.Type != "blank") continue;
            made.Add((slide, basis is null ? "new" : Same(basis, slide) ? "same" : "changed"));
        }
        if (index is { } i)
        {
            if (made.Count == 0) return ([.. original], [.. original.Select(_ => "same")], 0);
            var slides = original.Take(i).Concat(made.Select(m => m.Slide)).Concat(original.Skip(i + 1)).Take(MaxSlides).ToList();
            var marks = original.Take(i).Select(_ => "same").Concat(made.Select(m => m.Mark)).Concat(original.Skip(i + 1).Select(_ => "same")).Take(MaxSlides).ToList();
            return (slides, marks, 0);
        }
        var kept = made.Take(MaxSlides).ToList();
        return ([.. kept.Select(m => m.Slide)], [.. kept.Select(m => m.Mark)], original.Count - used.Count);
    }

    private static bool Same(TeachingSlide a, TeachingSlide b) =>
        a.Type == b.Type && a.Question.Trim() == b.Question.Trim() && a.Answer.Trim() == b.Answer.Trim() && a.Space == b.Space
        && a.Show == b.Show && (a.Options ?? []).SequenceEqual(b.Options ?? []) && b.Drawing is null;

    private static IResult NotYours() =>
        ApiResults.Error(StatusCodes.Status403Forbidden, "Only the teacher who made these slides, or an admin, can change them. Make a copy to change it for your class.");

    /// <summary>A private copy for the teacher to adapt; it keeps the subject, chapter and courses of the original.</summary>
    private static async Task<IResult> Duplicate(Guid id, AcademyDbContext db, ICurrentUser user, HttpContext http, CancellationToken ct)
    {
        if (!Access(http).CanCreate) return ViewOnly();
        var source = await Visible(db, user).AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (source is null) return Results.NotFound();
        var copy = new TeachingDeck
        {
            Title = (source.Title + " (copy)")[..Math.Min(200, source.Title.Length + 7)],
            Subject = source.Subject, ClassName = source.ClassName, Pattern = source.Pattern, Accent = source.Accent,
            Theme = source.Theme, Notes = source.Notes, SlidesJson = source.SlidesJson, ConvertedBy = source.ConvertedBy,
            SubjectId = source.SubjectId, ChapterId = source.ChapterId
        };
        db.TeachingDecks.Add(copy);
        foreach (var courseId in await db.TeachingDeckCourses.Where(c => c.DeckId == id).Select(c => c.CourseId).ToListAsync(ct))
            db.TeachingDeckCourses.Add(new TeachingDeckCourse { DeckId = copy.Id, CourseId = courseId });
        await db.SaveChangesAsync(ct);
        return Results.Ok(await ShapeAsync(db, copy, user, true, ct));
    }

    /// <summary>The academy's active courses, to publish a deck to.</summary>
    private static async Task<IResult> Courses(AcademyDbContext db, CancellationToken ct) =>
        Results.Ok(await db.Courses.AsNoTracking().Where(c => c.Active).OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct));

    /// <summary>
    /// Sets the deck's courses and who sees it: only its maker (Draft), the teachers of its subject (Teachers), or
    /// those teachers and the students of its courses (Students). Students always read the latest saved version;
    /// answers are shown to them only when <see cref="PublishRequest.ShareAnswers"/> is on.
    /// </summary>
    private static async Task<IResult> Publish(Guid id, PublishRequest request, AcademyDbContext db, ICurrentUser user, HttpContext http, CancellationToken ct)
    {
        if (!Access(http).CanCreate) return ViewOnly();
        var deck = await Editable(db, user).FirstOrDefaultAsync(d => d.Id == id, ct);
        if (deck is null) return await Visible(db, user).AnyAsync(d => d.Id == id, ct) ? NotYours() : Results.NotFound();
        var wanted = (request.CourseIds ?? []).Distinct().ToList();
        if (wanted.Count > 0 && await db.Courses.CountAsync(c => wanted.Contains(c.Id) && c.Active, ct) != wanted.Count)
            return ApiResults.Bad("Pick courses from the list.");
        DeckVisibility visibility;
        if (request.Visibility is null) visibility = wanted.Count > 0 ? DeckVisibility.Students : DeckVisibility.Draft;
        else if (!Enum.TryParse(request.Visibility, true, out visibility) || !Enum.IsDefined(visibility)) return ApiResults.Bad("Choose who can see the slides.");
        if (visibility == DeckVisibility.Students && wanted.Count == 0) return ApiResults.Bad("Pick the courses whose students should see the slides.");

        var existing = await db.TeachingDeckCourses.Where(c => c.DeckId == id).ToListAsync(ct);
        db.TeachingDeckCourses.RemoveRange(existing.Where(c => !wanted.Contains(c.CourseId)));
        foreach (var courseId in wanted.Where(w => existing.All(c => c.CourseId != w)))
            db.TeachingDeckCourses.Add(new TeachingDeckCourse { DeckId = id, CourseId = courseId });
        deck.ShareAnswers = request.ShareAnswers;
        deck.Visibility = visibility;
        deck.PublishedAtUtc = visibility == DeckVisibility.Students ? deck.PublishedAtUtc ?? DateTime.UtcNow : null;
        await db.SaveChangesAsync(ct);
        return Results.Ok(await ShapeAsync(db, deck, user, true, ct));
    }

    // ---- The student portal ----

    private static async Task<Guid?> StudentCourseAsync(AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var studentId = await db.Users.Where(u => u.Id == user.UserId).Select(u => u.StudentId).FirstOrDefaultAsync(ct);
        if (studentId is null) return null;
        return await db.Students.Where(s => s.Id == studentId).Select(s => (Guid?)s.CourseId).FirstOrDefaultAsync(ct);
    }

    private static IQueryable<TeachingDeck> PublishedTo(AcademyDbContext db, Guid courseId) =>
        db.TeachingDecks.Where(d => d.Visibility == DeckVisibility.Students && db.TeachingDeckCourses.Any(c => c.DeckId == d.Id && c.CourseId == courseId));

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
                Chapter = db.SyllabusChapters.Where(c => c.Id == d.ChapterId).Select(c => new { c.Title, c.Position }).FirstOrDefault(),
                Teacher = users.Where(u => u.Id == d.CreatedByUserId).Select(u => u.DisplayName).FirstOrDefault() ?? ""
            })
            .Take(300).ToListAsync(ct);
        return Results.Ok(decks.Select(d => new
        {
            d.Id, d.Title, d.Subject, d.ClassName, d.Accent, d.Theme, d.Pattern, d.ShareAnswers, d.PublishedAtUtc, d.UpdatedAtUtc, d.Teacher,
            chapter = d.Chapter?.Title ?? "", chapterPosition = d.Chapter?.Position,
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
            slides = d.ShareAnswers ? slides : WithoutPrivateAnswers(slides),
            // Classes the teacher shared: the slides as taught, with what they wrote on them.
            classes
        });
    }

    /// <summary>A deck published to the signed-in student's course, or null.</summary>
    internal static async Task<TeachingDeck?> StudentDeckAsync(AcademyDbContext db, ICurrentUser user, Guid deckId, CancellationToken ct) =>
        await StudentCourseAsync(db, user, ct) is { } courseId
            ? await PublishedTo(db, courseId).AsNoTracking().FirstOrDefaultAsync(d => d.Id == deckId, ct)
            : null;

    private static async Task<IResult> Delete(Guid id, AcademyDbContext db, ICurrentUser user, HttpContext http, CancellationToken ct)
    {
        if (!Access(http).CanCreate) return ViewOnly();
        var deck = await Editable(db, user).FirstOrDefaultAsync(d => d.Id == id, ct);
        if (deck is null) return await Visible(db, user).AnyAsync(d => d.Id == id, ct) ? NotYours() : Results.NotFound();
        db.TeachingDecks.Remove(deck);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { success = true });
    }

    /// <summary>The colour templates a deck can use; "Dark" and "Light" are the original blackboard and whiteboard.</summary>
    public static readonly string[] Themes = ["Dark", "Light", "Green", "Navy", "Maroon", "Graphite", "Purple", "Teal", "Cream", "Sky", "Mint", "Rose"];

    /// <summary>Keeps a slide within known types and sensible lengths.</summary>
    public static TeachingSlide Clean(TeachingSlide s) => CleanFields(PointsOnSlide(s));

    /// <summary>
    /// A key-points slide whose points ended up in the answer (only a heading in the question) gets them back on
    /// the slide, so the class does not see a heading alone.
    /// </summary>
    public static TeachingSlide PointsOnSlide(TeachingSlide s)
    {
        if (s.Type != "points") return s;
        var question = (s.Question ?? "").Trim();
        var answer = (s.Answer ?? "").Trim();
        if (answer.Length == 0 || question.Contains('\n')) return s;
        var points = answer.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (points.Count < 2) return s;
        var bulleted = points.Select(l => Regex.IsMatch(l, @"^(?:[-•*▪●]|\d{1,2}[.)])\s*") ? "• " + Regex.Replace(l, @"^(?:[-•*▪●]|\d{1,2}[.)])\s*", "") : "• " + l);
        return s with { Question = string.Join('\n', bulleted.Prepend(question).Where(l => l.Length > 0)), Answer = "" };
    }

    private static TeachingSlide CleanFields(TeachingSlide s) => new(
        SlideTypes.Contains(s.Type) ? s.Type : "question",
        Cut(s.Question, 2000),
        s.Options is { Count: > 0 } o ? o.Where(x => !string.IsNullOrWhiteSpace(x)).Take(6).Select(x => Cut(x, 300)).ToList() : null,
        Cut(s.Answer, 4000),
        Spaces.Contains(s.Space) ? s.Space : "medium",
        IsPicture(s.Image) ? s.Image : null,
        Shows.Contains(s.Show) && s.Type is not ("title" or "blank") ? s.Show : "hidden",
        // Once the picture is cut out the place is no longer needed; a box off the page is dropped.
        IsPicture(s.Image) ? null : CleanFigure(s.Figure),
        IsPicture(s.Image) ? null : CleanDrawing(s.Drawing));

    public const int MaxDrawingChars = 30_000;

    /// <summary>
    /// Keeps an AI drawing only when it is a plain SVG picture: shapes and text, nothing that runs or loads anything.
    /// The browser also draws it as an image, where scripts and outside files are never used.
    /// </summary>
    public static string? CleanDrawing(string? svg)
    {
        var text = (svg ?? "").Trim();
        if (text.Length is < 20 or > MaxDrawingChars || !text.StartsWith("<svg", StringComparison.OrdinalIgnoreCase)
            || !text.EndsWith("</svg>", StringComparison.OrdinalIgnoreCase)) return null;
        if (Regex.IsMatch(text, @"<\s*(script|foreignObject|image|iframe|object|embed|a|use|style|animate\w*|set)\b|\son\w+\s*=|javascript:|href\s*=|@import|url\(\s*['""]?(?!#)",
                RegexOptions.IgnoreCase)) return null;
        return text;
    }

    private static SlideFigure? CleanFigure(SlideFigure? f)
    {
        if (f is null || f.Page < 1 || f.Page > 2000) return null;
        double Clip(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;
        var (left, top) = (Clip(f.Left), Clip(f.Top));
        var (width, height) = (Math.Min(Clip(f.Width), 1 - left), Math.Min(Clip(f.Height), 1 - top));
        return width < 0.03 || height < 0.03 ? null : new SlideFigure(f.Page, Math.Round(left, 4), Math.Round(top, 4), Math.Round(width, 4), Math.Round(height, 4));
    }

    /// <summary>A PNG, JPEG or WebP picture as a base64 data URL, within the size limit.</summary>
    private static bool IsPicture(string? image) =>
        image is { Length: > 30 and <= MaxImageChars }
        && Regex.IsMatch(image[..Math.Min(40, image.Length)], "^data:image/(png|jpeg|webp);base64,");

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

    /// <summary>
    /// Finds the questions in the notes. For a theory subject, passages that are not questions become key-point
    /// slides for the class to read; for numerical and diagram subjects they stay prompts to work on the board.
    /// </summary>
    public static List<TeachingSlide> Convert(string notes, string format = SlideFormats.Numericals, string style = DeckStyles.Practice)
    {
        var lines = notes.Replace("\r\n", "\n").Split('\n');
        var hasQuestions = lines.Count(l => QuestionStart().IsMatch(l)) >= 2;
        // Numbered questions are practice material: in a mixed deck the rules cannot tell which are explanations,
        // so their answers stay with the teacher (MCQs still reveal on a click).
        var effective = hasQuestions && style == DeckStyles.Mixed ? DeckStyles.Practice : style;
        return WithShow(hasQuestions ? ByQuestions(lines) : ByParagraphs(lines, format == SlideFormats.Theory), effective);
    }

    /// <summary>
    /// Where each slide's answer appears, by the deck's style: when teaching, explanations are on the slide and quick
    /// checks are revealed with a click; when practising, answers stay with the teacher.
    /// </summary>
    public static List<TeachingSlide> WithShow(List<TeachingSlide> slides, string style) =>
        slides.Select(s => s with { Show = DefaultShow(s, style) }).ToList();

    public static string DefaultShow(TeachingSlide s, string style)
    {
        if (s.Type is "title" or "blank" or "points" || s.Answer.Trim().Length == 0) return "hidden";
        if (s.Type == "mcq") return "click";
        if (style == DeckStyles.Practice) return "hidden";
        if (style == DeckStyles.Teach) return s.Type is "numerical" or "derivation" ? "click" : "always";
        return s.Type is "concept" or "diagram" ? "always" : "hidden";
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

    private static List<TeachingSlide> ByParagraphs(string[] lines, bool points)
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
            {
                var type = TypeOf(part);
                if (points && type == "question") type = "points";
                slides.Add(new TeachingSlide(type, part, null, "", SpaceOf(type)));
            }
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
        "mcq" or "title" or "points" => "small",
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
