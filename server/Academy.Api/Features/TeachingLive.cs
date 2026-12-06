using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Academy.Api.Data;
using Academy.Api.Infrastructure.Tenancy;
using Academy.Api.Infrastructure.Web;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Features;

/// <summary>
/// Where a live presentation is: the slide on the board (0 is the cover), whether the board is blanked, how many times
/// the ink was cleared from the phone, and how many boards and phone remotes are connected.
/// </summary>
public sealed record LiveState(int Slide, bool Blank, int ClearCount, int Boards, int Remotes, bool Revealed = false);

/// <summary>
/// Keeps a teacher's board and their phone in step while presenting. Each teacher presenting a deck has a room;
/// the board and the phone both listen to it (server-sent events) and both send commands to it. Rooms live in memory:
/// the app runs as one instance, and a restart only loses the slide number, which the board sends again.
/// </summary>
public sealed class TeachingLiveHub
{
    private static readonly TimeSpan IdleRoom = TimeSpan.FromHours(12);

    private sealed class Room
    {
        public int Slide;
        public bool Blank;
        public int ClearCount;
        /// <summary>The answer of a show-on-click slide is on the board.</summary>
        public bool Revealed;
        public DateTime TouchedUtc = DateTime.UtcNow;
        public readonly List<(Channel<LiveState> Channel, bool Remote)> Listeners = [];

        public LiveState Snapshot() => new(Slide, Blank, ClearCount, Listeners.Count(l => !l.Remote), Listeners.Count(l => l.Remote), Revealed);

        public void Broadcast()
        {
            var state = Snapshot();
            foreach (var (channel, _) in Listeners) channel.Writer.TryWrite(state);
        }
    }

    private readonly ConcurrentDictionary<(Guid User, Guid Deck), Room> rooms = new();

    /// <summary>Starts listening. The current state is the first thing read; dispose the result to stop.</summary>
    public Listener Join(Guid userId, Guid deckId, bool remote)
    {
        Prune();
        var room = rooms.GetOrAdd((userId, deckId), _ => new Room());
        var channel = Channel.CreateBounded<LiveState>(new BoundedChannelOptions(16) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        lock (room)
        {
            room.Listeners.Add((channel, remote));
            room.TouchedUtc = DateTime.UtcNow;
            room.Broadcast();
        }
        return new Listener(channel.Reader, () =>
        {
            lock (room)
            {
                room.Listeners.RemoveAll(l => l.Channel == channel);
                room.TouchedUtc = DateTime.UtcNow;
                room.Broadcast();
            }
            channel.Writer.TryComplete();
        });
    }

    /// <summary>
    /// Applies a command from the board or the phone: "goto" (with a slide), "next", "prev", "blank" (on, off, or
    /// toggle without a value), "clear" (wipe the ink on the current slide) or "reveal" (show or hide a show-on-click
    /// answer). On a show-on-click slide "next" first reveals the answer and "prev" first hides it, so a clicker or the
    /// phone steps through the answer like any slide. Null for an unknown command.
    /// </summary>
    public LiveState? Command(Guid userId, Guid deckId, string? action, int? slide, bool? blank, IReadOnlyList<TeachingSlide> slides)
    {
        var room = rooms.GetOrAdd((userId, deckId), _ => new Room());
        lock (room)
        {
            // The cover is slide 0, so a deck of n slides presents n + 1.
            var last = slides.Count;
            bool ClickHere() => room.Slide >= 1 && room.Slide <= slides.Count && slides[room.Slide - 1].Show == "click";
            switch (action)
            {
                case "goto" when slide is { } s: room.Slide = Math.Clamp(s, 0, last); room.Blank = false; room.Revealed = false; break;
                case "next" when ClickHere() && !room.Revealed: room.Revealed = true; room.Blank = false; break;
                case "next": room.Slide = Math.Min(last, room.Slide + 1); room.Blank = false; room.Revealed = false; break;
                case "prev" when room.Revealed: room.Revealed = false; room.Blank = false; break;
                case "prev": room.Slide = Math.Max(0, room.Slide - 1); room.Blank = false; room.Revealed = false; break;
                case "reveal": room.Revealed = ClickHere() && (blank ?? !room.Revealed); break;
                case "blank": room.Blank = blank ?? !room.Blank; break;
                case "clear": room.ClearCount++; break;
                default: return null;
            }
            room.TouchedUtc = DateTime.UtcNow;
            room.Broadcast();
            return room.Snapshot();
        }
    }

    private void Prune()
    {
        var cutoff = DateTime.UtcNow - IdleRoom;
        foreach (var (key, room) in rooms)
        {
            lock (room)
            {
                if (room.Listeners.Count == 0 && room.TouchedUtc < cutoff) rooms.TryRemove(key, out _);
            }
        }
    }

    public sealed class Listener(ChannelReader<LiveState> reader, Action leave) : IDisposable
    {
        public ChannelReader<LiveState> Reader { get; } = reader;
        public void Dispose() => leave();
    }
}

public static class TeachingLiveEndpoints
{
    public sealed record LiveCommand(string? Action, int? Slide, bool? Blank);

    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(20);

    public static void MapTeachingLiveEndpoints(this RouteGroupBuilder teaching)
    {
        teaching.MapGet("/decks/{id:guid}/live", Stream);
        teaching.MapPost("/decks/{id:guid}/live", Command);
    }

    /// <summary>
    /// A server-sent event stream of the presentation's state, for the board (role=board) and the phone (role=remote).
    /// A comment line every 20 seconds keeps proxies from closing a quiet connection.
    /// </summary>
    private static async Task Stream(Guid id, string? role, AcademyDbContext db, ICurrentUser user, TeachingLiveHub hub, HttpContext http)
    {
        var ct = http.RequestAborted;
        if (user.UserId is not { } userId || !await TeachingStudio.Visible(db, user).AnyAsync(d => d.Id == id, ct))
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache, no-store";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        using var listener = hub.Join(userId, id, role == "remote");
        try
        {
            await http.Response.WriteAsync("retry: 2000\n\n", ct);
            await http.Response.Body.FlushAsync(ct);
            while (!ct.IsCancellationRequested)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(Heartbeat);
                try
                {
                    var state = await listener.Reader.ReadAsync(wait.Token);
                    await http.Response.WriteAsync($"data: {JsonSerializer.Serialize(state, TeachingStudio.Json)}\n\n", ct);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    await http.Response.WriteAsync(": ping\n\n", ct);
                }
                catch (ChannelClosedException)
                {
                    break;
                }
                await http.Response.Body.FlushAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
            // The board or phone went away.
        }
    }

    private static async Task<IResult> Command(
        Guid id, LiveCommand command, AcademyDbContext db, ICurrentUser user, TeachingLiveHub hub, CancellationToken ct)
    {
        if (user.UserId is not { } userId) return Results.NotFound();
        var json = await TeachingStudio.Visible(db, user).Where(d => d.Id == id).Select(d => d.SlidesJson).FirstOrDefaultAsync(ct);
        if (json is null) return Results.NotFound();
        var state = hub.Command(userId, id, command.Action, command.Slide, command.Blank, TeachingStudio.Slides(json));
        return state is null ? ApiResults.Bad("Unknown command.") : Results.Ok(state);
    }
}
