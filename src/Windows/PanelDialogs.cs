using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using WHScheduler.Core;

namespace WHScheduler.Windows;

internal static class PanelDialogs
{
    public static OneShot? OneShot(Form owner, OneShot? prior)
    {
        using var form = Dialog(owner, "安排一次性计划", 380);
        var now = DateTime.Now;
        var initial = prior is { State: OneShotState.Pending } && prior.LocalTime > now ? prior.LocalTime : now.AddMinutes(5);
        var date = new TextBox
        {
            Name = "one-shot-date", AccessibleName = "日期", BorderStyle = BorderStyle.None,
            Text = initial.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(4, 0, 4, 0)
        };
        var datePicker = new Button
        {
            Name = "one-shot-calendar", AccessibleName = "打开日期日历", Text = "▾", Dock = DockStyle.Fill,
            FlatStyle = FlatStyle.Flat, Margin = Padding.Empty
        };
        datePicker.FlatAppearance.BorderSize = 0;
        var dateField = new TableLayoutPanel
        {
            ColumnCount = 2, RowCount = 1, Width = 145, Height = date.PreferredHeight + 8,
            BorderStyle = BorderStyle.FixedSingle, BackColor = SystemColors.Window, Anchor = AnchorStyles.Left
        };
        dateField.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        dateField.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 24));
        dateField.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        dateField.Controls.Add(date, 0, 0);
        dateField.Controls.Add(datePicker, 1, 0);

        using var formatTip = new ToolTip { IsBalloon = true, ToolTipIcon = ToolTipIcon.Warning };
        Control? indicatedField = null;
        using var datePopup = new ToolStripDropDown { Padding = Padding.Empty };
        var calendar = new MonthCalendar { MaxSelectionCount = 1 };
        datePopup.Items.Add(new ToolStripControlHost(calendar) { Margin = Padding.Empty, Padding = Padding.Empty });
        datePicker.Click += (_, _) => ShowCalendar();
        date.KeyDown += (_, key) =>
        {
            if (key.KeyCode != Keys.F4 && !(key.Alt && key.KeyCode == Keys.Down)) return;
            key.SuppressKeyPress = true;
            ShowCalendar();
        };
        calendar.DateSelected += (_, args) =>
        {
            date.Text = args.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            datePopup.Close();
            date.Focus();
        };
        var time = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDown, MaxDropDownItems = 12, Width = 88,
            AccessibleName = "时间（24 小时制）", Anchor = AnchorStyles.Left
        };
        time.Items.AddRange(Enumerable.Range(0, 24 * 60)
            .Select(minute => TimeOnly.MinValue.AddMinutes(minute).ToString("HH:mm", CultureInfo.InvariantCulture)).ToArray());
        time.Text = initial.ToString("HH:mm", CultureInfo.InvariantCulture);
        var action = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 92, AccessibleName = "动作", Anchor = AnchorStyles.Left };
        action.Items.AddRange(["挂起", "恢复"]);
        action.SelectedIndex = prior?.Action == ActionKind.Resume ? 1 : 0;

        dateField.Leave += (_, _) =>
        {
            if (!datePopup.Visible && !OneShotInput.TryDate(date.Text, out _)) ShowFormatError(dateField, OneShotInput.DateError);
        };
        time.Leave += (_, _) =>
        {
            if (!time.DroppedDown && !OneShotInput.TryTime(time.Text, out _)) ShowFormatError(time, OneShotInput.TimeError);
        };
        date.TextChanged += (_, _) => HideFormatError(dateField);
        time.TextChanged += (_, _) => HideFormatError(time);
        time.DropDown += (_, _) => HideFormatError(time);

        var save = new Button { Text = "保存", AutoSize = true };
        OneShot? selected = null;
        save.Click += (_, _) =>
        {
            if (!OneShotInput.TryParse(date.Text, time.Text, out var minute, out var inputError))
            {
                var dateValid = OneShotInput.TryDate(date.Text, out _);
                if (dateValid) time.Focus();
                else date.Focus();
                ShowFormatError(dateValid ? time : dateField, inputError);
                return;
            }
            if (indicatedField is { } field) HideFormatError(field);
            date.Text = minute.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            time.Text = minute.ToString("HH:mm", CultureInfo.InvariantCulture);
            var candidate = new OneShot(minute, action.SelectedIndex == 0 ? ActionKind.Suspend : ActionKind.Resume);
            if (Schedule.Validate(TimeZoneInfo.Local, candidate, DateTimeOffset.UtcNow) is { } error)
            {
                MessageBox.Show(form, error, "不能保存一次性计划");
                return;
            }
            selected = candidate;
            form.DialogResult = DialogResult.OK;
        };
        var layout = Layout(form);
        layout.Controls.Add(new Label { Text = "本地时间（精确到分钟），只执行一次：", AutoSize = true });
        var fields = new TableLayoutPanel
        {
            ColumnCount = 4, RowCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        fields.Controls.Add(FieldTitle("日期"), 0, 0);
        fields.Controls.Add(dateField, 1, 0);
        fields.Controls.Add(FieldTitle("时间"), 2, 0);
        fields.Controls.Add(time, 3, 0);
        fields.Controls.Add(FieldTitle("动作"), 0, 1);
        fields.Controls.Add(action, 1, 1);
        layout.Controls.Add(fields);
        AddActions(form, layout, save);
        return form.ShowDialog(owner) == DialogResult.OK ? selected : null;

        void ShowCalendar()
        {
            HideFormatError(dateField);
            var pick = OneShotInput.TryDate(date.Text, out var day) ? day.ToDateTime(TimeOnly.MinValue) : DateTime.Today;
            calendar.SetDate(pick >= calendar.MinDate && pick <= calendar.MaxDate ? pick : DateTime.Today);
            datePopup.Show(dateField, new Point(0, dateField.Height));
        }

        void ShowFormatError(Control field, string error)
        {
            if (!form.Visible) return;
            formatTip.Hide(form);
            indicatedField = field;
            var anchor = form.PointToClient(field.PointToScreen(new Point(field.Width / 2, field.Height)));
            formatTip.Show(error, form, anchor, 5000);
        }

        void HideFormatError(Control field)
        {
            if (indicatedField != field) return;
            formatTip.Hide(form);
            indicatedField = null;
        }
    }

    internal static OpenFileDialog CreatePsSuspendPicker(PortableStore store, Settings settings)
    {
        var bundledFolder = Path.Combine(store.DirectoryPath, "bin");
        var selectedFolder = Path.GetDirectoryName(store.ResolvePsSuspendPath(settings));
        return new OpenFileDialog
        {
            Filter = "PsSuspend (*.exe)|*.exe",
            Title = "选择微软 Sysinternals PsSuspend",
            InitialDirectory = selectedFolder is not null && Directory.Exists(selectedFolder) ? selectedFolder
                : Directory.Exists(bundledFolder) ? bundledFolder : store.DirectoryPath,
            RestoreDirectory = true
        };
    }

    public static (string Target, string? Path)? Target(Form owner, Settings settings, PortableStore store)
    {
        const string downloadUrl = "https://learn.microsoft.com/sysinternals/downloads/pssuspend";
        const string downloadHelp = "未检测到PsSuspend.exe程序（进程挂起/恢复的执行程序），去微软官方下载。";
        using var form = Dialog(owner, "进程设置", 410);
        using var downloadTip = new ToolTip();
        var target = new TextBox { Width = 365, Text = settings.Target };
        var path = new TextBox
        {
            Name = "pssuspend-path", Width = 288, Text = settings.PsSuspendPath ?? "", PlaceholderText = @"默认：bin\pssuspend.exe"
        };
        var browse = new Button { Name = "pssuspend-browse", Text = "浏览…", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var file = CreatePsSuspendPicker(store, settings);
            if (file.ShowDialog(form) == DialogResult.OK) path.Text = file.FileName;
        };
        var download = new Button
        {
            Name = "pssuspend-download", Text = "微软官方下载", AutoSize = true,
            Anchor = AnchorStyles.Right, AccessibleDescription = downloadHelp
        };
        downloadTip.SetToolTip(download, downloadHelp);
        download.Click += (_, _) =>
        {
            try { using var browser = Process.Start(new ProcessStartInfo(downloadUrl) { UseShellExecute = true }); }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException)
            {
                MessageBox.Show(form, $"无法打开浏览器，请手动访问：\n{downloadUrl}", "无法打开下载页面");
            }
        };
        path.TextChanged += (_, _) => UpdateDownloadVisibility();
        form.Activated += (_, _) => UpdateDownloadVisibility();
        UpdateDownloadVisibility();

        var save = new Button { Name = "target-save", Text = "保存", AutoSize = true, Anchor = AnchorStyles.Left };
        var cancel = new Button
        {
            Name = "target-cancel", Text = "取消", AutoSize = true, Anchor = AnchorStyles.Left, DialogResult = DialogResult.Cancel
        };
        (string, string?)? selected = null;
        save.Click += (_, _) =>
        {
            var name = target.Text.Trim();
            var executable = path.Text.Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            if (!PortableStore.IsTargetName(name) || (executable.Length > 0 && !IsAbsoluteExecutablePath(executable)))
            {
                MessageBox.Show(form, @"请输入有效的进程名；PsSuspend 请留空使用默认路径 bin\pssuspend.exe，或输入可执行文件的绝对路径。", "不能保存进程设置");
                return;
            }
            selected = (name, executable.Length == 0 ? null : executable);
            form.DialogResult = DialogResult.OK;
        };
        form.AcceptButton = save;
        form.CancelButton = cancel;
        var layout = Layout(form);
        layout.Controls.Add(new Label { Text = "目标进程名（不含路径）：", AutoSize = true });
        layout.Controls.Add(target);
        layout.Controls.Add(new Label { Text = "PsSuspend 可执行文件：", AutoSize = true });
        layout.Controls.Add(Row(path, browse));
        var actions = new TableLayoutPanel
        {
            ColumnCount = 3, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Left | AnchorStyles.Right
        };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.Controls.Add(save, 0, 0);
        actions.Controls.Add(cancel, 1, 0);
        actions.Controls.Add(download, 2, 0);
        layout.Controls.Add(actions);
        return form.ShowDialog(owner) == DialogResult.OK ? selected : null;

        void UpdateDownloadVisibility()
        {
            var executable = path.Text.Trim();
            download.Visible = executable.Length == 0
                ? !File.Exists(store.ResolvePsSuspendPath(settings with { PsSuspendPath = null }))
                : !IsAbsoluteExecutablePath(executable) || !File.Exists(executable);
        }

        static bool IsAbsoluteExecutablePath(string executable) =>
            Path.IsPathFullyQualified(executable) && executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static Label FieldTitle(string text) => new()
    {
        Name = $"one-shot-label-{text}", Text = text, AutoSize = true, Anchor = AnchorStyles.Left
    };

    private static Form Dialog(Form owner, string title, int width) => new()
    {
        Text = title, Font = owner.Font, AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
        FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
        StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        ClientSize = new Size(width, 100)
    };

    private static FlowLayoutPanel Layout(Form form)
    {
        var layout = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(10)
        };
        form.Controls.Add(layout);
        return layout;
    }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row.Controls.AddRange(controls);
        return row;
    }

    private static void AddActions(Form form, FlowLayoutPanel layout, Button save)
    {
        var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
        form.AcceptButton = save;
        form.CancelButton = cancel;
        layout.Controls.Add(Row(save, cancel));
    }
}
