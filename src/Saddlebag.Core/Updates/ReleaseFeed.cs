using System.Text.Json;

namespace Saddlebag.Core.Updates;

public sealed record ReleaseInfo(string Version, string MsiUrl, string SignatureUrl, string PageUrl);

/// <summary>Reads a GitHub "latest release" answer.</summary>
public static class ReleaseFeed
{
    /// <summary>
    /// The release if it's newer than <paramref name="current"/> (versions are yyyy.MM.dd.HHmm, so they compare as text)
    /// and carries an installer with its signature; otherwise null. Drafts and pre-releases are ignored.
    /// </summary>
    public static ReleaseInfo? Parse(JsonElement release, string current, string fallbackPage)
    {
        if (release.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
        if (release.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;
        if (!release.TryGetProperty("tag_name", out var tag) || !release.TryGetProperty("assets", out var assets)) return null;
        var version = (tag.GetString() ?? "").TrimStart('v', 'V');
        if (!IsVersion(version) || string.CompareOrdinal(version, current) <= 0) return null;

        string? msi = null, sig = null;
        foreach (var a in assets.EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            var url = a.GetProperty("browser_download_url").GetString();
            if (name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) msi = url;
            else if (name.EndsWith(".msi.sig", StringComparison.OrdinalIgnoreCase)) sig = url;
        }
        var page = release.TryGetProperty("html_url", out var h) ? h.GetString() ?? fallbackPage : fallbackPage;
        return msi is null || sig is null ? null : new ReleaseInfo(version, msi, sig, page);
    }

    public static bool IsVersion(string v) =>
        DateTime.TryParseExact(v, "yyyy.MM.dd.HHmm", null, System.Globalization.DateTimeStyles.None, out _);
}
