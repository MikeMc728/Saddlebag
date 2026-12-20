using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Saddlebag.Core;
using Saddlebag.Core.Storage;
using Saddlebag.Services;
using Saddlebag.ViewModels;

namespace Saddlebag.Views;

/// <summary>
/// Drag and drop: messages onto a folder (move), a folder onto a folder or account (move the folder),
/// and messages out to Explorer or the desktop (as .eml files).
/// </summary>
public partial class MainWindow
{
    private const string MessagesFormat = "Saddlebag.Messages";
    private const string FolderFormat = "Saddlebag.Folder";

    private Point? _listDragStart;
    private Point? _treeDragStart;
    private MessageItem? _pressedSelected;
    private FolderNode? _dragFolderNode;
    private List<MessageItem>? _draggedMessages;
    private FolderNode? _dropNode;
    private DateTime _dropNodeSince;

    // ------------------------------------------------------- dragging messages

    private void MessageList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _listDragStart = null;
        _pressedSelected = null;
        var row = Ancestor<ListViewItem>(e.OriginalSource as DependencyObject);
        if (row?.DataContext is not MessageItem item || IsRowAction(e.OriginalSource)) return;
        _listDragStart = e.GetPosition(MessageList);
        // Pressing on one of several selected rows would normally drop the others from the
        // selection before a drag can start; keep them, and settle it on mouse up if no drag happened.
        if (row.IsSelected && MessageList.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None && !IsCellButton(e.OriginalSource))
        {
            _pressedSelected = item;
            e.Handled = true;
            MessageList.Focus();
        }
    }

    private void MessageList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressedSelected is { } item)
        {
            MessageList.SelectedItems.Clear();
            MessageList.SelectedItem = item;
        }
        _pressedSelected = null;
        _listDragStart = null;
    }

    private void MessageList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_listDragStart is not { } start || e.LeftButton != MouseButtonState.Pressed || !PastThreshold(start, e.GetPosition(MessageList))) return;
        _listDragStart = null;
        _pressedSelected = null;
        var items = Selected();
        if (items.Count == 0) return;

        var data = new DataObject();
        data.SetData(MessagesFormat, "1");
        // Explorer and the desktop get .eml copies (kept to a sensible number).
        var files = items.Count <= 50 ? ExportForDrag(items) : [];
        if (files.Count > 0) data.SetData(DataFormats.FileDrop, files.ToArray());

        _draggedMessages = items;
        try { DragDrop.DoDragDrop(MessageList, data, DragDropEffects.Move | DragDropEffects.Copy); }
        finally
        {
            _draggedMessages = null;
            ClearDropTarget();
        }
    }

    /// <summary>A press on one of a row's hover buttons (archive, read, delete): not a drag or a selection.</summary>
    private static bool IsRowAction(object source)
    {
        for (var d = source as DependencyObject; d is not null and not ListViewItem; d = ParentOf(d))
            if (d is System.Windows.Controls.Primitives.ButtonBase) return true;
        return false;
    }

    /// <summary>Visual parent, or the logical one for text pieces (a Run in a TextBlock isn't a Visual).</summary>
    private static DependencyObject? ParentOf(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    private static bool IsCellButton(object source)
    {
        for (var d = source as DependencyObject; d is not null and not ListViewItem; d = ParentOf(d))
            if (d is Border { Cursor: not null } b && b.Cursor == Cursors.Hand) return true;
        return false;
    }

    /// <summary>Writes the messages as .eml files in a fresh temp folder, named after their subjects.</summary>
    private static List<string> ExportForDrag(List<MessageItem> items)
    {
        var files = new List<string>();
        try
        {
            var dir = Path.Combine(AppPaths.TempDir, "drag", Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            foreach (var row in items.SelectMany(i => i.Rows).DistinctBy(r => r.Id))
            {
                var name = string.Concat((row.Subject.Trim().Length > 0 ? row.Subject.Trim() : "message").Split(Path.GetInvalidFileNameChars()));
                if (name.Length > 80) name = name[..80].Trim();
                var path = Path.Combine(dir, name + ".eml");
                for (int n = 2; File.Exists(path); n++) path = Path.Combine(dir, $"{name} ({n}).eml");
                File.Copy(AppServices.Blobs.PathFor(row.Blob), path);
                files.Add(path);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Preparing dragged messages", ex);
        }
        return files;
    }

    // -------------------------------------------------------- dragging folders

    private void FolderTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragFolderNode = Ancestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext as FolderNode;
        _treeDragStart = _dragFolderNode is { Kind: FolderNodeKind.Folder, Role: null } ? e.GetPosition(FolderTree) : null;
    }

    private void FolderTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_treeDragStart is not { } start || _dragFolderNode is null || e.LeftButton != MouseButtonState.Pressed ||
            !PastThreshold(start, e.GetPosition(FolderTree))) return;
        _treeDragStart = null;
        var data = new DataObject();
        data.SetData(FolderFormat, "1");
        try { DragDrop.DoDragDrop(FolderTree, data, DragDropEffects.Move); }
        finally
        {
            _dragFolderNode = null;
            ClearDropTarget();
        }
    }

    // ------------------------------------------------------------- dropping

    private void FolderTree_DragOver(object sender, DragEventArgs e)
    {
        var node = Ancestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext as FolderNode;
        var ok = node is not null && (e.Data.GetDataPresent(MessagesFormat) ? CanDropMessages(node) : e.Data.GetDataPresent(FolderFormat) && CanDropFolder(node));
        e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        SetDropTarget(ok ? node : null);

        // Hovering over a closed folder opens it, so you can drop into its sub-folders.
        if (node is not null && node != _dropNode) { _dropNode = node; _dropNodeSince = DateTime.UtcNow; }
        else if (node is { IsExpanded: false, Children.Count: > 0 } && DateTime.UtcNow - _dropNodeSince > TimeSpan.FromMilliseconds(700))
            node.IsExpanded = true;

        // Scroll when near the top or bottom edge.
        if (Descendant<ScrollViewer>(FolderTree) is { } sv)
        {
            var y = e.GetPosition(FolderTree).Y;
            if (y < 24) sv.LineUp();
            else if (y > FolderTree.ActualHeight - 24) sv.LineDown();
        }
    }

    private void FolderTree_DragLeave(object sender, DragEventArgs e) => ClearDropTarget();

    private async void FolderTree_Drop(object sender, DragEventArgs e)
    {
        var node = Ancestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext as FolderNode;
        ClearDropTarget();
        e.Handled = true;
        if (node is null) return;

        if (e.Data.GetDataPresent(MessagesFormat) && _draggedMessages is { } items && CanDropMessages(node) &&
            AppServices.Index.GetFolder(node.FolderId!.Value) is { } dest)
        {
            e.Effects = DragDropEffects.Move;
            MoveItems(items, dest);
        }
        else if (e.Data.GetDataPresent(FolderFormat) && _dragFolderNode is { } src && CanDropFolder(node) &&
                 AppServices.Accounts.Get(src.AccountId!) is { } account && AppServices.Index.GetFolder(src.FolderId!.Value) is { } folder)
        {
            e.Effects = DragDropEffects.Move;
            var parent = node.Kind == FolderNodeKind.Account ? null : AppServices.Index.GetFolder(node.FolderId!.Value);
            await MoveFolderTo(account, folder, parent);
        }
    }

    /// <summary>Messages go to a real folder of the same account that isn't where they already are.</summary>
    private bool CanDropMessages(FolderNode node)
    {
        if (_draggedMessages is not { Count: > 0 } items) return false;
        if (node is not { Kind: FolderNodeKind.Folder, Selectable: true, FolderId: long id }) return false;
        if (node.Role is FolderRoles.All or FolderRoles.Important or FolderRoles.Flagged or FolderRoles.Drafts) return false;
        var rows = items.SelectMany(i => i.Rows).ToList();
        return rows.All(r => r.AccountId == node.AccountId) && rows.Any(r => r.FolderId != id);
    }

    /// <summary>A folder goes inside another folder or to the top of its own account, never inside itself.</summary>
    private bool CanDropFolder(FolderNode node)
    {
        if (_dragFolderNode is not { } src || node == src || node.AccountId != src.AccountId) return false;
        if (src.SelfAndDescendants().Contains(node)) return false;
        if (node.Kind == FolderNodeKind.Account) return !node.Children.Contains(src); // already at the top
        if (node.Kind != FolderNodeKind.Folder || node.Role is FolderRoles.All or FolderRoles.Important or FolderRoles.Flagged) return false;
        return !node.Children.Contains(src); // already in there
    }

    private void SetDropTarget(FolderNode? node)
    {
        foreach (var n in _roots.SelectMany(r => r.SelfAndDescendants()))
            if (n.IsDropTarget && n != node) n.IsDropTarget = false;
        if (node is not null) node.IsDropTarget = true;
    }

    private void ClearDropTarget()
    {
        SetDropTarget(null);
        _dropNode = null;
    }

    // -------------------------------------------------------------- helpers

    private static bool PastThreshold(Point a, Point b) =>
        Math.Abs(a.X - b.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(a.Y - b.Y) >= SystemParameters.MinimumVerticalDragDistance;

    private static T? Ancestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null and not T)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    private static T? Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (Descendant<T>(c) is { } found) return found;
        }
        return null;
    }
}
