using System.Globalization;
using WHScheduler.Core;

namespace WHScheduler.Windows;

internal sealed record DashboardState(string ProcessState, string Target, IReadOnlyList<TargetObservation> Processes, bool Enabled, bool ManualAvailable,
    Slot? Suspend, Slot? Resume, OneShot? Once, ExecutionEntry[] Log, string? Warning);

internal sealed class DashboardView : UserControl
{
    internal static readonly Size WindowSize = new(804, 646);
    private const int PageSize = 3;
    private const TextFormatFlags LineMeasure = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
    private static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");
    private static readonly Color Ink = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(22, 35, 52);
    private static readonly Color Muted = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(72, 88, 108);
    private static readonly Color Accent = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(21, 76, 133);
    private static readonly Color Paper = SystemInformation.HighContrast ? SystemColors.Window : Color.White;
    private readonly List<(Control Control, Rectangle Bounds, int TextSize, FontStyle Style)> _placements = [];
    private Dictionary<(int, FontStyle), Font> _fonts = [];
    private readonly (Label Pid, Label Image, Button Suspend, Button Resume)[] _processRows = new (Label, Label, Button, Button)[PageSize];
    private readonly Button _suspendAll = Button("process-all-suspend", "全部挂起");
    private readonly Button _resumeAll = Button("process-all-resume", "全部恢复");
    private readonly DataGridView _history = Grid("execution-grid", ScrollBars.Vertical);
    private readonly Label _state, _target, _pageLabel, _planHint, _suspendTime, _resumeTime, _suspendSource, _resumeSource, _once;
    private readonly Button _previous = Button("pid-previous", "‹", "上一页 PID");
    private readonly Button _next = Button("pid-next", "›", "下一页 PID");
    private IReadOnlyList<TargetObservation> _processes = [];
    private ExecutionEntry[]? _entries;
    private string? _warning;
    private string? _lastTarget;
    private int _page;
    private bool _ready;
    private bool _manualAvailable;
    private double _scale;

    internal event Action<TargetInstance?, ActionKind>? ProcessActionRequested;

    internal CheckBox EnabledOption { get; } = new() { Text = "启用计划", UseVisualStyleBackColor = true };
    internal CheckBox StartupOption { get; } = new() { Text = "登录后自启", UseVisualStyleBackColor = true };
    internal Button TargetButton { get; } = Button("target-settings", "进程设置…");
    internal Button EditButton { get; } = Button("one-shot-arrange", "安排一次性计划…");
    internal Button CancelButton { get; } = Button("one-shot-cancel", "取消一次性计划…");

