using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace Saddlebag.Services;

/// <summary>
/// What Windows starts Saddlebag to do: write to an email link (mailto:), open a saved email (.eml), or a taskbar
/// task (--compose, --get-mail). When Saddlebag is already running, the new copy hands the request over through a
/// pipe only this Windows user can reach, then exits.
/// </summary>
public static class AppRequests
{
    public const string Compose = Core.LaunchRequest.Compose;
    public const string GetMail = Core.LaunchRequest.GetMail;

    public static string? FromArgs(IEnumerable<string> args) => Core.LaunchRequest.FromArgs(args);
    public static string? Normalise(string? a) => Core.LaunchRequest.Normalise(a);

    private static string PipeName(string key) => "Saddlebag-requests-" + key;

    /// <summary>Hands a request to the copy that's running. False if it couldn't be reached.</summary>
    public static bool Send(string key, string request)
    {
        try
        {
            // Lets the running copy bring its window to the front (Windows only allows that to the app you clicked).
            AllowSetForegroundWindow(-1);
            using var pipe = new NamedPipeClientStream(".", PipeName(key), PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(3000);
            var bytes = Encoding.UTF8.GetBytes(request);
            pipe.Write(bytes);
            pipe.Flush();
            return true;
        }
        catch (Exception ex)
        {
            Log.Info("Handing over to the running copy: " + ex.Message);
            return false;
        }
    }

    /// <summary>Listens for requests from later copies, on a background thread, for as long as the app runs.</summary>
    public static void Listen(string key, Action<string> onRequest)
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(PipeName(key), PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                    pipe.WaitForConnection();
                    using var ms = new MemoryStream();
                    var buf = new byte[8192];
                    int n;
                    while ((n = pipe.Read(buf)) > 0 && ms.Length < 64_000) ms.Write(buf, 0, n);
                    if (Normalise(Encoding.UTF8.GetString(ms.ToArray())) is { } request) onRequest(request);
                }
                catch (Exception ex)
                {
                    Log.Info("Request pipe: " + ex.Message);
                    Thread.Sleep(1000);
                }
            }
        }) { IsBackground = true, Name = "Saddlebag request listener" };
        t.Start();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
