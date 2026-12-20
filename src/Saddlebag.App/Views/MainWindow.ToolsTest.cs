using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Storage;
using Saddlebag.Core.Sync;
using Saddlebag.Services;
using Saddlebag.ViewModels;

namespace Saddlebag.Views;

/// <summary>
/// Testing aid (SADDLEBAG_TOOLSTEST=&lt;folder&gt;, with the windows placed off-screen): opens Clean up and Moving address,
/// prints the shown message to PDF, squeezes the toolbar and shows a row's hover buttons, saving pictures and a report.
/// Nothing is sent, deleted or unsubscribed. Moving and undo are only tried in a throwaway data folder (SADDLEBAG_DATA).
/// </summary>
public partial class MainWindow
{
    internal async Task RunToolsTestAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var r = new StringBuilder();
        void Line(string s) { r.AppendLine(s); File.WriteAllText(Path.Combine(dir, "report.txt"), r.ToString()); }
        async Task Until(Func<bool> done, int seconds)
        {
            for (var i = 0; i < seconds * 10 && !done(); i++) await Task.Delay(100);
        }

        try
        {
            // ---- a click on a piece of text (a Run) in a row must not crash the drag check
            var run = new System.Windows.Documents.Run("x");
            _ = new TextBlock(run);
            Line($"click on text: row action={IsRowAction(run)}, cell button={IsCellButton(run)} (no crash)");

            // ---- archive folder per account (found only; nothing is made)
            foreach (var a in AppServices.Accounts.All)
                Line($"archive for {a.Email}: {ArchiveFolderOf(a.Id)?.Path ?? "(none yet: would make \"Archive\")"}");

            // ---- clean up
            CleanupWindow.ShowFor(this);
            var c = CleanupWindow.Current!;
            await Until(() => c.SummaryText != "Counting…" && c.Shown.Count > 0, 60);
            await Until(() => c.Shown.Take(60).All(x => x.Probed), 60);
            Line("cleanup: " + c.SummaryText);
            foreach (var s in c.Shown.Take(15))
                Line($"  {s.Unread,5} / {s.Total,5}  {s.Address,-45} unsub={(s.CanUnsub ? s.Info!.Automatic ? "auto" : "web" : "-")}  last={s.LastText}");
            Line($"  with unsubscribe: {c.Shown.Count(x => x.Info is not null)} of {c.Shown.Count(x => x.Probed)} checked");
            await Task.Delay(500);
            App.Snapshot(c, Path.Combine(dir, "cleanup.png"));
            c.Close();

            // ---- moving address
            AddressMoveWindow.ShowFor(this);
            var m = AddressMoveWindow.Current!;
            await Until(() => !m.SummaryText.StartsWith("Looking", StringComparison.Ordinal) && m.SummaryText.Length > 0, 60);
            Line("move: " + m.SummaryText);
            string? query = null;
            foreach (var s in m.Shown.Take(15))
                Line($"  {s.Total,5}  {s.Name,-50} {s.Detail}  last={s.LastText}");
            Line("  age of the mail: " + m.FreshnessText);
            Line($"  look done already: {m.Shown.Count(x => x.LooksDone)}; ticked before: {m.Shown.Count(x => x.IsUpdated)}");
            foreach (var s in m.Shown.Where(x => x.LooksDone).Take(40))
                Line($"    {s.Name,-40} {s.Note}");
            foreach (var s in m.Shown.Where(x => x.Note.StartsWith("Writes", StringComparison.Ordinal)).Take(20)) Line($"    both: {s.Name,-40} last to old {s.LastText}");
            foreach (var s in m.Shown.Where(x => x.IsUpdated).Take(3)) Line($"    ticked: {s.Name,-40} {s.Note}");
            await Task.Delay(500);
            App.Snapshot(m, Path.Combine(dir, "move-before.png"));
            if (m.Shown.Count(x => !x.IsDone) > 1)
            {
                var first = m.Shown.First(x => !x.IsDone);
                m.Press("updated", first);
                Line($"  ticked '{first.Name}': updated={first.IsUpdated} note='{first.Note}' wroteAgain={first.WroteAgain}");
                // Pretend it was ticked before their last mail: should be flagged.
                AppServices.Settings.AddressMove[(first.OldAddress + "|" + first.Group).ToLowerInvariant()].At = first.Last.LocalDateTime.AddDays(-1);
                m.Refill();
                Line($"  backdated tick: wroteAgain={first.WroteAgain} note='{first.Note}'");
                var second = m.Shown.First(x => x != first && !x.IsDone);
                m.Press("skip", second);
                Line($"  not needed '{second.Name}': {second.IsNotNeeded} note='{second.Note}'");
                Line("  " + m.SummaryText);
                query = first.Query;
            }
            await Task.Delay(500);
            App.Snapshot(m, Path.Combine(dir, "move.png"));
            m.Close();
            if (query is not null) Line($"  search '{query}': {AppServices.Index.Search(query).Count} messages");

            // ---- print the first message to PDF
            if (_messages.Count > 0)
            {
                MessageList.SelectedItem = _messages[0];
                await Until(() => _shown is not null && Reader.CoreWebView2 is not null && Reader.Visibility == Visibility.Visible, 20);
                await Task.Delay(1500);
                using (var png = File.Create(Path.Combine(dir, "reader.png")))
                    await Reader.CoreWebView2!.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, png);
                var pdf = Path.Combine(dir, "print.pdf");
                var ok = Reader.CoreWebView2 is not null && await Reader.CoreWebView2.PrintToPdfAsync(pdf);
                Line($"print: {(ok ? "PDF saved" : "failed")} for '{_shown?.Subject}'");

                // ---- a row's hover buttons (forced visible; a test can't move the mouse)
                if (MessageList.ItemContainerGenerator.ContainerFromIndex(0) is ListViewItem row &&
                    row.Template?.FindName("Actions", row) is FrameworkElement actions)
                {
                    actions.Visibility = Visibility.Visible;
                    Line("hover buttons: found in the row template");
                }
                else Line("hover buttons: NOT found");
            }
            await Task.Delay(500);
            App.Snapshot(this, Path.Combine(dir, "main.png"));

            // ---- narrow window: labels go
            Width = 1000;
            await Task.Delay(1500);
            Line($"toolbar at {ToolbarDock.ActualWidth:0}px: level={_toolsLevel} (full width needs {_toolsFullWidth:0}px, right names {_rightLabelsWidth:0}px, left names {_leftLabelsWidth:0}px)");
            App.Snapshot(this, Path.Combine(dir, "main-narrow.png"));
            Width = 1700;
            await Task.Delay(1500);
            Line($"toolbar at {ToolbarDock.ActualWidth:0}px: level={_toolsLevel}");

            // ---- pop-ups only for known people
            foreach (var x in _messages.Take(8))
                Line($"known sender? {AppServices.Index.IsContact(x.Row.FromAddress),-5} {x.Row.FromAddress}");

            // ---- undo, with mail that is only on this PC (nothing to reach); in a throwaway data folder only
            if (Environment.GetEnvironmentVariable("SADDLEBAG_DATA") is { Length: > 0 })
            {
                await TestInboxSplitAsync(dir, Line);
                await TestUndoAsync(dir, Line);
                await TestBouncesAsync(dir, Line);
                await TestBackupAsync(dir, Line);
            }

            Line("DONE");
        }
        catch (Exception ex)
        {
            Line("FAILED: " + ex);
        }
    }

    private async Task TestInboxSplitAsync(string dir, Action<string> line)
    {
        var known = AppServices.Index.KnownAddresses();
        line($"inbox split: {known.Count} known addresses, own addresses left out: " +
             string.Join(", ", AppServices.Accounts.All.Select(a => $"{a.Email}={!known.Contains(a.Email)}")));
        var unified = _roots.First(n => n.Kind == FolderNodeKind.Unified);
        unified.IsSelected = true;
        _currentNode = unified;
        var counts = new Dictionary<string, int>();
        foreach (var (name, button) in new[] { ("All", SplitAll), ("People", SplitPeople), ("Other", SplitOther) })
        {
            button.IsChecked = true;
            await Task.Delay(1200);
            counts[name] = _messages.Count;
            var mixed = name switch
            {
                "People" => _messages.Count(m => !m.Rows.Any(r => known.Contains(r.FromAddress))),
                "Other" => _messages.Count(m => m.Rows.Any(r => known.Contains(r.FromAddress))),
                _ => 0,
            };
            line($"  {name,-6}: {_messages.Count,5} shown, wrong side={mixed}, setting={AppServices.Settings.InboxView}, " +
                 $"counts People='{PeopleCount.Text}' Other='{OtherCount.Text}', status '{CountText.Text}'");
            App.Snapshot(this, Path.Combine(dir, $"split-{name.ToLowerInvariant()}.png"));
        }
        line($"  People + Other = All: {counts["People"] + counts["Other"] == counts["All"]}");

        // The choice sticks when coming back, and the buttons only show for inboxes.
        SplitPeople.IsChecked = true;
        await Task.Delay(800);
        var sent = AppServices.Accounts.All.Select(a => AppServices.Index.FindFolderByRole(a.Id, FolderRoles.Sent)).FirstOrDefault(f => f is not null);
        if (sent is not null)
        {
            GoTo(sent.Id, null);
            await Task.Delay(1200);
            line($"  in {sent.Path}: buttons shown={InboxSplitPanel.Visibility == Visibility.Visible}, list={_messages.Count}");
        }
        unified.IsSelected = true;
        _currentNode = unified;
        LoadMessages();
        await Task.Delay(800);
        line($"  back in All inboxes: People still chosen={SplitPeople.IsChecked == true}, shown={_messages.Count}");
        SearchBox.Text = "invoice";
        await Task.Delay(1500);
        line($"  while searching: buttons shown={InboxSplitPanel.Visibility == Visibility.Visible}");
        SearchBox.Text = "";
        SplitAll.IsChecked = true;
        await Task.Delay(800);
    }

    private async Task TestBouncesAsync(string dir, Action<string> line)
    {
        // The scan at start runs in the background: give it a moment.
        List<MessageRow> reports = [];
        for (var i = 0; i < 100; i++)
        {
            reports = AppServices.Index.Search("Undelivered").Concat(AppServices.Index.Search("Delivery Status Notification"))
                .Where(r => AppServices.Index.BounceReportOf(r.Id).Count > 0).DistinctBy(r => r.Id).ToList();
            if (reports.Count > 0) break;
            await Task.Delay(200);
        }
        line($"bounces: {reports.Count} reports read");
        MessageRow? sentOne = null;
        foreach (var r in reports.OrderByDescending(r => r.Date))
            foreach (var b in AppServices.Index.BounceReportOf(r.Id))
            {
                var original = b.OriginalMessageId is { } id ? AppServices.Index.FindByMessageId(id) : null;
                sentOne ??= original is { Bounced: true } ? original : null;
                line($"  {r.Date:d MMM yyyy}  to @{b.Recipient.Split('@')[^1]}  {b.Status}  your mail found: {(original is null ? "no" : $"yes, in {original.FolderName}, marked={original.Bounced}")}");
                line($"     {b.Reason}");
            }
        if (reports.Count == 0) return;

        async Task Open(MessageRow row, string png)
        {
            GoTo(row.FolderId, row.LocationId);
            await Task.Delay(2500);
            line($"  opened '{row.Subject}' ({row.FolderName}): panel shown={BouncePanel.Visibility == Visibility.Visible}, list mark={(MessageList.SelectedItem as MessageItem)?.IsBounced}");
            App.Snapshot(this, Path.Combine(dir, png));
        }
        await Open(reports.OrderByDescending(r => r.Date).First(), "bounce-report.png");
        if (sentOne is not null) await Open(sentOne, "bounce-sent.png");

        var report = reports.OrderByDescending(r => r.Date).First();
        StatusText.Text = "";
        var announced = AnnounceBounces(AppServices.Accounts.Get(report.AccountId)!, [report]);
        line($"  as new mail: announced={announced.Count}, status bar says '{StatusText.Text}'");
        var normal = AppServices.Index.ListFolder(report.FolderId, 5).Where(r => AppServices.Index.BounceReportOf(r.Id).Count == 0).Take(2).ToList();
        line($"  ordinary mail isn't announced: {AnnounceBounces(AppServices.Accounts.Get(report.AccountId)!, normal).Count == 0}");
    }

    private async Task TestBackupAsync(string dir, Action<string> line)
    {
        var s = AppServices.Settings;
        var root = Path.Combine(dir, "backups");
        s.BackupFolder = root;
        var pcDir = Backup.FolderFor(root);
        Directory.CreateDirectory(pcDir);
        for (var i = 0; i < 33; i++) File.WriteAllText(Path.Combine(pcDir, $"saddlebag-2020-01-{i + 1:00}-000000.zip"), "old");
        var error = await RunBackupAsync();
        var zips = Directory.GetFiles(pcDir, "*.zip").Order().ToList();
        line($"backup: error={error ?? "none"}, zips kept={zips.Count} (oldest {Path.GetFileName(zips[0])}), last={s.LastBackup:HH:mm:ss}");
        var newest = zips[^1];
        using (var zip = System.IO.Compression.ZipFile.OpenRead(newest))
            foreach (var e in zip.Entries) line($"  {e.FullName,-40} {e.Length,8:N0} bytes");
        line($"  has secrets: {File.ReadAllText(newest).Contains("secrets")}, size {new FileInfo(newest).Length:N0}");

        // Restore: take a contact away and change a setting, then put the backup back.
        var contacts = AppServices.Index.ListContacts();
        var victim = contacts.First(c => c.Emails.Count > 0);
        AppServices.Index.DeleteContact(victim.Id);
        var before = Backup.Inspect(newest);
        line($"restore check: {before.Contacts} contacts in it, {before.NewContacts} not here (expect 1), accounts known={before.AccountsKnown.Count} added={before.AccountsAdded.Count}, rules={before.RuleFiles}, from {before.FromPc}");
        var added = Backup.Restore(newest);
        line($"  restored {added} contact(s); back: {AppServices.Index.FindContactByEmail(victim.Emails[0]) is not null}; total {AppServices.Index.ListContacts().Count} (was {contacts.Count})");
        line($"  a second restore adds {Backup.Restore(newest)}");
        var pending = Path.Combine(Core.AppPaths.DataRoot, "restore-pending");
        line($"  waiting for restart: {string.Join(", ", Directory.GetFiles(pending, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(pending, p)))}");
        var settingsBefore = File.ReadAllText(Core.AppPaths.SettingsFile);
        File.WriteAllText(Core.AppPaths.SettingsFile, settingsBefore.Replace("\"Theme\": \"dark\"", "\"Theme\": \"light\""));
        Backup.ApplyPendingRestore();
        line($"  after the restart step: settings back={File.ReadAllText(Core.AppPaths.SettingsFile).Contains("\"Theme\": \"dark\"")}, pending gone={!Directory.Exists(pending)}, accounts={new AccountStore().All.Count}");
    }

    private async Task TestUndoAsync(string dir, Action<string> line)
    {
        var local = AppServices.Accounts.All.FirstOrDefault(a => a.Kind == AccountKind.Local);
        var folders = local is null ? [] : AppServices.Index.GetFolders(local.Id).Where(f => f.Role is not (FolderRoles.Trash or FolderRoles.Junk)).ToList();
        var from = folders.FirstOrDefault(f => AppServices.Index.ListFolder(f.Id, 3).Count == 3);
        var to = folders.FirstOrDefault(f => f.Id != from?.Id);
        if (from is null || to is null) { line("undo: no local folders to test with"); return; }

        int InFrom(List<MessageRow> rows) => rows.Count(r => AppServices.Index.GetLocations(r.Id).Any(l => l.FolderId == from.Id));
        Button? UndoButton() => UndoHost.Children.OfType<StackPanel>().SelectMany(p => p.Children.OfType<Button>()).FirstOrDefault(b => b.Content is "Undo");

        async Task RoundTrip(string what, string done, Func<Task<List<MovedMessage>>> action, bool withButton)
        {
            var rows = AppServices.Index.ListFolder(from.Id, 3);
            var ok = await RunUndoableAsync(what, done, action);
            var left = InFrom(rows);
            var shown = UndoButton() is not null;
            if (withButton) { await Task.Delay(700); App.Snapshot(this, Path.Combine(dir, "undo.png")); }
            if (withButton) UndoButton()?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            else await UndoLastMoveAsync();
            for (var i = 0; i < 50 && StatusText.Text is "" or "Putting it back…"; i++) await Task.Delay(100);
            line($"undo ({what}, {(withButton ? "button" : "Ctrl+Z")}): ran={ok}, left behind={left}, button shown={shown}, back={InFrom(rows)} of 3, says '{StatusText.Text}', button gone={UndoButton() is null}");
        }

        var picked = AppServices.Index.ListFolder(from.Id, 3);
        await RoundTrip("Moving", "Moved 3 messages", () => AppServices.Actions.MoveAsync(picked, to), true);
        await Task.Delay(300);
        picked = AppServices.Index.ListFolder(from.Id, 3);
        await RoundTrip("Moving again", "Moved 3 messages", () => AppServices.Actions.MoveAsync(picked, to), false);
        await UndoLastMoveAsync();
        line($"undo with nothing left to undo: '{StatusText.Text}'");
        var fine = await RunUndoableAsync("Moving", "Moved", () => Task.FromException<List<MovedMessage>>(new IOException("the server is away")));
        line($"a move that fails: ran={fine}, says '{StatusText.Text}', button gone={UndoButton() is null}");
    }
}

