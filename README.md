# ZenDroid

**One Windows interface for all of your Android apps.**

ZenDroid brings app-specific scrcpy sessions from a connected Android phone or tablet into one desktop workspace. Launch apps and switch between running sessions from the sidebar, without juggling separate scrcpy windows.

## A simpler way to manage scrcpy sessions

- **Browse your phone just like you browse the web.**
- **Search apps and the web together.**
- **Pin and rearrange favorites, or hide apps you don't need.**
- **Stream multiple apps with crystal-clear**.
- **Control media playback without switching apps.**
- **Keep device features close at hand.**
- **Pair wirelessly with a QR code and switch connected devices from the title bar.**
- **Fully portable, take it with you.**

## Get started

### Requirements

- Windows 10 version 1809 or later (x64 or ARM64).
- An Android device with USB debugging enabled.
- [scrcpy](https://github.com/Genymobile/scrcpy) `winget install Genymobile.scrcpy`; make sure `scrcpy` is on `PATH`. ZenDroid can find `adb` on `PATH` or in scrcpy's folder.
- Android 10 or later for virtual displays; Android 13 or later is recommended.
- For wireless QR pairing: Android 11 or later with Wireless debugging enabled, and the PC and device on the same network.

### Connect and launch

1. Connect your device over USB and approve its debugging prompt, or choose **Pair with QR code** from ZenDroid's device menu to connect wirelessly.
2. Select the device in ZenDroid.
3. Search for an installed app in the sidebar and press Enter to open it. Pin apps you use often, or open Settings to restore hidden apps and uninstall apps from the device.

## Build and run

To run from source, install the .NET 10 SDK and use:

```powershell
dotnet run --project src\ZenDroid
```

To create a portable build:

```powershell
.\publish.ps1
.\publish.ps1 -Runtime win-arm64 -Zip
```

The default output is `dist\win-x64\ZenDroid.exe`. The published executable includes the .NET and Windows App SDK runtime; `scrcpy` and `adb` remain separate requirements.

To create a GitHub release, update the `<Version>` in `ZenDroid.csproj` (the first release is `1.0.0`; each subsequent release increments it by `0.0.1`), commit the change, then run the VS Code task **Publish (portable x64 + ARM64)**. After both local builds succeed, the task pushes the matching `v<Version>` tag; GitHub Actions validates the version, signs both executables, and attaches only the x64 and ARM64 `.exe` files. The task requires a clean Git working tree and a configured, push-accessible `origin` remote.

## Technical overview

ZenDroid is a WinUI 3 desktop shell built around [scrcpy](https://github.com/Genymobile/scrcpy) and Android Debug Bridge (`adb`). Android apps continue to run on your device, each in its own virtual display and scrcpy session; ZenDroid hosts those sessions in one window and lets you select them from its sidebar. USB and Android Wireless debugging provide the connection; QR pairing helps set up the wireless option.

Preferences include theme, tool paths, and additional scrcpy arguments. App pins, hidden apps, and mouse-capture preferences can be managed from the interface.

## Tests

Run the focused regression checks with the .NET 10 SDK:

```powershell
dotnet run --project tests\AppListEncoding
dotnet run --project tests\AppSettingsPerDevice
dotnet run --project tests\MediaSnapshotParsing
dotnet run --project tests\ScrcpyLaunchArguments
```
