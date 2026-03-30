using System.Globalization;

namespace Cam360Editor.Utilities;

internal static class TimeFormatter
{
    public static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds))
        {
            return "00:00:00.000";
        }

        var clamped = Math.Max(0, seconds);
        var span = TimeSpan.FromSeconds(clamped);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}.{span.Milliseconds:000}");
    }
}
