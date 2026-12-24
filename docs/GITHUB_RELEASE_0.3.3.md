# GitHub release 0.3.3

Release source is tracked in [PR #64](https://github.com/aliihsaad/WinDock/pull/64)
and the `v0.3.3` tag. Windows and Linux assets were built and tested by workflow
[`51637764593`](https://github.com/aliihsaad/WinDock/actions/runs/51637764593)
from `bc3dbf9`. Later changes cover only the website, the download feed and this
record; the packaged application source is unchanged.

## Confirmed on device

On December 24, 2026, the user confirmed on their physical Android phone that a
running app comes to the front and that a closed app reopens. They used a Windows
test build of this branch from before the second review round and the version bump.

Not confirmed on real hardware: laptop brightness (#52) and Bitdefender with the new
build (#63). Both issues stay open until their reporters confirm the fixes.

## Package identity

- Host and installer: 0.3.3.
- Android: 0.3.3, version code 13, existing GitHub debug channel. The app source is
  unchanged since 0.3.2 apart from the version.
- Required Android signing certificate SHA-256:
  `488186d4c2e70bd171bafd8fe7a11b8cce7d0fa7863113f334e07f66f57f83c1`.
- Linux packages: 0.3.3-1, x86-64 Hyprland.

## Final validation

- JavaScript regression suite: 42/42 groups passed after the version bump.
- All eight native Windows test projects passed, including 54 input, 42 update and
  13 running-app and brightness assertions.
- Fresh installation, packaged startup, upgrade and uninstall passed in clean CI.
- Android debug build, JVM tests and lint passed. The APK reports 0.3.3/code 13 and
  its certificate matches the established GitHub identity above.
- Linux installation, startup, upgrade and uninstall passed in CI containers.
- The updated website pages were checked at desktop and 375 px width.

Final assets and checksums are in `artifacts/release-0.3.3/`. Android is the verified
local build with the existing certificate, not the disposable CI debug APK.

| Asset | Bytes | SHA-256 |
| --- | ---: | --- |
| WinDockSetup.exe | 124410866 | `7221591720859224685c625ef91ae6135eec6ca6af459181a03af946343ccae9` |
| WinDock-android-debug.apk | 3110202 | `3b23b080390619abe841c1cef3564abbc56808331b495cbb74cd7a98c16d55b4` |
| WinDock-linux-amd64.deb | 31891816 | `3fa061a4f4401e22d8be6143b97f8219ea8209801c6e4b0596705461bc1a9201` |
| WinDock-linux-x64.pkg.tar.zst | 44859517 | `73ab94ffefe188ea8ca1246a06ebf62358c9a9f972af40b7b1c94c05769f701d` |

## Publication

Upload the assets as a draft first, merge once the PR checks pass, then publish the
release right away: the merge puts the new download feed live. Verify public asset
hashes and the live feed afterwards.

Windows remains unsigned. Android retains its existing debug signing identity.
No installable iPhone release is included.
