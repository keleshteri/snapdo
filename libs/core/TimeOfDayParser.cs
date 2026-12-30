using System.Globalization;
using System.Text.RegularExpressions;

namespace SnapDo.Core;

/// <summary>Reads a time typed by hand: 15:00, 15.30, 3pm, 3:30 pm, 1530, 9.</summary>
public static partial class TimeOfDayParser
{
    public static bool TryParse(string? text, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var m = Pattern().Match(text.Trim());
        if (!m.Success)
        {
            return false;
        }

        int hour, minute = 0;
        var digits = m.Groups["h"].Value;
        if (m.Groups["m"].Success)
        {
            hour = int.Parse(digits, CultureInfo.InvariantCulture);
            minute = int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture);
        }
        else if (digits.Length >= 3)
        {
            // 930 or 1530
            hour = int.Parse(digits[..^2], CultureInfo.InvariantCulture);
            minute = int.Parse(digits[^2..], CultureInfo.InvariantCulture);
        }
        else
        {
            hour = int.Parse(digits, CultureInfo.InvariantCulture);
        }

        if (m.Groups["ampm"].Success)
        {
            if (hour is < 1 or > 12)
            {
                return false;
            }
            var pm = m.Groups["ampm"].Value.StartsWith('p') || m.Groups["ampm"].Value.StartsWith('P');
            hour = hour % 12 + (pm ? 12 : 0);
        }
        if (hour is < 0 or > 23 || minute is < 0 or > 59)
        {
            return false;
        }
        time = new TimeSpan(hour, minute, 0);
        return true;
    }

    [GeneratedRegex(@"^(?<h>\d{1,4})(?:[:.](?<m>\d{2}))?\s*(?<ampm>[ap]\.?m?\.?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();
}
