using System.Text.RegularExpressions;

namespace WinDock.Tray;

/// <summary>
/// Finds the line that explains a crash. Node.js prints the error first and its own
/// version last, so the last line says nothing about the reason.
/// </summary>
internal sealed partial class CrashReason
{
    private const string Reported = "log: crash: ", FailedStart = "WinDock failed to start: ";
    private string _text = "";
    private int _rank;

    [GeneratedRegex(@"^(Uncaught )?\w*Error( \[\w+\])?: |^FATAL ERROR: ")] private static partial Regex ErrorLine();

    internal string Text => _text;

    internal void Add(string? line)
    {
        line = line?.Trim() ?? "";
        if (line.Length == 0 || line.StartsWith("Node.js v", StringComparison.Ordinal)) return;
        if (line.StartsWith(Reported, StringComparison.Ordinal)) Keep(4, line[Reported.Length..]);
        else if (line.StartsWith("log: ", StringComparison.Ordinal)) { /* a failed action, not a crash */ }
        else if (line.StartsWith(FailedStart, StringComparison.Ordinal)) Keep(3, line[FailedStart.Length..]);
        else if (ErrorLine().IsMatch(line)) Keep(2, line);
        else if (_rank <= 1) { _rank = 1; _text = line; }
    }

    // The first line of a kind names the error; later ones are details.
    private void Keep(int rank, string text)
    {
        if (rank <= _rank) return;
        _rank = rank;
        _text = text;
    }
}
