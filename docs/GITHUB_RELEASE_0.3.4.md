# GitHub release 0.3.4

Release source is tracked in [PR #67](https://github.com/aliihsaad/WinDock/pull/67)
and the `v0.3.4` tag. Windows and Linux assets were built and tested by workflow
[`52510640593`](https://github.com/aliihsaad/WinDock/actions/runs/52510640593)
from `f0c9347`. Later changes cover only the website, the download feed and this
record; the packaged application source is unchanged.

## Confirmed on device

On December 29, 2026, the user confirmed on their physical Android tablet and phone
that the quick controls island touches the top edge. They also started a Windows test
build of this branch and used **Copy diagnostics**. Both were from before the version
bump.

The new music check was tested on the user's PC with test players: song changes, pause,
play, a missing picture and switching between two players.

Not confirmed on real hardware: switching **Start with Windows** by hand, and the new
Windows build together with a physical phone. Laptop brightness (#52) and firewall help
(#66) stay open until their reporters confirm.

## Package identity

- Host and installer: 0.3.4.
- Android: 0.3.4, version code 14, existing GitHub debug channel.
- Required Android signing certificate SHA-256:
  `488186d4c2e70bd171bafd8fe7a11b8cce7d0fa7863113f334e07f66f57f83c1`.
- Linux packages: 0.3.4-1, x86-64 Hyprland.

## Final validation

- JavaScript regression suite: 44/44 groups passed on the final application source.
- All eight native Windows test projects and the native pairing check passed, including
  66 tray assertions for startup, crash restart and diagnostics.
- Fresh installation, packaged startup, upgrade and uninstall passed in clean CI. The
  installer test also covers that an update keeps the **Start with Windows** choice.
- Android debug build, JVM tests and lint passed. The APK reports 0.3.4/code 14 and
  its certificate matches the established GitHub identity above.
- Linux installation, startup, upgrade and uninstall passed in CI containers.
- The updated website pages were checked at desktop and 375 px width.
- The iPhone build did not run on this pull request, because GitHub had no free Mac. It
  is not a required check, and no iPhone app is released.

Final assets and checksums are in `artifacts/release-0.3.4/`. Android is the verified
local build with the existing certificate, not the disposable CI debug APK.

| Asset | Bytes | SHA-256 |
| --- | ---: | --- |
| WinDockSetup.exe | 124407415 | `bd0eae347fb723367a2c2429b7106dd95d986ac9892d9611135d8e7d6b90a574` |
| WinDock-android-debug.apk | 3110646 | `26a106e70128532dbf36415e1c398d29e1899f402ea02a49ebdf773e80b9e80c` |
| WinDock-linux-amd64.deb | 31897096 | `25aa640d944aa9dd245a90380b683e6aa87f4e0845fd4473c52389501d2c9d69` |
| WinDock-linux-x64.pkg.tar.zst | 44865239 | `55b84cdb66436a37b63eedc6063e29205c8e7a98cc2f349a94a17076b9e5c005` |

## Publication

Upload the assets as a draft first, merge once the required PR checks pass, then publish
the release right away: the merge puts the new download feed live. Verify public asset
hashes and the live feed afterwards.

Windows remains unsigned. Android retains its existing debug signing identity.
No installable iPhone release is included.
