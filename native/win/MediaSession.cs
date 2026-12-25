// Now-playing via the Windows media transport controls.
//
// GlobalSystemMediaTransportControlsSessionManager reports whatever app owns
// the current media session (Spotify, a browser tab, a local player), so the
// dock shows real track information instead of guessing from window titles.

using Windows.Media.Control;

namespace WinDock;

internal static class MediaSession
{
    public static object? Current()
    {
        try
        {
            var manager = GlobalSystemMediaTransportControlsSessionManager
                .RequestAsync().AsTask().GetAwaiter().GetResult();

            var session = manager?.GetCurrentSession();
            if (session is null) return null;

            return Describe(session);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"nowplaying: {ex.Message}");
            return null;
        }
    }

    /// <summary>The song as the dock expects it, or null while nothing with a title is loaded.</summary>
    internal static object? Describe(GlobalSystemMediaTransportControlsSession session)
    {
        // A player that hangs must not hang the helper too.
        var props = session.TryGetMediaPropertiesAsync().AsTask()
            .WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        if (props is null || string.IsNullOrWhiteSpace(props.Title)) return null;

        var playback = session.GetPlaybackInfo();
        var playing = playback?.PlaybackStatus
            == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

        return new
        {
            title = props.Title,
            artist = props.Artist ?? string.Empty,
            playing,
            artwork = MediaArtwork.Read(props.Thumbnail),
        };
    }
}
