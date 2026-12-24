using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using WHScheduler.Core;

namespace WHScheduler.Windows;

public sealed class WindowsTargetCatalog : ITargetCatalog
{
    public IReadOnlyList<TargetMatch> Find(string target)
    {
        var processes = Process.GetProcessesByName(target);
        try { return [.. processes.Select(process => new TargetMatch(process.Id, process.ProcessName)).OrderBy(match => match.Pid)]; }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    public ITargetProcess Open(int pid, string target) => new WindowsTargetProcess(pid, target);

    private sealed class WindowsTargetProcess : ITargetProcess
    {
        private readonly int _pid;
        private readonly SafeFileHandle _handle;

        public WindowsTargetProcess(int pid, string target)
        {
            _pid = pid;
            _handle = Native.OpenProcess(Native.QueryProcess | Native.Synchronize, 0, pid);
            try
            {
                if (_handle.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
                if (!string.Equals(ReadImageName(_handle), target, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("进程名称不再匹配，已跳过。");
            }
            catch { _handle.Dispose(); throw; }
        }

        public TargetState ReadState()
        {
            if (!IsAlive()) return TargetState.Gone;
            try
            {
                using var process = Process.GetProcessById(_pid);
                var before = ThreadIds(process);
                if (before.Length == 0) return TargetState.Unknown;
                var suspended = 0;
                var nested = false;
                foreach (var id in before)
                {
                    using var thread = Native.OpenThread(Native.QueryThread, 0, id);
                    if (thread.IsInvalid || Native.GetProcessIdOfThread(thread) != (uint)_pid ||
                        Native.NtQueryInformationThread(thread, Native.ThreadSuspendCount, out var count, sizeof(uint), 0) != 0)
                        return IsAlive() ? TargetState.Unknown : TargetState.Gone;
                    if (count > 0) suspended++;
                    if (count > 1) nested = true;
                }
                if (!IsAlive()) return TargetState.Gone;
                process.Refresh();
                if (!before.AsSpan().SequenceEqual(ThreadIds(process))) return TargetState.Unknown;
                return suspended == 0 ? TargetState.Running
                    : suspended != before.Length ? TargetState.Mixed
                    : nested ? TargetState.NestedSuspended : TargetState.Suspended;
            }
            catch (ArgumentException) when (!IsAlive()) { return TargetState.Gone; }
            catch (InvalidOperationException) when (!IsAlive()) { return TargetState.Gone; }
        }

        public void Dispose() => _handle.Dispose();

        private static int[] ThreadIds(Process process)
        {
            var ids = new List<int>();
            foreach (ProcessThread thread in process.Threads)
            {
                using (thread) ids.Add(thread.Id);
            }
            ids.Sort();
            return [.. ids];
        }

        private bool IsAlive() => Native.WaitForSingleObject(_handle, 0) switch
        {
            0 => false,
            258 => true,
            _ => throw new Win32Exception(Marshal.GetLastPInvokeError())
        };

        private static unsafe string ReadImageName(SafeFileHandle process)
        {
            var buffer = new char[32_768];
            var size = buffer.Length;
            fixed (char* pointer = buffer)
            {
                if (Native.QueryFullProcessImageName(process, 0, pointer, ref size) == 0)
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            return Path.GetFileNameWithoutExtension(new string(buffer, 0, size));
        }
    }
}

internal static partial class Native
{
    internal const uint QueryProcess = 0x1000, Synchronize = 0x0010_0000, QueryThread = 0x0800;
    // THREADINFOCLASS value used on Win11. A failed read is not inferred from thread wait reasons.
    internal const int ThreadSuspendCount = 35;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial SafeFileHandle OpenProcess(uint access, int inherit, int pid);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial SafeFileHandle OpenThread(uint access, int inherit, int id);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);
    [LibraryImport("kernel32.dll")]
    internal static partial uint GetProcessIdOfThread(SafeFileHandle thread);
    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    internal static unsafe partial int QueryFullProcessImageName(SafeFileHandle process, uint flags, char* buffer, ref int size);
    [LibraryImport("ntdll.dll")]
    internal static partial int NtQueryInformationThread(SafeFileHandle thread, int infoClass, out uint information, uint length, nint returnLength);
}

public sealed class PsSuspendCommand : IProcessCommand
{
    public async Task<CommandResult> InvokeAsync(string path, int pid, ActionKind action)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return new(false, "找不到 PsSuspend，请在设置中选择官方可执行文件。");
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(path)!
        };
        if (action == ActionKind.Resume) info.ArgumentList.Add("-r");
        info.ArgumentList.Add(pid.ToString(CultureInfo.InvariantCulture));
        using var process = Process.Start(info) ?? throw new InvalidOperationException("无法启动 PsSuspend。");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await Task.WhenAll(output, error, process.WaitForExitAsync(timeout.Token));
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (Win32Exception ex) { return new(false, $"执行超时，且未能终止 PsSuspend：{ex.Message}"); }
            return new(false, "执行超时；请检查权限和是否已接受 Sysinternals 许可。");
        }
        var text = string.Join(" ", (error.Result + " " + output.Result).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return process.ExitCode == 0 ? new(true, "") : new(false, $"退出代码 {process.ExitCode}。{text[..Math.Min(text.Length, 450)]}");
    }
}
