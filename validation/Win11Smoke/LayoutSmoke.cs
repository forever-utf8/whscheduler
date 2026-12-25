using System.Drawing.Imaging;
using System.Text.Json;
using WHScheduler.Core;
using WHScheduler.Windows;

internal static class LayoutSmoke
{
    public static int Run(string output)
    {
        Directory.CreateDirectory(output);
        var checks = new List<string>();
        Exception? failure = null;
        var ui = new Thread(() =>
        {
            try { Exercise(Path.GetFullPath(output), checks); }
            catch (Exception error) { failure = error; }
        });
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        ui.Join();
        var report = JsonSerializer.Serialize(new { result = failure is null ? "passed" : "failed", checks, error = failure?.ToString() },
            new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(output, "layout-smoke.json"), report + "\n");
        Console.WriteLine(report);
        return failure is null ? 0 : 1;
    }

    private static void Exercise(string output, List<string> checks)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        using var view = new DashboardView { Dock = DockStyle.Fill };
        using var window = new Form { Text = "WHScheduler · 仪表板预览（模拟数据）", FormBorderStyle = FormBorderStyle.FixedSingle,
            MaximizeBox = false, StartPosition = FormStartPosition.CenterScreen };
        window.Controls.Add(view);
        var at = new DateTime(2026, 12, 28, 15, 31, 0);
        var targets = Enumerable.Range(5001, 8).Select(pid => new TargetObservation(pid, "AcceptanceProbe.exe",
            pid == 5002 ? TargetState.Suspended : TargetState.Running, pid * 10L)).ToArray();
        ExecutionEntry[] logs = [];
        for (var i = 0; i < 205; i++)
            logs = ExecutionHistory.Add(logs, new(Guid.NewGuid(), new DateTimeOffset(at.AddMinutes(i)), "固定恢复", $"样例 #{i}：已执行 2 个。"));
        Check(logs is { Length: 200 } && logs[0].Result.Contains("#204", StringComparison.Ordinal) &&
            logs[^1].Result.Contains("#5", StringComparison.Ordinal), "历史记录倒序保留最近 200 条");
        var scratch = Path.Combine(Path.GetTempPath(), $"whscheduler-smoke-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(scratch);
            var store = new PortableStore(scratch);
            var settings = new Settings { Target = "AcceptanceProbe" };
            Check(new PortableStore().ResolvePsSuspendPath(settings) == Path.Combine(AppContext.BaseDirectory, "bin", "pssuspend.exe"),
                "默认 PsSuspend 路径相对于程序目录");
            var bundled = Directory.CreateDirectory(Path.Combine(scratch, "bin")).FullName;
            var custom = Directory.CreateDirectory(Path.Combine(scratch, "custom")).FullName;
            var overrideSettings = settings with { PsSuspendPath = Path.Combine(custom, "pssuspend.exe") };
            using (var picker = PanelDialogs.CreatePsSuspendPicker(store, settings))
                Check(picker.InitialDirectory == bundled && picker.FileName.Length == 0, "默认浏览打开程序的 bin，不预选自定义文件");
            using (var picker = PanelDialogs.CreatePsSuspendPicker(store, overrideSettings))
                Check(picker.InitialDirectory == custom, "浏览打开当前自定义 PsSuspend 所在的目录");
            Directory.Delete(custom);
            using (var picker = PanelDialogs.CreatePsSuspendPicker(store, overrideSettings))
                Check(picker.InitialDirectory == bundled, "自定义目录不存在时浏览回到程序的 bin");
            Directory.Delete(bundled);
            using (var picker = PanelDialogs.CreatePsSuspendPicker(store, settings))
                Check(picker.InitialDirectory == scratch, "没有 bin 时浏览回到程序目录");
            store.SaveSettings(settings);
            store.SaveHistory(logs);
            var reopened = new PortableStore(scratch);
            Check(File.Exists(Path.Combine(scratch, "settings.json")) && File.Exists(Path.Combine(scratch, "execution.log")) &&
                reopened.LoadSettings() == settings && reopened.LoadHistory().SequenceEqual(logs), "配置与执行记录各从独立文件重新加载");
        }
        finally { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }

        var dashboard = new DashboardState("运行 7 个，挂起 1 个", "AcceptanceProbe", targets, false, true,
            new Slot(at, new DateTimeOffset(at), ActionKind.Suspend), new Slot(at.AddHours(5), new DateTimeOffset(at.AddHours(5)), ActionKind.Resume),
            new OneShot(at.AddDays(1).AddMinutes(29), ActionKind.Resume), logs, null);
        view.Render(dashboard);
        window.ClientSize = new Size(view.LogicalToDeviceUnits(DashboardView.WindowSize.Width), view.LogicalToDeviceUnits(DashboardView.WindowSize.Height));
        window.Show();
        Application.DoEvents();

