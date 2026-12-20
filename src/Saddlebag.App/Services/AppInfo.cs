using System.Reflection;

namespace Saddlebag.Services;

/// <summary>Which build this is. The version is the build's date and time (yyyy.MM.dd.HHmm), plus the git commit.</summary>
public static class AppInfo
{
    private static readonly string Informational =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

    /// <summary>e.g. 2026.12.05.1420</summary>
    public static string Version => Informational.Split('+')[0];

    /// <summary>Short git commit the build was made from, or "" if unknown.</summary>
    public static string Commit
    {
        get
        {
            var parts = Informational.Split('+');
            return parts.Length > 1 ? parts[1][..Math.Min(7, parts[1].Length)] : "";
        }
    }

    /// <summary>When it was built, read back from the version.</summary>
    public static DateTime? BuiltAt =>
        DateTime.TryParseExact(Version, "yyyy.MM.dd.HHmm", null, System.Globalization.DateTimeStyles.None, out var t) ? t : null;

    /// <summary>e.g. "Saddlebag 2026.12.05.1420 · built Sat 5 Dec 2026 14:20 · commit 63d2eed"</summary>
    public static string Describe()
    {
        var s = $"Saddlebag {Version}";
        if (BuiltAt is { } t) s += $" · built {t:ddd d MMM yyyy HH:mm}";
        if (Commit.Length > 0) s += $" · commit {Commit}";
        return s;
    }
}
