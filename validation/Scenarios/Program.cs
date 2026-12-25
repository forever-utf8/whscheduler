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

var fixture = new ProcessRig(new() { [100] = TargetState.Running, [200] = TargetState.Running });
var withWindows = new ProcessController(fixture, fixture);
fixture.PrepareWindows = (pid, _) => Task.FromResult(pid == 100 ? "窗口未响应" : null);
result = await withWindows.RunAsync("probe", "fixture", ActionKind.Suspend, CancellationToken.None);
Check(result is { Changed: 2, Problems: 0, Completed: true } && result.Details.Any(detail => detail.Contains("PID 100", StringComparison.Ordinal) && detail.Contains("窗口未响应", StringComparison.Ordinal)),
    "windows/records minimize failure without blocking suspension or other targets");
Check(fixture.Events.SequenceEqual([(100, "minimize"), (100, "Suspend"), (200, "minimize"), (200, "Suspend")]),
    "windows/minimizes each window before its PID is suspended");
fixture.Events.Clear();
result = await withWindows.RunAsync("probe", "fixture", ActionKind.Suspend, CancellationToken.None);
Check(result.Unchanged == 2 && fixture.Events.Count == 0, "windows/duplicate suspend does not touch windows");
result = await withWindows.RunAsync("probe", "fixture", ActionKind.Resume, CancellationToken.None);
Check(result.Changed == 2 && fixture.Events.SequenceEqual([(100, "Resume"), (200, "Resume")]), "windows/resume does not touch windows");
fixture.States.Remove(200);
fixture.Events.Clear();
fixture.Unavailable = "找不到 PsSuspend";
result = await withWindows.RunAsync("probe", "fixture", ActionKind.Suspend, CancellationToken.None);
Check(result.Problems == 1 && fixture.Events.Count == 0, "windows/missing PsSuspend does not minimize windows");
fixture.Unavailable = null;
fixture.PrepareWindows = (pid, _) =>
{
    fixture.States[pid] = TargetState.Mixed;
    return Task.FromResult<string?>(null);
};
result = await withWindows.RunAsync("probe", "fixture", ActionKind.Suspend, CancellationToken.None);
Check(result.Problems == 1 && fixture.Events.SequenceEqual([(100, "minimize")]), "windows/rechecks changed thread state before PsSuspend");
fixture.States[100] = TargetState.Running;
fixture.Events.Clear();
using var disable = new CancellationTokenSource();
fixture.PrepareWindows = (_, stop) =>
{
    disable.Cancel();
    return Task.FromCanceled<string?>(stop);
};
result = await withWindows.RunAsync("probe", "fixture", ActionKind.Suspend, disable.Token);
Check(result is { Stopped: true, Changed: 0 } && fixture.Events.SequenceEqual([(100, "minimize")]), "windows/disabling during minimize prevents PsSuspend");

var manual = new ProcessRig(new() { [40] = TargetState.Running, [70] = TargetState.Running, [90] = TargetState.Suspended });
var manualController = new ProcessController(manual, manual);
var targetRows = manualController.Observe("filter-alias");
Check(targetRows.Select(row => row.Name).SequenceEqual(["Fixture40.exe", "Fixture70.exe", "Fixture90.exe"]), "manual/uses actual executable names, not the filter");
var firstRow = targetRows[0].Instance!.Value;
var secondRow = targetRows[1].Instance!.Value;
var lookups = manual.CatalogLookups;
result = await manualController.RunOneAsync("filter-alias", "fixture", firstRow, ActionKind.Suspend, CancellationToken.None);
Check(result is { Matched: 1, Changed: 1 } && manual.Calls.SequenceEqual([(40, ActionKind.Suspend)]) && manual.CatalogLookups == lookups,
    "manual/single suspend uses the selected PID directly and never enumerates the name");
result = await manualController.RunOneAsync("filter-alias", "fixture", firstRow, ActionKind.Suspend, CancellationToken.None);
Check(result.Unchanged == 1 && manual.Calls.Count == 1, "manual/stale suspend click never adds a suspend layer");
result = await manualController.RunOneAsync("filter-alias", "fixture", firstRow, ActionKind.Resume, CancellationToken.None);
Check(result is { Matched: 1, Changed: 1 } && manual.Calls.Last() == (40, ActionKind.Resume), "manual/single resume affects only the selected PID");
manual.Generation = 1;
result = await manualController.RunOneAsync("filter-alias", "fixture", secondRow, ActionKind.Suspend, CancellationToken.None);
Check(result is { Changed: 0, Problems: 1 } && manual.Calls.Count == 2, "manual/reused PID cannot act on a different instance with the same name");
manual.States.Remove(70);
result = await manualController.RunOneAsync("filter-alias", "fixture", secondRow, ActionKind.Suspend, CancellationToken.None);
Check(result is { Changed: 0, Problems: 1 } && manual.Calls.Count == 2, "manual/exited PID cannot fall back to a name-wide command");
result = await manualController.RunAsync("filter-alias", "fixture", ActionKind.Resume, CancellationToken.None);
Check(result is { Changed: 1, Unchanged: 1 } && manual.Calls.Last() == (90, ActionKind.Resume), "manual/bulk resume invokes PsSuspend only on eligible PIDs");

