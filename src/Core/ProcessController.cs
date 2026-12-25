using System.ComponentModel;

namespace WHScheduler.Core;

public enum TargetState { Running, Suspended, NestedSuspended, Mixed, Unknown, Gone }
public readonly record struct TargetInstance(int Pid, long CreationTime);
public readonly record struct TargetObservation(int Pid, string Name, TargetState State, long? CreationTime)
{
    public TargetInstance? Instance => CreationTime is { } created ? new(Pid, created) : null;
}
public interface ITargetProcess : IDisposable
{
    string ImageName { get; }
    long CreationTime { get; }
    TargetState ReadState();
    Task<string?> MinimizeWindowsAsync(CancellationToken stop);
}
public interface ITargetCatalog
{
    IReadOnlyList<int> Find(string target);
    ITargetProcess Open(int pid, string target);
}
public readonly record struct CommandResult(bool Ok, string Detail);
public interface IProcessCommand
{
    string? CheckAvailability(string path);
    Task<CommandResult> InvokeAsync(string path, int pid, ActionKind action);
}

public sealed record ControlResult(int Matched, int Changed, int Unchanged, int Problems, bool Stopped, IReadOnlyList<string> Details)
{
    public string Summary => Matched == 0 && Problems == 0 ? "未找到目标进程，未操作。"
        : $"已执行 {Changed} 个；无需执行 {Unchanged} 个；未完成 {Problems} 个{(Stopped ? "（已停止）" : "")}。";
    public bool Completed => Problems == 0 && !Stopped;
}

public sealed class ProcessController(ITargetCatalog catalog, IProcessCommand command)
{
    private static bool Expected(Exception error) => error is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException or ArgumentException;
    public static bool IsSuspended(TargetState state) => state is TargetState.Suspended or TargetState.NestedSuspended;

    public static bool CanInvoke(TargetState state, ActionKind action) => action == ActionKind.Suspend
        ? state == TargetState.Running : state == TargetState.Suspended;

    public IReadOnlyList<TargetObservation> Observe(string target)
    {
        var states = new List<TargetObservation>();
        foreach (var pid in catalog.Find(target))
        {
            var observation = new TargetObservation(pid, "—", TargetState.Unknown, null);
            try
            {
                using var process = catalog.Open(pid, target);
                observation = new(pid, process.ImageName, TargetState.Unknown, process.CreationTime);
                observation = observation with { State = process.ReadState() };
            }
            catch (Exception error) when (Expected(error)) { }
            if (observation.State != TargetState.Gone) states.Add(observation);
        }
        return states;
    }

    public Task<ControlResult> RunAsync(string target, string path, ActionKind action, CancellationToken stop)
    {
        IReadOnlyList<int> matches;
        try { matches = catalog.Find(target); }
        catch (Exception error) when (Expected(error)) { return Task.FromResult(new ControlResult(0, 0, 0, 1, false, [error.Message])); }
        return RunMatchesAsync(target, path, action, matches, null, stop);
    }

    public Task<ControlResult> RunOneAsync(string target, string path, TargetInstance instance, ActionKind action, CancellationToken stop) =>
        RunMatchesAsync(target, path, action, [instance.Pid], instance.CreationTime, stop);

    private async Task<ControlResult> RunMatchesAsync(string target, string path, ActionKind action, IReadOnlyList<int> matches,
        long? creationTime, CancellationToken stop)
    {
        var details = new List<string>();
        int changed = 0, unchanged = 0, problems = 0;
        foreach (var pid in matches)
        {
            if (stop.IsCancellationRequested) break;
            try
            {
                using var process = catalog.Open(pid, target);
                if (creationTime is { } created && process.CreationTime != created)
                {
                    Problem(pid, "进程实例已更换，未操作。");
                    continue;
                }
                if (!ShouldInvoke(pid, process.ReadState())) continue;
                if (stop.IsCancellationRequested) break;
                if (action == ActionKind.Suspend)
                {
                    if (command.CheckAvailability(path) is { } unavailable)
                    {
                        Problem(pid, $"PsSuspend 未执行：{unavailable}");
                        continue;
                    }
                    string? warning;
                    try { warning = await process.MinimizeWindowsAsync(stop); }
                    catch (Exception error) when (Expected(error)) { warning = error.Message; }
                    if (warning is not null) details.Add($"PID {pid}：窗口最小化未完全确认：{warning}");
                    if (stop.IsCancellationRequested) break;
                    if (!ShouldInvoke(pid, process.ReadState())) continue;
                }
                if (stop.IsCancellationRequested) break;
                var invocation = await command.InvokeAsync(path, pid, action);
                var after = process.ReadState();
                if (!invocation.Ok)
                {
                    Problem(pid, $"PsSuspend 未成功：{invocation.Detail}；复核状态：{Describe(after)}。");
                    continue;
                }

                for (var attempt = 0; attempt < 2 && after != TargetState.Gone && !Reached(after); attempt++)
                {
                    await Task.Delay(120);
                    after = process.ReadState();
                }
                if (Reached(after)) changed++;
                else Problem(pid, $"已调用 PsSuspend，但复核未达到目标：{Describe(after)}；不重试命令。");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception error) when (Expected(error)) { Problem(pid, error.Message); }
        }

        var stopped = stop.IsCancellationRequested && changed + unchanged + problems < matches.Count;
        if (stopped)
        {
            problems = matches.Count - changed - unchanged;
            details.Add("计划停用或程序退出，未继续处理剩余进程。");
        }
        return new(matches.Count, changed, unchanged, problems, stopped, details);

        bool Reached(TargetState state) => action == ActionKind.Suspend ? IsSuspended(state) : state == TargetState.Running;
        bool ShouldInvoke(int pid, TargetState state)
        {
            if (state == TargetState.Gone || Reached(state))
            {
                unchanged++;
                return false;
            }
            if (CanInvoke(state, action)) return true;
            Problem(pid, state switch
            {
                TargetState.NestedSuspended => "已存在多层挂起，不自动解除。",
                TargetState.Mixed => "同一进程内线程状态不一致，未操作。",
                _ => "无法确认线程状态，未操作。"
            });
            return false;
        }
        void Problem(int pid, string detail)
        {
            problems++;
            details.Add($"PID {pid}：{detail}");
        }
    }

    private static string Describe(TargetState state) => state switch
    {
        TargetState.Running => "正在运行",
        TargetState.Suspended => "已挂起",
        TargetState.NestedSuspended => "多层挂起",
        TargetState.Mixed => "部分线程挂起",
        TargetState.Gone => "进程已退出",
        _ => "无法确认"
    };
}
