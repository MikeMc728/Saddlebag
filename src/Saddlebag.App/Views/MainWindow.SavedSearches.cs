using System.Windows;
using Saddlebag.Core.Storage;
using Saddlebag.Services;
using Saddlebag.ViewModels;

namespace Saddlebag.Views;

/// <summary>Saved searches: searches kept at the bottom of the folder list, filled fresh each time you open one.</summary>
public partial class MainWindow
{
    private void SeedSavedSearches()
    {
        var s = AppServices.Settings;
        if (s.SavedSearchesSeeded) return;
        s.SavedSearches.Add(new SavedSearch { Name = "Unread from my contacts", Query = "is:unread from:contacts" });
        s.SavedSearches.Add(new SavedSearch { Name = "Flagged, last month", Query = "is:flagged newer:30d" });
        s.SavedSearchesSeeded = true;
        s.Save();
    }

    private void AddSavedSearchNodes(HashSet<string> expanded, bool firstBuild)
    {
        var list = AppServices.Settings.SavedSearches;
        var root = new FolderNode { Kind = FolderNodeKind.SavedSearches, Name = "Saved searches", Selectable = false };
        foreach (var s in list)
            root.Children.Add(new FolderNode { Kind = FolderNodeKind.Search, Name = s.Name, Query = s.Query });
        root.IsExpanded = firstBuild || expanded.Contains(NodeKey(root));
        _roots.Add(root);
    }

    private static int SearchUnread(string query)
    {
        try { return AppServices.Index.Search(query).Count(r => !r.Flags.HasFlag(MailFlags.Seen)); }
        catch (Exception ex) { Log.Error($"Saved search '{query}'", ex); return 0; }
    }

    private void SaveSearch_Click(object sender, RoutedEventArgs e)
    {
        var query = SearchBox.Text.Trim();
        if (query.Length == 0) return;
        var name = InputDialog.Ask(this, "Save search", "Name in the folder list:", query);
        if (string.IsNullOrWhiteSpace(name)) return;
        var s = AppServices.Settings;
        s.SavedSearches.RemoveAll(x => x.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        s.SavedSearches.Add(new SavedSearch { Name = name.Trim(), Query = query });
        s.Save();
        BuildTree();
        OpenSavedSearch(name.Trim());
    }

    private void OpenSavedSearch(string name)
    {
        var root = _roots.FirstOrDefault(r => r.Kind == FolderNodeKind.SavedSearches);
        if (root is null) return;
        root.IsExpanded = true;
        if (root.Children.FirstOrDefault(c => c.Name == name) is { } node)
            Dispatcher.BeginInvoke(() => node.IsSelected = true, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void FillSavedSearchMenu(FolderNode node, Action<string, Action, bool> add)
    {
        if (node.Kind == FolderNodeKind.Search)
        {
            add("Mark all as read", () => MarkAllRead(node), node.Unread > 0);
            add("Rename…", () => EditSavedSearch(node, rename: true), true);
            add("Change what it searches for…", () => EditSavedSearch(node, rename: false), true);
            add("Remove from the list", () => RemoveSavedSearch(node), true);
        }
        else add("New saved search…", NewSavedSearch, true);
    }

    private void NewSavedSearch()
    {
        var query = InputDialog.Ask(this, "New saved search", "Search for (e.g. is:unread from:anna, or has:attachment newer:7d):");
        if (string.IsNullOrWhiteSpace(query)) return;
        SearchBox.Text = query.Trim();
        SaveSearch_Click(this, new RoutedEventArgs());
    }

    private void EditSavedSearch(FolderNode node, bool rename)
    {
        var s = AppServices.Settings;
        var entry = s.SavedSearches.FirstOrDefault(x => x.Name == node.Name);
        if (entry is null) return;
        var value = rename ? InputDialog.Ask(this, "Rename saved search", "New name:", entry.Name)
                           : InputDialog.Ask(this, "Saved search", "Search for:", entry.Query);
        if (string.IsNullOrWhiteSpace(value)) return;
        if (rename) entry.Name = value.Trim(); else entry.Query = value.Trim();
        s.Save();
        BuildTree();
        OpenSavedSearch(entry.Name);
    }

    private void RemoveSavedSearch(FolderNode node)
    {
        AppServices.Settings.SavedSearches.RemoveAll(x => x.Name == node.Name);
        AppServices.Settings.Save();
        if (_currentNode == node) _currentNode = null;
        BuildTree();
        if (_currentNode is null && _roots.FirstOrDefault() is { } first) first.IsSelected = true;
    }
}
