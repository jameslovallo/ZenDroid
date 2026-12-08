# ZenDroid

A portable WinUI 3 desktop app that mirrors individual Android apps with [scrcpy](https://github.com/Genymobile/scrcpy), embedded in a taskbar-style shell.

The layout is inspired by the Arc and Zen browsers:

- **Title bar**
  - Device button: shows the device name. Its dropdown selects the device, can refresh devices or reload the app list, and offers **Pair with QR code** when no usable device is connected.
  - **Settings** button (gear): opens the settings view in the main area
  - The current app's name, left-aligned above the mirror view
  - **Back** button in the title bar; sends `KEYCODE_BACK` to the current app's display
  - **Control** button (cursor icon) in the footer: starts an input-only session with no video; its surface is embedded in the sidebar and the button fills in while it is active
  - **Fullscreen** button in the footer: toggles true fullscreen; press it again or `Esc` to exit
- **Keyboard shortcuts** (these work even while the mirrored app has focus, and aren't forwarded to the device)
  - `Ctrl+T` (or `Ctrl+F`): focus the search box
  - `Ctrl+W`: close the current app (or the settings view)
- **Sidebar** (icon-only, except for running app names)
  - **Search** box ("Open an app", localized), aligned with the top of the mirror view: click it or type to see installed apps (icon + name). Enter launches the best match.
  - **Pinned apps**: a grid of icon tiles that can be rearranged by dragging. An accent border marks the app on screen.
  - **Running apps**: unpinned sessions, each with an icon, its name, and ✕ to close it
  - **Input control**: while the control session is active, an embedded surface below the running apps receives keyboard, mouse, and gamepad input; press `Alt` to release the captured mouse
  - **Audio capture**: starts for the selected device at launch; the footer button shows whether it is active and toggles capture
  - **Media card**: shows the active Android media session's artwork, title, and playback controls; click the artwork to open its app in scrcpy
  - Right-click a tile or running app to **Pin/Unpin**, **Relaunch** (or **Launch**), or **Close** it. **Hide** removes it from the sidebar and search (restore it in Settings). **Capture mouse** launches that app with `-M` (UHID mouse, captured) from its next launch; press Alt to release the mouse.
  - The app list contains user apps plus common system apps (Chrome, Settings, Camera, Photos, ...).
- **Main view**: the selected app's scrcpy window, borderless and embedded in an inset card with all four corners rounded. Each app runs on its own resizable virtual display (`--new-display=<width>x<height>/<dpi> -x`), initially rendered at the host view's size and then resized with the window.
- **Settings view**: restore hidden apps, and uninstall apps. Uninstall asks for confirmation first. User apps are removed with `adb uninstall <pkg>`; system apps with `adb shell pm uninstall --user 0 <pkg>`, which removes them for the current user only.

## Requirements

- Windows 10 1809+ (x64 or ARM64)
- `scrcpy` with `-x` / `--flex-display` support on `PATH` (tested with 5.0.1; `winget install Genymobile.scrcpy`). `adb` is used from `PATH` or from scrcpy's folder.
- Android device with USB debugging enabled. Virtual displays need Android 10+, and Android 13+ is recommended.
- QR-code wireless pairing needs Android 11+ with Wireless debugging, and the phone on the same network as the PC.

## Build & run

Requires the .NET 10 SDK.

```powershell
dotnet run --project src\ZenDroid
```

To run the app-list encoding regression test:

```powershell
dotnet run --project tests\AppListEncoding
```

To run the per-device settings regression test:

```powershell
dotnet run --project tests\AppSettingsPerDevice
```

To run the scrcpy launch-argument regression test:

```powershell
dotnet run --project tests\ScrcpyLaunchArguments
```

## Portable build

```powershell
.\publish.ps1                  # -> dist\win-x64\ZenDroid.exe
.\publish.ps1 -Runtime win-arm64 -Zip
```

The output is a single self-contained executable (.NET and Windows App SDK files are bundled), unpackaged, and needs no installer. Copy `ZenDroid.exe` anywhere and run it. Runtime files are extracted to the user's temporary .NET bundle cache when the app starts; the embedded icon and Android helper are extracted under `%LOCALAPPDATA%\ZenDroid\BundledAssets`.

## Code signing

`publish.ps1` can Authenticode-sign the distributed executable:

```powershell
.\publish.ps1 -PfxPath C:\certs\zendroid.pfx -PfxPassword 'secret'
.\publish.ps1 -CertificateThumbprint 0123456789ABCDEF0123456789ABCDEF01234567
```

Signatures use SHA-256 and are timestamped (override with `-TimestampUrl`). `signtool.exe` is taken from `PATH`, or from the `Microsoft.Windows.SDK.BuildTools` package restored by the build.

A self-signed certificate is enough for local tooling that checks Authenticode (and to test the pipeline):

```powershell
$cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=ZenDroid Dev' `
    -KeyUsage DigitalSignature -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddYears(2)
.\publish.ps1 -CertificateThumbprint $cert.Thumbprint
```

Note: **a self-signed certificate does not satisfy Smart App Control** — SAC only accepts RSA certificates issued by a CA in the Microsoft Trusted Root Program, and it has no per-app exclusion. With Smart App Control enabled, unsigned builds (including local ones) are blocked from loading, so for development either turn SAC off (Settings → Privacy & security → Windows Security → App & browser control → Smart App Control) or test unsigned builds in a VM.

## Settings

Settings are stored under `%LOCALAPPDATA%\ZenDroid`. `settings.json` contains shared tool paths and initial defaults; preferences are saved separately in `Devices\device-<escaped-adb-serial>.json` for each device. A legacy `settings.json` next to the executable is imported on first run.

| Key | Description |
| --- | --- |
| `ScrcpyPath` / `AdbPath` | Executable name (resolved via `PATH`) or absolute path |
| `Theme` | `System` (default, follows Windows light/dark), `Light` or `Dark` |
| `ExtraScrcpyArgs` | Extra arguments for every session, e.g. `["--max-fps=60"]` |
| `PinnedApps` | Package names shown as pinned tiles (default: Chrome, Settings). Updated by Pin/Unpin. |
| `CaptureMouseApps` | Packages launched with `-M` (mouse captured). Updated by the Capture mouse menu option. |
| `HiddenApps` | Packages hidden from the sidebar and search. Updated by Hide and by Restore in Settings. |
| `ShowAllSystemApps` | List every system app instead of only the allowlist |
| `SystemAppAllowlist` | System packages that remain visible |

## How it works

For each app, the launcher runs:

```
scrcpy --serial=<id> --new-display=<width>x<height>/<dpi> -x --no-vd-system-decorations --window-borderless
       --window-title=<unique> --start-app=<package> --window-x=-20000 --window-y=-20000
       -K --mouse-bind=+hbn:bhsn --no-audio
```

- The launcher passes the host view's current pixel dimensions and a calibrated density of 180 dpi to `--new-display`, so Android renders at the target size from startup. With `-x`, the virtual display follows subsequent window resizes, keeping Android content at the host display's scaling.
- The window starts off-screen. The launcher finds it by its unique title, positions it as an owned popup over the main view, and keeps it sized to that view. A one-time window region (`SetWindowRgn`) rounds all four corners to match the view card. It's rebuilt only when the size changes, so there's no per-frame cost.
- `--no-vd-system-decorations` hides the Android status and navigation bars.
- `-K` uses UHID keyboard input (physical keyboard simulation). Apps with **Capture mouse** enabled also get `-M` (UHID mouse; scrcpy captures the pointer until Alt is pressed).
- `--mouse-bind=+hbn:bhsn` sets up the mouse:
  - Right click is forwarded to the app.
  - Middle click = HOME, the back side button = BACK, and the forward side button = notification panel.
  - With Shift held, scrcpy's default bindings apply.
- `--no-audio` disables audio forwarding. The app list comes from `scrcpy --list-apps` and is decoded as UTF-8, where `*` marks system apps. Closing a session (or the launcher) closes scrcpy gracefully, which removes the virtual display.
- A separate `scrcpy --serial=<id> --no-video --no-window --no-control` process captures device audio, independently of app windows. The launcher starts it for the selected device and stops it when toggled off, when switching devices, or on exit.
- The footer's cursor button starts an input-only session (`--no-video --no-audio -KMG`). The launcher embeds the resulting scrcpy window over the sidebar's **Input control** card and focuses it, so scrcpy's UHID mouse capture works as it does for a mirrored app. The session stays active until the button is toggled off, the device changes, or scrcpy exits. Press `Alt` to release the captured mouse.
- The sidebar media card polls the active media-key session through the on-device helper and uses `cmd media_session dispatch` for playback controls. Artwork is cached under `%LOCALAPPDATA%\ZenDroid\MediaCache`.

### Wireless debugging (QR pairing)

When no usable device is connected, the device menu offers **Pair with QR code…**. The launcher:

1. Shows a QR code containing a random mDNS service name and pairing password (`WIFI:T:ADB;S:<name>;P:<password>;;`).
2. Browses `_adb-tls-pairing._tcp` for the phone's advertisement of that name, then runs `adb pair <ip>:<port> <password>`.
3. Discovers the phone's `_adb-tls-connect._tcp` port and runs `adb connect <ip>:<port>`, then refreshes the device list.

The phone and PC must be on the same network, with **Wireless debugging** enabled on the phone (Android 11+), and mDNS (UDP 5353) must not be blocked by the firewall. If the connect port isn't found automatically, open Wireless debugging on the phone and use its IP address and port with `adb connect`.

### App icons

Icons and active media metadata are read on the device. The launcher extracts its bundled `iconhelper.jar` (a small dex program, source in [tools/IconHelper](tools/IconHelper/Main.java)) under `%LOCALAPPDATA%\ZenDroid\BundledAssets`, pushes it to `/data/local/tmp`, and runs it with `app_process`, the same way scrcpy runs its server. The helper loads each app's resources, draws its icon (adaptive icons use the device's icon mask) to a 96 px PNG, and can retrieve the current media session and export its artwork; the launcher `adb pull`s the results.

If the device can't render an icon, the launcher uses the icon from the app's Play Store listing (`og:image`) instead. That request goes through the system proxy with your Windows credentials. Apps with no icon from either source keep a letter tile.

Icons are cached in `IconCache\<serial>\` next to the executable, or in `%LOCALAPPDATA%\ZenDroid\IconCache` if that folder isn't writable. To refresh an icon, delete its file. **Reload apps** in the device menu also retries apps that previously had no icon.

To rebuild the helper, you need a JDK and `r8.jar` from Google Maven:

```powershell
winget install Microsoft.OpenJDK.21
.\tools\IconHelper\build.ps1 -R8Jar path\to\r8.jar
```
