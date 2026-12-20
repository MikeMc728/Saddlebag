using System.Runtime.CompilerServices;

namespace Saddlebag.Core.Tests;

/// <summary>Points Saddlebag's data folder at a throwaway folder before any test touches it: tests never see real mail or accounts.</summary>
internal static class TestSetup
{
    public static string DataRoot { get; } = Path.Combine(Path.GetTempPath(), "saddlebag-tests-" + Guid.NewGuid().ToString("N")[..8]);

    [ModuleInitializer]
    internal static void Init() => Environment.SetEnvironmentVariable("SADDLEBAG_DATA", DataRoot);

    public static string NewDir()
    {
        var d = Path.Combine(DataRoot, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }
}
