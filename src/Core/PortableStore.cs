using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace WHScheduler.Core;

internal sealed record Settings
{
    public bool Enabled { get; init; }
    public string Target { get; init; } = "mytrader_whsp";
    public string? PsSuspendPath { get; init; }
    public OneShot? OneShot { get; init; }
    public DateTime? LastFixedSlot { get; init; }
}

internal sealed record ExecutionEntry(Guid Id, DateTimeOffset Time, string Action, string Result, bool Pending = false);

internal static class ExecutionHistory
{
    public const int Limit = 200;

    public static ExecutionEntry[] Add(ExecutionEntry[] history, ExecutionEntry entry) =>
        [entry, .. history.Where(previous => previous.Id != entry.Id).Take(Limit - 1)];
}

internal sealed class PortableStore(string directory)
{
    public PortableStore() : this(AppContext.BaseDirectory) { }

    public string DirectoryPath { get; } = Path.GetFullPath(directory);
    private static readonly JsonSerializerOptions SettingsJson = new()
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
    private static readonly JsonSerializerOptions HistoryJson = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    private string SettingsPath => Path.Combine(DirectoryPath, "settings.json");
    private string HistoryPath => Path.Combine(DirectoryPath, "execution.log");

    public string ResolvePsSuspendPath(Settings settings) => settings.PsSuspendPath ?? Path.Combine(DirectoryPath, "bin", "pssuspend.exe");

    public Settings LoadSettings()
    {
        try
        {
            using var stream = File.OpenRead(SettingsPath);
            var settings = JsonSerializer.Deserialize<Settings>(stream, SettingsJson) ?? throw new JsonException("设置文件为空。");
            if (!IsTargetName(settings.Target) || (settings.PsSuspendPath is { } path && !Path.IsPathFullyQualified(path)))
                throw new JsonException("目标进程名或 PsSuspend 路径无效。");
            return settings;
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    public ExecutionEntry[] LoadHistory()
    {
        try
        {
            var entries = new List<ExecutionEntry>();
            foreach (var line in File.ReadLines(HistoryPath))
            {
                var entry = JsonSerializer.Deserialize<ExecutionEntry>(line, HistoryJson);
                if (entries.Count == ExecutionHistory.Limit || entry is null || entry.Id == Guid.Empty ||
                    entry.Action is null || entry.Result is null)
                    throw new JsonException("执行记录格式无效。");
                entries.Add(entry);
            }
            return [.. entries];
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    public void SaveSettings(Settings settings) => WriteAtomically(SettingsPath, stream => JsonSerializer.Serialize(stream, settings, SettingsJson));

    public void SaveHistory(ExecutionEntry[] history) => WriteAtomically(HistoryPath, stream =>
    {
        using var writer = new StreamWriter(stream, leaveOpen: true);
        foreach (var entry in history)
            writer.WriteLine(JsonSerializer.Serialize(entry, HistoryJson));
    });

    private static void WriteAtomically(string path, Action<FileStream> write)
    {
        var temporary = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    public static bool IsTargetName(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 120 &&
        value is not "." and not ".." && value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
}
