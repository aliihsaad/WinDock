# WinDock 0.3.3 — release overview

A reliability release: running apps come to the front, closed apps reopen, no
temporary DLL for antivirus software to report, laptop brightness without false
errors, a dock backup, and startup that recovers after a crash. See
[the changelog](../CHANGELOG.md) and
[PR #64](https://github.com/aliihsaad/WinDock/pull/64). Package details are in
[GITHUB_RELEASE_0.3.3.md](GITHUB_RELEASE_0.3.3.md).

On December 24, 2026, the user confirmed on their physical Android phone that a
running app comes to the front and that a closed app reopens, using a Windows test
build of this branch. Issues #52 (laptop brightness) and #63 (Bitdefender) stay open
until their reporters confirm the fixes.

Version 0.3.3 uses Android version code 13 with the established GitHub signing
certificate. Windows, Android and Linux packages must carry the same release
version. Existing unsigned Windows and GitHub Android signing policies continue.

Publish the packages first, then the download feed and website together. No
installable iPhone or macOS release is included.
