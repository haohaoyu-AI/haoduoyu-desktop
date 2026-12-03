namespace Haoduoyu.NativeSticky;

/// <summary>Remaining is the time left at the start of the current running segment, or at pause.</summary>
public sealed record FocusSession(int Minutes = 30, bool Sound = true, TimeSpan Remaining = default,
    DateTimeOffset? Started = null, DateOnly Day = default, TimeSpan Banked = default)
{
    public bool Active => Remaining > TimeSpan.Zero;
    public FocusSession Adjust(int step) => Active ? this : this with { Minutes = Math.Clamp(Minutes + step * 5, 5, 240) };
    public FocusSession Start(DateTimeOffset now) => Active ? this : this with { Remaining = TimeSpan.FromMinutes(Minutes), Started = now };
    public FocusSession Resume(DateTimeOffset now) => Active && Started is null ? this with { Started = now } : this;

    private TimeSpan Elapsed(DateTimeOffset now) => Started is {} start
        ? TimeSpan.FromTicks(Math.Clamp((now - start).Ticks, 0, Remaining.Ticks)) : TimeSpan.Zero;
    public TimeSpan Left(DateTimeOffset now) => Remaining - Elapsed(now);
    public bool Expired(DateTimeOffset now) => Active && Left(now) == TimeSpan.Zero;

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
    public FocusSession End(DateTimeOffset now) => Pause(now) with { Remaining = TimeSpan.Zero };
}
