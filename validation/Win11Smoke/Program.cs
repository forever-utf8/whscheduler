using System.Diagnostics;
using System.Text.Json;
using WHScheduler.Core;
using WHScheduler.Windows;

if (args is ["--layout", ..] && args.Length <= 2)
    return LayoutSmoke.Run(args.Length == 2 ? args[1] : "whscheduler-layout-preview");

if (args is ["--child"])
{
    Console.WriteLine("READY");
    Thread.Sleep(Timeout.Infinite);
    return 0;
}
if (args is ["--window-child"])
{
    var ui = new Thread(() =>
    {
        using var first = new Form { Text = "WHScheduler 验收窗口 A", ClientSize = new Size(230, 80) };
        using var second = new Form { Text = "WHScheduler 验收窗口 B", ClientSize = new Size(230, 80) };
        first.Shown += (_, _) =>
        {
            second.Show();
            Console.WriteLine($"READY {first.Handle} {second.Handle}");
        };
        Application.Run(first);
    });
    ui.SetApartmentState(ApartmentState.STA);
    ui.Start();
    ui.Join();
    return 0;
}
if (args is not [var rawPath] || !File.Exists(rawPath))
{
    Console.Error.WriteLine("用法：Win11Smoke.exe <官方 PsSuspend.exe 的路径> 或 Win11Smoke.exe --layout [截图目录]");
    return 2;
}

var path = Path.GetFullPath(rawPath);
var target = $"WHSProbe{Guid.NewGuid():N}"[..20];
var copy = Path.Combine(AppContext.BaseDirectory, target + ".exe");
var children = new List<Process>();
var cases = new List<string>();
void Check(bool condition, string name, string diagnostics = "")
{
    if (!condition) throw new InvalidOperationException($"{name}: {diagnostics}");
    cases.Add(name);
}

try
{
    File.Copy(Environment.ProcessPath!, copy);
    nint[] windows = [];
    foreach (var hasWindows in new[] { false, true })
    {
        var info = new ProcessStartInfo(copy, hasWindows ? "--window-child" : "--child")
            { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        var child = Process.Start(info) ?? throw new InvalidOperationException("无法启动验收子进程");
        children.Add(child);
        var ready = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
        if (!hasWindows && ready == "READY") continue;
        if (hasWindows && ready?.Split(' ') is ["READY", var firstWindow, var secondWindow])
        {
            windows = [nint.Parse(firstWindow, System.Globalization.CultureInfo.InvariantCulture),
                nint.Parse(secondWindow, System.Globalization.CultureInfo.InvariantCulture)];
            Check(windows.All(window => Native.GetWindowThreadProcessId(window, out var pid) != 0 &&
                pid == (uint)child.Id && Native.IsWindowVisible(window) != 0 && Native.IsIconic(window) == 0),
                "两个验收窗口可见、未最小化，且同属随机命名的验收子进程");
            continue;
        }
        throw new InvalidOperationException("验收子进程未就绪");
    }

    var catalog = new WindowsTargetCatalog();
    var command = new PsSuspendCommand();
    var checkedCommand = new CheckedSuspendCommand(command, children[1].Id, windows);
    var controller = new ProcessController(catalog, checkedCommand);
    Check(catalog.Find(target).Order().SequenceEqual(children.Select(child => child.Id).Order()), "仅匹配两个随机命名的验收子进程");
    Check(controller.Observe(target).All(process => process.Name == Path.GetFileName(copy) &&
        process.State == TargetState.Running && process.Instance is not null), "探测保留真实 PID 与带扩展名的程序名");
    var first = await command.InvokeAsync(path, children[0].Id, ActionKind.Suspend);
    Check(first.Ok, "准备一个挂起、一个运行的同名进程", first.Detail);
    var result = await controller.RunAsync(target, path, ActionKind.Suspend, CancellationToken.None);
    Check(result is { Changed: 1, Unchanged: 1, Problems: 0 }, "混合状态只挂起正在运行的 PID", string.Join("；", result.Details.Prepend(result.Summary)));
    Check(checkedCommand.Verified && windows.All(window => Native.IsIconic(window) != 0), "调用官方 PsSuspend 前已确认两个窗口最小化");
    result = await controller.RunAsync(target, path, ActionKind.Suspend, CancellationToken.None);
    Check(result is { Changed: 0, Unchanged: 2, Problems: 0 }, "重复挂起不叠加", result.Summary);
    result = await controller.RunAsync(target, path, ActionKind.Resume, CancellationToken.None);
    Check(result is { Changed: 2, Unchanged: 0, Problems: 0 }, "一次恢复就恢复两个进程", result.Summary);
    Check(windows.All(window => Native.IsIconic(window) != 0), "恢复进程后，窗口仍保持最小化");
    result = await controller.RunAsync(target, path, ActionKind.Resume, CancellationToken.None);
    Check(result is { Changed: 0, Unchanged: 2, Problems: 0 }, "重复恢复不再次调用", result.Summary);
    result = await controller.RunAsync(target, path + ".missing", ActionKind.Suspend, CancellationToken.None);
    Check(result is { Changed: 0, Problems: 2 }, "缺少 PsSuspend 时不会误报成功", result.Summary);
    var windowTarget = controller.Observe(target).Single(process => process.Pid == children[1].Id).Instance!.Value;
    result = await controller.RunOneAsync(target, path, windowTarget, ActionKind.Suspend, CancellationToken.None);
    Check(result is { Matched: 1, Changed: 1 } && controller.Observe(target).Any(process => process.Pid == children[0].Id && process.State == TargetState.Running),
        "单独挂起仅作用于选中的 PID", result.Summary);
    result = await controller.RunOneAsync(target, path, windowTarget, ActionKind.Resume, CancellationToken.None);
    Check(result is { Matched: 1, Changed: 1 } && windows.All(window => Native.IsIconic(window) != 0), "单独恢复不弹出窗口", result.Summary);
}
catch (Exception error)
{
    return await Report("failed", error.Message, 1);
}
finally
{
    foreach (var child in children)
    {
        using (child)
        {
            if (!child.HasExited)
            {
                child.Kill();
                child.WaitForExit();
            }
        }
    }
    if (File.Exists(copy)) File.Delete(copy);
}
return await Report("passed", null, 0);

async Task<int> Report(string result, string? error, int code)
{
    var report = JsonSerializer.Serialize(new { result, cases, error, os = Environment.OSVersion.VersionString }, new JsonSerializerOptions { WriteIndented = true });
    await File.WriteAllTextAsync("whscheduler-win11-smoke.json", report + "\n");
    Console.WriteLine(report);
    return code;
}

sealed class CheckedSuspendCommand(PsSuspendCommand command, int windowPid, nint[] windows) : IProcessCommand
{
    public bool Verified { get; private set; }
    public string? CheckAvailability(string path) => command.CheckAvailability(path);

    public Task<CommandResult> InvokeAsync(string path, int pid, ActionKind action)
    {
        if (pid == windowPid && action == ActionKind.Suspend)
        {
            if (!windows.All(window => Native.IsIconic(window) != 0))
                throw new InvalidOperationException("调用 PsSuspend 前仍有验收窗口未最小化");
            Verified = true;
        }
        return command.InvokeAsync(path, pid, action);
    }
}
