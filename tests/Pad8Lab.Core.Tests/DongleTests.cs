using System.Security.Cryptography;
using Pad8Lab.Core.Firmware;
using Pad8Lab.Core.Hid;
using Pad8Lab.Core.Ops;
using Pad8Lab.Core.Profiles;
using Pad8Lab.Core.Protocol;

namespace Pad8Lab.Core.Tests;

public sealed class DongleCatalogTests
{
    private static readonly Recipe Switch = U2cDongle.Catalog.All[DongleCatalog.Switch];

    private static byte[] Blob => Switch.Edits.Single(e => e.Addr == DongleCatalog.SwitchSlot).New;

    [Fact]
    public void Edits_stay_inside_bank_A_and_never_overlap()
    {
        var edits = Switch.Edits.OrderBy(e => e.Addr).ToList();
        foreach (var edit in edits)
        {
            Assert.InRange(edit.Addr, U2cDongle.Base, U2cDongle.BankEnd - edit.Size);
            Assert.True(edit.Size > 0);
        }
        for (var i = 1; i < edits.Count; i++)
            Assert.True(edits[i - 1].Addr + edits[i - 1].Size <= edits[i].Addr, $"edits overlap at 0x{edits[i].Addr:x}");
    }

    [Fact]
    public void The_blob_fills_its_slot_and_starts_with_both_entry_points()
    {
        Assert.Equal(DongleCatalog.SwitchSlotEnd - DongleCatalog.SwitchSlot, Blob.Length);
        // push {r4-r7, lr} and push {lr}, in TC32's nibble order (Thumb b5f0 and b500)
        Assert.Equal(new byte[] { 0xF0, 0x65 }, Blob[..2]);
        Assert.Equal(new byte[] { 0x00, 0x65 }, Blob[DongleCatalog.SwitchLinkOffset..(DongleCatalog.SwitchLinkOffset + 2)]);
    }

    [Fact]
    public void The_link_call_reaches_switch_link()
    {
        var bl = Switch.Edits.Single(e => e.Addr == DongleCatalog.LinkCall).New;
        var high = bl[0] | (bl[1] << 8);
        var low = bl[2] | (bl[3] << 8);
        Assert.Equal(0x9000, high & 0xF800);
        Assert.Equal(0x9800, low & 0xF800);
        var offset = ((high & 0x7FF) << 11) | (low & 0x7FF);
        offset = (offset << 10) >> 10;   // 22-bit signed
        var at = DongleCatalog.LinkCall - DongleCatalog.RamCodeBase;
        Assert.Equal(DongleCatalog.SwitchSlot - DongleCatalog.RamCodeBase + DongleCatalog.SwitchLinkOffset, at + 4 + offset * 2);
    }

    [Fact]
    public void Bl_matches_known_encodings()
    {
        // 1.03's own call at run 0x940 to init_usb_xinput is 0d 90 72 9a
        Assert.Equal(new byte[] { 0x0D, 0x90, 0x72, 0x9A }, DongleCatalog.Bl(0x940, 0xDE28));
        Assert.Equal(new byte[] { 0xFF, 0x97, 0xFE, 0x9F }, DongleCatalog.Bl(0x100, 0x100));   // bl to itself
    }

    [Fact]
    public void The_report_map_describes_an_8_byte_input_report()
    {
        var map = DongleCatalog.SwitchReportMap;
        Assert.True(map.Length < 0x91);
        Assert.Contains(Switch.Edits, e => e.Addr == 0xF201 && e.New.Single() == map.Length);
        Assert.Contains(Switch.Edits, e => e.Addr == 0xF3D8 && e.New.Single() == map.Length);
        Assert.Contains(Switch.Edits, e => e.Addr == 0xDAF2 && e.New[0] == map.Length);

        int size = 0, count = 0, inputBits = 0, depth = 0;
        for (var i = 0; i < map.Length;)
        {
            var prefix = map[i];
            var length = (prefix & 3) == 3 ? 4 : prefix & 3;
            var value = 0;
            for (var b = 0; b < length; b++)
                value |= map[i + 1 + b] << (8 * b);
            switch (prefix & 0xFC)
            {
                case 0x74: size = value; break;
                case 0x94: count = value; break;
                case 0x80: inputBits += size * count; break;
                case 0x84: Assert.Fail("the report map must not use report IDs"); break;
                case 0xA0: depth++; break;
                case 0xC0: depth--; break;
            }
            i += 1 + length;
        }
        Assert.Equal(0, depth);
        Assert.Equal(64, inputBits);
        Assert.Equal(new byte[] { 0x0D, 0x0F, 0x92, 0x00 }, DongleCatalog.SwitchVidPid);
    }

