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
        var targets = Enumerable.Range(5001, 8).Select(pid => new TargetObservation(pid, "AcceptanceProbe", TargetState.Running)).ToArray();
        ExecutionEntry[] logs = [];
        for (var i = 0; i < 205; i++)
            logs = ExecutionHistory.Add(logs, new(Guid.NewGuid(), new DateTimeOffset(at.AddMinutes(i)), "固定恢复", $"样例 #{i}：已执行 2 个。"));
        Check(logs is { Length: 200 } && logs[0].Result.Contains("#204", StringComparison.Ordinal) &&
            logs[^1].Result.Contains("#5", StringComparison.Ordinal), "历史记录倒序保留最近 200 条");
        var scratch = Path.Combine(Path.GetTempPath(), $"whscheduler-smoke-{Guid.NewGuid():N}");
        try
        {
            var store = new SettingsStore(scratch);
            store.Save(new Settings { Log = logs });
            Check(logs.SequenceEqual(new SettingsStore(scratch).Load().Log), "重新打开设置后历史完整恢复");
        }
        finally { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }

        view.Render(new DashboardState("正在运行 8 个相关进程", "AcceptanceProbe", targets, true,
            new Slot(at, new DateTimeOffset(at), ActionKind.Suspend), new Slot(at.AddHours(5), new DateTimeOffset(at.AddHours(5)), ActionKind.Resume),
            new OneShot(at.AddDays(1).AddMinutes(29), ActionKind.Resume), logs, null));
        window.ClientSize = new Size(view.LogicalToDeviceUnits(DashboardView.WindowSize.Width), view.LogicalToDeviceUnits(DashboardView.WindowSize.Height));
        window.Show();
        Application.DoEvents();

        var status = Find("process-card");
        var weekly = Find("weekly-card");
        var plan = Find("next-card");
        var history = Find("log-card");
        var processGrid = (DataGridView)Find("process-list");
        var executionGrid = (DataGridView)Find("execution-grid");
        Check(status.Top == weekly.Top && status.Height == weekly.Height, "状态与固定周计划等高对齐");
        Check(plan.Left == history.Left && plan.Width == history.Width && plan.Width > status.Width, "计划与日志均横跨两列且等宽");
        Check(plan.Bottom <= history.Top, "执行记录在计划下方");
        Check(Find("target-settings").Top < Find("process-state").Top && Find("target-settings").Left > Find("process-title").Left,
            "进程设置在状态栏右上角");
        Check(Find("one-shot-arrange").Top == Find("one-shot-cancel").Top && Find("one-shot-arrange").Left > Find("next-title").Left,
            "一次性计划按钮在标题右侧");
        Check(Find("once-value").Text.Contains("2026-12-29", StringComparison.Ordinal), "一次性日期可在计划栏读到");
        Check(processGrid.ScrollBars == ScrollBars.None && executionGrid.ScrollBars == ScrollBars.Vertical && !view.AutoScroll,
            "只有执行记录有滚动条");
        Check(processGrid.Rows.Count == 3 && Equals(processGrid.Rows[0].Cells[0].Value, "5001") &&
            Equals(processGrid.Rows[0].Cells[1].Value, "AcceptanceProbe"), "状态栏显示 PID 与 Name");
        ((Button)Find("pid-next")).PerformClick();
        Check(Equals(processGrid.Rows[0].Cells[0].Value, "5004"), "栏内分页可看到后续 PID");
        ((Button)Find("pid-previous")).PerformClick();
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
        return;

        Control Find(string name) => view.Controls.Find(name, true).Single();
        void Check(bool ok, string caption)
        {
            if (!ok) throw new InvalidOperationException(caption);
            checks.Add(caption);
        }
    }
}
