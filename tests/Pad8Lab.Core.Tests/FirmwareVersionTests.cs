using Pad8Lab.Core.Firmware;
using Pad8Lab.Core.Ops;
using Pad8Lab.Core.Profiles;

namespace Pad8Lab.Core.Tests;

// the version in a bank's header, and what the adapter's install and restore do with a version the app doesn't know
public sealed class FirmwareVersionTests
{
    // the start of a Telink app header naming this version (times 100), as 1.03 and 1.09 have it
    private static byte[] Header(int hundredths, int length = U2cDongle.BankSize)
    {
        var bank = new byte[length];
        Array.Fill(bank, (byte)0x5A);
        bank[0] = 0x0E;
        bank[1] = 0x80;
        bank[2] = (byte)hundredths;
        bank[3] = (byte)(hundredths >> 8);
        "KNLT"u8.CopyTo(bank.AsSpan(8));
        return bank;
    }

    private static DongleBackup Backup(string name, byte[] bank, FirmwareState state)
    {
        var data = new byte[U2cDongle.FlashSize];
        Array.Fill(data, (byte)0xFF);
        bank.CopyTo(data, U2cDongle.Base);
        return new DongleBackup(name, "", state, data);
    }

    private static readonly FirmwareState Original = new(true, Array.Empty<string>(), Version: 1.03);
    private static readonly FirmwareState WithSwitch = new(true, new[] { DongleCatalog.Switch }, Version: 1.03);

    [Theory]
    [InlineData(103, 1.03)]
    [InlineData(109, 1.09)]
    [InlineData(100, 1.00)]
    public void The_header_names_its_version(int hundredths, double version)
    {
        Assert.Equal(version, FirmwareHeader.Version(Header(hundredths, FirmwareHeader.Size)));
        Assert.Equal(version.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
            FirmwareHeader.Text(FirmwareHeader.Version(Header(hundredths))));
    }

    [Fact]
    public void Erased_half_written_or_foreign_banks_name_no_version()
    {
        var erased = Enumerable.Repeat((byte)0xFF, 64).ToArray();
        Assert.Null(FirmwareHeader.Version(erased));
        Assert.Null(FirmwareHeader.Version(new byte[64]));

        var noSignature = Header(103, 64);
        noSignature[8] = (byte)'X';
        Assert.Null(FirmwareHeader.Version(noSignature));
        Assert.Null(FirmwareHeader.Version(Header(0, 64)));
        Assert.Null(FirmwareHeader.Version(Header(103, 64)[..11]));   // too short to hold the signature
    }

    // the real headers: 8BitDo's 1.03 adapter and 1.09 controller banks start like this
    [Fact]
    public void The_real_1_03_and_1_09_headers_read_as_their_versions()
    {
        var adapter = Convert.FromHexString("0E80670000005D024B4E4C54");
        var controller = Convert.FromHexString("58806D0000005D024B4E4C54");
        Assert.Equal(1.03, FirmwareHeader.Version(adapter));
        Assert.Equal(1.09, FirmwareHeader.Version(controller));
    }

    [Fact]
    public void Switch_mode_is_never_built_over_a_version_the_app_doesnt_know()
    {
        var refused = Dongle.RefuseInstallOver(Header(100));
        Assert.NotNull(refused);
        Assert.Contains("firmware 1.00", refused);
        Assert.Contains("8BitDo's updater", refused);

        var empty = Dongle.RefuseInstallOver(Enumerable.Repeat((byte)0xFF, U2cDongle.BankSize).ToArray());
        Assert.NotNull(empty);
        Assert.Contains("Restore", empty);
    }

    [Fact]
    public void Restore_prefers_the_original_then_any_recognised_backup()
    {
        var newest = Backup("dongle-3.bin", Header(100), FirmwareState.Unknown);
        var tweaked = Backup("dongle-2.bin", Header(103), WithSwitch);
        var original = Backup("dongle-1.bin", Header(103), Original);

        Assert.Same(original, Dongle.ChooseRestore(new[] { newest, tweaked, original }, forceUnknown: false));
        Assert.Same(tweaked, Dongle.ChooseRestore(new[] { newest, tweaked }, forceUnknown: false));
        // forcing changes nothing while a recognised backup exists
        Assert.Same(tweaked, Dongle.ChooseRestore(new[] { newest, tweaked }, forceUnknown: true));
    }

    [Fact]
    public void An_unrecognised_backup_is_only_restored_when_confirmed()
    {
        var v100 = Backup("dongle-1.bin", Header(100), FirmwareState.Unknown);
        var halfWritten = Backup("dongle-2.bin", Enumerable.Repeat((byte)0xFF, U2cDongle.BankSize).ToArray(), FirmwareState.Unknown);
        var backups = new[] { halfWritten, v100 };

        var asked = Assert.Throws<UnrecognisedBackupException>(() => Dongle.ChooseRestore(backups, forceUnknown: false));
        Assert.Equal("dongle-1.bin", asked.BackupName);
        Assert.Equal(1.00, asked.Version);
        Assert.Contains("firmware 1.00", asked.Message);

        // confirmed: the newest whole one, never the newer half-written bank
        Assert.Same(v100, Dongle.ChooseRestore(backups, forceUnknown: true));
    }

    [Fact]
    public void Nothing_is_restored_from_backups_without_a_whole_app()
    {
        var halfWritten = Backup("dongle-1.bin", Enumerable.Repeat((byte)0xFF, U2cDongle.BankSize).ToArray(), FirmwareState.Unknown);
        var ex = Assert.Throws<OpException>(() => Dongle.ChooseRestore(new[] { halfWritten }, forceUnknown: true));
        Assert.IsNotType<UnrecognisedBackupException>(ex);
    }

    // with PAD8LAB_DONGLE_IMAGE naming a real 1.03 adapter backup: the normal path stays open
    [Fact]
    public void Install_is_still_allowed_over_the_real_1_03_and_over_Switch_mode()
    {
        var path = Environment.GetEnvironmentVariable("PAD8LAB_DONGLE_IMAGE");
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return;
        var data = File.ReadAllBytes(path);
        var stock = data.Length == U2cDongle.FlashSize ? data[U2cDongle.Base..U2cDongle.BankEnd] : data;
        Assert.True(U2cDongle.Catalog.IsStock(stock));

        Assert.Equal(1.03, FirmwareHeader.Version(stock));
        Assert.Null(Dongle.RefuseInstallOver(stock));
        var switched = U2cDongle.Catalog.Build(stock, new[] { DongleCatalog.Switch });
        Assert.Equal(1.03, FirmwareHeader.Version(switched));
        Assert.Null(Dongle.RefuseInstallOver(switched));
    }

    [Fact]
    public void A_backup_of_1_00_is_described_with_its_version()
    {
        Assert.Equal("firmware 1.00, which this app doesn't recognise", Dongle.Describe(FirmwareState.Unknown, Header(100)));
        Assert.Equal("firmware this app doesn't recognise", Dongle.Describe(FirmwareState.Unknown));
        Assert.Equal("the original firmware 1.03", Dongle.Describe(Original, Header(103)));
    }
}
