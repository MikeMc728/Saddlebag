using System.Text.Json;
using System.Text.RegularExpressions;

namespace Saddlebag.Core.Import;

/// <summary>Reads Thunderbird's prefs.js (lines like user_pref("name", value);).</summary>
public sealed partial class ThunderbirdPrefs
{
    private readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);

    public static ThunderbirdPrefs Load(string prefsJsPath)
    {
        var prefs = new ThunderbirdPrefs();
        foreach (var line in File.ReadLines(prefsJsPath))
        {
            var m = PrefLine().Match(line);
            if (!m.Success) continue;
            var name = JsonSerializer.Deserialize<string>("\"" + m.Groups[1].Value + "\"")!;
            var raw = m.Groups[2].Value.Trim();
            object value;
            if (raw.StartsWith('"'))
            {
                try { value = JsonSerializer.Deserialize<string>(raw) ?? ""; }
                catch (JsonException) { value = raw.Trim('"'); }
            }
            else if (raw == "true") value = true;
            else if (raw == "false") value = false;
            else if (long.TryParse(raw, out var n)) value = n;
            else value = raw;
            prefs._values[name] = value;
        }
        return prefs;
    }

    public string? String(string name) => _values.TryGetValue(name, out var v) ? v as string ?? v.ToString() : null;

    public long? Int(string name) => _values.TryGetValue(name, out var v) && v is long n ? n : null;

    public bool? Bool(string name) => _values.TryGetValue(name, out var v) && v is bool b ? b : null;

    public IEnumerable<string> Names(string prefix) => _values.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal));

    [GeneratedRegex("""^\s*user_pref\("((?:[^"\\]|\\.)*)",\s*(.*)\);\s*$""")]
    private static partial Regex PrefLine();
}
