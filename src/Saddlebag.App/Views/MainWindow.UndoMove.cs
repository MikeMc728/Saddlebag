using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Saddlebag.Core.Sync;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>"Archived 3 messages  [Undo]" in the status bar after a delete, archive or move; Ctrl+Z in the list does the same.</summary>
public partial class MainWindow
{
    private static readonly TimeSpan UndoBarTime = TimeSpan.FromSeconds(15);

    /// <summary>The last delete/archive/move: the bar goes after a while, Ctrl+Z keeps working until the next one.</summary>
    private sealed class MoveUndo(Task<List<MovedMessage>> work)
    {
        public Task<List<MovedMessage>> Work { get; } = work;
        public StackPanel? Panel;
        public DispatcherTimer? Timer;
        public bool Used;
    }

    private MoveUndo? _lastMove;

    /// <summary>
    /// Runs a delete/archive/move with an Undo button, which is there from the start (pressing it waits for the move
    /// to finish first). Returns false if it failed; the status bar says why.
    /// </summary>
    internal async Task<bool> RunUndoableAsync(string doing, string done, Func<Task<List<MovedMessage>>> action, bool canUndo = true)
    {
        if (_lastMove is { } previous) CloseUndoBar(previous);
        var busy = doing + "…";
        StatusText.Text = busy;
        var undo = new MoveUndo(Task.Run(action));
        _lastMove = canUndo ? undo : null;
        if (canUndo) ShowUndoBar(undo, done);
        try
        {
            var moved = await undo.Work;
            if (StatusText.Text == busy) StatusText.Text = "";
            if (moved.Count == 0) Forget(undo); // removed for good, or the server didn't say where it went
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(doing, ex);
            Forget(undo);
            StatusText.Text = $"{doing} failed: {ex.Message}";
            RefreshAll(); // put the list back to what the index says
            return false;
        }
    }

    private void ShowUndoBar(MoveUndo undo, string done)
    {
        var text = new TextBlock { Text = done, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var button = new Button { Content = "Undo", Padding = new Thickness(12, 1, 12, 1), FontSize = 12, ToolTip = "Put it back (Ctrl+Z in the message list)" };
        button.Click += async (_, _) => await UndoMoveAsync(undo);
        undo.Panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 0), Children = { text, button } };
        UndoHost.Children.Add(undo.Panel);
        undo.Timer = new DispatcherTimer { Interval = UndoBarTime };
        undo.Timer.Tick += (_, _) => CloseUndoBar(undo);
        undo.Timer.Start();
    }

    private void CloseUndoBar(MoveUndo undo)
    {
        undo.Timer?.Stop();
        if (undo.Panel is not null) UndoHost.Children.Remove(undo.Panel);
    }

    private void Forget(MoveUndo undo)
    {
        CloseUndoBar(undo);
        if (_lastMove == undo) _lastMove = null;
    }

    private async Task UndoLastMoveAsync()
    {
        if (_lastMove is { } undo) await UndoMoveAsync(undo);
        else StatusText.Text = "Nothing to undo";
    }

    private async Task UndoMoveAsync(MoveUndo undo)
    {
        if (undo.Used) return;
        undo.Used = true;
        CloseUndoBar(undo);
        StatusText.Text = "Putting it back…";
        try
        {
            var moved = await undo.Work;
            var back = await Task.Run(() => AppServices.Actions.PutBackAsync(moved));
            Forget(undo);
            StatusText.Text = back == moved.Count ? $"Put back {Messages(back)}."
                : $"Put back {back:N0} of {Messages(moved.Count)}; the rest have been moved or removed since.";
        }
        catch (Exception ex)
        {
            Log.Error("Undo", ex);
            StatusText.Text = "Couldn't put it back: " + ex.Message;
            undo.Used = false; // Ctrl+Z can try again
        }
        RefreshAll();
    }

    private static string Messages(int n) => n == 1 ? "1 message" : $"{n:N0} messages";
}
