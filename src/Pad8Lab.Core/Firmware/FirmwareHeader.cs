using System.Globalization;

namespace Pad8Lab.Core.Firmware;

/// <summary>
/// The Telink app header at the start of a bank (0x6000 on the controller and the dongle): bytes 2-3 hold the firmware
/// version times 100 (1.09 is 0x006d, 1.03 is 0x0067), and bytes 8-11 the signature "KNLT". The same version byte is in
/// the update record and 8BitDo's .dat. It is there whatever the firmware, so it names versions the app doesn't support.
/// </summary>
public static class FirmwareHeader
{
    /// <summary>How many bytes from the start of the bank are needed.</summary>
    public const int Size = 12;

    private static readonly byte[] Signature = "KNLT"u8.ToArray();

    /// <summary>The version this header names, or null when it isn't an app header (erased, half-written or unknown).</summary>
    public static double? Version(ReadOnlySpan<byte> bank)
    {
        if (bank.Length < Size || !bank.Slice(8, 4).SequenceEqual(Signature))
            return null;
        var value = bank[2] | (bank[3] << 8);
        return value is 0 or >= 10000 ? null : value / 100.0;
    }

    /// <summary>"1.03", or null.</summary>
    public static string? Text(double? version) =>
        version?.ToString("0.00", CultureInfo.InvariantCulture);
}
