using System.Diagnostics;
using System.Security;
using System.Text.Json;
using Microsoft.Win32;
using WHScheduler.Core;

namespace WHScheduler.Windows;

internal sealed class MainForm : Form
{
    private readonly PortableStore _store;
    private readonly ProcessController _processes = new(new WindowsTargetCatalog(), new PsSuspendCommand());
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 800 };
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _trayMenu = new();
    private readonly DashboardView _dashboard = new() { Dock = DockStyle.Fill };
    private CheckBox EnabledOption => _dashboard.EnabledOption;
    private CheckBox StartupOption => _dashboard.StartupOption;
    private string _processState = "正在读取";
    private string? _processMessage;
    private IReadOnlyList<TargetObservation> _observations = [];
    private Settings _settings = new();
    private ExecutionEntry[] _history = [];
    private string? _storageError;
    private string? _startupError;
    private bool _changing;
    private bool _exitRequested;
    private bool _observing;
    private bool _needsObservation = true;
    private bool _dispatchIsScheduled;
    private int _observationVersion;
    private CancellationTokenSource? _dispatch;
    private DateTimeOffset? _previous;
    private long _previousTick;
    private long _nextObservation;
    private int _resetClock;

    public MainForm(PortableStore store)
    {
        _store = store;
        try { _settings = _store.LoadSettings(); }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            _storageError = $"无法读取程序目录中的 settings.json。{ex.Message}";
        }
        try { _history = _store.LoadHistory(); }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            var error = $"无法读取程序目录中的 execution.log。{ex.Message}";
            _storageError = _storageError is null ? error : $"{_storageError}\n{error}";
        }
        RecoverInterrupted();

        Text = "WHScheduler";
        Font = new Font("Microsoft YaHei UI", 10F);
        AutoScaleMode = AutoScaleMode.None; // Dashboard measures its contents using the current monitor DPI.
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        ClientSize = DashboardView.WindowSize;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = SystemIcons.Application;
        Controls.Add(_dashboard);

        _trayMenu.Items.Add("打开面板", null, (_, _) => OpenPanel());
        _trayMenu.Items.Add("退出并停止调度", null, (_, _) => ExitTool());
        _tray = new NotifyIcon { Text = "WHScheduler", Icon = SystemIcons.Application, ContextMenuStrip = _trayMenu, Visible = true };
        _tray.DoubleClick += (_, _) => OpenPanel();

        _changing = true;
        try { StartupOption.Checked = LogonStartup.Matches(LogonStartup.Read()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { _startupError = $"无法读取登录自启设置：{ex.Message}"; }
        _changing = false;
        EnabledOption.CheckedChanged += (_, _) => ChangeEnabled();
        StartupOption.CheckedChanged += (_, _) => ChangeStartup();
        _dashboard.EditButton.Click += (_, _) => EditOneShot();
        _dashboard.CancelButton.Click += (_, _) => CancelOneShot();
        _dashboard.TargetButton.Click += (_, _) => EditTarget();
        _dashboard.ProcessActionRequested += (instance, action) => Dispatch(action, instance);
        SystemEvents.PowerModeChanged += PowerChanged;
        SystemEvents.TimeChanged += TimeChanged;
        _timer.Tick += (_, _) => Poll();
        RefreshPanel();
        MarkOnline();
        _timer.Start();
    }

    private bool IsEnabled => _settings.Enabled && _storageError is null && !_exitRequested;

    private void RecoverInterrupted()
    {
        var claimed = _settings.OneShot is { State: OneShotState.Claimed } ? _settings.OneShot : null;
        if (_storageError is not null || (claimed is null && !_history.Any(entry => entry.Pending))) return;
        const string interrupted = "上次执行中断，结果未知，不会重试。";
        var log = _history.Select(entry => entry.Pending ? entry with { Pending = false, Result = interrupted } : entry).ToArray();
        if (claimed is not null)
        {
            if (!_history.Any(entry => entry.Pending && entry.Action == $"一次性{Caption(claimed.Action)}"))
                log = ExecutionHistory.Add(log, new(Guid.NewGuid(), DateTimeOffset.Now, $"一次性{Caption(claimed.Action)}", interrupted));
            if (!Commit(_settings with { OneShot = claimed with { State = OneShotState.Failed } })) return;
        }
        CommitHistory(log);
    }

    private void MarkOnline()
    {
        _previous = DateTimeOffset.UtcNow;
        _previousTick = Stopwatch.GetTimestamp();
    }

    private void Poll()
    {
        if (_exitRequested) return;
        var now = DateTimeOffset.UtcNow;
        var stamp = Stopwatch.GetTimestamp();
        if (Interlocked.Exchange(ref _resetClock, 0) != 0)
        {
            TimeZoneInfo.ClearCachedData();
            _previous = null;
        }
        if (_previous is { } previous && Math.Abs((now - previous - Stopwatch.GetElapsedTime(_previousTick, stamp)).TotalSeconds) > 2)
            _previous = null;
        var decision = Schedule.Check(TimeZoneInfo.Local, _previous, now, IsEnabled && _dispatch is null,
            _settings.OneShot, _settings.LastFixedSlot);
        _previous = now;
        _previousTick = stamp;
        if (_storageError is null && decision.MissedOneShot && _settings.OneShot is { State: OneShotState.Pending } missed)
        {
            var entry = new ExecutionEntry(Guid.NewGuid(), now, $"一次性{Caption(missed.Action)}",
                "已错过：到点时程序未连续运行、调度关闭或仍在执行之前的动作；不会补执行。");
            if (Commit(_settings with { OneShot = missed with { State = OneShotState.Missed } }))
                CommitHistory(ExecutionHistory.Add(_history, entry));
        }
        if (decision.Due is { } slot && IsEnabled) Dispatch(slot.Action, slot: slot);
        if (!_observing && _dispatch is null && Environment.TickCount64 >= _nextObservation) Observe();
        RefreshPanel();
    }

    private async void Dispatch(ActionKind action, TargetInstance? instance = null, Slot? slot = null)
    {
        if (_dispatch is not null || _exitRequested || _storageError is not null || (slot is null && _needsObservation)) return;
        var caption = slot is { } scheduled ? $"{(scheduled.IsOneShot ? "一次性" : "固定")}{Caption(action)}"
            : instance is { } selected ? $"手动{Caption(action)} PID {selected.Pid}" : $"手动全部{Caption(action)}";
        var entry = new ExecutionEntry(Guid.NewGuid(), DateTimeOffset.Now, caption, "正在处理", Pending: true);
        var start = _settings;
        if (slot is { } due)
        {
            start = due.IsOneShot && start.OneShot is { } shot
                ? start with { OneShot = shot with { State = OneShotState.Claimed } }
                : start with { LastFixedSlot = due.LocalTime };
            if (!Commit(start)) return;
        }
        if (!CommitHistory(ExecutionHistory.Add(_history, entry))) return;
        var psSuspendPath = _store.ResolvePsSuspendPath(start);

        using var stop = new CancellationTokenSource();
        _dispatch = stop;
        _dispatchIsScheduled = slot is not null;
        _observationVersion++;
        _needsObservation = true;
        RefreshPanel();
        string outcome;
        var completed = false;
        try
        {
            var result = await Task.Run(() => instance is { } item
                ? _processes.RunOneAsync(start.Target, psSuspendPath, item, action, stop.Token)
                : _processes.RunAsync(start.Target, psSuspendPath, action, stop.Token));
            completed = result.Completed;
            outcome = string.Join(Environment.NewLine, result.Details.Prepend(result.Summary));
        }
        catch (Exception ex)
        {
            outcome = $"未能完成：{ex.Message}";
        }
        finally { _dispatch = null; }
        entry = entry with { Time = DateTimeOffset.Now, Pending = false, Result = outcome };
        if (slot is { IsOneShot: true } && _settings.OneShot is { State: OneShotState.Claimed } claimed)
            Commit(_settings with { OneShot = claimed with { State = completed ? OneShotState.Done : OneShotState.Failed } });
        CommitHistory(ExecutionHistory.Add(_history, entry));
        _nextObservation = 0;
        if (IsDisposed) return;
        RefreshPanel();
        if (_exitRequested) Close();
        else if (!_observing) Observe();
    }

    private async void Observe()
    {
        _observing = true;
        var target = _settings.Target;
        var version = _observationVersion;
        try
        {
            var states = await Task.Run(() => _processes.Observe(target));
            if (version != _observationVersion || IsDisposed) return;
            _needsObservation = false;
            var running = states.Count(process => process.State == TargetState.Running);
            var sleeping = states.Count(process => ProcessController.IsSuspended(process.State));
            var remaining = states.Count - running - sleeping;
            var status = states.Count == 0 ? "未找到相关进程"
                : running == states.Count ? $"正在运行 {running} 个相关进程"
                : sleeping == states.Count ? $"已挂起 {sleeping} 个相关进程"
                : $"运行 {running} 个，挂起 {sleeping} 个，无法确认 {remaining} 个";
            DisplayStatus(status, states);
        }
        catch (Exception ex)
        {
            if (!IsDisposed && version == _observationVersion)
            {
                _needsObservation = false;
                DisplayStatus("无法确认进程状态", detail: $"进程探测失败：{ex.Message}");
            }
        }
        finally
        {
            _observing = false;
            _nextObservation = version == _observationVersion ? Environment.TickCount64 + 2_500 : 0;
        }
    }

    private void DisplayStatus(string text, IReadOnlyList<TargetObservation>? observations = null, string? detail = null)
    {
        _processState = text;
        _observations = observations ?? [];
        _processMessage = detail;
        RefreshPanel();
    }

    private void RefreshPanel()
    {
        _changing = true;
        EnabledOption.Checked = IsEnabled;
        EnabledOption.Enabled = _storageError is null && !_exitRequested;
        _changing = false;
        var editable = _storageError is null && _dispatch is null && !_exitRequested;
        _dashboard.EditButton.Enabled = _dashboard.TargetButton.Enabled = editable;
        _dashboard.CancelButton.Enabled = editable && _settings.OneShot?.State == OneShotState.Pending;
        StartupOption.Enabled = _startupError is null && !_exitRequested;
        var zone = TimeZoneInfo.Local;
        var now = DateTimeOffset.UtcNow;
        var storageWarning = _storageError is null ? null : $"已停止本次会话的调度和手动操作。请检查程序目录后重启。{_storageError}";
        var warning = string.Join("\n", new[] { storageWarning, _startupError, _processMessage }.OfType<string>());
        _dashboard.Render(new DashboardState(_processState, _settings.Target, _observations, IsEnabled, editable && !_needsObservation,
            Schedule.Next(zone, now, ActionKind.Suspend, _settings.OneShot),
            Schedule.Next(zone, now, ActionKind.Resume, _settings.OneShot),
            _settings.OneShot, _history, warning));
    }

    private bool Commit(Settings next)
    {
        if (!TryPersist("settings.json", () => _store.SaveSettings(next))) return false;
        _settings = next;
        return true;
    }

    private bool CommitHistory(ExecutionEntry[] next)
    {
        if (!TryPersist("execution.log", () => _store.SaveHistory(next))) return false;
        _history = next;
        return true;
    }

    private bool TryPersist(string file, Action save)
    {
        if (_storageError is not null) return false;
        try { save(); return true; }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            _storageError = $"无法写入程序目录中的 {file}。{ex.Message}";
            _dispatch?.Cancel();
            if (Visible) RefreshPanel();
            return false;
        }
    }

    private static bool IsStorageFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or SecurityException;

    private void ChangeEnabled()
    {
        if (_changing) return;
        if (!EnabledOption.Checked && _dispatchIsScheduled) _dispatch?.Cancel();
        Commit(_settings with { Enabled = EnabledOption.Checked });
        MarkOnline();
        RefreshPanel();
    }

    private void ChangeStartup()
    {
        if (_changing) return;
        try { LogonStartup.Set(StartupOption.Checked); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            _changing = true;
            StartupOption.Checked = !StartupOption.Checked;
            _changing = false;
            MessageBox.Show(this, ex.Message, "登录自启设置失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void EditOneShot()
    {
        var selected = PanelDialogs.OneShot(this, _settings.OneShot);
        if (selected is null || _dispatch is not null || _exitRequested) return;
        if (Schedule.Validate(TimeZoneInfo.Local, selected, DateTimeOffset.UtcNow) is { } error)
        {
            MessageBox.Show(this, error, "不能保存一次性计划");
            return;
        }
        if (Commit(_settings with { OneShot = selected })) MarkOnline();
        RefreshPanel();
    }

    private void CancelOneShot()
    {
        if (_settings.OneShot is not { State: OneShotState.Pending } shot || _dispatch is not null) return;
        Commit(_settings with { OneShot = shot with { State = OneShotState.Canceled } });
        RefreshPanel();
    }

    private void EditTarget()
    {
        var updated = PanelDialogs.Target(this, _settings, _store);
        if (updated is null || _dispatch is not null || _exitRequested) return;
        if (Commit(_settings with { Target = updated.Value.Target, PsSuspendPath = updated.Value.Path }))
        {
            _observationVersion++;
            _needsObservation = true;
            DisplayStatus("正在读取");
            _nextObservation = 0;
        }
        RefreshPanel();
    }

    protected override void OnShown(EventArgs e)
    {
        ResizeForScreen();
        base.OnShown(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ResizeForScreen();
    }

    private void ResizeForScreen()
    {
        var preferred = DashboardView.WindowSize;
        var work = Screen.FromControl(this).WorkingArea;
        var frame = Size - ClientSize;
        var edge = LogicalToDeviceUnits(12);
        var scale = Math.Min(DeviceDpi / 96d, Math.Min(
            (work.Width - frame.Width - edge) / (double)preferred.Width,
            (work.Height - frame.Height - edge) / (double)preferred.Height));
        ClientSize = new(Math.Max(1, (int)Math.Floor(preferred.Width * scale)), Math.Max(1, (int)Math.Floor(preferred.Height * scale)));
        Location = new Point(Math.Clamp(Left, work.Left, Math.Max(work.Left, work.Right - Width)),
            Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - Height)));
    }

    private void OpenPanel()
    {
        if (_exitRequested) return;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ExitTool()
    {
        _exitRequested = true;
        _timer.Stop();
        if (_dispatch is null) Close();
        else
        {
            _dispatch.Cancel();
            Hide();
            _tray.Text = "WHScheduler · 正在停止";
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !_exitRequested)
        {
            e.Cancel = true;
            Hide();
        }
        else
        {
            _timer.Stop();
            _dispatch?.Cancel();
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        SystemEvents.PowerModeChanged -= PowerChanged;
        SystemEvents.TimeChanged -= TimeChanged;
        _tray.Visible = false;
        _tray.Dispose();
        _trayMenu.Dispose();
        _timer.Dispose();
        base.OnFormClosed(e);
    }

    private void PowerChanged(object sender, PowerModeChangedEventArgs args)
    {
        if (args.Mode is PowerModes.Resume or PowerModes.Suspend) Interlocked.Exchange(ref _resetClock, 1);
    }

    private void TimeChanged(object? sender, EventArgs args) => Interlocked.Exchange(ref _resetClock, 1);
    internal static string Caption(ActionKind action) => action == ActionKind.Suspend ? "挂起" : "恢复";
}
