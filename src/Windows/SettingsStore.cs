using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using WHScheduler.Core;

namespace WHScheduler.Windows;

internal sealed record Settings
{
    public bool Enabled { get; init; }
    public string Target { get; init; } = "mytrader_whsp";
    public string PsSuspendPath { get; init; } = Path.Combine(AppContext.BaseDirectory, "pssuspend.exe");
    public OneShot? OneShot { get; init; }
    public DateTime? LastFixedSlot { get; init; }
    public ExecutionEntry[] Log { get; init; } = [];
}

internal sealed record ExecutionEntry(Guid Id, DateTimeOffset Time, string Action, string Result, bool Pending = false);

internal static class ExecutionHistory
{
    public const int Limit = 200;

    public static ExecutionEntry[] Add(ExecutionEntry[] history, ExecutionEntry entry) =>
        [entry, .. history.Where(previous => previous.Id != entry.Id).Take(Limit - 1)];
}

internal sealed class SettingsStore(string directory)
{
    public SettingsStore() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WHScheduler")) { }
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
    private string SettingsPath => Path.Combine(directory, "settings.json");

    public Settings Load()
    {
        try
        {
            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath), JsonOptions)
                ?? throw new InvalidDataException("设置文件为空。");
            if (!IsTargetName(settings.Target) || !Path.IsPathFullyQualified(settings.PsSuspendPath))
                throw new InvalidDataException("目标进程名或 PsSuspend 路径无效。");
            if (settings.Log is null || settings.Log.Length > ExecutionHistory.Limit ||
                settings.Log.Any(entry => entry is null || entry.Action is null || entry.Result is null))
                throw new InvalidDataException("执行记录格式无效。");
            return settings;
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    public void Save(Settings settings)
    {
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, "settings.tmp");
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, settings, JsonOptions);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, SettingsPath, overwrite: true);
    }

    public static bool IsTargetName(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 120 &&
        value is not "." and not ".." && value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
}

internal static class LogonStartup
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "WHScheduler";
    private static string Command => $"\"{Application.ExecutablePath}\" --tray";

    public static string? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Key);
        return key?.GetValue(Name) as string;
    }

    public static bool Matches(string? value) => string.Equals(value, Command, StringComparison.OrdinalIgnoreCase);

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Key, writable: true);
        if (enabled) key.SetValue(Name, Command, RegistryValueKind.String);
        else key.DeleteValue(Name, throwOnMissingValue: false);
    }
}
