namespace Hisa.App;

public partial class MainWindow
{
    // Work held back while the splash screen is up; null once startup is complete. UI thread only.
    private List<Action>? _heldUntilStarted = [];

    private bool IsStartingUp => _heldUntilStarted is not null;

    /// <summary>Runs <paramref name="action"/> now, or once the splash screen has closed if it is still up.</summary>
    private void RunAfterStartup(Action action)
    {
        if (_heldUntilStarted is { } held) held.Add(action);
        else action();
    }

    /// <summary>Called once the splash screen has closed: releases held work in the order it arrived.</summary>
    internal void CompleteStartup()
    {
        if (_heldUntilStarted is not { } held) return;
        _heldUntilStarted = null;
        foreach (var action in held) action();
    }
}
