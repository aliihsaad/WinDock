# WinDock 0.3.4 — release overview

WinDock runs by itself on Windows: it can start with Windows, restarts its server after
a crash, copies diagnostics for a bug report, and checks for the current song with one
lasting helper. The Android app no longer leaves the space at the screen edges twice.
See [the changelog](../CHANGELOG.md) and
[PR #67](https://github.com/aliihsaad/WinDock/pull/67). Package details are in
[GITHUB_RELEASE_0.3.4.md](GITHUB_RELEASE_0.3.4.md).

On December 29, 2026, the user confirmed on their physical Android tablet and phone that
the quick controls island touches the top edge, using a test build of the Android app.
Issue #52 (laptop brightness) and issue #66 (firewall help) stay open until their
reporters confirm. Issue #63 (Bitdefender) was confirmed with 0.3.3 and is closed.

Version 0.3.4 uses Android version code 14 with the established GitHub signing
certificate. Windows, Android and Linux packages must carry the same release
version. Existing unsigned Windows and GitHub Android signing policies continue.

Publish the packages first, then the download feed and website together. No
installable iPhone or macOS release is included.