    [Fact]
    public void Build_and_Identify_round_trip_on_a_synthetic_stock_bank()
    {
        var (catalog, stock) = Synthetic();
        Assert.True(catalog.IsStock(stock));

        var state = catalog.Identify(stock);
        Assert.True(state.Known);
        Assert.Empty(state.Recipes);

        var patched = catalog.Build(stock, new[] { DongleCatalog.Switch });
        Assert.False(catalog.IsStock(patched));
        state = catalog.Identify(patched);
        Assert.True(state.Known);
        Assert.Equal(new[] { DongleCatalog.Switch }, state.Recipes);

        // only the edit regions changed
        var allowed = new bool[stock.Length];
        foreach (var edit in Switch.Edits)
            for (var i = 0; i < edit.Size; i++)
                allowed[edit.Addr - DongleCatalog.Base + i] = true;
        for (var i = 0; i < stock.Length; i++)
            Assert.True(allowed[i] || stock[i] == patched[i], $"byte 0x{DongleCatalog.Base + i:x} changed");

        Assert.Equal(stock, catalog.Build(stock, Array.Empty<string>()));
    }

    [Fact]
    public void A_partial_tweak_or_a_foreign_byte_is_unknown()
    {
        var (catalog, stock) = Synthetic();
        var patched = catalog.Build(stock, new[] { DongleCatalog.Switch });

        var partial = (byte[])patched.Clone();
        var vid = DongleCatalog.SwitchVidPid.Length;
        Array.Copy(stock, 0xF2F0 - DongleCatalog.Base, partial, 0xF2F0 - DongleCatalog.Base, vid);
        Assert.False(catalog.Identify(partial).Known);

        var foreign = (byte[])patched.Clone();
        foreign[0x9000 - DongleCatalog.Base] ^= 1;
        Assert.False(catalog.Identify(foreign).Known);

        Assert.False(catalog.Identify(stock[..^1]).Known);
    }

    [Fact]
    public void Build_refuses_anything_but_stock_and_unknown_tweaks()
    {
        var (catalog, stock) = Synthetic();
        var other = (byte[])stock.Clone();
        other[0] ^= 1;
        Assert.Throws<RecipeException>(() => catalog.Build(other, new[] { DongleCatalog.Switch }));
        Assert.Throws<RecipeException>(() => catalog.Build(stock, new[] { "nope" }));
        Assert.Throws<RecipeException>(() => U2cDongle.Catalog.Build(stock, new[] { DongleCatalog.Switch }));
    }

    [Fact]
    public void An_edit_outside_bank_A_or_without_a_hash_is_rejected()
    {
        var edit = new Edit(0x10000, new byte[] { 1 }, null, Array.Empty<byte[]>());
        var recipe = new Recipe("x", "x", Array.Empty<string>(), new[] { edit });
        var regions = new Dictionary<(int, int), string> { [(0x10000, 1)] = "" };
        Assert.Throws<ArgumentException>(() => new DongleCatalog("", regions, "", new[] { recipe }));

        var inside = recipe with { Edits = new[] { edit with { Addr = 0x7000 } } };
        Assert.Throws<ArgumentException>(() => new DongleCatalog("", regions, "", new[] { inside }));
    }

