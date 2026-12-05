namespace Academy.Api.Infrastructure;

/// <summary>
/// When the background jobs run. The hosted Postgres (Neon) suspends itself after about five minutes without queries
/// and bills compute while awake, so the jobs do not poll: billing, forgotten clock-outs and email retries all run
/// together eight times a day, at 9 and 11 in the morning and 1, 3, 5, 7, 9 and 11 at night, Indian time. Between those
/// moments a quiet academy causes no queries at all. Work that people are waiting for (an email just queued, a
/// subscription that lapsed, a class left running) does not wait for a run: the request that needs it does it.
/// </summary>
public static class QuietSchedule
{
    /// <summary>The hours, Indian time, at which the jobs run.</summary>
    public static readonly IReadOnlyList<int> RunHours = [9, 11, 13, 15, 17, 19, 21, 23];

    /// <summary>Time from <paramref name="utcNow"/> to the next run (never zero: exactly on a run, the one after).</summary>
    public static TimeSpan UntilNextRun(DateTime utcNow)
    {
        var local = utcNow + Features.AcademyClock.Offset;
        for (var day = 0; day <= 1; day++)
            foreach (var hour in RunHours)
            {
                var run = local.Date.AddDays(day).AddHours(hour);
                if (run > local) return run - local;
            }
        throw new InvalidOperationException("No run time configured.");
    }

    /// <summary>Time from <paramref name="utcNow"/> to the next wall-clock multiple of <paramref name="every"/> (never zero).</summary>
    public static TimeSpan UntilNext(TimeSpan every, DateTime utcNow)
    {
        var ticks = every.Ticks;
        var next = (utcNow.Ticks / ticks + 1) * ticks;
        return TimeSpan.FromTicks(next - utcNow.Ticks);
    }
}

/// <summary>
/// Wakes the email sender as soon as a request has saved new mail, so receipts go out within seconds even though
/// the sender otherwise only looks at the queue at the scheduled runs. One process-wide signal is enough.
/// </summary>
public static class EmailWakeUp
{
    private static readonly SemaphoreSlim Signal = new(0, 1);

    public static void Notify()
    {
        if (Signal.CurrentCount > 0) return;
        try { Signal.Release(); }
        catch (SemaphoreFullException) { }
    }

    /// <summary>True when woken by <see cref="Notify"/>, false when the timeout passed first.</summary>
    public static Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => Signal.WaitAsync(timeout, ct);
}