    public DashboardView()
    {
        AutoScaleMode = AutoScaleMode.None;
        BackColor = SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(238, 243, 249);
        LabelAt(this, "dashboard-title", "进程调度", 20, 10, 200, 34, 25, bold: true);
        LabelAt(this, "dashboard-subtitle", "按 Windows 本地时间挂起或恢复目标进程", 20, 43, 375, 20, 13, color: Muted);
        Place(this, EnabledOption, 534, 25, 106, 28, 14, bold: true);
        Place(this, StartupOption, 650, 25, 136, 28, 14);

        var status = Card("process-card", 18, 76, 378, 194);
        LabelAt(status, "process-title", "当前状态", 14, 10, 69, 26, 16, bold: true);
        Place(status, _suspendAll, 87, 10, 77, 26, 13);
        Place(status, _resumeAll, 170, 10, 77, 26, 13);
        _suspendAll.Click += (_, _) => ProcessActionRequested?.Invoke(null, ActionKind.Suspend);
        _resumeAll.Click += (_, _) => ProcessActionRequested?.Invoke(null, ActionKind.Resume);
        Place(status, TargetButton, 0, 10, 364, 26, 13); // Right edge; width is measured from the caption.
        _state = LabelAt(status, "process-state", "正在读取", 14, 40, 350, 27, 18, bold: true, color: Accent);
        var list = new Panel { Name = "process-list" };
        Place(status, list, 14, 72, 350, 89);
        LabelAt(list, "process-pid-header", "PID", 4, 0, 66, 18, 13, bold: true);
        LabelAt(list, "process-name-header", "Name", 72, 0, 159, 18, 13, bold: true);
        LabelAt(list, "process-action-header", "操作", 236, 0, 114, 18, 13, bold: true);
        for (var i = 0; i < PageSize; i++)
        {
            var y = 18 + i * 23;
            var pid = LabelAt(list, $"process-pid-{i}", "", 4, y, 66, 22, 13);
            var image = LabelAt(list, $"process-name-{i}", "", 72, y, 159, 22, 13, ellipsis: true);
            var suspend = Button($"process-suspend-{i}", "挂起");
            var resume = Button($"process-resume-{i}", "恢复");
            Place(list, suspend, 236, y, 53, 22, 12);
            Place(list, resume, 295, y, 55, 22, 12);
            suspend.Click += (_, _) => RequestRow(suspend, ActionKind.Suspend);
            resume.Click += (_, _) => RequestRow(resume, ActionKind.Resume);
            _processRows[i] = (pid, image, suspend, resume);
        }
        _target = LabelAt(status, "target-value", "", 14, 165, 215, 24, 12, color: Muted, ellipsis: true);
        Place(status, _previous, 237, 164, 28, 24, 16);
        _pageLabel = LabelAt(status, "pid-page", "", 267, 164, 67, 24, 12, color: Muted);
        _pageLabel.TextAlign = ContentAlignment.MiddleCenter;
        Place(status, _next, 336, 164, 28, 24, 16);
        _previous.Click += (_, _) => { _page--; RenderProcesses(); };
        _next.Click += (_, _) => { _page++; RenderProcesses(); };

        var weekly = Card("weekly-card", 408, 76, 378, 194);
        LabelAt(weekly, "weekly-title", "固定周计划", 14, 10, 160, 26, 16, bold: true);
        LabelAt(weekly, "weekly-suspend-title", "挂起", 14, 46, 165, 24, 14, bold: true, color: Accent);
        LabelAt(weekly, "weekly-resume-title", "恢复", 193, 46, 169, 24, 14, bold: true, color: Accent);
        LabelAt(weekly, "weekly-suspend-a", "周二至周六  02:31", 14, 76, 165, 25, 15);
        LabelAt(weekly, "weekly-suspend-b", "周一至周五  15:31", 14, 107, 165, 25, 15);
        LabelAt(weekly, "weekly-resume-a", "周一至周五  08:31", 193, 76, 169, 25, 15);
        LabelAt(weekly, "weekly-resume-b", "周一至周五  20:31", 193, 107, 169, 25, 15);
        LabelAt(weekly, "weekly-zone", "以上均为 Windows 本地时间", 14, 163, 350, 24, 12, color: Muted);

        var plan = Card("next-card", 18, 282, 768, 146);
        LabelAt(plan, "next-title", "下一次计划", 14, 10, 132, 27, 16, bold: true);
        _planHint = LabelAt(plan, "plan-hint", "", 149, 10, 282, 27, 13, color: Muted);
        Place(plan, EditButton, 0, 10, 0, 27, 13);
        Place(plan, CancelButton, 0, 10, 754, 27, 13);
        LabelAt(plan, "suspend-title", "挂起", 14, 45, 220, 21, 14, bold: true, color: Accent);
        LabelAt(plan, "resume-title", "恢复", 258, 45, 220, 21, 14, bold: true, color: Accent);
        LabelAt(plan, "once-title", "一次性计划", 502, 45, 252, 21, 14, bold: true, color: Accent);
        _suspendTime = LabelAt(plan, "suspend-time", "", 14, 70, 234, 28, 18, bold: true);
        _resumeTime = LabelAt(plan, "resume-time", "", 258, 70, 234, 28, 18, bold: true);
        _suspendSource = LabelAt(plan, "suspend-source", "", 14, 103, 234, 27, 13, color: Muted);
        _resumeSource = LabelAt(plan, "resume-source", "", 258, 103, 234, 27, 13, color: Muted);
        _once = LabelAt(plan, "once-value", "未安排", 502, 70, 252, 28, 16, bold: true);
        _onceStatus = LabelAt(plan, "once-status", "", 502, 103, 252, 27, 13, color: Muted);

        var log = Card("log-card", 18, 440, 768, 188);
        LabelAt(log, "log-title", "执行记录", 14, 9, 110, 24, 16, bold: true);
        LabelAt(log, "log-retention", "最近 200 条 · 最新在上", 126, 9, 235, 24, 12, color: Muted);
        _history.Columns.Add(Column("time", "时间"));
        _history.Columns.Add(Column("action", "动作"));
        _history.Columns.Add(Column("result", "结果", fill: true));
        Place(log, _history, 14, 39, 740, 136, 13);

        _ready = true;
        Arrange();
        RenderProcesses();
    }