    // a real 1.03 bank, if one is at hand: PAD8LAB_DONGLE_IMAGE names a 128 KB dongle backup or a 40 KB bank A
    [Fact]
    public void The_real_1_03_bank_builds_to_the_reference_image()
    {
        var path = Environment.GetEnvironmentVariable("PAD8LAB_DONGLE_IMAGE");
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return;
        var data = File.ReadAllBytes(path);
        var bank = data.Length == U2cDongle.FlashSize ? data[U2cDongle.Base..U2cDongle.BankEnd] : data;
        Assert.True(U2cDongle.Catalog.IsStock(bank));
        Assert.Empty(U2cDongle.Catalog.Identify(bank).Recipes);
        var patched = U2cDongle.Catalog.Build(bank, new[] { DongleCatalog.Switch });
        // firmware-src/dongle-switch/patch.py's output for the same bank
        Assert.Equal("03a171568f7bc8a705c7dd4e45f29b849e6b8b617ec89e46c96085a9f350cddc", Hex(patched));
        Assert.Equal(new[] { DongleCatalog.Switch }, U2cDongle.Catalog.Identify(patched).Recipes);
    }

    /// <summary>A random "stock" bank and a catalog whose hashes describe it, with the real Switch recipe.</summary>
    internal static (DongleCatalog Catalog, byte[] Stock) Synthetic(int seed = 1)
    {
        var stock = new byte[DongleCatalog.BankSize];
        new Random(seed).NextBytes(stock);
        var regions = Switch.Edits.ToDictionary(e => (e.Addr, e.Size),
            e => Hex(stock[(e.Addr - DongleCatalog.Base)..(e.Addr - DongleCatalog.Base + e.Size)]));
        var masked = (byte[])stock.Clone();
        foreach (var e in Switch.Edits)
            Array.Clear(masked, e.Addr - DongleCatalog.Base, e.Size);
        return (new DongleCatalog(Hex(stock), regions, Hex(masked), new[] { DongleCatalog.SwitchRecipe(Blob) }), stock);
    }

    internal static string Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}

public sealed class DongleWriteTests
{
    [Fact]
    public void Staged_follows_the_bootloaders_test()
    {
        var record = Enumerable.Repeat((byte)0xFF, 0x24).ToArray();
        Assert.False(Dongle.Staged(record));
        new byte[] { 0x6C, 0x4D, 0xB1, 0xAE }.CopyTo(record, 0x18);
        Assert.False(Dongle.Staged(record));   // length 0xffffffff
        BitConverter.GetBytes(0x9000u).CopyTo(record, 0x20);
        Assert.True(Dongle.Staged(record));
        BitConverter.GetBytes(0u).CopyTo(record, 0x20);
        Assert.False(Dongle.Staged(record));
        BitConverter.GetBytes(0x3F000u).CopyTo(record, 0x20);
        Assert.False(Dongle.Staged(record));
        Assert.False(Dongle.Staged(new byte[0x10]));
    }

    [Fact]
    public void Write_puts_exactly_the_bank_in_bank_A_with_the_header_last()
    {
        var device = new FakeBootloader(Flash(7));
        var backup = (byte[])device.Flash.Clone();
        var bank = new byte[U2cDongle.BankSize];
        new Random(8).NextBytes(bank);
        Array.Fill(bank, (byte)0xFF, 0x2000, 0x100);   // a blank stretch the write skips

        Dongle.Write(device, backup, bank, (_, _, _) => { });

        Assert.Equal(bank, device.Flash[U2cDongle.Base..U2cDongle.BankEnd]);
        Assert.Equal(backup[..U2cDongle.Base], device.Flash[..U2cDongle.Base]);
        Assert.Equal(backup[U2cDongle.BankEnd..], device.Flash[U2cDongle.BankEnd..]);
        Assert.Equal(new[] { (U2cDongle.Base, U2cDongle.BankSize) }, device.Erased);
        Assert.Equal(U2cDongle.Base, device.Written[^1]);
        Assert.DoesNotContain(U2cDongle.Base, device.Written.SkipLast(1));
        Assert.All(device.Written, a => Assert.InRange(a, U2cDongle.Base, U2cDongle.BankEnd - 1));
        Assert.DoesNotContain(U2cDongle.Base + 0x2000 + Dongle.Chunk, device.Written);
    }

