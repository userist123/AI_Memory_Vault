namespace LogAnalyzer.Dfir.Devices;

/// <summary>
/// What each moment that Windows keeps of a USB device means (devpkey.h, {83da6326-97a6-4088-9453-a1923f573b29}, properties 100 to 103 = keys 0064 to 0067).
/// DEVPKEY_Device_FirstInstallDate (0065) does not change; DEVPKEY_Device_InstallDate (0064) is written again at every update of the driver, so it is the last installation
/// and proves neither the first one nor a connection.
/// </summary>
public static class UsbDeviceTimes
{
    public const string FirstInstall = "USB device first install (DEVPKEY 0065)", LastInstall = "USB device last install (DEVPKEY 0064)",
        LastArrival = "USB device last arrival (DEVPKEY 0066)", LastRemoval = "USB device last removal (DEVPKEY 0067)";

    /// <summary>What a case analysed with a build older than 24 December 2026 calls the last installation: 0064 was read then as the first one.</summary>
    public const string LastInstallBefore = "USB device first install (DEVPKEY 0064)";

    public static bool IsLastInstall(string semantics) => semantics is LastInstall or LastInstallBefore;
}
