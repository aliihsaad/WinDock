namespace WinDock.Tray;

/// <summary>Decides whether a server that stopped by itself is started again, and when.</summary>
internal sealed class RestartPolicy
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan[] Delays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];
    private readonly List<DateTime> _crashes = [];

    /// <summary>The wait before the next start, or null to stop and show the error.</summary>
    internal TimeSpan? OnExit(DateTime now, bool wasReady)
    {
        _crashes.RemoveAll(time => now - time > Window);
        // Never worked and didn't crash before: a wrong setting, which a restart can't fix.
        if (!wasReady && _crashes.Count == 0) return null;
        _crashes.Add(now);
        return _crashes.Count <= Delays.Length ? Delays[_crashes.Count - 1] : null;
    }

    /// <summary>Somebody started the server by hand, so earlier crashes no longer count.</summary>
    internal void Reset() => _crashes.Clear();
}
