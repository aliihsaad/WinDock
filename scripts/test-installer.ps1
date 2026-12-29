param()
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$artifactsRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'artifacts'))
$installRoot = Join-Path $artifactsRoot ('installer-smoke-' + [guid]::NewGuid().ToString('N'))
if (-not $installRoot.StartsWith($artifactsRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Test path escaped artifacts.' }
$setupPath = Join-Path $artifactsRoot 'installer\WinDockSetup.exe'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{A5613067-949D-4D26-B81D-8FD6328D8A7A}_is1'
$shortcutPath = Join-Path ([Environment]::GetFolderPath('Programs')) 'WinDock.lnk'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (Test-Path -LiteralPath $uninstallKey) { throw 'An installed WinDock already exists; refusing to replace it during testing.' }
if (Test-Path -LiteralPath $shortcutPath) { throw 'An existing WinDock Start menu shortcut would conflict with this test.' }
if (Get-ItemProperty -LiteralPath $runKey -Name 'WinDock' -ErrorAction SilentlyContinue) { throw 'An existing WinDock autostart setting would conflict with this test.' }
$personalConfig = Join-Path $env:APPDATA 'windock\config.json'
$originalConfig = if (Test-Path -LiteralPath $personalConfig) { [Convert]::ToBase64String([IO.File]::ReadAllBytes($personalConfig)) } else { $null }
New-Item -ItemType Directory -Path $installRoot -Force | Out-Null
$oldPort = $env:PORT
$oldConfig = $env:WINDOCK_CONFIG
$installed = $false
$logFolder = Join-Path $env:LOCALAPPDATA 'WinDock\logs'
$checkLog = $false
try {
    $arguments = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOCLOSEAPPLICATIONS','/NORESTARTAPPLICATIONS','/SP-','/TASKS=!desktopicon,!autostart',('/DIR="'+$installRoot+'"'),('/LOG="'+(Join-Path $artifactsRoot 'installer-smoke-install.log')+'"'))
    $setup = Start-Process -FilePath $setupPath -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    if ($setup.ExitCode -ne 0) { throw "Install failed: $($setup.ExitCode)" }
    $installed = $true
    $registered = Get-ItemProperty -LiteralPath $uninstallKey
    if ($registered.InstallLocation.TrimEnd('\') -ne $installRoot) { throw 'Installer registered an unexpected location.' }
    foreach ($file in @('WinDockTray.exe','WinDockHelper.exe','node.exe','server.js','public\index.html','public\now-playing.js','src\platform\windows.js','node_modules\ws\index.js','unins000.exe')) {
        if (-not (Test-Path -LiteralPath (Join-Path $installRoot $file))) { throw "Missing installed file: $file" }
    }
    if (-not (Test-Path -LiteralPath $shortcutPath)) { throw 'Start menu shortcut missing.' }
    if (Test-Path -LiteralPath (Join-Path $installRoot 'config.json')) { throw 'Personal config included in installer.' }
    Write-Output 'PASS fresh installation, runtime files, Start menu entry, and uninstall registration.'
    $env:PORT = '18625'
    $env:WINDOCK_CONFIG = Join-Path $installRoot 'smoke-config.json'
    foreach ($mode in @('--smoke-test', '--smoke-restart')) {
        $tray = Start-Process -FilePath (Join-Path $installRoot 'WinDockTray.exe') -ArgumentList $mode -WorkingDirectory $installRoot -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $artifactsRoot 'installer-smoke-tray.stdout.log') -RedirectStandardError (Join-Path $artifactsRoot 'installer-smoke-tray.stderr.log')
        # Windows PowerShell 5.1 can lose ExitCode for redirected Start-Process
        # unless the process handle is retained before waiting for termination.
        $null = $tray.Handle
        if (-not $tray.WaitForExit(45000)) { throw 'Installed tray smoke test timed out.' }
        $tray.WaitForExit() # Finish draining redirected output after termination.
        $trayExitCode = $tray.ExitCode
        $tray.Dispose()
        $exitLabel = if ($null -eq $trayExitCode) { 'unavailable' } else { "$trayExitCode" }
        Write-Output "Installed tray exit code: $exitLabel"
        if ($null -eq $trayExitCode -or $trayExitCode -ne 0) { throw "Installed tray smoke test failed (exit code $exitLabel); see artifacts/installer-smoke-tray.stderr.log." }
        if ((Get-Content -LiteralPath (Join-Path $artifactsRoot 'installer-smoke-tray.stdout.log') -Raw) -notmatch 'TRAY OK') { throw 'Installed host readiness was not verified.' }
        Write-Output "PASS installed app ($mode): bundled server ready, URL/PIN received, clean exit."
    }
    [IO.File]::WriteAllText((Join-Path $installRoot 'preserve-test.txt'), 'upgrade sentinel')
    $upgrade = Start-Process -FilePath $setupPath -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    if ($upgrade.ExitCode -ne 0 -or [IO.File]::ReadAllText((Join-Path $installRoot 'preserve-test.txt')) -ne 'upgrade sentinel') { throw 'Upgrade failed or removed unrelated data.' }
    Write-Output 'PASS reinstall/upgrade preserves existing data.'
    # The tray changes the startup entry between updates. A normal update has no /TASKS choice.
    $update = @($arguments | Where-Object { $_ -notlike '/TASKS=*' })
    $entry = '"' + (Join-Path $installRoot 'WinDockTray.exe') + '"'
    function Read-StartupEntry { (Get-ItemProperty -LiteralPath $runKey -Name 'WinDock' -ErrorAction SilentlyContinue).WinDock }
    function Set-StartupEntry {
        # A fresh Windows account has no Run key yet. Never use -Force on an existing one: that empties it.
        if (-not (Test-Path -LiteralPath $runKey)) { New-Item -Path $runKey -Force | Out-Null }
        New-ItemProperty -LiteralPath $runKey -Name 'WinDock' -Value $entry -Force | Out-Null
    }
    function Install-Update {
        $process = Start-Process -FilePath $setupPath -ArgumentList $update -WindowStyle Hidden -Wait -PassThru
        if ($process.ExitCode -ne 0) { throw "Update failed: $($process.ExitCode)" }
    }
    if (Read-StartupEntry) { throw 'The first installation must not switch on Start with Windows.' }
    Set-StartupEntry
    Install-Update
    if ((Read-StartupEntry) -ne $entry) { throw 'An update switched off Start with Windows.' }
    Remove-ItemProperty -LiteralPath $runKey -Name 'WinDock'
    Install-Update
    if (Read-StartupEntry) { throw 'An update switched Start with Windows on again.' }
    Write-Output 'PASS updates keep the Start with Windows setting, on and off.'
    # Leftovers that uninstalling must remove: the entry made by the tray, and the log.
    Set-StartupEntry
    if (-not (Test-Path -LiteralPath $logFolder)) {
        New-Item -ItemType Directory -Path $logFolder -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $logFolder 'windock.log'), 'log sentinel')
        $checkLog = $true
    }
} finally {
    $env:PORT = $oldPort
    $env:WINDOCK_CONFIG = $oldConfig
    if ($installed) {
        $registered = Get-ItemProperty -LiteralPath $uninstallKey
        if ($registered.InstallLocation.TrimEnd('\') -ne $installRoot) { throw 'Uninstall target changed; refusing cleanup.' }
        $uninstall = Start-Process -FilePath (Join-Path $installRoot 'unins000.exe') -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') -WindowStyle Hidden -Wait -PassThru
        if ($uninstall.ExitCode -ne 0) { throw 'Uninstaller failed.' }
        if ((Test-Path -LiteralPath $uninstallKey) -or (Test-Path -LiteralPath (Join-Path $installRoot 'WinDockTray.exe')) -or (Test-Path -LiteralPath $shortcutPath)) { throw 'Uninstall left managed app files or registration behind.' }
        if (Get-ItemProperty -LiteralPath $runKey -Name 'WinDock' -ErrorAction SilentlyContinue) { throw 'Uninstall left the Start with Windows entry behind.' }
        if ($checkLog -and (Test-Path -LiteralPath $logFolder)) { throw 'Uninstall left the log behind.' }
        Write-Output 'PASS uninstall removes managed files, shortcut, registration, startup entry and log.'
    }
    $currentConfig = if (Test-Path -LiteralPath $personalConfig) { [Convert]::ToBase64String([IO.File]::ReadAllBytes($personalConfig)) } else { $null }
    if ($currentConfig -cne $originalConfig) { throw 'Personal dock configuration changed.' }
    Write-Output 'PASS personal dock configuration unchanged.'
}
