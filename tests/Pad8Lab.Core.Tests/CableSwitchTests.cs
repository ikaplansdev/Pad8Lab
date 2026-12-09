using System.Security.Cryptography;
using Pad8Lab.Core.Firmware;
using Pad8Lab.Core.Ops;
using Pad8Lab.Core.Profiles;

namespace Pad8Lab.Core.Tests;

public sealed class CableSwitchTests
{
    private static readonly IFirmwareCatalog Catalog = U2cWireless.Profile.Primary.Catalog;
    private static readonly Recipe Recipe = Catalog.All[U2cFirmwareCatalog.CableSwitch];

    private static byte[] Blob => Recipe.Edits.Single(e => e.Addr == U2cFirmwareCatalog.CableSlot).New;

    [Fact]
    public void The_blob_fills_its_slot_and_starts_with_both_entry_points()
    {
        Assert.Equal(U2cFirmwareCatalog.CableSlotEnd - U2cFirmwareCatalog.CableSlot, Blob.Length);
        // push {r0-r3} and push {lr}, in TC32's nibble order (Thumb b40f and b500)
        Assert.Equal(new byte[] { 0x0F, 0x64 }, Blob[..2]);
        Assert.Equal(new byte[] { 0x00, 0x65 },
            Blob[U2cFirmwareCatalog.CableModeOffset..(U2cFirmwareCatalog.CableModeOffset + 2)]);
    }

    [Fact]
    public void The_mode_chooser_calls_cable_mode()
    {
        var bl = Recipe.Edits.Single(e => e.Addr == U2cFirmwareCatalog.CableModeCall).New;
        var high = bl[0] | (bl[1] << 8);
        var low = bl[2] | (bl[3] << 8);
        Assert.Equal(0x9000, high & 0xF800);
        Assert.Equal(0x9800, low & 0xF800);
        var offset = (((high & 0x7FF) << 11) | (low & 0x7FF)) << 10 >> 10;
        Assert.Equal(U2cFirmwareCatalog.CableSlot + U2cFirmwareCatalog.CableModeOffset,
            U2cFirmwareCatalog.CableModeCall + 4 + offset * 2);
    }

    [Fact]
    public void It_uses_the_same_identity_and_report_map_as_the_adapter()
    {
        var length = (byte)DongleCatalog.SwitchReportMap.Length;
        Assert.Equal(DongleCatalog.SwitchVidPid, Recipe.Edits.Single(e => e.Addr == 0x17AFC).New);
        Assert.Equal(DongleCatalog.SwitchVidPid, Recipe.Edits.Single(e => e.Addr == 0x17984).New);
        Assert.Equal(DongleCatalog.SwitchReportMap, Recipe.Edits.Single(e => e.Addr == 0x17B74).New[..length]);
        Assert.Equal(new[] { length }, Recipe.Edits.Single(e => e.Addr == 0x179E1).New);
        Assert.Equal(new[] { length }, Recipe.Edits.Single(e => e.Addr == 0x17C18).New);
        Assert.Equal(new[] { length, (byte)0xA3 }, Recipe.Edits.Single(e => e.Addr == 0xE82E).New);
    }

    [Fact]
    public void It_shares_no_bytes_with_any_other_tweak()
    {
        foreach (var other in Catalog.All.Values.Where(r => r.Key != Recipe.Key))
        {
            foreach (var mine in Recipe.Edits)
            {
                foreach (var theirs in other.Edits)
                    Assert.False(mine.Addr < theirs.Addr + theirs.Size && theirs.Addr < mine.Addr + mine.Size,
                        $"cable_switch at 0x{mine.Addr:x} overlaps {other.Key} at 0x{theirs.Addr:x}");
            }
        }
    }

    [Fact]
    public void The_choices_offer_Xbox_or_Switch_but_never_both()
    {
        var presentations = Tweaks.Choices.Where(c => c.OneOf == Tweaks.Presentation).ToList();
        Assert.Equal(2, presentations.Count);
        var xbox = Assert.Single(presentations, c => c.Keys.Contains("bt_xbox"));
        var cable = Assert.Single(presentations, c => c.Keys.Contains(U2cFirmwareCatalog.CableSwitch));
        Assert.True(xbox.DefaultOn);
        Assert.False(cable.DefaultOn);
        Assert.False(cable.NeedsRing);

        var sticks = Assert.Single(Tweaks.Choices, c => c.OneOf is null);
        Assert.True(Tweaks.Allowed(new[] { xbox, sticks }));
        Assert.True(Tweaks.Allowed(new[] { cable, sticks }));
        Assert.True(Tweaks.Allowed(new[] { sticks }));
        Assert.False(Tweaks.Allowed(new[] { xbox, cable }));
        Assert.True(Tweaks.Allowed(Tweaks.Choices.Where(c => c.DefaultOn)));
    }

    // a controller with cable_switch that was plugged in without X is recognised, but never flashed in that mode
    [Fact]
    public void A_Switch_pad_is_recognised_and_is_not_a_USB_mode()
    {
        var mode = Assert.Single(U2cWireless.Profile.Modes, m => m.Mode == DeviceMode.SwitchPad);
        Assert.Equal((ushort)0x0F0D, mode.Vendor);
        Assert.Equal((ushort)0x0092, mode.Product);
        Assert.Equal(DongleCatalog.SwitchVidPid, new[] { (byte)mode.Vendor, (byte)(mode.Vendor >> 8), (byte)mode.Product, (byte)(mode.Product >> 8) });
        Assert.False(ControllerProfile.IsUsbMode(DeviceMode.SwitchPad));
        Assert.False(ControllerProfile.IsCableMode(DeviceMode.SwitchPad));
    }

    // 8BitDo's 1.09 if one is at hand: PAD8LAB_CONTROLLER_FIRMWARE names the .dat from its update server, its bank A or a backup
    [Fact]
    public void The_real_1_09_bank_builds_to_the_reference_image()
    {
        var path = Environment.GetEnvironmentVariable("PAD8LAB_CONTROLLER_FIRMWARE");
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return;
        var layout = U2cWireless.Layout;
        var data = File.ReadAllBytes(path);
        var stock = data.Length switch
        {
            0x80000 => data[layout.Base..(layout.Base + layout.BankASize)],
            _ when Hex(data) == "87349e603bb92d6ae9ff6defb6f32b10de2f2d3252fe4e442fa7993f982f2a5a" => data[0x1C..],
            _ => data,
        };

        var built = Catalog.Build(stock, new[] { U2cFirmwareCatalog.CableSwitch });
        // firmware-src/cable-switch/patch.py's output for the same bank
        Assert.Equal("d25c7e20f0f48955d8fb74ef69fefc00d3c5ca4f21fe34e98952ee8ab186f15d", Hex(built[..layout.BankASize]));
        Assert.Equal(new[] { U2cFirmwareCatalog.CableSwitch }, Catalog.Identify(built).Recipes);

        // with the other tweaks the Switch option can sit beside
        var keys = new[] { U2cFirmwareCatalog.CableSwitch, "ring_normal", "stick_precision", "ble_interval" };
        var state = Catalog.Identify(Catalog.Build(stock, keys));
        Assert.True(state.Known);
        Assert.Equal(keys.OrderBy(k => k, StringComparer.Ordinal), state.Recipes);
    }

    private static string Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}
