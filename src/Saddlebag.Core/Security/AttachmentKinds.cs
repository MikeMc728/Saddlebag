using System.Text.RegularExpressions;

namespace Saddlebag.Core.Security;

/// <summary>
/// What an attachment's name really means on Windows. Windows drops trailing dots and spaces when a file is saved,
/// so "invoice.exe." is stored, and runs, as invoice.exe: every check works on the name as it will be saved.
/// </summary>
public static partial class AttachmentKinds
{
    public const int MaxNameLength = 150;

    /// <summary>The name to save an attachment under: no folders, no characters Windows refuses, nothing Windows would
    /// quietly change (trailing dots and spaces), not a device name (CON, NUL, COM1...), and not too long.</summary>
    public static string SafeName(string? name)
    {
        name ??= "";
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.', ' ');
        if (name.Length == 0) return "attachment";
        if (DeviceName().IsMatch(name)) name = "_" + name;
        if (name.Length > MaxNameLength)
        {
            // Shorten the middle, keeping the extension, so a long name can't lose (or gain) its file type.
            var ext = Path.GetExtension(name);
            if (ext.Length > 20) ext = "";
            name = name[..(MaxNameLength - ext.Length)].TrimEnd('.', ' ') + ext;
        }
        return name;
    }

    /// <summary>The file type Windows will go by, e.g. ".exe" for "invoice.exe." (lower case, with the dot).</summary>
    public static string ExtensionOf(string? name) => Path.GetExtension(SafeName(name)).ToLowerInvariant();

    /// <summary>Programs and scripts: opening one runs it.</summary>
    public static bool IsProgram(string? name) => Programs.Contains(ExtensionOf(name));

    /// <summary>Disk images: opening one shows its files, which can be programs (a common way past checks).</summary>
    public static bool IsDiskImage(string? name) => DiskImages.Contains(ExtensionOf(name));

    public static bool IsWebPage(string? name) => WebPages.Contains(ExtensionOf(name));

    public static bool HasMacros(string? name) => Macros.Contains(ExtensionOf(name));

    public static readonly IReadOnlySet<string> Programs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".scr", ".bat", ".cmd", ".com", ".pif", ".js", ".jse", ".vbs", ".vbe", ".vb", ".wsf", ".wsh", ".ws", ".hta",
        ".ps1", ".psm1", ".msi", ".msp", ".msix", ".msixbundle", ".appx", ".appxbundle", ".appinstaller", ".lnk", ".jar",
        ".cpl", ".msc", ".reg", ".url", ".scf", ".chm", ".xll", ".application", ".appref-ms", ".settingcontent-ms", ".gadget",
    };
    public static readonly IReadOnlySet<string> WebPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".html", ".htm", ".shtml", ".xhtml", ".svg", ".mht", ".mhtml" };
    public static readonly IReadOnlySet<string> Macros = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".docm", ".xlsm", ".pptm", ".dotm", ".xltm", ".xlam" };
    public static readonly IReadOnlySet<string> DiskImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".iso", ".img", ".vhd", ".vhdx" };

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceName();
}
