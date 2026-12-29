using System.Globalization;
using Microsoft.Win32;
using WinDock.Tray;

var checks = 0;
void Check(bool ok, string message) { checks++; if (!ok) throw new Exception(message); }
void Same<T>(T actual, T expected, string message) =>
    Check(EqualityComparer<T>.Default.Equals(actual, expected), $"{message} (got {actual}, want {expected})");

// ---- restart policy ---------------------------------------------------------
{
    var start = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
    var policy = new RestartPolicy();
    Same(policy.OnExit(start, wasReady: false), null, "a server that never started shows its error at once");
    Same(policy.OnExit(start, wasReady: true), TimeSpan.FromSeconds(2), "first crash");
    Same(policy.OnExit(start.AddSeconds(5), wasReady: false), TimeSpan.FromSeconds(10), "a failed restart counts as a crash");
    Same(policy.OnExit(start.AddSeconds(20), wasReady: true), TimeSpan.FromSeconds(30), "third crash");
    Same(policy.OnExit(start.AddSeconds(60), wasReady: true), null, "the fourth crash within 10 minutes stops the restarts");

    policy.Reset();
    Same(policy.OnExit(start.AddSeconds(90), wasReady: true), TimeSpan.FromSeconds(2), "starting it by hand begins a new count");
    Same(policy.OnExit(start.AddMinutes(12), wasReady: true), TimeSpan.FromSeconds(2), "old crashes no longer count");
    Same(policy.OnExit(start.AddMinutes(30), wasReady: false), null, "a start that fails long after a crash shows its error");

    Same(RestartPolicy.SignOutWait(start, DateTime.MinValue), null, "nobody is signing out");
    Same(RestartPolicy.SignOutWait(start.AddSeconds(30), start), TimeSpan.FromMinutes(2), "no start while Windows signs out, also when the restart was planned before");
    Same(RestartPolicy.SignOutWait(start.AddMinutes(2.5), start), null, "a cancelled sign-out no longer counts");
}

// ---- crash reason -----------------------------------------------------------
{
    string Reason(params string[] lines)
    {
        var reason = new CrashReason();
        foreach (var line in lines) reason.Add(line);
        return reason.Text;
    }
    Same(Reason("file:///C:/app/server.js:12", "    throw new Error('x')", "          ^", "", "Error: listen EACCES 0.0.0.0:8620",
        "    at Server.setupListenHandle (node:net:1)", "", "Node.js v24.11.0"), "Error: listen EACCES 0.0.0.0:8620", "the error line, not the Node.js version");
    Same(Reason("TypeError [ERR_X]: bad value", "    at x", "Node.js v24.11.0"), "TypeError [ERR_X]: bad value", "errors with a code");
    Same(Reason("Error: something harmless", "log: crash: RangeError: too big", "log: crash: at src/sync.js:3:1"), "RangeError: too big", "the server's own report wins");
    Same(Reason("WinDock failed to start: HTTP and HTTPS require different ports."), "HTTP and HTTPS require different ports.", "a failed start");
    Same(Reason("<--- Last few GCs --->", "FATAL ERROR: Reached heap limit Allocation failed - JavaScript heap out of memory", " 1: 00007FF6"),
        "FATAL ERROR: Reached heap limit Allocation failed - JavaScript heap out of memory", "out of memory");
    Same(Reason("log: POST /api/apps/focus failed: exit 2", "something else", "Node.js v24.11.0"), "something else", "a failed tap is not the crash reason");
    Same(Reason(), "", "no output");
    Same(Reason("Node.js v24.11.0", "  "), "", "the version alone is no reason");
}