/// <summary>
/// Testing aid (SADDLEBAG_CONTACTSTEST=&lt;folder&gt;, throwaway SADDLEBAG_DATA whose sync account points at a test
/// CardDAV server): shows Settings > Contacts sync, syncs, then edits a contact here and waits for the automatic sync.
/// </summary>
public partial class MainWindow
{
    internal async Task RunContactsTestAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var r = new StringBuilder();
        void Line(string s) { r.AppendLine(s); File.WriteAllText(Path.Combine(dir, "report.txt"), r.ToString()); }
        try
        {
            if (Environment.GetEnvironmentVariable("SADDLEBAG_DATA") is not { Length: > 0 }) { Line("refused: only in a throwaway SADDLEBAG_DATA"); return; }
            Line("sync account: " + (ContactsAccount?.ToString() ?? "(none)"));
            Line("first: " + await RunContactSyncAsync(dryRun: false, allowManyDeletes: false));
            Line("again: " + await RunContactSyncAsync(dryRun: false, allowManyDeletes: false));

            var c = AppServices.Index.ListContacts().First(x => x.DisplayName == "Test Person");
            c.Notes = "Edited in the app test " + DateTime.Now.ToString("HH:mm:ss");
            AppServices.Index.SaveContact(c);
            ContactsEdited();
            Line("edited Test Person; waiting for the automatic sync");
            var before = LastContactSync(ContactsAccount!)?.At;
            for (var i = 0; i < 600 && LastContactSync(ContactsAccount!)?.At == before; i++) await Task.Delay(100);
            Line("automatic: " + (LastContactSync(ContactsAccount!)?.What ?? "(didn't run)"));

            SettingsWindow.ShowFor(this, "contacts");
            await Task.Delay(2500);
            if (OwnedWindows.OfType<SettingsWindow>().FirstOrDefault() is { } sw) { App.Snapshot(sw, Path.Combine(dir, "settings.png")); sw.Close(); }
            Line("done");
        }
        catch (Exception ex) { Line("FAILED: " + ex); }
    }
}
