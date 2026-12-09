using Pad8Lab.Core.Firmware;

namespace Pad8Lab.Core.Profiles;

/// <summary>
/// The Ultimate 2C Wireless's 2.4 GHz dongle on firmware 1.03: its own 128 KB part, with its own bootloader.
/// Idle (the controller off) it shows the update channel at 2dc8:301c; its bootloader is 2dc8:3208 and identifies as 0x301c.
/// </summary>
public static class U2cDongle
{
    public const string Name = "8BitDo Ultimate 2C 2.4 GHz adapter";
    public const double FirmwareVersion = 1.03;
    public const string StockSha256 = "15caaa7c705629c768dc7c22417abf047cb06b499376c5c8b8fe14c0f606028c";

    /// <summary>The whole part: reads above it wrap around.</summary>
    public const int FlashSize = 0x20000;

    /// <summary>The bootloader, never written.</summary>
    public const int BootEnd = 0x6000;

    /// <summary>Bank A, the running app: the only region the app writes.</summary>
    public const int Base = 0x6000;
    public const int BankSize = 0xA000;
    public const int BankEnd = Base + BankSize;

    /// <summary>The update record; a staged update there would replace bank A at the next start.</summary>
    public const int UpdateRecord = 0x12000;

    /// <summary>A few unit-specific calibration bytes, compared with the backup and never written.</summary>
    public const int Calibration = 0x1E000;
    public const int CalibrationSize = 0x40;

    /// <summary>What the dongle's bootloader answers the identity query with.</summary>
    public const int BootIdentity = 0x301C;

    public static readonly DongleCatalog Catalog = DongleCatalog.V103;
}
