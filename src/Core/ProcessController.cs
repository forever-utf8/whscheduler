using System.ComponentModel;

namespace WHScheduler.Core;

public enum TargetState { Running, Suspended, NestedSuspended, Mixed, Unknown, Gone }
public readonly record struct TargetMatch(int Pid, string Name);
public readonly record struct TargetObservation(int Pid, string Name, TargetState State);
public interface ITargetProcess : IDisposable { TargetState ReadState(); }
public interface ITargetCatalog
{
    IReadOnlyList<TargetMatch> Find(string target);
    ITargetProcess Open(int pid, string target);
}
public readonly record struct CommandResult(bool Ok, string Detail);
public interface IProcessCommand { Task<CommandResult> InvokeAsync(string path, int pid, ActionKind action); }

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

    public IReadOnlyList<TargetObservation> Observe(string target)
    {
        var states = new List<TargetObservation>();
        foreach (var match in catalog.Find(target))
        {
            TargetState state;
            try
            {
                using var process = catalog.Open(match.Pid, target);
                state = process.ReadState();
            }
            catch (Exception error) when (Expected(error)) { state = TargetState.Unknown; }
            if (state != TargetState.Gone) states.Add(new(match.Pid, match.Name, state));
        }
        return states;
    }

    public async Task<ControlResult> RunAsync(string target, string path, ActionKind action, CancellationToken stop)
    {
        var details = new List<string>();
        int changed = 0, unchanged = 0, problems = 0;
        IReadOnlyList<TargetMatch> matches;
        try { matches = catalog.Find(target); }
        catch (Exception error) when (Expected(error)) { return new(0, 0, 0, 1, false, [error.Message]); }

        foreach (var (pid, _) in matches)
        {
            if (stop.IsCancellationRequested) break;
            try
            {
                using var process = catalog.Open(pid, target);
                var before = process.ReadState();
                if (before == TargetState.Gone || (action == ActionKind.Resume ? before == TargetState.Running : IsSuspended(before)))
                {
                    unchanged++;
                    continue;
                }
                if (before is TargetState.Unknown or TargetState.Mixed or TargetState.NestedSuspended)
                {
                    Problem(pid, before switch
                    {
                        TargetState.NestedSuspended => "已存在多层挂起，不自动解除。",
                        TargetState.Mixed => "同一进程内线程状态不一致，未操作。",
                        _ => "无法确认线程状态，未操作。"
                    });
                    continue;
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
