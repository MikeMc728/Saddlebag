using System.IO;
using System.Text.Json;
using Saddlebag.Core;

namespace Saddlebag.Services;

/// <summary>Small UI preferences, kept in settings.json in the data folder.</summary>
public sealed class AppSettings
{
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1500;
    public double WindowHeight { get; set; } = 900;
    public bool WindowMaximized { get; set; }
    public double FolderPaneWidth { get; set; } = 240;
    public double ListPaneWidth { get; set; } = 760;
    public double ListPaneHeight { get; set; } = 360;

    /// <summary>Reader under the list (classic) or beside it.</summary>
    public bool ReaderBelow { get; set; } = true;
    public bool GroupConversations { get; set; }
    /// <summary>Look (see Themes.All) and, for the Windows 11 ones, the accent colour (Themes.Accents).</summary>
    public string Theme { get; set; } = "dark";
    public string Accent { get; set; } = "saddle";
    /// <summary>Message list: "Auto" (two lines when the reader is beside the list), "Columns" or "Cards".</summary>
    public string ListStyle { get; set; } = "Auto";
    /// <summary>List shows only unread mail (plus whatever you open while it's on).</summary>
    public bool UnreadOnly { get; set; }
    /// <summary>Inboxes: "All", "People" (contacts and anyone you've written to) or "Other" (everything else).</summary>
    public string InboxView { get; set; } = "All";
    public string SortColumn { get; set; } = "Date";
    public bool SortDescending { get; set; } = true;
    public Dictionary<string, double> ColumnWidths { get; set; } = new();

    public static readonly string[] DefaultColumns = ["Unread", "Flag", "Attach", "From", "Subject", "Account", "Date"];

    /// <summary>Visible list columns, in order.</summary>
    public List<string> Columns { get; set; } = DefaultColumns.ToList();

    /// <summary>Senders whose remote images load automatically.</summary>
    public List<string> TrustedSenders { get; set; } = new();

    /// <summary>Your answers to calendar invitations (event UID → ACCEPTED / TENTATIVE / DECLINED).</summary>
    public Dictionary<string, string> InviteResponses { get; set; } = new();

    /// <summary>Senders you unsubscribed from (lower-case address → when).</summary>
    public Dictionary<string, DateTime> Unsubscribed { get; set; } = new();

    /// <summary>Moving address checklist: "old address|sender group" → updated / not needed, and when.</summary>
    public Dictionary<string, AddressMoveMark> AddressMove { get; set; } = new();
    /// <summary>The address you're moving to (blank = the main address of your own mail server).</summary>
    public string AddressMoveTo { get; set; } = "";

    /// <summary>Searches kept in the folder list (see MailQuery for what a query can say).</summary>
    public List<SavedSearch> SavedSearches { get; set; } = new();
    /// <summary>The two example saved searches have been added once (deleting them keeps them gone).</summary>
    public bool SavedSearchesSeeded { get; set; }

    /// <summary>Ready-made replies: text you insert into a message from the Templates menu.</summary>
    public List<ReplyTemplate> Templates { get; set; } = new();

    /// <summary>Underline spelling mistakes while writing.</summary>
    public bool SpellCheck { get; set; } = true;

    public bool NotifyNewMail { get; set; } = true;
    /// <summary>Pop up only for mail from people you know (contacts and people you've written to).</summary>
    public bool NotifyOnlyContacts { get; set; }

    /// <summary>Seconds a sent message waits with an Undo button before it really goes (0 = send at once).</summary>
    public int UndoSendSeconds { get; set; } = 10;

    /// <summary>Use the graphics card for the app's own windows (off: some drivers leave them blank after sleep).</summary>
    public bool HardwareRendering { get; set; }
    /// <summary>The window's close button hides Saddlebag to the tray (it keeps checking mail); Exit in the tray menu quits.
    /// Minimise always stays on the taskbar.</summary>
    public bool CloseToTray { get; set; } = true;
    /// <summary>The "still running in the tray" note has been shown once.</summary>
    public bool TrayHintShown { get; set; }

    /// <summary>A daily zip of accounts (no passwords), settings, rules and contacts; see Backup.</summary>
    public bool BackupEnabled { get; set; } = true;
    public string BackupFolder { get; set; } = Backup.DefaultFolder;
    public DateTime? LastBackup { get; set; }
    /// <summary>Why the last try failed (null when it worked).</summary>
    public string? LastBackupError { get; set; }

    /// <summary>Your own Microsoft app ID (Entra app registration) for "Sign in with Microsoft", instead of the one built in.</summary>
    public string? MicrosoftClientId { get; set; }

    /// <summary>The version that ran last time: a different one means it was just updated (shows what changed).</summary>
    public string? LastRunVersion { get; set; }

    /// <summary>Show images embedded in emails (off by default). Remote images still need allowing.</summary>
    public bool ShowImages { get; set; }

    /// <summary>NaN (window position not set yet, auto-sized columns) must survive a save:
    /// plain JSON can't hold it, so it's written as "NaN".</summary>
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), JsonOptions) ?? new();
        }
        catch (Exception ex)
        {
            Log.Error("Reading settings", ex);
        }
        return new();
    }

    /// <summary>The settings as they'd be saved (for the backup).</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public void Save()
    {
        try
        {
            var tmp = AppPaths.SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(tmp, AppPaths.SettingsFile, true);
        }
        catch (Exception ex)
        {
            Log.Error("Saving settings", ex);
        }
    }

    public bool IsTrusted(string? address) =>
        address is not null && TrustedSenders.Contains(address, StringComparer.OrdinalIgnoreCase);
}

public sealed class AddressMoveMark
{
    public const string Updated = "updated", NotNeeded = "not-needed";
    public string Status { get; set; } = "";
    public DateTime At { get; set; }
}

public sealed class SavedSearch
{
    public string Name { get; set; } = "";
    public string Query { get; set; } = "";
}

public sealed class ReplyTemplate
{
    public string Name { get; set; } = "";
    /// <summary>The text as HTML (formatting kept).</summary>
    public string Html { get; set; } = "";
}