// ---- log file ---------------------------------------------------------------
{
    var directory = Path.Combine(Path.GetTempPath(), "windock-tray-tests-" + Guid.NewGuid().ToString("N"));
    var path = Path.Combine(directory, "logs", "windock.log");
    var culture = CultureInfo.CurrentCulture;
    try
    {
        // Saudi Arabia's calendar is in another year: the log must not depend on the PC's region.
        CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
        var log = new LogFile(path, maxBytes: 4000);
        Same(log.Tail(5).Count, 0, "no file yet");
        log.Write("first\r\nsecond");
        var line = log.Tail(5).Single();
        Check(line.EndsWith(" first second"), "one entry stays one line: " + line);
        Check(DateTime.TryParseExact(line[..19], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var written)
            && Math.Abs((DateTime.Now - written).TotalMinutes) < 5, "every line starts with date and time: " + line);
        log.Write(new string('x', 5000));
        Check(log.Tail(1)[0].Length < 600, "long lines are shortened");

        for (var i = 0; i < 200; i++) log.Write($"entry {i}");
        var old = Path.Combine(directory, "logs", "windock.old.log");
        Check(new FileInfo(path).Length <= 4000 && new FileInfo(old).Length <= 4000, "both files stay within the limit");
        Same(Directory.GetFiles(Path.GetDirectoryName(path)!).Length, 2, "only one older file is kept");
        var tail = log.Tail(40);
        Same(tail.Count, 40, "the tail continues in the older file");
        Check(tail[^1].EndsWith("entry 199") && tail[0].EndsWith("entry 160"), "the tail is in order");

        Parallel.For(0, 50, i => log.Write($"parallel {i}"));
        Same(log.Tail(50).Count(entry => entry.Contains("parallel")), 50, "parallel writes lose nothing");

        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            log.Write("while locked");
            Check(log.Tail(3).Count <= 3, "a locked file is ignored");
        }
        File.WriteAllText(Path.Combine(directory, "blocked"), "");
        new LogFile(Path.Combine(directory, "blocked", "windock.log")).Write("no folder possible");
        var off = new LogFile(null);
        off.Write("nothing");
        Same(off.Tail(5).Count, 0, "a switched-off log writes nothing");
    }
    finally
    {
        CultureInfo.CurrentCulture = culture;
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    Same(LogFile.Clean($"cannot open {profile}\\AppData\\x.json"), "cannot open <path>", "a path in the user's folder");
    Same(LogFile.Clean(@"WinDock: the saved dock is damaged. The damaged file was kept as D:\Private Client\Personal Dock.json.damaged"),
        "WinDock: the saved dock is damaged. The damaged file was kept as <path>", "a path with spaces, to its end");
    Same(LogFile.Clean(@"open '\\server\Private Client\dock.json'"), "open '<path>", "a network path");
    Same(LogFile.Clean("at file:///C:/Users/jane/app/server.js:12:3"), "at file:///<path>", "a file address");
    Same(LogFile.Clean("\"C:\\\\Users\\\\jane\\\\x\""), "\"<path>", "a path inside JSON");
    // WinDock's own files are not private, and a missing one explains a failed start.
    Same(LogFile.Clean($"Cannot find module '{AppContext.BaseDirectory}src\\input.js'"), @"Cannot find module '<app>\src\input.js'", "WinDock's own file");
    Same(LogFile.Clean($"at file:///{AppContext.BaseDirectory.Replace('\\', '/')}server.js:12:3"), "at file:///<app>/server.js:12:3", "and its address");
    Same(LogFile.Clean(@"open C:\Apps\WinDock Private\dock.json", @"C:\Apps\WinDock\"), "open <path>", "a folder that only starts like WinDock's");
    Same(LogFile.Clean(@"open D:\Private\dock.json", @"D:\"), "open <path>", "WinDock directly on a drive does not reveal the whole drive");
    Same(LogFile.Clean(@"stopped with code 2: drive C: is full"), "stopped with code 2: drive C: is full", "a drive alone is no path");
    Same(LogFile.Clean("PIN 482913 and 482913."), "PIN <number> and <number>.", "pairing codes");
    Same(LogFile.Clean("port 28620, code 0x80070005, exit 3221225786"), "port 28620, code 0x80070005, exit 3221225786", "ports and error codes stay readable");
    Same(LogFile.Clean("open http://127.0.0.1:8620/pair?x=1 now"), "open <link> now", "links");
}

// ---- start with Windows -----------------------------------------------------
{
    // A throwaway key, never the real startup entries.
    var testKey = @"Software\WinDockTests-" + Guid.NewGuid().ToString("N");
    var run = testKey + @"\Run";
    var approved = testKey + @"\Approved";
    var executable = Environment.ProcessPath!;
    try
    {
        object? Entry() { using var key = Registry.CurrentUser.OpenSubKey(run); return key?.GetValue("WinDock"); }
        void Set(string path, object value) { using var key = Registry.CurrentUser.CreateSubKey(path); key.SetValue("WinDock", value); }
        var setting = new StartupSetting(executable, run, approved);

        Same(setting.State, StartupState.Off, "nothing set yet");
        setting.Disable();
        Same(setting.State, StartupState.Off, "switching off twice is harmless");
        setting.Enable();
        Same(setting.State, StartupState.On, "switched on");
        Same(Entry(), $"\"{executable}\"", "the same entry as the installer writes, with quotes");
        setting.Disable();
        Same(Entry(), null, "switched off removes the entry");

        // The first byte is how Windows' own Startup page stores its switch.
        setting.Enable();
        Set(approved, new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 });
        Same(setting.State, StartupState.BlockedByWindows, "switched off in Windows' settings");
        setting.Enable();
        Same(setting.State, StartupState.BlockedByWindows, "WinDock does not override that choice");
        Set(approved, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        Same(setting.State, StartupState.On, "switched on again in Windows' settings");
        Set(approved, "unexpected");
        Same(setting.State, StartupState.On, "an unknown format does not block");

        Set(run, @"""C:\deleted\WinDockTray.exe""");
        Same(setting.State, StartupState.Off, "an entry for a deleted copy starts nothing");
        setting.Enable();
        Same(setting.State, StartupState.On, "a click repairs it");
        Set(run, executable + " --option");
        Same(setting.State, StartupState.On, "an entry without quotes and with options");
        Set(run, 5);
        Same(setting.State, StartupState.Off, "an entry of the wrong type");
    }
    finally { Registry.CurrentUser.DeleteSubKeyTree(testKey, throwOnMissingSubKey: false); }
}

// ---- copy diagnostics -------------------------------------------------------
{
    var text = Diagnostics.Build(new DiagnosticsInfo("0.3.4", new Version(10, 0, 26300), "running", 8620, 8621, 2, StartupState.On),
        ["2026-12-25 10:00:00 WinDock 0.3.4 opened", "2026-12-25 10:00:01 server ready on port 8620"]);
    Same(text, string.Join(Environment.NewLine, "WinDock 0.3.4", "Windows 11 (10.0.26300)", "Server: running", "Ports: 8620, secure 8621",
        "Active secure sessions: 2", "Start with Windows: on", "", "Log:", "2026-12-25 10:00:00 WinDock 0.3.4 opened",
        "2026-12-25 10:00:01 server ready on port 8620"), "everything that helps, in a readable order");
    var stopped = Diagnostics.Build(new DiagnosticsInfo("0.3.4", new Version(10, 0, 19045), "not running", null, null, null, StartupState.BlockedByWindows), []);
    Check(stopped.Contains("Windows 10 (10.0.19045)"), "Windows 10 is named correctly");
    Check(stopped.Contains("Ports: unknown") && stopped.Contains("Active secure sessions: unknown"), "a stopped server leaves no gaps: " + stopped);
    Check(stopped.Contains("Start with Windows: switched off in Windows' settings"), "the startup state is explained");
    Check(stopped.EndsWith("Log:" + Environment.NewLine + "(empty)"), "an empty log is said so");

    Same(Diagnostics.ReadServer("""{"hostId":"x","managedPort":8621,"secureSessions":3}"""), (8621, 3), "the server's answer");
    Same(Diagnostics.ReadServer("""{"state":"manual HTTPS only"}"""), (null, null), "manual HTTPS has neither value");
    Same(Diagnostics.ReadServer("""{"managedPort":"x","secureSessions":-1.5}"""), (null, null), "unexpected values are ignored");
    Same(Diagnostics.ReadServer("[]"), (null, null), "an unexpected answer is ignored");
    Same(Diagnostics.ReadServer("not json"), (null, null), "an unreadable answer is ignored");
}

Console.WriteLine($"TRAY TESTS OK: {checks} assertions");
