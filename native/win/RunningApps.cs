// Processes that own a top-level window, for the dock's running state.
//
// This lives in the helper because reading a packaged app's identity needs a
// Win32 call. Doing that from PowerShell means compiling a DLL into Temp on
// every read, which antivirus software reports as malware.
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WinDock;

internal static class RunningApps
{
    // Property names are the JSON contract with parseRunning in src/platform/windows.js.
    internal sealed record App(int Id, string ProcessName, string MainWindowTitle, long Handle, string? Path, string? AppUserModelId);

    public static List<App> Read()
    {
        var apps = new List<App>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    var window = process.MainWindowHandle;
                    if (window == IntPtr.Zero) continue;
                    apps.Add(new App(process.Id, process.ProcessName, process.MainWindowTitle, window.ToInt64(),
                        ExecutablePath(process), PackagedIdentity(process.Id)));
                }
                catch (InvalidOperationException) { /* The app closed while it was being read. */ }
            }
        }
        return apps;
    }

    private static string? ExecutablePath(Process process)
    {
        // Windows refuses this for apps running as administrator.
        try { return process.MainModule?.FileName; }
        catch (Win32Exception) { return null; }
    }

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder id);

    /// <summary>The app identity of a packaged (Store) app, or null for a classic desktop app.</summary>
    private static string? PackagedIdentity(int pid)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            uint length = 256;
            var id = new StringBuilder((int)length);
            return GetApplicationUserModelId(handle, ref length, id) == 0 ? id.ToString() : null;
        }
        finally { CloseHandle(handle); }
    }
}
