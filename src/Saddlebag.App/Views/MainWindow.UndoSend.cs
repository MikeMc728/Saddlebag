using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>"Sending in 10 s… Undo" in the status bar, for messages held back before they really go.</summary>
public partial class MainWindow
{
    private readonly List<TaskCompletionSource<bool>> _pendingSends = new();
    private int _sendsInFlight;
    private bool _exitAfterSends;

    /// <summary>
    /// Holds a message for the undo delay. True = the user pressed Undo; false = go ahead and send.
    /// No delay when it's off, or when this window is hidden (the Undo button would be out of sight).
    /// </summary>
    public Task<bool> HoldForUndoAsync(string what)
    {
        var seconds = AppServices.Settings.UndoSendSeconds;
        if (seconds <= 0 || !IsVisible || WindowState == WindowState.Minimized || _exitAfterSends) return Task.FromResult(false);

        var tcs = new TaskCompletionSource<bool>();
        _pendingSends.Add(tcs);
        var left = seconds;
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var undo = new Button { Content = "Undo", Padding = new Thickness(12, 1, 12, 1), FontSize = 12 };
        undo.SetResourceReference(StyleProperty, "AccentButtonStyle");
        var now = new Button { Content = "Send now", Padding = new Thickness(10, 1, 10, 1), FontSize = 12, Margin = new Thickness(6, 0, 0, 0) };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 0), Children = { text, undo, now } };
        UndoHost.Children.Add(panel);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        void Update() => text.Text = $"Sending \"{what}\" in {left} s";
        void Finish(bool undone)
        {
            timer.Stop();
            UndoHost.Children.Remove(panel);
            _pendingSends.Remove(tcs);
            tcs.TrySetResult(undone);
        }
        timer.Tick += (_, _) => { if (--left <= 0) Finish(false); else Update(); };
        undo.Click += (_, _) => Finish(true);
        now.Click += (_, _) => Finish(false);
        tcs.Task.ContinueWith(_ => Dispatcher.BeginInvoke(() => { if (UndoHost.Children.Contains(panel)) { timer.Stop(); UndoHost.Children.Remove(panel); } }));
        Update();
        timer.Start();
        return tcs.Task;
    }

    /// <summary>Compose windows report sends in progress, so quitting waits for them.</summary>
    public void SendStarted() => _sendsInFlight++;

    public void SendFinished()
    {
        _sendsInFlight = Math.Max(0, _sendsInFlight - 1);
        if (_exitAfterSends && _sendsInFlight == 0 && _pendingSends.Count == 0) ExitApp();
    }

    /// <summary>Quitting with messages still waiting: send them now, then quit.</summary>
    private bool FlushPendingSendsBeforeExit()
    {
        if (_pendingSends.Count == 0 && _sendsInFlight == 0) return false;
        _exitAfterSends = true;
        StatusText.Text = "Sending the waiting messages before closing…";
        foreach (var t in _pendingSends.ToList()) t.TrySetResult(false);
        return true;
    }
}
