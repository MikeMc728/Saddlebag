using Saddlebag.Core.Sync;
using Saddlebag.Services;
using Saddlebag.ViewModels;
using WinForms = System.Windows.Forms;

namespace Saddlebag.Views;

/// <summary>A mailbox running out of space: a line under the account, and a pop-up once per session.</summary>
public partial class MainWindow
{
    /// <summary>Accounts already warned this session, and at which level (1 nearly full, 2 full).</summary>
    private readonly Dictionary<string, int> _quotaWarned = new();

    private static void ShowQuota(FolderNode node, MailboxQuota quota)
    {
        node.Quota = quota.Warning;
        node.QuotaIsError = quota.IsFull;
        node.QuotaTip = $"Mailbox: {quota.Describe()}. Delete or archive old mail with big attachments to free space.";
    }

    private void OnQuota(string accountId, MailboxQuota quota)
    {
        var node = _roots.FirstOrDefault(r => r.AccountId == accountId && r.Kind == FolderNodeKind.Account);
        if (node is not null) ShowQuota(node, quota);

        var level = quota.IsFull ? 2 : quota.IsWarning ? 1 : 0;
        if (level == 0) { _quotaWarned.Remove(accountId); return; }
        if (_quotaWarned.TryGetValue(accountId, out var was) && was >= level) return;
        _quotaWarned[accountId] = level;

        var account = AppServices.Accounts.Get(accountId);
        var text = $"{account}: mailbox {(level == 2 ? "full" : "nearly full")}, {quota.Describe()}.";
        Log.Info(text);
        StatusText.Text = text + (level == 2 ? " New mail may bounce until you free some space." : "");
        _tray?.ShowBalloonTip(8000, level == 2 ? $"{account}: mailbox full" : $"{account}: mailbox nearly full",
            $"{quota.Describe()}.\n" + (level == 2 ? "New mail may bounce back to the sender until you free some space." : "Free some space before new mail starts bouncing."),
            WinForms.ToolTipIcon.Warning);
    }
}
