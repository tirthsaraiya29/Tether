# Remediation Progress Log

Branch: `main` (changes pushed through the GitHub connector; latest code/config commit `5a9eddb`)
Baseline: `d3df8bf`

Verification legend: **unit** = automated test run here; **build** = compiled here;
**code-verified** = reviewed against the implementation, not executed; **not verified** =
no representative environment available.

| # | Phase / change | Commit | Verification |
|---|---|---|---|
| 1 | Cross-platform audit (`AUDIT/CROSS_PLATFORM_GAP_REPORT.md`) | `4f8752b` | code-verified |
| 2 | Linux grants + advertises admin capability; Android maps `LINUX_ADMIN`/`ADMIN`; legacy trust records migrated at load | `714b88c` | unit (Android `CompanionCapabilityTests`, .NET suites) |
| – | Credential provider no longer requires a missing `pch.h` (pre-existing build break) | `6da282c` | build (MSBuild x64) |
| 3 | Linux admin telemetry/specs match the Android JSON contract; no fabricated GPU VRAM/disk/RAM; ACPI/power-profiles-daemon/cpufreq power backend with verified apply; distro-aware update check (apt/dnf/zypper/pacman) and removal of the shadowing `CHECK_UPDATES`; validated + critical-unit-guarded service control; Linux battery report + router handler | `eb1846a` | unit (127 Linux tests), build |
| 4 | Android: System Apps launcher removed; admin UI platform-aware; no `C:`/`NTFS` defaults | `0a7978a` | build (`assembleDebug`) |
| 5 | Android: transfer-token denials surfaced instead of empty-token requests; failed on disconnect; laptop cache keyed to the authenticated peer fingerprint and cleared on Forget | `124520f` | build, unit |
| 6 | Linux: client-supplied audio device / sink-input ids validated before reaching wpctl/pactl | `ac9e7a9` | unit |
| 7 | Linux: pure-Wayland capture refused instead of root KMS bypass; docs corrected | `89da7b7` | build, unit |
| 8 | Linux: capture resolves only root-owned distro ffmpeg paths, drops to the session user via runuser; terminal resolves the user's `/etc/passwd` login shell, validates explicit shells, sets HOME/SHELL/USER | `1306621` | build, unit |
| 9 | Linux: a reconnecting device aborts its replaced session so stale transports stop receiving broadcasts | `15a11a5` | build, unit |
| 10 | Android: remaining Windows-only labels removed from shared UI | `ad0275a` | build, unit |
| 11 | Linux: command dedup cache scoped to the authenticated device; cross-device request-id replay covered | `c85be54` | unit |
| 12 | Linux: transfer tokens accepted only from headers, never URLs; Windows running-window regression tests | `0849f7e` | unit |
| 13 | Linux audio runs as the active desktop user with `XDG_RUNTIME_DIR`/`DBUS_SESSION_BUS_ADDRESS`/`PULSE_SERVER`; `mute_on`/`mute_off` accepted; honest `-1`/null instead of fabricated 50%/unmuted; pactl/amixer fallbacks; mic, default-device and per-app stream control use the same session and resolve the phone's pid to a sink-input | `0402317`, `80738f3` | unit, build |
| 14 | Android↔Linux file transfer uses the Windows contract `/api/fs/{list,download,upload,search,mkdir,rename,move,delete,recycle-bin/empty}` with absolute paths, raw-body uploads verified by `X-Tether-File-SHA512`, XDG-trash delete, and symlink-safe directory creation | `662e008`, `6ac2ae8` | unit, build |
| 15 | Router contracts/authorization: `guid` for power plans, `updates` response key, MEDIA required for laptop state, POWER_ELEVATED for lock commands, structured errors for missing capabilities; service name validation/parsing; failed update checks report `-1`/`checkSucceeded=false` | `80738f3` | unit |
| 16 | Desktop/app control runs as the desktop user with real display/XAUTHORITY; window ids validated; pid termination removed; window geometry no longer invented; ffmpeg bounded by timeout; window snap/state implemented on Linux; `GET_METADATA`, app catalog, service filter and `APP_LAUNCH path` aligned; Wayland window enumeration advertises unsupported | `80738f3`, `f2149ba`, `391eac7` | unit, build |
| 17 | Android terminal uses the authenticated peer OS for labels/default shell/shortcuts/clear, no longer fabricates a PowerShell tab from out-of-order output, and does not send input to a phantom session; peer telemetry/wallpaper/metrics reset on connect and Forget | `f2149ba`, `b10b665` | build (Android), unit |
| 18 | Linux active desktop session discovery now filters for active local graphical logind sessions and reads the session leader's real environment; removed UID 1000, :0, wayland-0 and GNOME assumptions | `f0b8535` | code-reviewed via GitHub; build/runtime not run here |
| 19 | Linux hardware specs now populate manufacturer, model and BIOS version from DMI/sysfs when readable | `abf8afe` | code-reviewed via GitHub; build/runtime not run here |
| 20 | Linux file-transfer replay proofs are reserved only after signature verification; atomic duplicate detection, bounded cache and oversized-proof rejection | `3d0fa04` | code-reviewed via GitHub; concurrency tests not run here |
| 21 | Android admin and app/window Compose state is keyed to the authenticated peer fingerprint and reset on LAN peer-state changes; empty hardware values no longer inherit the previous PC's values | `17fcb52`, `4c3058f` | code-reviewed via GitHub; Android build/instrumentation not run here |
| 22 | Android rejects frames from retired transport generations and stops their socket loops so late responses cannot mutate the current peer's state | `3652583` | code-reviewed via GitHub; Android build/instrumentation not run here |
| 23 | Linux running-window enumeration now drains stdout concurrently with the timeout and resolves the user's actual home directory for per-user desktop entries | `cf1c05d` | code-reviewed via GitHub; build/runtime not run here |
| 24 | README systemd sandbox claims corrected to match the shipped unit (`ProtectSystem=full`, `ProtectHome=no`, `PrivateTmp=yes`) | `d052d78` | documentation review |
| 25 | File-transfer proof timestamp conversion now rejects out-of-range Unix timestamps as 401 instead of allowing an exception to escape the auth middleware | `25d6ee5` | code-reviewed via GitHub; build/runtime not run here |
| 26 | Linux desktop capture no longer guesses DISPLAY=:0; wmctrl and ffmpeg stdout/stderr are drained concurrently with timeout enforcement, and unknown desktop geometry is not fabricated as 1920×1080 | `6bb8422` | code-reviewed via GitHub; real X11/Wayland validation not run here |
| 27 | Canonical path resolution now resolves the nearest existing ancestor for non-existent upload targets and rejects parent-traversal segments before normalization | `bf5c5314` | Linux CI regression suite passed |
| 28 | Dangling symlink targets are resolved while appending missing path segments; a regression test covers a symlink to a not-yet-created directory outside the allowed root | `ab354941`, `5aadca83` | Linux CI regression suite passed |
| 29 | Disk telemetry filters kernel pseudo-filesystems and isolates unreadable mounts; Linux OS descriptions explicitly identify Linux regardless of distro PRETTY_NAME | `d242359e`, `54ad8cfa` | Linux CI regression suite passed |
| 30 | Added a GitHub Actions workflow that builds the Linux daemon, runs Linux tests, and builds/tests the Android companion using the API 37.0 platform package | `1ac5bdda`, `01956fa8`, `70fc88d5`, `2d644f96`, `d7e5032c`, `5a9eddb5` | workflow executing on main |
| 31 | GitHub Actions on Ubuntu 24.04: Linux daemon Release build succeeded with 0 warnings/0 errors; Linux tests passed 137, failed 0, skipped 8 (145 total) | `5aadca83` run `46147842976` | passed |


