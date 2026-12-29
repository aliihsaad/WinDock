## WinDock 0.3.4

WinDock now runs by itself: it starts with Windows and comes back after a crash.

- **Start with Windows:** switch it on or off in the tray menu. Installing an update
  keeps your choice; before, an update could switch it off. If Wi-Fi connects later
  than WinDock, WinDock notices and shows the right address.
- **Back after a crash:** if WinDock's server stops unexpectedly, WinDock restarts it.
  If that keeps happening, it stops and tells you why.
- **Lighter on your PC:** WinDock no longer starts a program every two seconds to ask
  for the current song. On our test PC this took about 14% of one processor core
  before and less than 1% now.
- **Quick controls touch the top edge again:** on some Android phones and tablets, the
  island hung a little below the edge. This fix is in the Android app.
- **Easier bug reports:** **Copy diagnostics** in the tray menu copies the versions,
  ports and last log lines. PINs, keys, file names and music titles stay out, and
  nothing is sent anywhere.
- **Clearer connection help:** it now says which phones need which port (#66).
- **Security:** the connection library is updated and fixes five known flaws that
  could be used to overload WinDock.

Update both the PC companion and the Android app.

### Upgrade

1. Quit the Windows companion and run WinDockSetup.exe under the same Windows
   account, or update the Linux package. Keep your existing data; do not uninstall
   or clear it. If an earlier update switched off starting with Windows, switch it
   on again in the tray menu. From now on, updates keep it.
2. Install WinDock-android-debug.apk over the existing Android app. Version 0.3.4
   uses version code 14 and the existing GitHub signing certificate. The historical
   filename is retained for compatibility with update checks.
   Public APKs older than 0.2.2 used a different signing key and require uninstalling
   that old Android app first. This resets phone-only settings; the PC dock is kept.
3. Open the companion and phone app. Existing secure pairings should reconnect.
   Users moving from the older PIN-only connection can choose Scan computer code
   to enable secure features. The GitHub APK retains older HTTP/PIN connections;
   file transfer requires the new secure connection.

Android 7 or newer and an up-to-date compatible WebView are required. Android's
App updates checks the WinDock download feed and opens the website download page; it does not use
Google Play or silently install updates. Updating this GitHub version requires
the same signing certificate. Google Play delivery is a separate future channel.

### Scope and known limitations

- Windows packages are unsigned; Android retains the existing debug certificate
  and debug build configuration. Stable version numbering does not change these
  signing properties. Verify the supplied SHA-256 checksums.
- Linux packages support x86-64 Hyprland desktops; see the Linux instructions below.
- Galaxy S4 automatic Performance mode detection remains tracked in #9; use
  manual On when needed. The laptop brightness fix from 0.3.3 (#52) still awaits
  confirmation from the person who reported it.
  Windows can still refuse to bring an app forward, for example while a program
  running as administrator is in front. Network-specific firewall permission can still be required.
- Native Voice to PC was removed; voice typing through the Android keyboard
  remains available. No microphone or broad storage permission is required.
- iOS source is not an installable iPhone release. No macOS host is included.