    [Fact]
    public void Write_refuses_another_dongle_or_device_before_erasing()
    {
        var device = new FakeBootloader(Flash(7));
        var other = Flash(9);
        var bank = new byte[U2cDongle.BankSize];
        Assert.Throws<OpException>(() => Dongle.Write(device, other, bank, (_, _, _) => { }));
        Assert.Empty(device.Erased);

        device = new FakeBootloader(Flash(7)) { Identity = BootProtocol.ControllerId };
        Assert.Throws<OpException>(() => Dongle.Write(device, (byte[])device.Flash.Clone(), bank, (_, _, _) => { }));
        Assert.Empty(device.Erased);
    }

    [Fact]
    public void Write_refuses_a_staged_update_before_erasing()
    {
        var flash = Flash(7);
        new byte[] { 0x6C, 0x4D, 0xB1, 0xAE }.CopyTo(flash, U2cDongle.UpdateRecord + 0x18);
        BitConverter.GetBytes(0x9000u).CopyTo(flash, U2cDongle.UpdateRecord + 0x20);
        var device = new FakeBootloader(flash);
        var error = Assert.Throws<OpException>(() =>
            Dongle.Write(device, (byte[])flash.Clone(), new byte[U2cDongle.BankSize], (_, _, _) => { }));
        Assert.Equal(Dongle.StagedMessage, error.Message);
        Assert.Empty(device.Erased);
    }

    [Fact]
    public void A_failed_read_back_never_writes_the_header()
    {
        var device = new FakeBootloader(Flash(7)) { Corrupt = U2cDongle.Base + 0x5000 };
        var bank = new byte[U2cDongle.BankSize];
        new Random(8).NextBytes(bank);
        var error = Assert.Throws<OpException>(() => Dongle.Write(device, (byte[])device.Flash.Clone(), bank, (_, _, _) => { }));
        Assert.Contains("Restore", error.Message);
        Assert.DoesNotContain(U2cDongle.Base, device.Written);
        Assert.All(device.Flash[U2cDongle.Base..(U2cDongle.Base + Dongle.Chunk)], b => Assert.Equal(0xFF, b));
    }

    private static byte[] Flash(int seed)
    {
        var flash = new byte[U2cDongle.FlashSize];
        new Random(seed).NextBytes(flash);
        Array.Fill(flash, (byte)0xFF, U2cDongle.UpdateRecord, 0x1000);
        return flash;
    }

    /// <summary>The dongle's bootloader over a 128 KB flash: identify, read, erase and CRC-checked chunk writes.</summary>
    private sealed class FakeBootloader : IChannel
    {
        public FakeBootloader(byte[] flash) => Flash = flash;

        public byte[] Flash { get; }
        public int Identity { get; init; } = BootProtocol.DongleId;
        public int Corrupt { get; init; } = -1;   // an address whose writes are lost
        public List<(int Addr, int Size)> Erased { get; } = new();
        public List<int> Written { get; } = new();

        public byte[]? Xfer(byte[] report, double timeoutSeconds = 0.5, Func<byte[], bool>? accept = null)
        {
            var cmd = report[1] | (report[2] << 8);
            var length = report[5] | (report[6] << 8);
            var param = BitConverter.ToInt32(report, 9);
            var addr = BitConverter.ToInt32(report, 13);
            var reply = new byte[65];   // the dongle's replies: 00 05 00 .. cmd, the address at 14, data at 18
            reply[1] = 0x05;
            reply[4] = (byte)cmd;
            Array.Copy(report, 13, reply, 14, 4);
            switch (cmd)
            {
                case 8:
                    reply[6] = 0x02;
                    reply[7] = 0x00;
                    reply[18] = (byte)Identity;
                    reply[19] = (byte)(Identity >> 8);
                    break;
                case 5:
                    Array.Copy(Flash, addr, reply, 18, length);
                    break;
                case 4:
                    Erased.Add((addr, param));
                    Array.Fill(Flash, (byte)0xFF, addr, param);
                    break;
                case 3:
                    var data = report[17..(17 + length)];
                    if (BootProtocol.Crc16(data) != (report[7] | (report[8] << 8)))
                        return null;
                    Written.Add(addr);
                    for (var i = 0; i < length; i++)
                        if (addr + i != Corrupt)
                            Flash[addr + i] &= data[i];
                    break;
                default:
                    return null;
            }
            return reply;
        }

        public void Dispose()
        {
        }
    }
}
