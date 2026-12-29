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
    // A path can contain spaces, so nobody can tell where it ends: the rest of the line goes too.
    [GeneratedRegex(@"(?:\b[a-z]:[\\/]|\\\\).*", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex PrivatePath();
    [GeneratedRegex(@"(?<![\w.])\d{6}(?!\w)")] private static partial Regex PairingCode();

    /// <summary>Remove links, pairing codes and paths, which name people and their files.</summary>
    internal static string Clean(string text, string? appFolder = null)
    {
        text = Link().Replace(text, "<link>");
        // WinDock's own files are not private, and a missing one explains a failed start.
        var app = appFolder ?? AppContext.BaseDirectory; // Ends with a separator.
        if (app != Path.GetPathRoot(app))
            text = text.Replace(app, @"<app>\", StringComparison.OrdinalIgnoreCase)
                .Replace(app.Replace('\\', '/'), "<app>/", StringComparison.OrdinalIgnoreCase);
        return PairingCode().Replace(PrivatePath().Replace(text, "<path>"), "<number>");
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
