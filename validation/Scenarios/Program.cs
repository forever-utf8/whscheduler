using System.Text.Json;
using WHScheduler.Core;

var passed = new List<string>();
void Check(bool result, string scenario)
{
    if (!result) throw new InvalidOperationException(scenario);
    passed.Add(scenario);
}

var zone = TimeZoneInfo.Utc;
DateTimeOffset At(int day, int hour, int minute, int second = 0) => new(2026, 12, day, hour, minute, second, TimeSpan.Zero);
var days = new (int[] Days, int Hour, int Minute, ActionKind Action)[]
{
    ([22, 23, 24, 25, 26],  2, 31, ActionKind.Suspend),
    ([21, 22, 23, 24, 25],  8, 31, ActionKind.Resume),
    ([21, 22, 23, 24, 25], 15, 31, ActionKind.Suspend),
    ([21, 22, 23, 24, 25], 20, 31, ActionKind.Resume)
};
foreach (var row in days)
{
    for (var day = 21; day <= 27; day++)
    {
        var slot = At(day, row.Hour, row.Minute);
        var tick = Schedule.Check(zone, slot.AddSeconds(-1), slot, true, null, null);
        Check(tick.Due?.Action == (row.Days.Contains(day) ? row.Action : null), $"weekly/{slot:ddd-dd-HH:mm}");
    }
}
var fixedSlot = At(21, 8, 31);
Check(Schedule.Next(zone, At(26, 2, 31), ActionKind.Suspend)?.Instant == At(28, 15, 31), "next/Monday after Saturday cutoff");
Check(Schedule.Next(zone, At(26, 2, 31), ActionKind.Resume)?.Instant == At(28, 8, 31), "next/Monday resume");
Check(!Schedule.Check(zone, null, fixedSlot.AddSeconds(1), true, null, null).Due.HasValue, "startup/does not catch up");
Check(!Schedule.Check(zone, fixedSlot.AddMinutes(-10), fixedSlot.AddSeconds(1), true, null, null).Due.HasValue, "sleep/does not catch up");
Check(!Schedule.Check(zone, fixedSlot.AddSeconds(-1), fixedSlot, false, null, null).Due.HasValue, "disabled/no fixed action");
Check(!Schedule.Check(zone, fixedSlot.AddSeconds(-1), fixedSlot, true, null, fixedSlot.DateTime).Due.HasValue, "restart/fixed claim prevents replay");
foreach (var action in Enum.GetValues<ActionKind>())
{
    var conflict = new OneShot(fixedSlot.DateTime, action);
    Check(Schedule.Validate(zone, conflict, fixedSlot.AddHours(-1)) is not null, $"one-shot/rejects conflicts ({action})");
    var once = new OneShot(At(26, 12, 0).DateTime, action);
    var due = At(26, 12, 0);
    Check(Schedule.Validate(zone, once, due.AddSeconds(-1)) is null, $"one-shot/accepts a future weekend ({action})");
    Check(Schedule.Validate(zone, once, due) is not null, $"one-shot/rejects non-future time ({action})");
    Check(Schedule.Check(zone, due.AddSeconds(-1), due, true, once, null).Due?.IsOneShot == true, $"one-shot/dispatches ({action})");
    Check(Schedule.Check(zone, due.AddSeconds(-1), due, false, once, null).MissedOneShot, $"one-shot/disabled action expires ({action})");
    Check(Schedule.Check(zone, null, due, true, once, null).MissedOneShot, $"one-shot/offline action expires ({action})");
    Check(Schedule.Check(zone, due.AddSeconds(-1), due, true, once with { State = OneShotState.Claimed }, null).Due is null, $"one-shot/durable claim prevents replay ({action})");
}

DateTime normalized = default;
foreach (var date in new[] { "2026-12-26", "20261226" })
foreach (var time in new[] { "08:31", "0831" })
    Check(OneShotInput.TryParse(date, time, out normalized, out _) &&
        normalized == At(26, 8, 31).DateTime && normalized.Kind == DateTimeKind.Unspecified &&
        Schedule.Validate(zone, new OneShot(normalized, ActionKind.Resume), At(26, 8, 30)) is null,
        $"one-shot/accepts and normalizes {date} {time}");
Check(OneShotInput.TryParse("2024-02-29", "00:00", out normalized, out _) && normalized == new DateTime(2024, 2, 29),
    "one-shot/accepts leap day and midnight");
foreach (var date in new[] { "2026/12/26", "2026-2-06", "2026-12-6", "0261226", "2026-12-26 ", " 20261226", "", "２０２６１２２６" })
    Check(!OneShotInput.TryParse(date, "0831", out _, out var error) && error?.Contains("YYYYMMDD", StringComparison.Ordinal) == true,
        $"one-shot/rejects nonstandard date '{date}'");
