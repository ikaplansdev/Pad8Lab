using Pad8Lab.Core.Hid;

namespace Pad8Lab.Core.Profiles;

/// <summary>One HID identity a controller shows, and the mode it means.</summary>
public sealed record DeviceMode(
    ushort Vendor,
    ushort Product,
    ushort? UsagePage,
    string Mode,
    bool BluetoothOnly = false,
    bool Once = false,
    ushort? PairedVersion = null,
    string? PairedMode = null)
{
    public const string Cable = "cable";
    public const string Cable360 = "cable_360";
    public const string Boot = "boot";
    public const string Dongle = "dongle";
    public const string DonglePaired = "dongle_paired";
    public const string Bluetooth = "bluetooth";
    public const string BluetoothXbox = "bluetooth_xbox";

    /// <summary>A wired Switch pad (0f0d:0092): the controller with cable_switch, or the adapter with dongle_switch.
    /// It has no update channel; the controller leaves it when X is held while plugging in.</summary>
    public const string SwitchPad = "switch_pad";

    public bool Matches(DeviceInfo device) =>
        device.Vendor == Vendor
        && device.Product == Product
        && (UsagePage is null || device.UsagePage == UsagePage)
        && (!BluetoothOnly || device.Transport.Contains("Bluetooth", StringComparison.Ordinal));

    public string Resolve(DeviceInfo device) =>
        PairedVersion is not null && device.Version == PairedVersion ? PairedMode ?? Mode : Mode;
}
