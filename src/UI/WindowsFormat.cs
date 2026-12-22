using static ColorProfileKeeper.Native;

namespace ColorProfileKeeper;

/// <summary>
/// Dates and times in the short formats set in Windows. .NET's own formatting can't do this here, because the app is
/// built with InvariantGlobalization. Windows is asked each time, so a changed format applies without a restart.
/// </summary>
internal static class WindowsFormat
{
    public static string Time(DateTime when)
    {
        var buffer = new char[80];
        var time = ToSystemTime(when);
        int length = GetLocaleInfoEx(null, LOCALE_SSHORTTIME, buffer, buffer.Length);
        if (length > 0)
            length = GetTimeFormatEx(null, 0, ref time, new string(buffer, 0, length - 1), buffer, buffer.Length);
        return length > 0 ? new string(buffer, 0, length - 1) : $"{when:HH:mm}"; // the length counts the ending null
    }

    public static string Date(DateTime when)
    {
        var buffer = new char[80];
        var date = ToSystemTime(when);
        int length = GetDateFormatEx(null, DATE_SHORTDATE, ref date, null, buffer, buffer.Length, null);
        return length > 0 ? new string(buffer, 0, length - 1) : $"{when:yyyy-MM-dd}";
    }

    private static SYSTEMTIME ToSystemTime(DateTime when) => new()
    {
        Year = (ushort)when.Year, Month = (ushort)when.Month, DayOfWeek = (ushort)when.DayOfWeek, Day = (ushort)when.Day,
        Hour = (ushort)when.Hour, Minute = (ushort)when.Minute, Second = (ushort)when.Second,
    };
}