        var status = Find("process-card");
        var weekly = Find("weekly-card");
        var plan = Find("next-card");
        var history = Find("log-card");
        var processRows = Find("process-list");
        var executionGrid = (DataGridView)Find("execution-grid");
        Check(status.Top == weekly.Top && status.Height == weekly.Height, "状态与固定周计划等高对齐");
        Check(plan.Left == history.Left && plan.Width == history.Width && plan.Width > status.Width, "计划与日志均横跨两列且等宽");
        Check(plan.Bottom <= history.Top, "执行记录在计划下方");
        Check(Find("target-settings").Top < Find("process-state").Top && Find("target-settings").Left > Find("process-title").Left,
            "进程设置在状态栏右上角");
        Check(Find("one-shot-arrange").Top == Find("one-shot-cancel").Top && Find("one-shot-arrange").Left > Find("next-title").Left,
            "一次性计划按钮在标题右侧");
        Check(Find("once-value").Text.Contains("2026-12-29", StringComparison.Ordinal), "一次性日期可在计划栏读到");
        Check(!((Panel)processRows).AutoScroll && executionGrid.ScrollBars == ScrollBars.Vertical && !view.AutoScroll,
            "只有执行记录有滚动条");
        Check(Find("process-pid-0").Text == "5001" && Find("process-name-0").Text == "AcceptanceProbe.exe", "状态栏显示 PID 与真实 EXE 名称");
        var suspendAll = (Button)Find("process-all-suspend");
        var resumeAll = (Button)Find("process-all-resume");
        Check(suspendAll.Left >= Find("process-title").Right && suspendAll.Right <= resumeAll.Left &&
            resumeAll.Right <= Find("target-settings").Left, "标题、批量按钮和设置按钮互不遮挡");
        Check(suspendAll.Enabled && resumeAll.Enabled && Find("process-suspend-0").Enabled && !Find("process-resume-0").Enabled &&
            !Find("process-suspend-1").Enabled && Find("process-resume-1").Enabled, "计划关闭时仍可手动操作，单行按钮状态互斥");
        var requests = new List<(TargetInstance? Instance, ActionKind Action)>();
        view.ProcessActionRequested += (instance, action) => requests.Add((instance, action));
        ((Button)Find("process-suspend-0")).PerformClick();
        resumeAll.PerformClick();
        ((Button)Find("pid-next")).PerformClick();
        Check(Find("process-pid-0").Text == "5004", "栏内分页可看到后续 PID");
        ((Button)Find("process-suspend-0")).PerformClick();
        Check(requests.SequenceEqual([(targets[0].Instance, ActionKind.Suspend), (null, ActionKind.Resume), (targets[3].Instance, ActionKind.Suspend)]),
            "批量按钮和翻页后的单行按钮发出正确请求");
        ((Button)Find("pid-previous")).PerformClick();
        view.Render(dashboard with { Processes = [.. targets.Select(process => process with { State = TargetState.Suspended })] });
        Check(!suspendAll.Enabled && resumeAll.Enabled, "全部挂起时仅允许全部恢复");
        view.Render(dashboard with { Processes = [.. targets.Select(process => process with { State = TargetState.Running })] });
        Check(suspendAll.Enabled && !resumeAll.Enabled, "全部运行时仅允许全部挂起");
        view.Render(dashboard with { Processes = [targets[0] with { State = TargetState.Mixed }, targets[1] with { State = TargetState.NestedSuspended }] });
        Check(!suspendAll.Enabled && !resumeAll.Enabled && !Find("process-suspend-0").Enabled && !Find("process-resume-1").Enabled,
            "混合线程和多层挂起不会开放不安全的按钮");
        view.Render(dashboard with { ManualAvailable = false });
        Check(!suspendAll.Enabled && !resumeAll.Enabled && !Find("process-suspend-0").Enabled && !Find("process-resume-1").Enabled,
            "忙碌时所有手动按钮置灰");
        view.Render(dashboard);
        Check(executionGrid.Rows.Count >= 200 && executionGrid.Columns.Count == 3 &&
            executionGrid.Rows[0].Cells[2].Value is string top && top.Contains("#204", StringComparison.Ordinal), "日志栏按时间/动作/结果呈现最新记录");
        var fixedBounds = new[] { status, weekly, plan, history }.Select(card => card.Bounds).ToArray();
        executionGrid.FirstDisplayedScrollingRowIndex = 100;
        Check(executionGrid.FirstDisplayedScrollingRowIndex == 100 && new[] { status, weekly, plan, history }.Select(card => card.Bounds).SequenceEqual(fixedBounds),
            "执行记录可滚到较早的条目，各栏高度不变");
        executionGrid.FirstDisplayedScrollingRowIndex = 0;
        using var bitmap = new Bitmap(window.ClientSize.Width, window.ClientSize.Height);
        view.DrawToBitmap(bitmap, view.ClientRectangle);
        bitmap.Save(Path.Combine(output, "dashboard.png"), ImageFormat.Png);
        Exception? dialogFailure = null;
        using var inspect = new System.Windows.Forms.Timer { Interval = 50 };
        inspect.Tick += (_, _) =>
        {
            var dialog = Application.OpenForms.Cast<Form>().SingleOrDefault(form => form.Owner == window && form.Visible);
            if (dialog is null) return;
            inspect.Stop();
            try
            {
                foreach (var title in new[] { "日期", "时间", "动作" })
                {
                    var label = dialog.Controls.Find($"one-shot-label-{title}", true).Single();
                    var preferred = label.GetPreferredSize(Size.Empty);
                    Check(label.Text == title && label.Width >= preferred.Width && label.Height >= preferred.Height,
                        $"一次性计划弹窗完整显示「{title}」");
                }
                var date = dialog.Controls.Find("one-shot-date", true).Single();
                var arrow = dialog.Controls.Find("one-shot-calendar", true).Single();
                Check(date is TextBox { BorderStyle: BorderStyle.None } && date.Parent == arrow.Parent &&
                    date.Parent is TableLayoutPanel { BorderStyle: BorderStyle.FixedSingle } && date.Right <= arrow.Left,
                    "手输日期与日历箭头共享同一边框");
                using var shot = new Bitmap(dialog.Width, dialog.Height);
                dialog.DrawToBitmap(shot, new Rectangle(Point.Empty, dialog.Size));
                shot.Save(Path.Combine(output, "one-shot-dialog.png"), ImageFormat.Png);
            }
            catch (Exception error) { dialogFailure = error; }
            finally { dialog.DialogResult = DialogResult.Cancel; }
        };
        inspect.Start();
        PanelDialogs.OneShot(window, prior: null);
        Check(!inspect.Enabled, "已检查一次性计划弹窗");
        if (dialogFailure is not null) throw new InvalidOperationException("一次性计划弹窗验收失败", dialogFailure);
        CheckTargetSettings(window, output, Check);
        return;

