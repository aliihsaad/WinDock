using System.Diagnostics;
using System.Management;
using WinDock;

var count = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception(name); count++; }

// ---- running apps: a real window owned by this process must be listed ----
const string title = "WinDock Prüfung ✓";
Check(!RunningApps.Read().Any(app => app.MainWindowTitle == title), "The test window is not listed before it opens");

using var ready = new ManualResetEventSlim();
using var form = new Form { Text = title, Width = 200, Height = 100 };
form.Shown += (_, _) => ready.Set();
var ui = new Thread(() => Application.Run(form));
ui.SetApartmentState(ApartmentState.STA);
ui.Start();
Check(ready.Wait(TimeSpan.FromSeconds(15)), "The test window opens");
try
{
    var apps = RunningApps.Read();
    var self = apps.SingleOrDefault(app => app.Id == Environment.ProcessId);
    Check(self is not null, "A process with a window is listed once");
    Check(self!.MainWindowTitle == title, "The window title keeps its non-English characters");
    Check(self.Handle != 0, "The window handle is reported");
    Check(string.Equals(self.Path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase), "The executable path identifies the app");
    Check(self.ProcessName == Process.GetCurrentProcess().ProcessName, "The process name is reported");
    Check(self.AppUserModelId is null, "A classic desktop app has no packaged identity");
    Check(apps.All(app => app.Handle != 0), "Processes without a window are left out");
}
finally
{
    form.Invoke(form.Close);
    ui.Join();
}

// ---- laptop brightness: what counts as success ----
Check(Brightness.PanelAccepted(null), "No return value is success: Windows reports a rejected change as an exception");
Check(Brightness.PanelAccepted(0u), "A driver that returns 0 accepted the change");
Check(!Brightness.PanelAccepted(1u), "A driver that returns an error code rejected the change");

// The rule above rests on WmiSetBrightness being declared without a return value.
// This only reads the declaration; it never changes the brightness.
try
{
    using var methods = new ManagementClass(@"\\.\root\wmi", "WmiMonitorBrightnessMethods", null);
    Check(methods.Methods["WmiSetBrightness"].OutParameters is null, "Windows declares WmiSetBrightness without a return value");
}
catch (ManagementException ex) when (ex.ErrorCode is ManagementStatus.NotFound or ManagementStatus.InvalidClass)
{
    Console.WriteLine("SKIPPED: this Windows edition has no laptop brightness interface to inspect");
}

Console.WriteLine($"HELPER TESTS OK: {count} assertions");
