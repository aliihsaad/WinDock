using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinDock;

var checks = 0;
void Check(bool ok, string name) { if (!ok) throw new Exception(name); checks++; }
byte[] Picture(int width, int height)
{
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i % 251);
    var encoder = new PngBitmapEncoder();
    encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, width * 3)));
    using var stream = new MemoryStream();
    encoder.Save(stream);
    return stream.ToArray();
}
Check(MediaArtwork.Read(null) is null, "missing artwork is optional");
Check(MediaArtwork.Encode([]) is null, "empty artwork falls back");
Check(MediaArtwork.Encode([1, 2, 3, 4]) is null, "invalid artwork falls back");
Check(MediaArtwork.Encode(new byte[4 * 1024 * 1024 + 1]) is null, "oversized source is rejected");
foreach (var (width, height) in new[] { (640, 640), (640, 360), (180, 480), (32, 32) })
{
    var source = Picture(width, height);
    var artwork = MediaArtwork.Encode(source);
    const string prefix = "data:image/jpeg;base64,";
    Check(artwork?.StartsWith(prefix) == true, "artwork is re-encoded as a JPEG data URL");
    var bytes = Convert.FromBase64String(artwork![prefix.Length..]);
    Check(bytes.Length <= MediaArtwork.MaxArtworkBytes, "output stays within the bridge/poll budget");
    using var stream = new MemoryStream(bytes);
    var image = BitmapFrame.Create(stream);
    Check(image.PixelWidth <= 160 && image.PixelHeight <= 160, "both thumbnail dimensions are bounded");
    Check(Math.Abs((double)image.PixelWidth / image.PixelHeight - (double)width / height) < .02, "landscape and portrait art keep their aspect ratio");
    Check(MediaArtwork.Encode(source) == artwork, "unchanged artwork is stable across polling");
}
Console.WriteLine($"MEDIA ARTWORK TESTS OK: {checks} assertions");

// ---- the lasting music check: prints a line only when something changed ----
checks = 0;
{
    using var watch = new Watch();
    Check(watch.Next() == "one", "the current song comes at once");
    watch.Song = "two";
    Check(watch.Next(50) is null, "nothing is read without a reason");
    watch.Changed.Set();
    Check(watch.Next() == "two", "a reported change is printed");
    watch.Changed.Set();
    Check(watch.Next() == "", "a report without a change only shows that the helper is alive");
    var reads = watch.Reads;
    for (var i = 0; i < 20; i++) { watch.Changed.Set(); Thread.Yield(); }
    watch.Next();
    Check(watch.Reads - reads <= 3, $"a burst of reports is read together, not {watch.Reads - reads} times");
    watch.End.Set();
    Check(watch.Finished(), "it ends when WinDock closes the input");
}
{
    using var watch = new Watch(refreshMs: 40);
    Check(watch.Next() == "one" && watch.Next() == "" && watch.Next() == "", "a sign of life comes regularly");
    Thread.Sleep(200); // A busy PC: several signs of life are waiting already.
    watch.Song = "missed";
    Check(watch.NextSong() == "missed", "a change that Windows did not report is found anyway");
}
{
    using var watch = new Watch(refreshMs: 40);
    watch.Next();
    watch.Failures = 2; watch.Song = "after a hiccup";
    Check(watch.NextSong() == "after a hiccup" && !watch.Finished(30), "two failed reads in a row are survived");
    watch.Failures = 100;
    Check(watch.Finished() && watch.Error is InvalidOperationException, "lasting failure ends the helper, so WinDock can use the old check");
}
{
    using var watch = new Watch(failures: 100);
    Thread.Sleep(5); watch.End.Set();
    Check(watch.Finished(), "it also ends between failed reads");
}
Console.WriteLine($"MEDIA WATCH TESTS OK: {checks} assertions");

internal sealed class Watch : IDisposable
{
    internal readonly AutoResetEvent Changed = new(false);
    internal readonly ManualResetEvent End = new(false);
    internal volatile string Song = "one";
    internal volatile int Failures, Reads;
    internal Exception? Error;
    private readonly System.Collections.Concurrent.BlockingCollection<string> _lines = [];
    private readonly Thread _thread;

    internal Watch(int refreshMs = 60_000, int failures = 0)
    {
        Failures = failures;
        _thread = new Thread(() =>
        {
            try { MediaWatch.Follow(Read, _lines.Add, Changed, End, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(refreshMs), TimeSpan.FromMilliseconds(10)); }
            catch (Exception ex) { Error = ex; }
        });
        _thread.Start();
    }
    private string Read()
    {
        Reads++;
        if (Failures > 0) { Failures--; throw new InvalidOperationException("media service"); }
        return Song;
    }
    internal string? Next(int ms = 5000) => _lines.TryTake(out var line, ms) ? line : null;
    /// <summary>The next song, past the signs of life that are already waiting.</summary>
    internal string? NextSong(int ms = 5000)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (ms - (int)clock.ElapsedMilliseconds is > 0 and var left)
            if (Next(left) is var line && line != "") return line;
        return null;
    }
    internal bool Finished(int ms = 5000) => _thread.Join(ms);
    public void Dispose() { End.Set(); _thread.Join(5000); }
}