        Control Find(string name) => view.Controls.Find(name, true).Single();
        void Check(bool ok, string caption)
        {
            if (!ok) throw new InvalidOperationException(caption);
            checks.Add(caption);
        }
    }

    private static void CheckTargetSettings(Form owner, string output, Action<bool, string> check)
    {
        var scratch = Directory.CreateTempSubdirectory("whscheduler-target-").FullName;
        try
        {
            var store = new PortableStore(scratch);
            var settings = new Settings { Target = "AcceptanceProbe" };
            var bundled = store.ResolvePsSuspendPath(settings);
            Directory.CreateDirectory(Path.GetDirectoryName(bundled)!);
            var custom = Path.Combine(scratch, "custom-tool.exe");
            Exception? failure = null;
            using var inspect = new System.Windows.Forms.Timer { Interval = 50 };
            inspect.Tick += (_, _) =>
            {
                var dialog = Application.OpenForms.Cast<Form>().SingleOrDefault(form => form.Owner == owner && form.Visible);
                if (dialog is null) return;
                inspect.Stop();
                try
                {
                    Control Find(string name) => dialog.Controls.Find(name, true).Single();
                    var save = Find("target-save");
                    var cancel = Find("target-cancel");
                    var download = Find("pssuspend-download");
                    var path = Find("pssuspend-path");
                    var browse = Find("pssuspend-browse");
                    Point At(Control control) => dialog.PointToClient(control.PointToScreen(Point.Empty));
                    check(download.Visible && download.Text == "微软官方下载" &&
                        download.AccessibleDescription == "未检测到PsSuspend.exe程序（进程挂起/恢复的执行程序），去微软官方下载。",
                        "缺少 PsSuspend 时显示官方下载入口和说明");
                    check(At(save).Y == At(cancel).Y && At(cancel).Y == At(download).Y &&
                        At(save).X + save.Width <= At(cancel).X && At(cancel).X + cancel.Width < At(download).X &&
                        Math.Abs(At(browse).X + browse.Width - At(download).X - download.Width) <= dialog.LogicalToDeviceUnits(12),
                        "保存和取消在底部左侧，下载按钮与右侧对齐");
                    using (var shot = new Bitmap(dialog.Width, dialog.Height))
                    {
                        dialog.DrawToBitmap(shot, new Rectangle(Point.Empty, dialog.Size));
                        shot.Save(Path.Combine(output, "target-settings-dialog.png"), ImageFormat.Png);
                    }
                    File.WriteAllBytes(custom, []);
                    path.Text = custom;
                    check(!download.Visible, "填写存在的可执行文件时隐藏下载按钮");
                    path.Text = "custom-tool.exe";
                    check(download.Visible, "相对路径不会被识别为有效的自定义可执行文件");
                    File.WriteAllBytes(bundled, []);
                    path.Text = "";
                    check(!download.Visible, "路径留空且默认文件存在时隐藏下载按钮");
                    path.Text = Path.Combine(scratch, "missing.exe");
                    check(download.Visible, "自定义路径失效时即使默认文件仍存在也显示下载按钮");
                }
                catch (Exception error) { failure = error; }
                finally { dialog.DialogResult = DialogResult.Cancel; }
            };
            inspect.Start();
            check(PanelDialogs.Target(owner, settings, store) is null && !inspect.Enabled, "取消进程设置不会保存改动");
            if (failure is not null) throw new InvalidOperationException("进程设置弹窗验收失败", failure);
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }
}
