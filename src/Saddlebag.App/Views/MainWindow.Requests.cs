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
                MessageWindow.OpenFile(this, request);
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

    /// <summary>The selected message in a window of its own (double-click or Enter); a draft opens in the editor instead.</summary>
    private void OpenSelectedInWindow()
    {
        if (MessageList.SelectedItem is not ViewModels.MessageItem item) return;
        if (item.Row.FolderRole == Core.Storage.FolderRoles.Drafts) { OpenSelectedDraft(); return; }
        try
        {
            var mime = AppServices.Actions.LoadMessage(item.Row);
            var findings = CheckMessage(item, mime);
            // Same rule as the reading pane: a trusted sender's pictures load, unless the message may be forged.
            var danger = findings.Any(f => f.Level == Core.Security.CheckLevel.Danger);
            var allow = _remoteAllowedFor == item.Row.Id || (!danger && AppServices.Settings.IsTrusted(item.Row.FromAddress));
            MessageWindow.Open(this, item, allow, findings);
        }
        catch (FileNotFoundException) { StatusText.Text = "That message's file is missing from the store; it will be downloaded again on the next sync."; }
        catch (Exception ex) { Log.Error("Open in window", ex); StatusText.Text = "Couldn't open message: " + ex.Message; }
    }

    internal void ArchiveFromWindow(ViewModels.MessageItem item) => ArchiveItems([item]);
    internal void DeleteFromWindow(ViewModels.MessageItem item) => DeleteItems([item]);
}
