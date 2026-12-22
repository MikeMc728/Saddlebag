using System.IO;
using System.Windows;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>What Windows asked for (see AppRequests): an email link, a saved email, or a taskbar task.</summary>
public partial class MainWindow
{
    internal void HandleRequest(string request)
    {
        try
        {
            if (request.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                Log.Info("Email link opened from Windows");
                Front(ComposeWindow.FromMailto(request, CurrentAccount()));
            }
            else if (request == AppRequests.Compose) Front(ComposeWindow.New(CurrentAccount()));
            else if (request == AppRequests.GetMail)
            {
                AppServices.Sync.SyncNow();
                StatusText.Text = "Checking all accounts…";
            }
            else if (request.EndsWith(".eml", StringComparison.OrdinalIgnoreCase) && File.Exists(request))
            {
                Log.Info("Saved email opened from Windows");
                EmlWindow.Open(this, request);
            }
        }
        catch (Exception ex) { Log.Error("Request from Windows", ex); }
    }

    private static void Front(Window w)
    {
        w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }
}
