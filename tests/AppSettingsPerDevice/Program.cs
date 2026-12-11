using ZenDroid.Services;

var expectedPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZenDroid", "settings.json");
if (AppSettings.FilePath != expectedPath)
    throw new Exception($"Settings path should be in AppData: {AppSettings.FilePath}");

var appDataDirectory = Path.Combine(Path.GetTempPath(), $"ZenDroid-AppSettings-{Guid.NewGuid():N}");
Directory.CreateDirectory(appDataDirectory);
try
{
    var shared = AppSettings.Load(appDataDirectory);
    shared.ScrcpyPath = "custom-scrcpy";
    shared.Save();

    const string usbSerial = "usb-device-123";
    const string wirelessSerial = "192.168.1.20:5555";

    var deviceSettings = AppSettings.Load(appDataDirectory);
    deviceSettings.LoadForDevice(usbSerial, appDataDirectory);
    deviceSettings.PinnedApps = ["com.example.usb"];
    deviceSettings.ShowChromeTabs = true;
    deviceSettings.Save();
    deviceSettings.LoadForDevice(wirelessSerial, appDataDirectory);
    deviceSettings.PinnedApps = ["com.example.wireless"];
    deviceSettings.Save();

    var usbPath = AppSettings.GetDeviceFilePath(usbSerial, appDataDirectory);
    var wirelessPath = AppSettings.GetDeviceFilePath(wirelessSerial, appDataDirectory);
    if (usbPath == wirelessPath || Path.GetFileName(wirelessPath).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !File.Exists(wirelessPath))
        throw new Exception("Wireless ADB serial did not map to a distinct valid settings filename.");

    deviceSettings.LoadForDevice("CON", appDataDirectory);
    deviceSettings.Save();
    if (!File.Exists(AppSettings.GetDeviceFilePath("CON", appDataDirectory)))
        throw new Exception("A reserved Windows basename did not map to a usable settings filename.");

    shared.ScrcpyPath = "updated-scrcpy";
    shared.Save();
    deviceSettings.LoadForDevice(usbSerial, appDataDirectory);
    var loadedUsbApp = deviceSettings.PinnedApps.Single();
    var loadedUsbScrcpyPath = deviceSettings.ScrcpyPath;
    var loadedUsbChromeTabsSetting = deviceSettings.ShowChromeTabs;
    deviceSettings.LoadForDevice(wirelessSerial, appDataDirectory);
    var loadedWirelessApp = deviceSettings.PinnedApps.Single();
    if (loadedUsbApp != "com.example.usb" || loadedWirelessApp != "com.example.wireless")
        throw new Exception("Device settings were not persisted independently.");
    if (!loadedUsbChromeTabsSetting || deviceSettings.ShowChromeTabs)
        throw new Exception("The Chrome tabs setting was not persisted independently per device.");
    if (loadedUsbScrcpyPath != "updated-scrcpy" || deviceSettings.ScrcpyPath != "updated-scrcpy")
        throw new Exception("Shared tool configuration was not retained when loading device settings.");
}
finally
{
    Directory.Delete(appDataDirectory, recursive: true);
}

Console.WriteLine("AppData and per-device settings persistence passed.");