using System.Text.Json;

namespace Saddlebag.Core.Updates;

public sealed record ReleaseInfo(string Version, string MsiUrl, string SignatureUrl, string PageUrl);

/// <summary>One release's notes, for "what's new".</summary>
public sealed record ReleaseNote(string Version, DateTimeOffset? Published, string Text);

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

    /// <summary>
    /// What changed: the notes of every published release after <paramref name="after"/>, up to and including
    /// <paramref name="upTo"/> (null: the newest), newest first. Reads GitHub's list of releases.
    /// </summary>
    public static List<ReleaseNote> NotesBetween(JsonElement releases, string after, string? upTo = null)
    {
        var notes = new List<ReleaseNote>();
        if (releases.ValueKind != JsonValueKind.Array) return notes;
        foreach (var r in releases.EnumerateArray())
        {
            if (r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) continue;
            if (r.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) continue;
            var version = (r.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "").TrimStart('v', 'V');
            if (!IsVersion(version) || string.CompareOrdinal(version, after) <= 0) continue;
            if (upTo is not null && string.CompareOrdinal(version, upTo) > 0) continue;
            var body = (r.TryGetProperty("body", out var b) ? b.GetString() : null)?.Trim() ?? "";
            // Releases made without notes carry the release script's stock text, which says nothing about changes.
            if (body.Length == 0 || body.StartsWith($"Saddlebag {version}. Download", StringComparison.Ordinal)) body = "Small fixes and improvements.";
            DateTimeOffset? published = r.TryGetProperty("published_at", out var pa) && pa.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(pa.GetString(), null, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null;
            notes.Add(new ReleaseNote(version, published, body));
        }
        notes.Sort((x, y) => string.CompareOrdinal(y.Version, x.Version));
        return notes;
    }

    /// <summary>The first sentence of a note, short enough for a pop-up.</summary>
    public static string Gist(string note, int max = 150)
    {
        var line = note.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim().TrimStart('-', '*', ' ') ?? "";
        var stop = line.IndexOf(". ", StringComparison.Ordinal);
        if (stop > 0) line = line[..(stop + 1)];
        return line.Length <= max ? line : line[..(max - 1)].TrimEnd() + "…";
    }

    public static bool IsVersion(string v) =>
        DateTime.TryParseExact(v, "yyyy.MM.dd.HHmm", null, System.Globalization.DateTimeStyles.None, out _);
}
