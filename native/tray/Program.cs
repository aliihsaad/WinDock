// Windows tray host. Process callbacks are marshalled to the UI thread.
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Net.Http;
using Microsoft.Win32;

namespace WinDock.Tray;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // --smoke-restart also ends the server once and waits until it is back.
        var smokeRestart = args.Contains("--smoke-restart");
        var smoke = smokeRestart || args.Contains("--smoke-test");
        using var instance = new Mutex(true, smoke ? null : @"Local\WinDock.Tray", out var firstInstance);
        if (!firstInstance)
        {
            MessageBox.Show("WinDock is already running. Find its icon in the Windows system tray.",
                "WinDock", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        using var app = new TrayApp(smoke, smokeRestart);
        Application.Run(app);
        return Environment.ExitCode;
    }
}

internal sealed partial class TrayApp : ApplicationContext
{
    private readonly Control _dispatcher = new();
    private readonly NotifyIcon _icon;
    private readonly Icon _trayImage;
    private readonly bool _smoke;
    private readonly System.Windows.Forms.Timer? _smokeTimer;
    private Process? _server;
    private bool _stopping;
    private string _endpoint = "starting…";
    private string? _secureEndpoint;
    private string? _securePin;
    private string? _pairUrl;
    private string _pin = "----";
    private CrashReason _crashReason = new();
    private readonly RestartPolicy _restarts = new();
    private readonly System.Windows.Forms.Timer _restartTimer = new();
    private readonly LogFile _log;
    private readonly StartupSetting _startup = new(Environment.ProcessPath ?? Application.ExecutablePath);
    private bool _restarted;
    private DateTime _signingOut = DateTime.MinValue;
    private string _portNotice = "";
    private readonly HttpClient _captureHttp = new() { Timeout = TimeSpan.FromSeconds(35) };
    private readonly System.Windows.Forms.Timer _captureTimer = new() { Interval = 2000 };
    private ToolStripMenuItem _stopRecording = null!;
    private bool _checkingCapture;
    private bool _recording;
    private readonly HttpClient _updateHttp = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 64 * 1024 };
    private readonly CancellationTokenSource _shutdown = new();
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 8000 };
    private ToolStripMenuItem _checkUpdates = null!, _downloadUpdate = null!;
    private bool _checkingUpdates, _startupCheckScheduled;
    private UpdateResult? _availableUpdate;
    private Uri? _balloonRelease;
    private Form? _connectionWindow;
    private PairingWindow? _pairingWindow;
    private TransferWindow? _transferWindow;
    private long _transferSequence;
    private bool _checkingTransfers, _balloonFiles;
    private Button? _connectionUpdates;
    private Label? _connectionDetails;

    // The build may add "+commit" to the version.
    private static string Version => Application.ProductVersion.Split('+')[0];

    [GeneratedRegex(@"open:\s*(\S+)")] private static partial Regex EndpointLine();
    [GeneratedRegex(@"PIN:\s*(\d{4,8})")] private static partial Regex PinLine();
    [GeneratedRegex(@"note:\s*(.+)")] private static partial Regex NoteLine();

    public TrayApp(bool smoke, bool smokeRestart = false)
    {
        _smoke = smoke;
        _log = new LogFile(smoke ? null : LogFile.DefaultPath);
        _log.Write($"WinDock {Version} opened");
        _ = _dispatcher.Handle;
        _trayImage = LoadTrayIcon();
        _icon = new NotifyIcon
        {
            Icon = _trayImage,
            Visible = !smoke,
            Text = "WinDock",
            ContextMenuStrip = new ContextMenuStrip(),
        };
        _icon.ContextMenuStrip.Items.Add("Show connection info", null, (_, _) => ShowInfo());
        _icon.ContextMenuStrip.Items.Add("Pair a phone securely", null, (_, _) => OpenPairing());
        _icon.ContextMenuStrip.Items.Add("Files & Media…", null, (_, _) => OpenTransfers());
        _icon.ContextMenuStrip.Items.Add("Copy URL", null, (_, _) => CopyUrl());
        _icon.ContextMenuStrip.Items.Add("Server port…", null, (_, _) => ConfigureServerPort());
        _icon.ContextMenuStrip.Items.Add("Allow pairing now", null, async (_, _) => await AllowPairing());
        _stopRecording = new ToolStripMenuItem("Stop recording", null, async (_, _) => await StopRecording());
        _stopRecording.Enabled = false;
        _icon.ContextMenuStrip.Items.Add(_stopRecording);
        var captures = new ToolStripMenuItem("Open saved files");
        captures.DropDownItems.Add("Screenshots", null, (_, _) => OpenCaptures(false));
        captures.DropDownItems.Add("Recordings", null, (_, _) => OpenCaptures(true));
        captures.DropDownItems.Add("Signatures", null, (_, _) => OpenCaptures(false, true));
        _icon.ContextMenuStrip.Items.Add(captures);
        _icon.ContextMenuStrip.Items.Add(new ToolStripSeparator());
        var startup = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup());
        _icon.ContextMenuStrip.Opening += (_, _) => startup.Checked = ReadStartup() == StartupState.On;
        _icon.ContextMenuStrip.Items.Add(startup);
        _checkUpdates = new ToolStripMenuItem("Check for updates…", null, async (_, _) => await CheckUpdates(true));
        _downloadUpdate = new ToolStripMenuItem("Download update…", null, (_, _) => OpenRelease(_availableUpdate?.ReleasePage)) { Visible = false };
        _icon.ContextMenuStrip.Items.Add(_checkUpdates);
        _icon.ContextMenuStrip.Items.Add(_downloadUpdate);
        _icon.ContextMenuStrip.Items.Add("Copy diagnostics", null, async (_, _) => await CopyDiagnostics());
        _icon.ContextMenuStrip.Items.Add("Quit WinDock", null, async (_, _) => { if (await StopRecording()) ExitThread(); });
        _icon.DoubleClick += (_, _) => ShowInfo();
        _icon.BalloonTipClicked += (_, _) => { if (_balloonFiles) OpenTransfers(); else if (_balloonRelease is { } page) OpenRelease(page); };
        _updateTimer.Tick += async (_, _) => { _updateTimer.Stop(); await CheckUpdates(false); };
        _captureTimer.Tick += async (_, _) => await CheckCapture();
        _captureTimer.Tick += async (_, _) => await CheckTransfers();
        if (!smoke) _captureTimer.Start();
        _restartTimer.Tick += (_, _) => Restart();
        SystemEvents.SessionEnding += OnSessionEnding;

        if (smoke)
        {
            var deadline = DateTime.UtcNow.AddSeconds(smokeRestart ? 30 : 20);
            var crashPending = smokeRestart;
            Process? crashed = null;
            _smokeTimer = new System.Windows.Forms.Timer { Interval = 200 };
            _smokeTimer.Tick += (_, _) =>
            {
                // A killed process needs a moment to end, and must not count as its own successor.
                if (_pin != "----" && _endpoint.StartsWith("http://") && _server is { HasExited: false } && _server != crashed)
                {
                    if (crashPending) { crashPending = false; crashed = _server; _server.Kill(); return; }
                    Console.WriteLine(smokeRestart ? "TRAY OK: server restarted after a crash, URL and PIN received"
                        : "TRAY OK: server started, URL and PIN received");
                    ExitThread();
                }
                else if (DateTime.UtcNow >= deadline)
                {
                    Fail("Timed out waiting for the server banner.");
                }
            };
            _smokeTimer.Start();
        }
        StartServer();
    }

    private static Icon LoadTrayIcon()
    {
        using var stream = typeof(TrayApp).Assembly.GetManifestResourceStream("WinDock.Tray.WinDock.ico")
            ?? throw new InvalidOperationException("The WinDock tray icon is missing.");
        using var source = new Icon(stream, SystemInformation.SmallIconSize);
        return (Icon)source.Clone();
    }

    private void OnUi(Action action)
    {
        if (_stopping || _dispatcher.IsDisposed) return;
        try { _dispatcher.BeginInvoke(action); }
        catch (InvalidOperationException) { /* shutdown won the race */ }
    }

    private void StartServer()
    {
        _transferSequence = 0;
        _pairingWindow?.Close();
        _server?.Dispose();
        _server = null;
        _crashReason = new CrashReason();
        _portNotice = "";
        _endpoint = "starting…";
        _secureEndpoint = null;
        _securePin = null;
        _pairUrl = null;
        _pin = "----";
        RefreshConnectionInfo();
        var root = AppContext.BaseDirectory;
        var bundledNode = Path.Combine(root, "node.exe");
        var psi = new ProcessStartInfo
        {
            FileName = File.Exists(bundledNode) ? bundledNode : "node",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = root,
        };
        psi.Environment["WINDOCK_TRAY"] = "1"; // Asks the server for log lines and address changes.
        try { ServerPortSettings.Load(ServerPortSettings.SettingsPath)?.Apply(psi); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { OnUi(() => Fail("Could not read the server port setting: " + ex.Message)); return; }
        psi.ArgumentList.Add(Path.Combine(root, "server.js"));
        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var reason = _crashReason;
        _server = proc;
        proc.OutputDataReceived += (_, e) => OnUi(() => { if (_server == proc) ReadBanner(e.Data); });
        proc.ErrorDataReceived += (_, e) => {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            lock (reason) reason.Add(e.Data);
            _log.Write(e.Data.StartsWith("log: ", StringComparison.Ordinal) ? e.Data[5..] : e.Data);
        };
        proc.Exited += (_, _) => {
            // Wait for redirected stderr to drain before showing the failure reason.
            _ = Task.Run(() => {
                try
                {
                    proc.WaitForExit();
                    var code = proc.ExitCode;
                    string text;
                    lock (reason) text = reason.Text;
                    OnUi(() => { if (_server == proc) ServerStopped(code, text); });
                }
                catch (InvalidOperationException) { /* disposed during shutdown */ }
            });
        };
        try
        {
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
        }
        catch (Exception ex) { OnUi(() => Fail(ex.Message)); }
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e) => _signingOut = DateTime.UtcNow;

    private void ServerStopped(int exitCode, string reason)
    {
        var wasReady = _pin != "----";
        // The exit code of a killed process is a large negative number; users know the hexadecimal form.
        var code = exitCode is >= 0 and < 1000 ? exitCode.ToString() : $"0x{exitCode:X8}";
        _log.Write($"server stopped with code {code}{(reason.Length > 0 ? ": " + reason : "")}");
        var wait = RestartPolicy.SignOutWait(DateTime.UtcNow, _signingOut) ?? _restarts.OnExit(DateTime.UtcNow, wasReady);
        if (wait is not { } delay)
        {
            Fail($"{(wasReady ? "The server stopped several times." : "The server could not start.")} {(reason.Length > 0 ? reason : $"Exit code {code}.")}");
            return;
        }
        _log.Write($"restarting in {delay.TotalSeconds:0} seconds");
        ShowNotRunning("restarting…", "WinDock — restarting");
        RestartIn(delay);
    }

    private void RestartIn(TimeSpan delay)
    {
        _restartTimer.Interval = (int)delay.TotalMilliseconds;
        _restartTimer.Start();
    }

    private void Restart()
    {
        _restartTimer.Stop();
        // The sign-out may have begun after this restart was planned.
        if (RestartPolicy.SignOutWait(DateTime.UtcNow, _signingOut) is { } wait) { RestartIn(wait); return; }
        _restarted = true;
        StartServer();
    }

    private void ShowNotRunning(string endpoint, string iconText)
    {
        _pairingWindow?.Close();
        _endpoint = endpoint;
        _secureEndpoint = null;
        _securePin = null;
        _pairUrl = null;
        _pin = "----";
        _portNotice = "";
        _recording = false;
        _stopRecording.Enabled = false;
        _icon.Text = iconText;
        _captureTimer.Stop();
        RefreshConnectionInfo();
    }

    private void Fail(string message)
    {
        _pairingWindow?.Close();
        _log.Write($"stopped trying: {message}");
        if (_smoke) { Environment.ExitCode = 1; Console.Error.WriteLine($"TRAY FAILED: {message}"); ExitThread(); return; }
        ShowNotRunning("not running", "WinDock — not running");
        if (MessageBox.Show($"WinDock could not run its server.\n\n{message}\n\nOpen Server port settings? You can also open them later from the tray menu.",
            "WinDock", MessageBoxButtons.YesNo, MessageBoxIcon.Error) == DialogResult.Yes) ConfigureServerPort();
    }

    /// <summary>For bug reports. The text only goes to the clipboard; the user sees it before sending it.</summary>
    private async Task CopyDiagnostics()
    {
        int? port = null, securePort = null, sessions = null;
        var server = _endpoint; // "starting…", "restarting…" or "not running"
        if (Uri.TryCreate(_endpoint, UriKind.Absolute, out var endpoint))
        {
            port = endpoint.Port;
            server = "running, but not answering";
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                (securePort, sessions) = Diagnostics.ReadServer(await _captureHttp.GetStringAsync(
                    $"http://127.0.0.1:{endpoint.Port}/api/pairing/diagnostics", timeout.Token));
                server = "running";
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { if (_stopping) return; }
        }
        var text = Diagnostics.Build(new DiagnosticsInfo(Version, Environment.OSVersion.Version, server, port, securePort, sessions, ReadStartup()), _log.Tail(40));
        try
        {
            // Another program can hold the clipboard for a moment.
            Clipboard.SetDataObject(text, copy: true, retryTimes: 10, retryDelay: 100);
            ShowBalloon("Diagnostics copied", "Paste them into your bug report. They contain no PINs, keys or names.");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            MessageBox.Show("The clipboard is in use by another program. Please try again.", "WinDock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private StartupState ReadStartup()
    {
        try { return _startup.State; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return StartupState.Off; }
    }

    private void ToggleStartup()
    {
        try
        {
            var wasOn = _startup.State == StartupState.On;
            if (wasOn) _startup.Disable();
            else _startup.Enable();
            var state = _startup.State;
            _log.Write($"start with Windows: {state}");
            if (state == StartupState.BlockedByWindows)
            {
                // Somebody switched WinDock off in Windows itself. Only that page may change it.
                ShowBalloon("Windows keeps WinDock from starting", "Switch WinDock on in the list that opens now.");
                Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true });
            }
            else ShowBalloon("Start with Windows", state == StartupState.On ? "WinDock now starts when you sign in." : "WinDock no longer starts by itself.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show("Could not change the startup setting.\n\n" + ex.Message, "WinDock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ConfigureServerPort()
    {
        if (!ServerPortDialog.Show()) return;
        if (_server is null || _endpoint == "not running" || _restartTimer.Enabled)
        {
            _restartTimer.Stop();
            _restarts.Reset();
            StartServer();
            return;
        }
        MessageBox.Show("Port setting saved. Quit WinDock from its tray menu and reopen it to apply the change, then find your PC again on the phone.",
            "WinDock", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ReadBanner(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        if (line.TrimStart().StartsWith("pair:")) { _pairUrl = line.Split("pair:", 2)[1].Trim(); RefreshConnectionInfo(); return; }
        if (line.TrimStart().StartsWith("secure:")) { _secureEndpoint = line.Split("secure:", 2)[1].Trim(); RefreshConnectionInfo(); return; }
        if (line.TrimStart().StartsWith("secure-code:")) { _securePin = line.Split("secure-code:", 2)[1].Trim(); RefreshConnectionInfo(); return; }
        var note = NoteLine().Match(line);
        if (note.Success) _portNotice = note.Groups[1].Value;
        var endpoint = EndpointLine().Match(line);
        if (endpoint.Success) { _endpoint = endpoint.Groups[1].Value; RefreshConnectionInfo(); }
        var pin = PinLine().Match(line);
        if (!pin.Success) return;
        _pin = pin.Groups[1].Value;
        RefreshConnectionInfo();
        _log.Write($"server ready on port {(Uri.TryCreate(_endpoint, UriKind.Absolute, out var uri) ? uri.Port : 0)}{(_portNotice.Length > 0 ? $" ({_portNotice})" : "")}");
        _icon.Text = "WinDock — running";
        if (!_smoke) _captureTimer.Start();
        if (!_smoke)
        {
            ShowBalloon(_restarted ? "WinDock restarted" : "WinDock is running",
                _restarted ? $"It had stopped unexpectedly. Phones paired by QR code reconnect by themselves.\nNew PIN {_pin}" : $"{_endpoint}\nPIN {_pin}");
            _restarted = false;
            if (!_startupCheckScheduled) { _startupCheckScheduled = true; _updateTimer.Start(); }
        }
    }

    private async Task AllowPairing()
    {
        if (!Uri.TryCreate(_endpoint, UriKind.Absolute, out var endpoint) || _stopping) return;
        try
        {
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
                { Timeout = TimeSpan.FromSeconds(5) };
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"http://127.0.0.1:{endpoint.Port}/api/pairing/reset");
            request.Headers.Add("X-WinDock-Local-Action", "allow-pairing");
            request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(request, _shutdown.Token);
            response.EnsureSuccessStatusCode();
            if (!_stopping) ShowBalloon("Pairing is available", $"Enter PIN {_pin} on your phone. A device with too many attempts must still wait for its own timeout.");
        }
        catch (OperationCanceledException) when (_stopping) { }
        catch (Exception)
        {
            if (!_stopping) MessageBox.Show("Could not reopen pairing. Check that WinDock is running and try again.",
                "WinDock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void RefreshConnectionInfo()
    {
        if (_connectionDetails is { IsDisposed: false })
            _connectionDetails.Text = $"Browser / preview:\n{_endpoint}\nPairing PIN: {_pin}\n\n" +
                (_pairUrl is not null ? "Android: choose 'Pair a phone securely' in the tray menu, then scan the code.\n\n" : "") +
                (_secureEndpoint is null ? "" :
                    $"Play app (HTTPS):\n{_secureEndpoint}\nSecure pairing PIN: {_securePin}\n\n") +
                $"{(_portNotice.Length > 0 ? _portNotice + "\n\n" : "")}Both devices must be on the same network. USB tethering is also supported.";
    }

    private void OpenPairing()
    {
        if (_pairingWindow is { IsDisposed: false })
        {
            if (_pairingWindow.WindowState == FormWindowState.Minimized) _pairingWindow.WindowState = FormWindowState.Normal;
            _pairingWindow.Activate(); return;
        }
        if (Uri.TryCreate(_pairUrl, UriKind.Absolute, out var uri) && PairingClient.IsLocalPairPage(uri))
        {
            var form = new PairingWindow(new PairingClient(uri), () => {
                // Keep the existing local management tools available on explicit request.
                try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
                catch (Exception) { MessageBox.Show("Couldn't open the local connection tools. Try again in a moment.", "WinDock"); }
            }) { Icon = _trayImage };
            form.FormClosed += (_, _) => _pairingWindow = null;
            _pairingWindow = form; form.Show();
        }
        else MessageBox.Show("Secure pairing is starting. Try again in a moment. If it stays unavailable, check WinDock's connection diagnostics.", "WinDock");
    }

    private void ShowInfo()
    {
        if (_connectionWindow is { IsDisposed: false }) { RefreshConnectionInfo(); _connectionWindow.Activate(); return; }
        var form = new Form { Text = "WinDock", AutoScaleMode = AutoScaleMode.Dpi,
            ClientSize = new Size(520, 480), MinimumSize = new Size(520, 500),
            StartPosition = FormStartPosition.CenterScreen, MaximizeBox = false };
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 1, RowCount = 5 };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(new Label { Text = "WinDock " + UpdateChecker.InstalledVersion, AutoSize = true,
            Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold), Margin = new Padding(0, 0, 0, 16) });
        _connectionDetails = new Label { AutoSize = true, Dock = DockStyle.Fill };
        RefreshConnectionInfo(); panel.Controls.Add(_connectionDetails);
        var pair = new Button { Text = "Pair a phone securely", AutoSize = true, Padding = new Padding(8), Anchor = AnchorStyles.Left };
        pair.Click += (_, _) => OpenPairing(); panel.Controls.Add(pair);
        var updates = new Button { Text = "Check for updates…", AutoSize = true, Padding = new Padding(8), Anchor = AnchorStyles.Left };
        updates.Enabled = !_checkingUpdates;
        if (_checkingUpdates) updates.Text = "Checking for updates…";
        _connectionUpdates = updates;
        updates.Click += async (_, _) => {
            updates.Enabled = false;
            try { await CheckUpdates(true); }
            finally { if (!updates.IsDisposed) updates.Enabled = true; }
        };
        panel.Controls.Add(updates);
        var close = new Button { Text = "Close", AutoSize = true, Anchor = AnchorStyles.Right, DialogResult = DialogResult.Cancel };
        close.Click += (_, _) => form.Close(); panel.Controls.Add(close); form.CancelButton = close;
        form.Controls.Add(panel); form.FormClosed += (_, _) => { _connectionWindow = null; _connectionUpdates = null; _connectionDetails = null; };
        _connectionWindow = form; form.Show();
    }

    private void ShowBalloon(string title, string text, Uri? release = null)
    {
        _balloonFiles = false;
        _balloonRelease = release;
        _icon.ShowBalloonTip(8000, title, text, ToolTipIcon.Info);
    }

    private Uri? TransferEndpoint() => Uri.TryCreate(_endpoint,UriKind.Absolute,out var value) && value.Scheme=="http"
        ? new Uri($"http://127.0.0.1:{value.Port}/api/transfers/local") : null;
    private void OpenTransfers()
    {
        if(TransferEndpoint() is not { } endpoint)return;
        if(_transferWindow is { IsDisposed:false }) { _transferWindow.Show(); _transferWindow.Activate(); return; }
        _transferWindow=new TransferWindow(endpoint); _transferWindow.Show();
    }
    private async Task CheckTransfers()
    {
        if(_checkingTransfers||_stopping||TransferEndpoint() is not { } endpoint)return;
        _checkingTransfers=true;
        try {
            using var request=new HttpRequestMessage(HttpMethod.Get,endpoint); request.Headers.Add("x-windock-files","local");
            using var response=await _captureHttp.SendAsync(request); if(!response.IsSuccessStatusCode)return;
            using var document=JsonDocument.Parse(await response.Content.ReadAsStringAsync()); if(_stopping)return;
            foreach(var item in document.RootElement.GetProperty("events").EnumerateArray()) {
                var sequence=item.GetProperty("sequence").GetInt64(); if(sequence<=_transferSequence)continue; _transferSequence=sequence;
                var phase=item.GetProperty("phase").GetString();
                if(phase is not ("incoming" or "completed" or "failed"))continue;
                ShowBalloon(phase=="incoming"?"Receiving files":phase=="completed"?"Files received":"Transfer interrupted",$"{item.GetProperty("count").GetInt32()} selected file(s). Click for Files & Media."); _balloonFiles=true;
            }
        } catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or JsonException) { }
        finally { _checkingTransfers=false; }
    }

    private async Task CheckUpdates(bool interactive)
    {
        if (interactive) _updateTimer.Stop();
        if (_checkingUpdates || _stopping) return;
        _checkingUpdates = true;
        _checkUpdates.Enabled = false;
        if (_connectionUpdates is { IsDisposed: false }) { _connectionUpdates.Enabled = false; _connectionUpdates.Text = "Checking for updates…"; }
        _checkUpdates.Text = "Checking for updates…";
        try
        {
            var result = await new UpdateChecker(_updateHttp, UpdateChecker.InstalledVersion).CheckAsync(_shutdown.Token);
            if (_stopping) return;
            if (result.Status != UpdateStatus.Failed)
            {
                _availableUpdate = result.Status == UpdateStatus.Available ? result : null;
                _downloadUpdate.Visible = _availableUpdate is not null;
                _downloadUpdate.Text = "Download WinDock " + result.Version + "…";
            }
            if (!result.ShouldNotify(interactive)) return;
            if (result.Status == UpdateStatus.Available)
            {
                if (!interactive) ShowBalloon("WinDock update available", $"Version {result.Version} is ready. Click to open the WinDock download page.", result.ReleasePage);
                else if (MessageBox.Show($"WinDock {result.Version} is available.\nYou have {UpdateChecker.InstalledVersion}.\n\nOpen the WinDock download page? Download the installer, quit WinDock, then run it. Your dock settings are kept.",
                    "WinDock update", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) OpenRelease(result.ReleasePage);
            }
            else MessageBox.Show(result.Status == UpdateStatus.Current
                ? $"You’re up to date.\nInstalled version: {UpdateChecker.InstalledVersion}"
                : "Couldn’t check for updates. Check your internet connection and try again. You can also find downloads at windock.vercel.app/#download.",
                "WinDock updates", MessageBoxButtons.OK, result.Status == UpdateStatus.Current ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        finally
        {
            _checkingUpdates = false;
            if (!_stopping) {
                _checkUpdates.Enabled = true; _checkUpdates.Text = "Check for updates…";
                if (_connectionUpdates is { IsDisposed: false }) { _connectionUpdates.Enabled = true; _connectionUpdates.Text = "Check for updates…"; }
            }
        }
    }

    private static void OpenRelease(Uri? page)
    {
        if (page is null) return;
        try { Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show($"Couldn’t open your browser. Visit {page}\n\n{ex.Message}", "WinDock updates", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private void CopyUrl()
    {
        if (_endpoint.StartsWith("http", StringComparison.OrdinalIgnoreCase)) Clipboard.SetText(_endpoint);
    }

    private Uri? CaptureEndpoint(string suffix = "") => Uri.TryCreate(_endpoint, UriKind.Absolute, out var endpoint)
        && endpoint.Scheme == "http" ? new Uri($"http://127.0.0.1:{endpoint.Port}/api/capture{suffix}") : null;

    private async Task CheckCapture()
    {
        if (_checkingCapture || _stopping || CaptureEndpoint() is not { } endpoint) return;
        _checkingCapture = true;
        try
        {
            var json = await _captureHttp.GetStringAsync(endpoint);
            if (_stopping || CaptureEndpoint() != endpoint) return;
            using var document = JsonDocument.Parse(json);
            var phase = document.RootElement.GetProperty("phase").GetString();
            var active = phase is "starting" or "recording" or "stopping";
            _stopRecording.Enabled = active && phase != "stopping";
            _icon.Text = active ? "WinDock — screen recording" : "WinDock — running";
            if (active && !_recording) ShowBalloon("Screen recording started", "Your main monitor is being recorded without audio. Right-click WinDock to stop.");
            _recording = active;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { }
        finally { _checkingCapture = false; }
    }
    private async Task<bool> StopRecording()
    {
        if (CaptureEndpoint("/stop") is not { } endpoint) return true;
        try
        {
            using var response = await _captureHttp.PostAsync(endpoint, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
            response.EnsureSuccessStatusCode();
            await CheckCapture();
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            MessageBox.Show("Could not save the recording. Check the connection and try stopping again before quitting.", "WinDock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }
    private static void OpenCaptures(bool video, bool signature = false)
    {
        var root = Environment.GetFolderPath(video ? Environment.SpecialFolder.MyVideos : Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrEmpty(root)) root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), video ? "Videos" : "Pictures");
        var folder = signature ? Path.Combine(root, "WinDock", "Signatures") : Path.Combine(root, "WinDock");
        try { Directory.CreateDirectory(folder); Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "WinDock captures", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_stopping)
        {
            _stopping = true;
            _connectionWindow?.Close();
            _pairingWindow?.Close();
            _transferWindow?.Close();
            SystemEvents.SessionEnding -= OnSessionEnding;
            _restartTimer.Dispose();
            _updateTimer.Dispose();
            _shutdown.Cancel();
            _updateHttp.Dispose();
            _shutdown.Dispose();
            _captureTimer.Dispose();
            _captureHttp.Dispose();
            _smokeTimer?.Dispose();
            _icon.Visible = false;
            _icon.ContextMenuStrip?.Dispose();
            _icon.Dispose();
            _trayImage.Dispose();
            try
            {
                if (_server is { HasExited: false })
                {
                    _server.Kill(entireProcessTree: true);
                    _server.WaitForExit(5000);
                }
            }
            catch (InvalidOperationException) { /* never started or already exited */ }
            _server?.Dispose();
            _log.Write("WinDock closed");
            _dispatcher.Dispose();
        }
        base.Dispose(disposing);
    }
}
