namespace Saddlebag.Core;

/// <summary>
/// What Windows can start Saddlebag to do, from its command line: write to an email link (mailto:), open a saved
/// email (.eml), or a taskbar task. Anything else is ignored.
/// </summary>
public static class LaunchRequest
{
    public const string Compose = "--compose";
    public const string GetMail = "--get-mail";

    /// <summary>The first request among the arguments, if any.</summary>
    public static string? FromArgs(IEnumerable<string> args) => args.Select(Normalise).FirstOrDefault(r => r is not null);

    /// <summary>A request in its usual form (an .eml as its full path), or null if it isn't one.</summary>
    public static string? Normalise(string? a)
    {
        a = a?.Trim().Trim('"').Trim();
        if (string.IsNullOrEmpty(a) || a.Length > 32_000) return null;
        if (a.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) return a;
        if (a.Equals(Compose, StringComparison.OrdinalIgnoreCase)) return Compose;
        if (a.Equals(GetMail, StringComparison.OrdinalIgnoreCase)) return GetMail;
        try
        {
            if (a.EndsWith(".eml", StringComparison.OrdinalIgnoreCase) && File.Exists(a)) return Path.GetFullPath(a);
        }
        catch (Exception) { /* not a usable path */ }
        return null;
    }
}