## Latest connector-driven follow-up

The follow-up changes above were authored and pushed directly to `main` through the GitHub connector. A local clone was not available in this execution environment, so edits were made against the live GitHub files. GitHub Actions on Ubuntu 24.04 verified the Linux daemon build and all 145 Linux tests (137 passed, 8 skipped, 0 failed). CodeQL passed on the C# and Java/Kotlin change commits. The Android API 37.0 SDK installation succeeded; the Android Gradle build/unit-test job was still running at the time this report was updated. No physical Linux desktop, Windows host, or Android device was available for real cross-device validation. The `RunCapture`/`RunTool` helpers in the current baseline already drain redirected output asynchronously and enforce process timeouts; the additional desktop/window process pipe handling was fixed in row 26.

## Findings closed
D1–D9 in `AUDIT/CROSS_PLATFORM_GAP_REPORT.md`, except D9: the stress test passed on every
rerun (`5/5` isolated runs plus full-suite runs); the single baseline failure was not reproduced.
The second audit pass (post-`0402317`) additionally closed the router, audio-session, file-transfer,
terminal-race, window-control and stale-peer-state defects listed in rows 13–17.

## Known limitations / not verified
- No Linux host or Android device was available. Linux behaviour is unit-tested on a Windows
  host with `/proc`, `/sys`, `systemctl`, `wpctl` and `ffmpeg` absent, so the *fallback and
  refusal* paths are exercised; the happy paths (real PipeWire, systemd, apt) are code-verified
  only.
- Pure Wayland screen capture needs a native XDG Desktop Portal `ScreenCast` + PipeWire frame
  client. No Linux toolchain or host was available here to build or validate one, so it remains
  unimplemented: X11 capture works and pure-Wayland capture refuses explicitly instead of
  bypassing the compositor. This is the one acceptance item still open.
- Running-window discovery on Linux uses `wmctrl`, so it only sees X11/XWayland windows. Pure
  Wayland reports `supported=false` with a reason to the Android UI.
- Android cache tests need an instrumented `Context`; `claimOwner`/`clearAll` are not unit-tested.
- The 8 `LiveDaemonIntegrationTests` are skipped by design on non-Linux hosts.
- `dotnet build Tether.slnx` cannot build the two `.vcxproj` projects (CLI limitation); they were
  built separately with VS BuildTools MSBuild x64.
- File-transfer routes/shapes are aligned with the client and Windows server and covered by
  path-safety unit tests, but no live Android device performed a real transfer here.
- `InProcess_RapidConnectDisconnect_StressTest` is timing-sensitive: it failed once in a
  full-suite run and passed on every isolated rerun before and after these changes.

## Remaining gaps
- Pure-Wayland screen capture (portal ScreenCast + PipeWire consumer) is not implemented.
- End-to-end transfer matrix and real-desktop audio/window validation need physical
  Linux/Windows/Android hosts.
- Linux audio/input/systemd/package-manager happy paths remain code-verified only.
- Performance/soak audit not performed.
- The automated security review flagged two Medium issues in this work (cache ownership fail-open,
  privileged ffmpeg resolution); both were fixed (`3e9d41e`, `1306621`).