    private readonly Label _onceStatus;

    internal void Render(DashboardState state)
    {
        _state.Text = state.ProcessState;
        if (_manualAvailable != state.ManualAvailable || _lastTarget != state.Target || !_processes.SequenceEqual(state.Processes))
        {
            _manualAvailable = state.ManualAvailable;
            if (_lastTarget != state.Target) _page = 0;
            _lastTarget = state.Target;
            _target.Text = $"目标：{state.Target}";
            _target.AccessibleName = _target.Text;
            _processes = state.Processes;
            RenderProcesses();
        }
        _planHint.Text = state.Enabled ? "" : "计划已停用，时间仅供参考";
        SetNext(state.Suspend, _suspendTime, _suspendSource);
        SetNext(state.Resume, _resumeTime, _resumeSource);
        _once.Text = state.Once is { } once ? $"{LocalMinute(once.LocalTime)} · {MainForm.Caption(once.Action)}" : "未安排";
        _onceStatus.Text = state.Once?.State switch
        {
            OneShotState.Pending => "待执行",
            OneShotState.Claimed => "正在处理",
            OneShotState.Done => "已处理，不再触发",
            OneShotState.Failed => "未完成，不会重试",
            OneShotState.Missed => "已错过，不会补执行",
            OneShotState.Canceled => "已取消",
            _ => "可安排一个未来时间"
        };
        if (!ReferenceEquals(_entries, state.Log) || _warning != state.Warning)
        {
            _entries = state.Log;
            _warning = state.Warning;
            RenderHistory();
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Arrange();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Arrange();
    }

    protected override void Dispose(bool disposing)
    {
        _ready = false;
        base.Dispose(disposing);
        if (disposing)
        {
            foreach (var font in _fonts.Values) font.Dispose();
            _fonts.Clear();
        }
    }

    private void Arrange()
    {
        if (!_ready || Width < 1 || Height < 1) return;
        var scale = Math.Min(Width / (double)WindowSize.Width, Height / (double)WindowSize.Height);
        if (_scale == scale) return;
        _scale = scale;
        var old = _fonts;
        _fonts = [];
        SuspendLayout();
        try
        {
            foreach (var (control, b, textSize, style) in _placements)
            {
                if (textSize > 0)
                {
                    if (!_fonts.TryGetValue((textSize, style), out var font))
                        _fonts[(textSize, style)] = font = new Font("Microsoft YaHei UI", Px(textSize), style, GraphicsUnit.Pixel);
                    control.Font = font;
                }
                if (control == TargetButton || control == EditButton || control == CancelButton) continue;
                control.SetBounds(Px(b.X), Px(b.Y), Px(b.Width), Px(b.Height));
            }
            RightButton(TargetButton, Px(364), 10, 26);
            RightButton(CancelButton, Px(754), 10, 27);
            RightButton(EditButton, CancelButton.Left - Px(8), 10, 27);
            ConfigureGrid(_history, Px(24), Px(24));
            _history.Columns[0].Width = Px(156);
            _history.Columns[1].Width = Px(100);
            RenderHistory();
        }
        finally
        {
            ResumeLayout(false);
            foreach (var font in old.Values) font.Dispose();
        }
    }

    private void RenderProcesses()
    {
        var pages = (_processes.Count + PageSize - 1) / PageSize;
        _page = Math.Clamp(_page, 0, Math.Max(0, pages - 1));
        for (var i = 0; i < _processRows.Length; i++)
        {
            var (pid, image, suspend, resume) = _processRows[i];
            var index = _page * PageSize + i;
            var process = index < _processes.Count ? _processes[index] : (TargetObservation?)null;
            pid.Text = process?.Pid.ToString(CultureInfo.InvariantCulture) ?? "";
            image.Text = process?.Name ?? "";
            suspend.Visible = resume.Visible = process is not null;
            PrepareButton(suspend, process, ActionKind.Suspend);
            PrepareButton(resume, process, ActionKind.Resume);
        }
        _suspendAll.Enabled = _manualAvailable && _processes.Any(process => ProcessController.CanInvoke(process.State, ActionKind.Suspend));
        _resumeAll.Enabled = _manualAvailable && _processes.Any(process => ProcessController.CanInvoke(process.State, ActionKind.Resume));
        _pageLabel.Text = pages == 0 ? "0 / 0" : $"{_page + 1} / {pages}";
        _previous.Enabled = _page > 0;
        _next.Enabled = _page + 1 < pages;
    }

    private void PrepareButton(Button button, TargetObservation? process, ActionKind action)
    {
        button.Enabled = _manualAvailable && process is { Instance: not null } observed && ProcessController.CanInvoke(observed.State, action);
        button.Tag = process?.Instance;
        button.AccessibleName = process is { } row ? $"{button.Text} {row.Name}，PID {row.Pid}" : button.Text;
    }

    private void RequestRow(Button button, ActionKind action)
    {
        if (button.Enabled && button.Tag is TargetInstance instance) ProcessActionRequested?.Invoke(instance, action);
    }

    private void RenderHistory()
    {
        if (_scale <= 0) return;
        var scroll = _history.FirstDisplayedScrollingRowIndex;
        var topMarker = scroll > 0 ? _history.Rows[scroll].Tag : null;
        var newTop = -1;
        _history.SuspendLayout();
        try
        {
            _history.Rows.Clear();
            if (!string.IsNullOrWhiteSpace(_warning)) AddResult("", "提醒", _warning, Guid.Empty);
            foreach (var entry in _entries ?? [])
                AddResult(entry.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), entry.Action, entry.Result, entry.Id);
            if (_history.Rows.Count == 0) _history.Rows.Add("—", "—", "暂无执行记录");
            _history.ClearSelection();
            if (_history.IsHandleCreated && _history.Visible && newTop >= 0) _history.FirstDisplayedScrollingRowIndex = newTop;
        }
        finally { _history.ResumeLayout(false); }

        void AddResult(string time, string action, string result, Guid id)
        {
            var available = _history.Width - _history.Columns[0].Width - _history.Columns[1].Width - SystemInformation.VerticalScrollBarWidth - Px(22);
            var part = 0;
            foreach (var line in Wrap(result, _history.Font, Math.Max(Px(25), available)))
            {
                var index = _history.Rows.Add(part == 0 ? time : "", part == 0 ? action : "", line);
                var marker = (id, part++);
                _history.Rows[index].Tag = marker;
                if (Equals(topMarker, marker)) newTop = index;
            }
        }
    }