var storageRoot = Path.Combine(Path.GetTempPath(), $"whscheduler-portable-{Guid.NewGuid():N}");
try
{
    var original = Path.Combine(storageRoot, "original");
    var moved = Path.Combine(storageRoot, "moved");
    Directory.CreateDirectory(original);
    var portable = new PortableStore(original);
    var configPath = Path.Combine(original, "settings.json");
    var logPath = Path.Combine(original, "execution.log");
    Check(!portable.LoadSettings().Enabled && portable.LoadHistory().Length == 0 && !Directory.EnumerateFiles(original).Any(),
        "portable/missing files start disabled and do not create data on read");
    var configured = new Settings { Enabled = true, Target = "TestProbe", OneShot = new(new(2026, 12, 27, 15, 10, 0), ActionKind.Suspend) };
    portable.SaveSettings(configured);
    var configBytes = File.ReadAllText(configPath);
    using var document = JsonDocument.Parse(configBytes);
    Check(!document.RootElement.TryGetProperty("Log", out _) && !File.Exists(logPath), "portable/settings file contains no execution history");
    ExecutionEntry[] history = [];
    for (var i = 0; i < 205; i++)
        history = ExecutionHistory.Add(history, new(Guid.NewGuid(), At(25, 10, 0).AddMinutes(i), "手动挂起", $"记录 {i}\nPID 123"));
    var pending = history[0] with { Pending = true };
    history = ExecutionHistory.Add(history, pending);
    portable.SaveHistory(history);
    var logBytes = File.ReadAllText(logPath);
    Check(File.ReadAllText(configPath) == configBytes && File.ReadAllLines(logPath).Length == 200 && portable.LoadHistory().SequenceEqual(history),
        "portable/independent log keeps 200 newest entries and round-trips multiline Unicode and pending state");
    var claimed = configured with { OneShot = configured.OneShot! with { State = OneShotState.Claimed }, LastFixedSlot = At(25, 8, 31).DateTime };
    portable.SaveSettings(claimed);
    Check(File.ReadAllText(logPath) == logBytes, "portable/settings update leaves log untouched");
    Directory.Move(original, moved);
    portable = new PortableStore(moved);
    Check(portable.LoadSettings() == claimed && portable.LoadHistory().SequenceEqual(history) &&
        portable.ResolvePsSuspendPath(claimed) == Path.Combine(moved, "bin", "pssuspend.exe"),
        "portable/moving the folder preserves settings and history and resolves the helper in the new location");
    var custom = Path.Combine(storageRoot, "custom.exe");
    portable.SaveSettings(claimed with { PsSuspendPath = custom });
    Check(portable.ResolvePsSuspendPath(portable.LoadSettings()) == custom, "portable/explicit helper path is preserved");

    configPath = Path.Combine(moved, "settings.json");
    logPath = Path.Combine(moved, "execution.log");
    File.WriteAllText(logPath, "not valid JSON");
    Check(Fails(() => portable.LoadHistory()) && portable.LoadSettings().LastFixedSlot == claimed.LastFixedSlot,
        "portable/corrupt log is rejected without touching the durable slot claim");
    File.Delete(logPath);
    Directory.CreateDirectory(logPath);
    var failConfig = File.ReadAllText(configPath);
    Check(Fails(() => portable.SaveHistory(history)) && File.ReadAllText(configPath) == failConfig && !File.Exists(logPath + ".tmp"),
        "portable/failed log write is reported, leaves settings intact and cleans staging file");
    Directory.Delete(logPath);
    portable.SaveHistory(history);
    File.Delete(configPath);
    Directory.CreateDirectory(configPath);
    Check(Fails(() => portable.SaveSettings(claimed)) && portable.LoadHistory().SequenceEqual(history) && !File.Exists(configPath + ".tmp"),
        "portable/failed config write is reported without altering the log");
}
finally { if (Directory.Exists(storageRoot)) Directory.Delete(storageRoot, recursive: true); }

var report = JsonSerializer.Serialize(new { result = "passed", count = passed.Count, scenarios = passed }, new JsonSerializerOptions { WriteIndented = true });
Console.WriteLine(report);
if (args.Length == 1) await File.WriteAllTextAsync(args[0], report + "\n");

static bool Fails(Action operation)
{
    try { operation(); return false; }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return true; }
}

sealed class ProcessRig(Dictionary<int, TargetState> states) : ITargetCatalog, IProcessCommand
{
    public Dictionary<int, TargetState> States => states;
    public List<(int, ActionKind)> Calls { get; } = [];
    public List<(int Pid, string Stage)> Events { get; } = [];
    public Func<int, CancellationToken, Task<string?>> PrepareWindows { get; set; } = (_, _) => Task.FromResult<string?>(null);
    public string? Unavailable { get; set; }
    public bool HonorCommand { get; set; } = true;
    public bool FailCommand { get; set; }
    public int CatalogLookups { get; private set; }
    public long Generation { get; set; }
    public IReadOnlyList<int> Find(string target)
    {
        CatalogLookups++;
        return [.. states.Keys.Order()];
    }
    public ITargetProcess Open(int pid, string target) => states.ContainsKey(pid)
        ? new Probe(this, pid) : throw new InvalidOperationException("Fixture process exited");
    public string? CheckAvailability(string path) => Unavailable;
    public Task<CommandResult> InvokeAsync(string path, int pid, ActionKind action)
    {
        Events.Add((pid, action.ToString()));
        Calls.Add((pid, action));
        if (FailCommand) return Task.FromResult(new CommandResult(false, "fixture failure"));
        if (HonorCommand) states[pid] = action == ActionKind.Suspend ? TargetState.Suspended : TargetState.Running;
        return Task.FromResult(new CommandResult(true, ""));
    }

    private sealed class Probe(ProcessRig owner, int pid) : ITargetProcess
    {
        public string ImageName => $"Fixture{pid}.exe";
        public long CreationTime => owner.Generation;
        public TargetState ReadState() => owner.States[pid];
        public Task<string?> MinimizeWindowsAsync(CancellationToken stop)
        {
            owner.Events.Add((pid, "minimize"));
            return owner.PrepareWindows(pid, stop);
        }
        public void Dispose() { }
    }
}