foreach (var time in new[] { "8:31", "08:1", "831", "08:31:00", "0831 ", " 08:31", "08：31", "", "０８３１" })
    Check(!OneShotInput.TryParse("20261226", time, out _, out var error) && error?.Contains("HHMM", StringComparison.Ordinal) == true,
        $"one-shot/rejects nonstandard time '{time}'");
Check(OneShotInput.TryParse("2026-12-21", "08:31", out normalized, out _) &&
    Schedule.Validate(zone, new OneShot(normalized, ActionKind.Resume), At(21, 8, 30)) is not null,
    "one-shot/manual input still rejects fixed schedule conflicts");
Check(!OneShotInput.TryParse("2026-02-29", "08:31", out _, out _) &&
    !OneShotInput.TryParse("2026-12-26", "24:00", out _, out _) &&
    !OneShotInput.TryParse("2026-12-26", "12:60", out _, out _), "one-shot/rejects invalid calendar dates and times");
var lateZone = TimeZoneInfo.CreateCustomTimeZone("test-minus-five", TimeSpan.FromHours(-5), "UTC-5", "UTC-5");
Check(OneShotInput.TryParse("9999-12-31", "23:59", out normalized, out _) &&
    Schedule.Validate(lateZone, new OneShot(normalized, ActionKind.Resume), At(26, 8, 30)) is not null,
    "one-shot/rejects local date-time outside representable UTC range");

var rig = new ProcessRig(new()
{
    [100] = TargetState.Running, [200] = TargetState.Suspended, [300] = TargetState.Mixed,
    [400] = TargetState.Unknown, [500] = TargetState.NestedSuspended
});
var controller = new ProcessController(rig, rig);
var result = await controller.RunAsync("probe", "fixture", ActionKind.Suspend, CancellationToken.None);
Check(result is { Changed: 1, Unchanged: 2, Problems: 2 } && rig.Calls.SequenceEqual([(100, ActionKind.Suspend)]), "controller/suspend only the running PID");
result = await controller.RunAsync("probe", "fixture", ActionKind.Suspend, CancellationToken.None);
Check(result.Changed == 0 && rig.Calls.Count == 1, "controller/duplicate suspend is a no-op");
result = await controller.RunAsync("probe", "fixture", ActionKind.Resume, CancellationToken.None);
Check(result is { Changed: 2, Problems: 3 } && rig.Calls.Skip(1).SequenceEqual([(100, ActionKind.Resume), (200, ActionKind.Resume)]), "controller/resume single layers only");
result = await controller.RunAsync("probe", "fixture", ActionKind.Resume, CancellationToken.None);
Check(result.Changed == 0 && rig.Calls.Count == 3, "controller/duplicate resume is a no-op");
rig.HonorCommand = false;
result = await controller.RunAsync("probe", "fixture", ActionKind.Suspend, CancellationToken.None);
Check(result.Changed == 0 && result.Problems == 4, "controller/successful exit code without state change is not success");
rig.FailCommand = true;
var calls = rig.Calls.Count;
result = await controller.RunAsync("probe", "fixture", ActionKind.Suspend, CancellationToken.None);
Check(result.Changed == 0 && rig.Calls.Count == calls + 2, "controller/command failures reported and not retried");
calls = rig.Calls.Count;
result = await controller.RunAsync("probe", "fixture", ActionKind.Suspend, new CancellationToken(true));
Check(result.Changed == 0 && rig.Calls.Count == calls, "controller/disabled while starting makes no calls");
rig.States.Clear();
result = await controller.RunAsync("probe", "fixture", ActionKind.Resume, CancellationToken.None);
Check(result.Matched == 0 && rig.Calls.Count == calls, "controller/missing target is not recreated");

var report = JsonSerializer.Serialize(new { result = "passed", count = passed.Count, scenarios = passed }, new JsonSerializerOptions { WriteIndented = true });
Console.WriteLine(report);
if (args.Length == 1) await File.WriteAllTextAsync(args[0], report + "\n");

sealed class ProcessRig(Dictionary<int, TargetState> states) : ITargetCatalog, IProcessCommand
{
    public Dictionary<int, TargetState> States => states;
    public List<(int, ActionKind)> Calls { get; } = [];
    public bool HonorCommand { get; set; } = true;
    public bool FailCommand { get; set; }
    public IReadOnlyList<TargetMatch> Find(string target) => [.. states.Keys.Order().Select(pid => new TargetMatch(pid, target))];
    public ITargetProcess Open(int pid, string target) => new Probe(this, pid);
    public Task<CommandResult> InvokeAsync(string path, int pid, ActionKind action)
    {
        Calls.Add((pid, action));
        if (FailCommand) return Task.FromResult(new CommandResult(false, "fixture failure"));
        if (HonorCommand) states[pid] = action == ActionKind.Suspend ? TargetState.Suspended : TargetState.Running;
        return Task.FromResult(new CommandResult(true, ""));
    }

    private sealed class Probe(ProcessRig owner, int pid) : ITargetProcess
    {
        public TargetState ReadState() => owner.States[pid];
        public void Dispose() { }
    }
}
