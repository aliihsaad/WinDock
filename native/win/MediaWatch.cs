// One lasting music check for an open dock.
//
// Starting this helper for every question cost about 150 ms of processor time every
// two seconds. Windows reports media changes itself, so one helper waits for them and
// prints a line per change. An empty line is a sign of life: WinDock replaces a helper
// that stays silent.

using System.Text.Json;
using Windows.Media.Control;

namespace WinDock;

internal static class MediaWatch
{
    private const int MaxFailures = 3;

    /// <summary>Prints until WinDock closes the input, which also happens when WinDock itself ends.</summary>
    public static int Run()
    {
        using var end = new ManualResetEvent(false);
        using var changed = new AutoResetEvent(false);
        new Thread(() =>
        {
            try
            {
                using var input = Console.OpenStandardInput();
                var ignored = new byte[64];
                while (input.Read(ignored) > 0) { }
            }
            catch (IOException) { /* the other side is gone */ }
            end.Set();
        }) { IsBackground = true }.Start();

        // Away from the main thread, which is reserved for windows and would delay the reports.
        Task.Run(() =>
        {
            var source = new Source(changed);
            Follow(source.Read, line => { Console.Out.WriteLine(line); Console.Out.Flush(); }, changed, end,
                settle: TimeSpan.FromMilliseconds(200), refresh: TimeSpan.FromSeconds(10), pause: TimeSpan.FromSeconds(1));
        }).GetAwaiter().GetResult();
        return 0;
    }

    /// <summary>Reads after each report and at least once per <paramref name="refresh"/>, and prints only what is new.</summary>
    internal static void Follow(Func<string> read, Action<string> print, WaitHandle changed, WaitHandle end,
        TimeSpan settle, TimeSpan refresh, TimeSpan pause)
    {
        string? last = null;
        var failures = 0;
        while (true)
        {
            string current;
            try { current = read(); failures = 0; }
            catch (Exception) when (++failures < MaxFailures)
            {
                if (end.WaitOne(pause)) return;
                continue;
            }
            print(current == last ? "" : current);
            last = current;

            // One new song causes several reports: wait a moment and read them together.
            switch (WaitHandle.WaitAny([end, changed], refresh))
            {
                case 0: return;
                case 1: if (end.WaitOne(settle)) return; break;
            }
        }
    }

    /// <summary>The current media session, and a signal whenever Windows reports a change of it.</summary>
    private sealed class Source(AutoResetEvent changed)
    {
        private GlobalSystemMediaTransportControlsSessionManager? _manager;
        private GlobalSystemMediaTransportControlsSession? _session;

        internal string Read()
        {
            try
            {
                if (_manager is null)
                {
                    _manager = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask()
                        .WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                    _manager.CurrentSessionChanged += (_, _) => Signal();
                }
                Follow(_manager.GetCurrentSession());
                return JsonSerializer.Serialize((_session is null ? null : MediaSession.Describe(_session)) ?? new { });
            }
            catch
            {
                // Windows' media service may have restarted: begin again with a new connection.
                Follow(null);
                _manager = null;
                throw;
            }
        }

        private void Follow(GlobalSystemMediaTransportControlsSession? session)
        {
            if (ReferenceEquals(session, _session)) return;
            if (_session is { } old)
            {
                try { old.MediaPropertiesChanged -= PropertiesChanged; old.PlaybackInfoChanged -= PlaybackChanged; }
                catch (Exception) { /* its player is gone */ }
            }
            _session = session;
            if (session is null) return;
            session.MediaPropertiesChanged += PropertiesChanged;
            session.PlaybackInfoChanged += PlaybackChanged;
        }

        private void PropertiesChanged(GlobalSystemMediaTransportControlsSession _, MediaPropertiesChangedEventArgs __) => Signal();
        private void PlaybackChanged(GlobalSystemMediaTransportControlsSession _, PlaybackInfoChangedEventArgs __) => Signal();

        private void Signal()
        {
            try { changed.Set(); } catch (ObjectDisposedException) { /* already ending */ }
        }
    }
}
