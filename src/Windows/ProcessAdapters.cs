using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using WHScheduler.Core;

namespace WHScheduler.Windows;

public sealed class WindowsTargetCatalog : ITargetCatalog
{
    public IReadOnlyList<int> Find(string target)
    {
        var processes = Process.GetProcessesByName(target);
        try { return [.. processes.Select(process => process.Id).Order()]; }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    public ITargetProcess Open(int pid, string target) => new WindowsTargetProcess(pid, target);

    private sealed class WindowsTargetProcess : ITargetProcess
    {
        private readonly int _pid;
        private readonly SafeFileHandle _handle;
        public string ImageName { get; }
        public long CreationTime { get; }

        public WindowsTargetProcess(int pid, string target)
        {
            _pid = pid;
            _handle = Native.OpenProcess(Native.QueryProcess | Native.Synchronize, 0, pid);
            try
            {
                if (_handle.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
                ImageName = ReadImageName(_handle);
                if (!string.Equals(Path.GetFileNameWithoutExtension(ImageName), target, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("进程名称不再匹配，已跳过。");
                if (Native.GetProcessTimes(_handle, out var created, out _, out _, out _) == 0)
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                CreationTime = created;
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

        public async Task<string?> MinimizeWindowsAsync(CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            if (!IsAlive()) return null;
            var pending = new List<nint>();
            if (Native.EnumWindows((window, _) =>
                {
                    if (IsTargetWindow(window)) pending.Add(window);
                    return 1;
                }, 0) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());

            foreach (var window in pending)
            {
                stop.ThrowIfCancellationRequested();
                if (!IsAlive()) return null;
                if (IsTargetWindow(window)) Native.ShowWindowAsync(window, Native.ShowMinNoActive);
            }

            // A queued request is not confirmation; give the target UI thread a bounded chance to process it.
            var start = Stopwatch.GetTimestamp();
            var timeout = TimeSpan.FromMilliseconds(500);
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                pending.RemoveAll(window => !IsTargetWindow(window));
                if (pending.Count == 0 || !IsAlive()) return null;
                var remaining = timeout - Stopwatch.GetElapsedTime(start);
                if (remaining <= TimeSpan.Zero) return $"仍有 {pending.Count} 个可见窗口未最小化，按计划继续挂起。";
                await Task.Delay(remaining < TimeSpan.FromMilliseconds(25) ? remaining : TimeSpan.FromMilliseconds(25), stop);
            }
        }

        private bool IsTargetWindow(nint window) =>
            Native.GetWindowThreadProcessId(window, out var pid) != 0 && pid == (uint)_pid &&
            Native.IsWindowVisible(window) != 0 && Native.IsIconic(window) == 0 &&
            (Native.DwmGetWindowAttribute(window, Native.DwmwaCloaked, out var cloaked, sizeof(uint)) < 0 || cloaked == 0);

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
            return Path.GetFileName(new string(buffer, 0, size));
        }
    }
}

internal static partial class Native
{
    internal const uint QueryProcess = 0x1000, Synchronize = 0x0010_0000, QueryThread = 0x0800;
    // THREADINFOCLASS value used on Win11. A failed read is not inferred from thread wait reasons.
    internal const int ThreadSuspendCount = 35;
    internal const int ShowMinNoActive = 7, DwmwaCloaked = 14;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate int WindowVisitor(nint window, nint data);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int EnumWindows(WindowVisitor visitor, nint data);
    [LibraryImport("user32.dll")]
    internal static partial uint GetWindowThreadProcessId(nint window, out uint processId);
    [LibraryImport("user32.dll")]
    internal static partial int IsWindowVisible(nint window);
    [LibraryImport("user32.dll")]
    internal static partial int IsIconic(nint window);
    [LibraryImport("user32.dll")]
    internal static partial int ShowWindowAsync(nint window, int command);
    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmGetWindowAttribute(nint window, int attribute, out uint value, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial SafeFileHandle OpenProcess(uint access, int inherit, int pid);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial int GetProcessTimes(SafeFileHandle handle, out long created, out long exited, out long kernel, out long user);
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
    public string? CheckAvailability(string path) => Path.IsPathFullyQualified(path) && File.Exists(path)
        ? null : "找不到 PsSuspend，请在设置中选择官方可执行文件。";

    public async Task<CommandResult> InvokeAsync(string path, int pid, ActionKind action)
    {
        if (CheckAvailability(path) is { } unavailable) return new(false, unavailable);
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
