using System.Text.Json;
using System.Text.RegularExpressions;
using Academy.Api.Data;
using Academy.Api.Domain;
using Academy.Api.Infrastructure.Auth;
using Academy.Api.Infrastructure.Tenancy;
using Academy.Api.Infrastructure.Web;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Features;

/// <summary>One pen line on a slide. Points are x,y pairs as fractions of the slide's width and height.</summary>
public sealed record InkStroke(string? Tool, string? Color, double Size, List<double>? Points);

/// <summary>The deck as it looked when a class began, so later edits to the deck never move the writing.</summary>
public sealed record SessionSnapshot(
    string Title, string Subject, string ClassName, string Pattern, string Accent, string Theme, List<TeachingSlide> Slides);

/// <summary>
/// Classes taught from a deck. Presenting creates one on the first pen stroke and saves the writing slide by slide
/// as the teacher goes, so a closed tab or a crash loses at most a couple of seconds. The teacher can share a class
/// with the students the deck is published to; they then see the slides with the teacher's writing on them.
/// </summary>
public static partial class TeachingSessions
{
    public const int MaxStrokesPerSlide = 3000;
    public const int MaxNumbersPerSlide = 600_000;
    private static readonly string[] Tools = ["pen", "highlighter", "eraser"];

    public sealed record SessionRequest(string? Title, bool Shared);
    public sealed record InkRequest(List<InkStroke>? Strokes);

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex Colour();

    public static void MapTeachingSessionEndpoints(this RouteGroupBuilder teaching, RouteGroupBuilder notes)
    {
        teaching.MapGet("/decks/{id:guid}/sessions", List);
        teaching.MapPost("/decks/{id:guid}/sessions", Create);
        teaching.MapGet("/decks/{id:guid}/sessions/{sid:guid}", Get);
        teaching.MapPut("/decks/{id:guid}/sessions/{sid:guid}", Update);
        teaching.MapPut("/decks/{id:guid}/sessions/{sid:guid}/ink/{slide:int}", SaveInk).WithMetadata(new RequestSizeLimitAttribute(6_000_000));
        teaching.MapDelete("/decks/{id:guid}/sessions/{sid:guid}", Delete);

        notes.MapGet("/{id:guid}/classes/{sid:guid}", StudentClass);
    }

    /// <summary>Classes taught from a deck: a teacher sees their own; Super Admins and Admins see everyone's.</summary>
    private static IQueryable<TeachingSession> Sessions(AcademyDbContext db, ICurrentUser user, Guid deckId) =>
        db.TeachingSessions.Where(s => s.DeckId == deckId && TeachingStudio.Visible(db, user).Any(d => d.Id == deckId)
            && (user.Role == Roles.SuperAdmin || user.Role == Roles.Admin || s.CreatedByUserId == user.UserId));

    private static object Shape(TeachingSession s) => new { s.Id, s.DeckId, s.Title, s.Shared, s.InkSlides, s.CreatedAtUtc, s.UpdatedAtUtc };

    private static async Task<IResult> List(Guid id, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (!await TeachingStudio.Visible(db, user).AnyAsync(d => d.Id == id, ct)) return Results.NotFound();
        var list = await Sessions(db, user, id).AsNoTracking()
            .OrderByDescending(s => s.CreatedAtUtc).Take(200).ToListAsync(ct);
        return Results.Ok(list.Select(Shape));
    }

    private static async Task<IResult> Create(Guid id, SessionRequest? request, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var deck = await TeachingStudio.Visible(db, user).AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (deck is null) return Results.NotFound();
        var snapshot = new SessionSnapshot(deck.Title, deck.Subject, deck.ClassName, deck.Pattern, deck.Accent, deck.Theme,
            TeachingStudio.Slides(deck.SlidesJson));
        var session = new TeachingSession
        {
            DeckId = id,
            Title = Validate.Text(request?.Title, 120),
            SnapshotJson = JsonSerializer.Serialize(snapshot, TeachingStudio.Json)
        };
        db.TeachingSessions.Add(session);
        await db.SaveChangesAsync(ct);
        // Presented during a clock-in: the lecture records which slides were shown.
        await LectureEndpoints.LinkTeachingSessionAsync(db, user, session.Id, ct);
        return Results.Ok(Shape(session));
    }

    internal static SessionSnapshot? Snapshot(string json)
    {
        try { return JsonSerializer.Deserialize<SessionSnapshot>(json, TeachingStudio.Json); }
        catch (JsonException) { return null; }
    }

    private static async Task<Dictionary<int, JsonElement>> InkAsync(AcademyDbContext db, Guid sessionId, CancellationToken ct)
    {
        var rows = await db.TeachingSessionInks.AsNoTracking().Where(i => i.SessionId == sessionId)
            .Select(i => new { i.Slide, i.StrokesJson }).ToListAsync(ct);
        return rows.ToDictionary(r => r.Slide, r => JsonSerializer.Deserialize<JsonElement>(r.StrokesJson));
    }

