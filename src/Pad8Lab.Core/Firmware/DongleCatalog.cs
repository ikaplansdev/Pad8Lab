namespace Pad8Lab.Core.Firmware;

/// <summary>
/// The dongle's tweak table for firmware 1.03: hash-checked edits over 8BitDo's bank A (0x6000-0x10000), and the
/// recogniser that tells stock, each tweak and unknown firmware apart. Like the controller's catalog it holds no
/// 8BitDo bytes, only the SHA-256 of every region it replaces and of everything else in the bank.
/// </summary>
public sealed class DongleCatalog
{
    /// <summary>The dongle comes up as a wired Switch controller once the controller links to it.</summary>
    public const string Switch = "dongle_switch";

    public const int Base = 0x6000;
    public const int BankSize = 0xA000;

    // 1.03's D-input report builder: RAM code (run address = image - 0x6000) that only its D-input sender calls.
    // switch.bin (firmware-src/dongle-switch) replaces it: switch_report at its start, switch_link 0x120 bytes in.
    public const int SwitchSlot = 0x74E8;
    public const int SwitchSlotEnd = 0x76B8;
    public const int SwitchLinkOffset = 0x120;
    public const int LinkCall = 0x6940;   // the link-up handler's bl init_usb_xinput (RAM code, run 0x940)
    public const int RamCodeBase = 0x6000;

    /// <summary>
    /// The HORI-style wired pad report map the Switch and Switch 2 accept, with no report ID: 16 buttons, the hat,
    /// X/Y/Z/Rz and a vendor byte in, 8 bytes out.
    /// </summary>
    public static readonly byte[] SwitchReportMap =
    {
        0x05, 0x01, 0x09, 0x05, 0xA1, 0x01,                     // Generic Desktop, Game Pad, Application
        0x15, 0x00, 0x25, 0x01, 0x35, 0x00, 0x45, 0x01,         //   16 one-bit buttons
        0x75, 0x01, 0x95, 0x10, 0x05, 0x09, 0x19, 0x01, 0x29, 0x10, 0x81, 0x02,
        0x05, 0x01, 0x25, 0x07, 0x46, 0x3B, 0x01, 0x75, 0x04,   //   the hat, 0-7 with a null state
        0x95, 0x01, 0x65, 0x14, 0x09, 0x39, 0x81, 0x42,
        0x65, 0x00, 0x95, 0x01, 0x81, 0x01,                     //   4 bits of padding
        0x26, 0xFF, 0x00, 0x46, 0xFF, 0x00,                     //   X, Y, Z, Rz: 0-255
        0x09, 0x30, 0x09, 0x31, 0x09, 0x32, 0x09, 0x35, 0x75, 0x08, 0x95, 0x04, 0x81, 0x02,
        0x06, 0x00, 0xFF, 0x09, 0x20, 0x95, 0x01, 0x81, 0x02,   //   the vendor byte
        0x0A, 0x21, 0x26, 0x95, 0x08, 0x91, 0x02,               //   8 output bytes
        0xC0,
    };

    /// <summary>The Switch's wired pad identity, 0f0d:0092, in the D-input device descriptor.</summary>
    public static readonly byte[] SwitchVidPid = { 0x0D, 0x0F, 0x92, 0x00 };

    // 1.03: the SHA-256 of each stock region the recipes replace, and of the bank with those regions zeroed
    private static readonly IReadOnlyDictionary<(int Addr, int Size), string> V103Regions = new Dictionary<(int, int), string>
    {
        [(0x6940, 4)] = "71765ada4b751b7f19545e2ef1eee5859672b3da4518b41eba77b6b746c75976",
        [(0x74e8, 464)] = "189b09153c479b99524e274ea370c5eed666eadef1dcab53a2d43686fc05045b",
        [(0xdaf2, 2)] = "3d2409b0c2c743d1c88418b9796f5311e7b8110c31a03dbc61c8fe7d3d0212f6",
        [(0xf201, 1)] = "7da59d0dfbe21f43e842e8afb43e12a6445bbac07c2fc26984c71d0de3f99c9c",
        [(0xf2f0, 4)] = "b1acc0fddaf45c2a812db2bf5b523f098da972bbd600d3497cbef50b9490ba33",
        [(0xf334, 145)] = "5d3268e014c0f50cda57cca30863a71d9c15c309b2b69118817fd8875e55f8c2",
        [(0xf3d8, 1)] = "7da59d0dfbe21f43e842e8afb43e12a6445bbac07c2fc26984c71d0de3f99c9c",
    };

    private const string V103Remainder = "8207c6305c934a442921566a707a9ff1d322507be0751450384a08500e2d1b39";

    public static DongleCatalog V103 { get; } = new(
        "15caaa7c705629c768dc7c22417abf047cb06b499376c5c8b8fe14c0f606028c", V103Regions, V103Remainder,
        new[] { SwitchRecipe(Blobs.Get("switch.bin")) });

    private readonly string _stockSha256;
    private readonly IReadOnlyDictionary<(int Addr, int Size), string> _regions;
    private readonly string _remainder;