    private static IEnumerable<string> Wrap(string value, Font font, int width)
    {
        foreach (var line in value.ReplaceLineEndings("\n").Split('\n'))
        {
            if (Fits(line)) { yield return line; continue; }
            var elements = StringInfo.ParseCombiningCharacters(line);
            for (var start = 0; start < elements.Length;)
            {
                var low = start + 1;
                var high = elements.Length;
                while (low < high)
                {
                    var mid = (low + high + 1) / 2;
                    if (Fits(Part(start, mid))) low = mid;
                    else high = mid - 1;
                }
                var end = low;
                if (end < elements.Length)
                {
                    for (var i = end - 1; i > start + (end - start) / 2; i--)
                    {
                        if (!char.IsWhiteSpace(line[elements[i]])) continue;
                        end = i + 1;
                        break;
                    }
                }
                yield return Part(start, end);
                start = end;
            }
            string Part(int from, int to) => line[elements[from]..(to == elements.Length ? line.Length : elements[to])];
        }
        bool Fits(string text) => TextRenderer.MeasureText(text, font, Size.Empty, LineMeasure).Width <= width;
    }

    private void RightButton(Button button, int right, int y, int height)
    {
        var width = TextRenderer.MeasureText(button.Text, button.Font, Size.Empty, LineMeasure).Width + Px(18);
        button.SetBounds(right - width, Px(y), width, Px(height));
    }

