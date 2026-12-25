using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WinDock.Tray;

/// <summary>
/// A small log for bug reports: one file and one older file. Logging must never
/// disturb the dock, so problems with the file itself are ignored.
/// </summary>
internal sealed partial class LogFile(string? path, long maxBytes = 1024 * 1024)
{
    private const int MaxLine = 500;
    private readonly object _gate = new();

    internal static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinDock", "logs", "windock.log");

    private string OldPath => Path.ChangeExtension(path!, ".old.log");

    [GeneratedRegex(@"\bhttps?://\S+", RegexOptions.IgnoreCase)] private static partial Regex Link();
    [GeneratedRegex(@"([a-z]:[\\/]+Users[\\/]+)[^\\/"":<>|]+", RegexOptions.IgnoreCase)] private static partial Regex UserFolder();
    [GeneratedRegex(@"(?<![\w.])\d{6}(?!\w)")] private static partial Regex PairingCode();

    /// <summary>Remove links, pairing codes and the Windows user name.</summary>
    internal static string Clean(string text)
    {
        text = UserFolder().Replace(Link().Replace(text, "<link>"), "$1<user>");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3) text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        return PairingCode().Replace(text, "<number>");
    }

    internal void Write(string text)
    {
        if (path is null) return;
        text = Clean(text.ReplaceLineEndings(" ")).Trim();
        if (text.Length > MaxLine) text = text[..MaxLine] + "…";
        var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + text + Environment.NewLine;
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var file = new FileInfo(path);
                if (file.Exists && file.Length + Encoding.UTF8.GetByteCount(line) > maxBytes) File.Move(path, OldPath, overwrite: true);
                File.AppendAllText(path, line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal IReadOnlyList<string> Tail(int count)
    {
        if (path is null) return [];
        lock (_gate)
        {
            try
            {
                return new[] { OldPath, path }.Where(File.Exists).SelectMany(File.ReadAllLines).TakeLast(count).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        }
    }
}
