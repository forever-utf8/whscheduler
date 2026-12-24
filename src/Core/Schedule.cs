namespace WHScheduler.Core;

public enum ActionKind { Suspend, Resume }
public enum OneShotState { Pending, Claimed, Done, Failed, Missed, Canceled }
public sealed record OneShot(DateTime LocalTime, ActionKind Action, OneShotState State = OneShotState.Pending);
public readonly record struct Slot(DateTime LocalTime, DateTimeOffset Instant, ActionKind Action, bool IsOneShot = false);
public readonly record struct PollResult(Slot? Due, bool MissedOneShot = false);

public static class Schedule
{
    private static readonly TimeSpan MaximumPollGap = TimeSpan.FromSeconds(4);

    public static ActionKind? FixedAction(DateTime localTime) => (localTime.DayOfWeek, localTime.Hour, localTime.Minute) switch
    {
        (>= DayOfWeek.Tuesday and <= DayOfWeek.Saturday, 2, 31) => ActionKind.Suspend,
        (>= DayOfWeek.Monday and <= DayOfWeek.Friday, 8, 31) => ActionKind.Resume,
        (>= DayOfWeek.Monday and <= DayOfWeek.Friday, 15, 31) => ActionKind.Suspend,
        (>= DayOfWeek.Monday and <= DayOfWeek.Friday, 20, 31) => ActionKind.Resume,
        _ => null
    };

    public static string? Validate(TimeZoneInfo zone, OneShot shot, DateTimeOffset now)
    {
        var local = DateTime.SpecifyKind(shot.LocalTime, DateTimeKind.Unspecified);
        if (local.Ticks % TimeSpan.TicksPerMinute != 0) return "一次性计划精确到分钟。";
        if (FixedAction(local) is not null) return "这一分钟已有固定计划，请换一个时间。";
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local)) return "这一分钟因夏令时不存在或重复，请换一个时间。";
        try { return ToInstant(zone, local) > now ? null : "请选择未来的时间。"; }
        catch (ArgumentOutOfRangeException) { return "这一分钟超出 Windows 本地时间可转换的范围，请换一个时间。"; }
    }

    public static Slot? Next(TimeZoneInfo zone, DateTimeOffset now, ActionKind action, OneShot? pending = null)
    {
        var date = LocalDateTime(zone, now).Date;
        var fixedSlot = Enumerable.Range(0, 9).SelectMany(offset => Slots(zone, date.AddDays(offset)))
            .Where(slot => slot.Action == action && slot.Instant > now)
            .OrderBy(slot => slot.Instant).Select(slot => (Slot?)slot).FirstOrDefault();
        var oneShot = PendingSlot(zone, pending);
        return oneShot is { } shot && shot.Action == action && shot.Instant > now && (fixedSlot is null || shot.Instant < fixedSlot.Value.Instant)
            ? shot : fixedSlot;
    }

    public static PollResult Check(TimeZoneInfo zone, DateTimeOffset? previous, DateTimeOffset now, bool enabled,
        OneShot? pending, DateTime? lastFixed)
    {
        var local = LocalDateTime(zone, now);
        var live = enabled && previous is { } last && now > last && now - last <= MaximumPollGap;
        var once = PendingSlot(zone, pending);
        var missed = false;
        if (once is { } shot && shot.Instant <= now)
        {
            if (live && shot.Instant > previous) return new(shot);
            missed = true;
        }
        else if (pending is { State: OneShotState.Pending } invalid && once is null && invalid.LocalTime <= local)
        {
            missed = true;
        }

        if (!live) return new(null, missed);
        var previousDay = LocalDateTime(zone, previous!.Value).Date;
        var dates = previousDay == local.Date ? new[] { local.Date } : [previousDay, local.Date];
        foreach (var slot in dates.SelectMany(date => Slots(zone, date)))
        {
            if (slot.Instant > previous && slot.Instant <= now && (lastFixed is null || slot.LocalTime > lastFixed))
                return new(slot, missed);
        }
        return new(null, missed);
    }

    private static DateTime LocalDateTime(TimeZoneInfo zone, DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, zone).DateTime;

    private static DateTimeOffset ToInstant(TimeZoneInfo zone, DateTime local) => new(local,
        zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local));

    private static Slot? PendingSlot(TimeZoneInfo zone, OneShot? pending)
    {
        if (pending is not { State: OneShotState.Pending } shot) return null;
        var local = DateTime.SpecifyKind(shot.LocalTime, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local) || FixedAction(local) is not null) return null;
        try { return new(local, ToInstant(zone, local), shot.Action, true); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static IEnumerable<Slot> Slots(TimeZoneInfo zone, DateTime day)
    {
        foreach (var hour in new[] { 2, 8, 15, 20 })
        {
            var local = day.AddHours(hour).AddMinutes(31);
            if (FixedAction(local) is { } action && !zone.IsInvalidTime(local))
                yield return new(local, ToInstant(zone, local), action);
        }
    }
}