    public DongleCatalog(string stockSha256, IReadOnlyDictionary<(int Addr, int Size), string> regions, string remainder,
        IReadOnlyList<Recipe> recipes)
    {
        _stockSha256 = stockSha256;
        _regions = regions;
        _remainder = remainder;
        All = recipes.ToDictionary(r => r.Key, StringComparer.Ordinal);
        Order = recipes.Select(r => r.Key).ToList();

        foreach (var edit in recipes.SelectMany(r => r.Edits))
        {
            if (edit.Addr < Base || edit.Addr + edit.Size > Base + BankSize)
                throw new ArgumentException($"The dongle edit at 0x{edit.Addr:x} falls outside bank A.");
            if (!_regions.ContainsKey((edit.Addr, edit.Size)))
                throw new ArgumentException($"The dongle edit at 0x{edit.Addr:x} has no stock hash.");
        }
    }

    public IReadOnlyDictionary<string, Recipe> All { get; }
    public IReadOnlyList<string> Order { get; }

    /// <summary>The Switch recipe: switch.bin in the D-input builder's slot, and the D-input descriptors as the Switch's.</summary>
    public static Recipe SwitchRecipe(byte[] blob)
    {
        var slot = SwitchSlotEnd - SwitchSlot;
        if (blob.Length > slot)
            throw new RecipeException("switch.bin doesn't fit the slot it replaces.");
        var linkRun = SwitchSlot - RamCodeBase + SwitchLinkOffset;
        return new Recipe(Switch, "Switch mode", Array.Empty<string>(), new[]
        {
            Edit(LinkCall, Bl(LinkCall - RamCodeBase, linkRun)),        // link-up: switch_link instead of init_usb_xinput
            Edit(SwitchSlot, blob.Pad(slot)),                           // switch_report and switch_link
            Edit(0xF2F0, SwitchVidPid),                                 // the D-input device descriptor's vendor and product
            Edit(0xF201, new[] { (byte)SwitchReportMap.Length }),       // the configuration's report map length
            Edit(0xF3D8, new[] { (byte)SwitchReportMap.Length }),       // the HID descriptor's copy of it
            Edit(0xF334, SwitchReportMap.Pad(0x91)),                    // the D-input report map, in its 145-byte slot
            Edit(0xDAF2, new[] { (byte)SwitchReportMap.Length, (byte)0xA3 }),   // movs r3, #length where the map is sent
        });
    }

    /// <summary>Bank A with exactly these tweaks, made from 8BitDo's 1.03 and checked region by region.</summary>
    public byte[] Build(byte[] stock, IReadOnlyList<string> keys)
    {
        if (stock.Length != BankSize || FirmwareHash.Sha256Hex(stock) != _stockSha256)
            throw new RecipeException("the base image is not the dongle's stock v1.03 bank A");
        foreach (var key in keys)
        {
            if (!All.ContainsKey(key))
                throw new RecipeException($"unknown dongle tweak '{key}'");
        }

        var image = (byte[])stock.Clone();
        foreach (var key in Order.Where(keys.Contains))
        {
            foreach (var edit in All[key].Edits)
            {
                if (FirmwareHash.Sha256Hex(Region(stock, edit)) != _regions[(edit.Addr, edit.Size)])
                    throw new RecipeException($"{key}: stock bytes at 0x{edit.Addr:x} are not as expected");
                Array.Copy(edit.New, 0, image, edit.Addr - Base, edit.Size);
            }
        }
        return image;
    }

    /// <summary>Stock 1.03 with the tweaks found whole, or unknown if anything else differs or a tweak is only in part.</summary>
    public FirmwareState Identify(byte[] bank)
    {
        if (bank.Length != BankSize || FirmwareHash.Sha256Hex(Masked(bank)) != _remainder)
            return FirmwareState.Unknown;

        var present = new List<string>();
        foreach (var key in Order)
        {
            var states = All[key].Edits.Select(edit =>
            {
                var got = Region(bank, edit);
                if (got.SequenceEqual(edit.New))
                    return "new";
                return FirmwareHash.Sha256Hex(got) == _regions[(edit.Addr, edit.Size)] ? "stock" : "other";
            }).ToList();
            if (states.All(s => s == "new"))
                present.Add(key);
            else if (!states.All(s => s == "stock"))
                return FirmwareState.Unknown;
        }
        return new FirmwareState(true, present, Version: 1.03);
    }

    public bool IsStock(byte[] bank) => bank.Length == BankSize && FirmwareHash.Sha256Hex(bank) == _stockSha256;

    /// <summary>The bank with every edit region zeroed: what no recipe touches.</summary>
    private byte[] Masked(byte[] bank)
    {
        var output = (byte[])bank.Clone();
        foreach (var (addr, size) in _regions.Keys)
            Array.Clear(output, addr - Base, size);
        return output;
    }

    private static byte[] Region(byte[] bank, Edit edit) => bank[(edit.Addr - Base)..(edit.Addr - Base + edit.Size)];

    private static Edit Edit(int addr, byte[] @new) => new(addr, @new, null, Array.Empty<byte[]>());

    /// <summary>A TC32 BL between two run addresses: Thumb-1's two halves, each with TC32's top nibble (9 for Thumb's F).</summary>
    public static byte[] Bl(int atRun, int toRun)
    {
        var offset = (toRun - (atRun + 4)) >> 1;
        var high = 0x9000 | ((offset >> 11) & 0x7FF);
        var low = 0x9800 | (offset & 0x7FF);
        return new[] { (byte)high, (byte)(high >> 8), (byte)low, (byte)(low >> 8) };
    }
}
