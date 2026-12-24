using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace WHScheduler.Core;

public static class OneShotInput
{
    public const string DateError = "日期格式错误：请输入有效的 YYYY-MM-DD 或 YYYYMMDD。";
    public const string TimeError = "时间格式错误：请输入有效的 24 小时时间 HHMM 或 HH:MM。";

    private static readonly string[] DateFormats = ["yyyy-MM-dd", "yyyyMMdd"];
    private static readonly string[] TimeFormats = ["HHmm", "HH:mm"];

    public static bool TryDate(string input, out DateOnly date) =>
        DateOnly.TryParseExact(input, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static bool TryTime(string input, out TimeOnly time) =>
        TimeOnly.TryParseExact(input, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    public static bool TryParse(string dateInput, string timeInput, out DateTime minute, [NotNullWhen(false)] out string? error)
    {
        minute = default;
        if (!TryDate(dateInput, out var date))
        {
            error = DateError;
            return false;
        }
        if (!TryTime(timeInput, out var time))
        {
            error = TimeError;
            return false;
        }
        minute = date.ToDateTime(time, DateTimeKind.Unspecified);
        error = null;
        return true;
    }
}