    private static async Task<IResult> Get(Guid id, Guid sid, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var session = await Sessions(db, user, id).AsNoTracking().FirstOrDefaultAsync(s => s.Id == sid, ct);
        if (session is null) return Results.NotFound();
        return Results.Ok(new { session = Shape(session), deck = Snapshot(session.SnapshotJson), ink = await InkAsync(db, sid, ct) });
    }

    private static async Task<IResult> Update(Guid id, Guid sid, SessionRequest request, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var session = await Sessions(db, user, id).FirstOrDefaultAsync(s => s.Id == sid, ct);
        if (session is null) return Results.NotFound();
        session.Title = Validate.Text(request.Title, 120);
        session.Shared = request.Shared;
        await db.SaveChangesAsync(ct);
        return Results.Ok(Shape(session));
    }

    /// <summary>Replaces the writing on one slide (0 is the cover). An empty list removes it.</summary>
    private static async Task<IResult> SaveInk(Guid id, Guid sid, int slide, InkRequest request, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var session = await Sessions(db, user, id).FirstOrDefaultAsync(s => s.Id == sid, ct);
        if (session is null) return Results.NotFound();
        if (slide < 0 || slide > TeachingStudio.MaxSlides) return ApiResults.Bad("That slide is not in the presentation.");
        var strokes = Clean(request.Strokes ?? []);
        if (strokes.Count > MaxStrokesPerSlide || strokes.Sum(s => s.Points!.Count) > MaxNumbersPerSlide)
            return ApiResults.Bad("There is too much writing on this slide to save. Clear some of it and carry on.");

        var row = await db.TeachingSessionInks.FirstOrDefaultAsync(i => i.SessionId == sid && i.Slide == slide, ct);
        if (strokes.Count == 0)
        {
            if (row is not null) db.TeachingSessionInks.Remove(row);
        }
        else
        {
            if (row is null) db.TeachingSessionInks.Add(row = new TeachingSessionInk { SessionId = sid, Slide = slide });
            row.StrokesJson = JsonSerializer.Serialize(strokes, TeachingStudio.Json);
        }
        session.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        session.InkSlides = await db.TeachingSessionInks.CountAsync(i => i.SessionId == sid, ct);
        await db.SaveChangesAsync(ct);
        return Results.Ok(Shape(session));
    }

    /// <summary>Keeps known tools, plain colours, sensible sizes, and points rounded and on the slide.</summary>
    internal static List<InkStroke> Clean(List<InkStroke> strokes) => strokes
        .Where(s => s.Points is { Count: >= 2 })
        .Select(s => new InkStroke(
            Tools.Contains(s.Tool) ? s.Tool : "pen",
            s.Color is { } c && Colour().IsMatch(c) ? c.ToLowerInvariant() : "#ffffff",
            Math.Round(Math.Clamp(double.IsFinite(s.Size) ? s.Size : 0.0028, 0.0005, 0.08), 5),
            s.Points!.Take(s.Points!.Count / 2 * 2)
                .Select(p => Math.Round(Math.Clamp(double.IsFinite(p) ? p : 0, -0.05, 1.05), 4)).ToList()))
        .ToList();

    private static async Task<IResult> Delete(Guid id, Guid sid, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var session = await Sessions(db, user, id).FirstOrDefaultAsync(s => s.Id == sid, ct);
        if (session is null) return Results.NotFound();
        db.TeachingSessions.Remove(session);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { success = true });
    }

    /// <summary>The classes of a deck shared with its students, for the student's notes page.</summary>
    internal static async Task<List<object>> SharedClassesAsync(AcademyDbContext db, Guid deckId, CancellationToken ct) =>
        (await db.TeachingSessions.AsNoTracking().Where(s => s.DeckId == deckId && s.Shared && s.InkSlides > 0)
            .OrderByDescending(s => s.CreatedAtUtc).Take(100)
            .Select(s => new { s.Id, s.Title, s.CreatedAtUtc, s.InkSlides }).ToListAsync(ct)).Cast<object>().ToList();

    private static async Task<IResult> StudentClass(Guid id, Guid sid, AcademyDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (await TeachingStudio.StudentDeckAsync(db, user, id, ct) is not { } deck) return Results.NotFound();
        var session = await db.TeachingSessions.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == sid && s.DeckId == id && s.Shared, ct);
        if (session is null || Snapshot(session.SnapshotJson) is not { } snapshot) return Results.NotFound();
        // As with the deck itself, the teacher's answers stay private unless they chose to share them.
        if (!deck.ShareAnswers) snapshot = snapshot with { Slides = snapshot.Slides.Select(s => s with { Answer = "" }).ToList() };
        return Results.Ok(new
        {
            session = new { session.Id, session.Title, session.CreatedAtUtc, session.InkSlides },
            deck = snapshot, shareAnswers = deck.ShareAnswers, ink = await InkAsync(db, sid, ct)
        });
    }
}