    private static void ConfigureGrid(DataGridView grid, int headerHeight, int rowHeight)
    {
        grid.ColumnHeadersHeight = Math.Max(4, headerHeight);
        grid.RowTemplate.Height = Math.Max(3, rowHeight);
        foreach (DataGridViewRow row in grid.Rows) row.Height = grid.RowTemplate.Height;
    }

    private static string LocalMinute(DateTime localTime) => localTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static void SetNext(Slot? slot, Label time, Label source)
    {
        time.Text = slot is { } s ? LocalMinute(s.LocalTime) : "暂无计划";
        source.Text = slot is { } next ? $"{next.LocalTime.ToString("ddd", Chinese)} · {(next.IsOneShot ? "一次性计划" : "固定周计划")}" : "";
    }

    private int Px(int value) => value == 0 ? 0 : Math.Max(1, (int)Math.Round(_scale * value));

    private Panel Card(string name, int x, int y, int width, int height)
    {
        var card = new Panel { Name = name, BackColor = Paper };
        Place(this, card, x, y, width, height);
        return card;
    }

    private void Place(Control parent, Control control, int x, int y, int width, int height, int textSize = 0, bool bold = false)
    {
        _placements.Add((control, new(x, y, width, height), textSize, bold ? FontStyle.Bold : FontStyle.Regular));
        parent.Controls.Add(control);
    }

    private Label LabelAt(Control parent, string name, string text, int x, int y, int width, int height, int size,
        bool bold = false, Color? color = null, bool ellipsis = false)
    {
        var label = new Label { Name = name, Text = text, ForeColor = color ?? Ink, UseMnemonic = false,
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = ellipsis };
        Place(parent, label, x, y, width, height, size, bold);
        return label;
    }

    private static Button Button(string name, string caption, string? accessibleName = null) =>
        new() { Name = name, Text = caption, AccessibleName = accessibleName ?? caption, UseVisualStyleBackColor = true };

    private static DataGridView Grid(string name, ScrollBars scrollBars) => new()
    {
        Name = name, ReadOnly = true, RowHeadersVisible = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false, AllowUserToResizeColumns = false, MultiSelect = false, ScrollBars = scrollBars,
        BackgroundColor = Paper, BorderStyle = BorderStyle.None, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        DefaultCellStyle = new DataGridViewCellStyle { BackColor = Paper, ForeColor = Ink, WrapMode = DataGridViewTriState.False },
        SelectionMode = DataGridViewSelectionMode.FullRowSelect
    };

    private static DataGridViewTextBoxColumn Column(string name, string title, bool fill = false) => new()
    {
        Name = name, HeaderText = title, SortMode = DataGridViewColumnSortMode.NotSortable,
        AutoSizeMode = fill ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None
    };
}
