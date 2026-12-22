using System.Globalization;

namespace SnapDo.Core.Updates;

/// <summary>Compares versions like 0.7.0 and 0.8.0-beta.1 (semantic versioning, "v" prefix allowed).</summary>
public static class AppVersion
{
    /// <returns>True if <paramref name="candidate"/> is a later version than <paramref name="current"/>.</returns>
    public static bool IsNewer(string candidate, string current) => Compare(candidate, current) > 0;

    /// <returns>Negative, zero or positive, like <see cref="string.Compare(string, string)"/>.</returns>
    /// <exception cref="FormatException">Either value is not a version.</exception>
    public static int Compare(string a, string b)
    {
        var (coreA, preA) = Parse(a);
        var (coreB, preB) = Parse(b);
        for (var i = 0; i < 3; i++)
        {
            var c = coreA[i].CompareTo(coreB[i]);
            if (c != 0)
            {
                return c;
            }
        }

        // Same x.y.z: a release beats any pre-release of it.
        if (preA is null || preB is null)
        {
            return (preA is null ? 1 : 0) - (preB is null ? 1 : 0);
        }
        return ComparePreRelease(preA, preB);
    }

    public static bool TryParse(string? value, out string normalized)
    {
        try
        {
            var (core, pre) = Parse(value ?? string.Empty);
            normalized = $"{core[0]}.{core[1]}.{core[2]}" + (pre is null ? string.Empty : "-" + pre);
            return true;
        }
        catch (FormatException)
        {
            normalized = string.Empty;
            return false;
        }
    }

    private static (int[] Core, string? Pre) Parse(string value)
    {
        var s = value.Trim().TrimStart('v', 'V');
        var plus = s.IndexOf('+');
        if (plus >= 0)
        {
            s = s[..plus];
        }
        var dash = s.IndexOf('-');
        var pre = dash < 0 ? null : s[(dash + 1)..];
        var parts = (dash < 0 ? s : s[..dash]).Split('.');
        if (parts.Length != 3 || pre is "")
        {
            throw new FormatException($"'{value}' is not a version like 1.2.3.");
        }
        var core = new int[3];
        for (var i = 0; i < 3; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out core[i]))
            {
                throw new FormatException($"'{value}' is not a version like 1.2.3.");
            }
        }
        return (core, pre);
    }

    private static int ComparePreRelease(string a, string b)
    {
        var pa = a.Split('.');
        var pb = b.Split('.');
        for (var i = 0; i < Math.Min(pa.Length, pb.Length); i++)
        {
            var numA = int.TryParse(pa[i], NumberStyles.None, CultureInfo.InvariantCulture, out var na);
            var numB = int.TryParse(pb[i], NumberStyles.None, CultureInfo.InvariantCulture, out var nb);
            var c = (numA, numB) switch
            {
                (true, true) => na.CompareTo(nb),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(pa[i], pb[i]),
            };
            if (c != 0)
            {
                return c;
            }
        }
        return pa.Length.CompareTo(pb.Length);
    }
}
