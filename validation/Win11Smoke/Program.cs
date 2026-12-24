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
    foreach (var _ in Enumerable.Range(0, 2))
    {
        var info = new ProcessStartInfo(copy, "--child") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        var child = Process.Start(info) ?? throw new InvalidOperationException("无法启动验收子进程");
        children.Add(child);
        if (await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)) != "READY")
            throw new InvalidOperationException("验收子进程未就绪");
    }

    var catalog = new WindowsTargetCatalog();
    var command = new PsSuspendCommand();
    var controller = new ProcessController(catalog, command);
    Check(catalog.Find(target).Select(process => process.Pid).Order().SequenceEqual(children.Select(child => child.Id).Order()), "仅匹配两个随机命名的验收子进程");
    Check(controller.Observe(target).All(process => process.Name == target && process.State == TargetState.Running), "探测保留真实 PID 与 Name");
    var first = await command.InvokeAsync(path, children[0].Id, ActionKind.Suspend);
    Check(first.Ok, "准备一个挂起、一个运行的同名进程", first.Detail);
    var result = await controller.RunAsync(target, path, ActionKind.Suspend, CancellationToken.None);
    Check(result is { Changed: 1, Unchanged: 1, Problems: 0 }, "混合状态只挂起正在运行的 PID", result.Summary);
    result = await controller.RunAsync(target, path, ActionKind.Suspend, CancellationToken.None);
    Check(result is { Changed: 0, Unchanged: 2, Problems: 0 }, "重复挂起不叠加", result.Summary);
    result = await controller.RunAsync(target, path, ActionKind.Resume, CancellationToken.None);
    Check(result is { Changed: 2, Unchanged: 0, Problems: 0 }, "一次恢复就恢复两个进程", result.Summary);
    result = await controller.RunAsync(target, path, ActionKind.Resume, CancellationToken.None);
    Check(result is { Changed: 0, Unchanged: 2, Problems: 0 }, "重复恢复不再次调用", result.Summary);
    result = await controller.RunAsync(target, path + ".missing", ActionKind.Suspend, CancellationToken.None);
    Check(result is { Changed: 0, Problems: 2 }, "缺少 PsSuspend 时不会误报成功", result.Summary);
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
