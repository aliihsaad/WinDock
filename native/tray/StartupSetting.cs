using Microsoft.Win32;

namespace WinDock.Tray;

internal enum StartupState { Off, On, BlockedByWindows }

/// <summary>
/// "Start with Windows". Uses the same entry as the installer, so there is only one setting,
/// and reads it every time because Windows and the installer can change it too.
/// </summary>
internal sealed class StartupSetting(string executable,
    string runPath = @"Software\Microsoft\Windows\CurrentVersion\Run",
    string approvedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run")
{
    private const string Name = "WinDock";

    internal StartupState State
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(runPath);
            if (run?.GetValue(Name) is not string command || !StartsSomething(command)) return StartupState.Off;
            // Windows' own Startup page keeps the entry and stores an odd first byte to switch it off.
            using var approved = Registry.CurrentUser.OpenSubKey(approvedPath);
            return approved?.GetValue(Name) is byte[] { Length: > 0 } flags && (flags[0] & 1) == 1
                ? StartupState.BlockedByWindows : StartupState.On;
        }
    }

    internal void Enable()
    {
        using var run = Registry.CurrentUser.CreateSubKey(runPath);
        run.SetValue(Name, $"\"{executable}\"");
    }

    internal void Disable()
    {
        using var run = Registry.CurrentUser.OpenSubKey(runPath, writable: true);
        run?.DeleteValue(Name, throwOnMissingValue: false);
    }

    // A copy that was moved or deleted leaves an entry behind that starts nothing.
    private static bool StartsSomething(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"')) return File.Exists(command[1..].Split('"')[0]);
        var end = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return File.Exists(end < 0 ? command : command[..(end + 4)]);
    }
}
