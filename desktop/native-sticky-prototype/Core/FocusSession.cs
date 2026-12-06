namespace Haoduoyu.NativeSticky;

/// <summary>
/// Remaining is the time left at the start of the current running segment, or at pause.
/// Minutes is the remembered choice; Length is the current or last run, which 「再来 5 分钟」 sets without changing the choice.
/// </summary>
public sealed record FocusSession(int Minutes = 30, bool Sound = true, TimeSpan Remaining = default,
    DateTimeOffset? Started = null, DateOnly Day = default, TimeSpan Banked = default, int Length = 0,
    bool Unlimited = false, bool CountingUp = false)
{
    public const int ExtraMinutes = 5;
    public bool Active => CountingUp || Remaining > TimeSpan.Zero;
    /// <summary>Sessions saved before Length existed ran for Minutes.</summary>
    public int Planned => CountingUp ? 24*60 : Length > 0 ? Length : Minutes;
    public FocusSession Adjust(int step) => Active || Unlimited ? this : this with { Minutes = Math.Clamp(Minutes + step * 5, 5, 240) };
    public FocusSession Start(DateTimeOffset now) => Run(now, Minutes, Unlimited);
    public FocusSession Again(DateTimeOffset now) => Run(now, ExtraMinutes);
    private FocusSession Run(DateTimeOffset now, int minutes,bool countingUp=false) =>
        Active ? this : this with { Remaining = countingUp?TimeSpan.FromDays(1):TimeSpan.FromMinutes(minutes), Started = now, Length = minutes, CountingUp=countingUp };
    public FocusSession Resume(DateTimeOffset now) => Active && Started is null ? this with { Started = now } : this;

    private TimeSpan Elapsed(DateTimeOffset now) => Started is {} start
        ? TimeSpan.FromTicks(Math.Clamp((now - start).Ticks, 0, Remaining.Ticks)) : TimeSpan.Zero;
    public TimeSpan Left(DateTimeOffset now) => Remaining - Elapsed(now);
    public bool Expired(DateTimeOffset now) => Active && !CountingUp && Left(now) == TimeSpan.Zero;

    private static DateTimeOffset Beijing(DateTimeOffset now) => now.ToOffset(TimeSpan.FromHours(8));
    public TimeSpan Today(DateTimeOffset now)
    {
        var local = Beijing(now);
        var midnight = new DateTimeOffset(local.Date, local.Offset);
        var total = Day == DateOnly.FromDateTime(local.Date) ? Banked : TimeSpan.Zero;
        if (Started is not {} start) return total;
        var segmentStart = start > midnight ? start : midnight;
        var overlap = start + Elapsed(now) - segmentStart;
        return overlap > TimeSpan.Zero ? total + overlap : total;
    }
    public FocusSession Pause(DateTimeOffset now) => this with {
        Remaining = Left(now), Started = null, Day = DateOnly.FromDateTime(Beijing(now).Date), Banked = Today(now)
    };
    public FocusSession End(DateTimeOffset now) => Pause(now) with { Remaining = TimeSpan.Zero, CountingUp=false };
}

/// <summary>Tracks the running segment on a monotonic clock. Project its start onto the
/// current wall clock for Beijing-day accounting and cross-process recovery.</summary>
public sealed class FocusTimeline
{
    private long anchor;
    private TimeSpan elapsedAtAnchor;

    public void Begin(TimeProvider clock)
    {
        anchor = clock.GetTimestamp();
        elapsedAtAnchor = TimeSpan.Zero;
    }

    public void Restore(FocusSession saved, TimeProvider clock)
    {
        Begin(clock);
        if (saved.Started is {} start && clock.GetUtcNow() - start is var elapsed && elapsed > TimeSpan.Zero)
            elapsedAtAnchor = elapsed;
    }

    public FocusSession Snapshot(FocusSession session, TimeProvider clock, DateTimeOffset wall)
    {
        if (!session.Started.HasValue) return session;
        var elapsed = elapsedAtAnchor + clock.GetElapsedTime(anchor);
        return session with { Started = wall - elapsed };
    }
}
