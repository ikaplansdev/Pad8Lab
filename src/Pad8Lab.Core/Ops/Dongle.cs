using System.Globalization;
using System.Security.Cryptography;
using Pad8Lab.Core.Firmware;
using Pad8Lab.Core.Hid;
using Pad8Lab.Core.Profiles;
using Pad8Lab.Core.Protocol;

namespace Pad8Lab.Core.Ops;

/// <summary>A full read-only backup of the dongle's 128 KB.</summary>
public sealed record DongleBackup(string FilePath, string Sha256, FirmwareState State, byte[] Data)
{
    public byte[] Bank => Data[U2cDongle.Base..U2cDongle.BankEnd];
}

/// <summary>
/// Restore found only backups whose firmware the app doesn't recognise (8BitDo's 1.00, say). Restoring one is the
/// user's call: the window asks, then restores with forceUnknown.
/// </summary>
public sealed class UnrecognisedBackupException : OpException
{
    public UnrecognisedBackupException(string message, string backupName, double? version) : base(message)
    {
        BackupName = backupName;
        Version = version;
    }

    public string BackupName { get; }
    public double? Version { get; }
}

/// <summary>What a dongle install or restore would do: the bank to write, and in words.</summary>
public sealed record DonglePlan(byte[] Bank, bool Changes, int DiffBytes, string Summary);

/// <summary>
/// The 2.4 GHz dongle: read it, back it up, recognise its firmware and write its bank A.
/// Reads are the controller's <c>81 05 05</c> on the idle dongle (2dc8:301c), or the bootloader's in update mode. A write
/// follows the stream proven on the dongle by the original toolkit: in the bootloader (identity 0x301c) the unit must
/// match the backup, then bank A (0x6000-0x10000) is erased, written except its first 46 bytes, read back, its first 46
/// bytes (the app header) written last and the whole bank read back. If anything stops before the header is written, the
/// bootloader finds no app and stays in update mode, where Restore works. Nothing outside bank A is ever written.
/// </summary>
public static class Dongle
{
    public const int Chunk = 46;   // the largest read the dongle answers

    // the bootloader's own test before it applies a staged update: this magic at +0x18 and a length of 1 to 0x3efff at +0x20
    private static readonly byte[] StagedMagic = { 0x6C, 0x4D, 0xB1, 0xAE };

    public const string StagedMessage =
        "An update is staged on this dongle, and its update-mode code would install it over the new firmware the next " +
        "time it starts. Nothing was written. Unplug the dongle and plug it back in once, then try again.";

    public const string InterruptedMessage =
        "The dongle may stay in update mode until it's finished. Plug it in again and use Restore to put back your backup.";

    /// <summary>n bytes from the idle dongle's update channel, or from its bootloader.</summary>
    public static byte[] Read(IChannel channel, bool boot, int addr, int count, Action<int, int>? progress = null)
    {
        if (boot)
            return BootProtocol.Read(channel, addr, count, progress);

        var output = new byte[count];
        for (var done = 0; done < count; done += Chunk)
        {
            var length = Math.Min(Chunk, count - done);
            var chunk = AppProtocol.Read(channel, addr + done, length)
                        ?? throw new OpException($"The dongle didn't answer at 0x{addr + done:x}. Unplug it, plug it back in and try again.");
            Array.Copy(chunk, 0, output, done, length);
            if (progress is not null && (done + length) % 0x2000 < Chunk)
                progress(done + length, count);
        }
        progress?.Invoke(count, count);
        return output;
    }

    /// <summary>What tells this dongle from another one: its bootloader and its calibration bytes, compared, never shown.</summary>
    public static byte[] UnitOf(byte[] full) =>
        full[..U2cDongle.BootEnd].Concat(full[U2cDongle.Calibration..(U2cDongle.Calibration + U2cDongle.CalibrationSize)]).ToArray();

    public static byte[] ReadUnit(IChannel channel, bool boot)
    {
        try
        {
            return Read(channel, boot, 0, U2cDongle.BootEnd)
                .Concat(Read(channel, boot, U2cDongle.Calibration, U2cDongle.CalibrationSize)).ToArray();
        }
        catch (ProtocolException e)
        {
            throw new OpException(e.Message);
        }
    }

    /// <summary>Whether the update record holds a staged update that the next start would install over bank A.</summary>
    public static bool Staged(byte[] record)
    {
        if (record.Length < 0x24 || !record.AsSpan(0x18, 4).SequenceEqual(StagedMagic))
            return false;
        var length = BitConverter.ToUInt32(record, 0x20);
        return length is >= 1 and <= 0x3EFFF;
    }

    public static FirmwareState State(byte[] bank) => U2cDongle.Catalog.Identify(bank);

    /// <summary>"the original firmware 1.03", "firmware 1.03 with Switch mode", or that it isn't recognised (with the
    /// version its header names, if the bank is given and has one).</summary>
    public static string Describe(FirmwareState state, byte[]? bank = null)
    {
        if (!state.Known)
        {
            var named = bank is null ? null : FirmwareHeader.Text(FirmwareHeader.Version(bank));
            return named is null
                ? "firmware this app doesn't recognise"
                : $"firmware {named}, which this app doesn't recognise";
        }
        var version = U2cDongle.FirmwareVersion.ToString("0.00", CultureInfo.InvariantCulture);
        return state.Recipes.Count == 0
            ? $"the original firmware {version}"
            : $"firmware {version} with " + Plan.Listed(state.Recipes.Select(k => U2cDongle.Catalog.All[k].Title));
    }

    /// <summary>The whole 128 KB read twice, compared, and kept as dongle-YYYYMMDD-HHMMSS.bin.</summary>
    public static DongleBackup Take(IChannel channel, bool boot, string store, Action<string, int, int> progress)
    {
        byte[] a;
        byte[] b;
        try
        {
            a = Read(channel, boot, 0, U2cDongle.FlashSize, (done, total) => progress("pass 1", done, total));
            b = Read(channel, boot, 0, U2cDongle.FlashSize, (done, total) => progress("pass 2", done, total));
        }
        catch (ProtocolException e)
        {
            throw new OpException(e.Message);
        }
        if (!a.SequenceEqual(b))
            throw new OpException("The two reads of the dongle's memory differ, so nothing was saved. Try again in another USB port.");

        Directory.CreateDirectory(store);
        var path = Path.Combine(store, $"dongle-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.bin");
        var suffix = 1;
        while (File.Exists(path))
        {
            var stem = Path.GetFileNameWithoutExtension(path).Split('+')[0];
            path = Path.Combine(store, $"{stem}+{suffix}.bin");
            suffix++;
        }
        File.WriteAllBytes(path, a);
        var sha = Sha256(a);
        if (Sha256(File.ReadAllBytes(path)) != sha)
            throw new OpException($"{Path.GetFileName(path)} didn't read back identically.");
        File.AppendAllText(Path.Combine(store, "SHA256SUMS"), $"{sha}  {Path.GetFileName(path)}\n");
        return new DongleBackup(path, sha, State(a[U2cDongle.Base..U2cDongle.BankEnd]), a);
    }

    public static DongleBackup Load(string path)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length != U2cDongle.FlashSize)
            throw new OpException($"{path} isn't a full backup of the dongle ({data.Length} bytes).");
        return new DongleBackup(path, Sha256(data), State(data[U2cDongle.Base..U2cDongle.BankEnd]), data);
    }

    /// <summary>Every readable dongle backup in the store, newest first.</summary>
    public static IReadOnlyList<DongleBackup> Stored(string store)
    {
        if (!Directory.Exists(store))
            return Array.Empty<DongleBackup>();
        return Directory.GetFiles(store, "dongle-*.bin")
            .OrderByDescending(p => p, StringComparer.Ordinal)
            .Select(p =>
            {
                try
                {
                    return Load(p);
                }
                catch (Exception e) when (e is IOException or OpException)
                {
                    return null;
                }
            })
            .Where(b => b is not null)
            .Select(b => b!)
            .ToList();
    }

    /// <summary>This dongle's backups, newest first.</summary>
    public static IReadOnlyList<DongleBackup> UnitBackups(string store, byte[] unit) =>
        Stored(store).Where(b => UnitOf(b.Data).SequenceEqual(unit)).ToList();

    public static int Count(string store) => Directory.Exists(store) ? Directory.GetFiles(store, "dongle-*.bin").Length : 0;

    /// <summary>8BitDo's 1.03 bank A from any dongle backup (it is the same on every unit), or the dongle's own if stock.</summary>
    public static byte[]? FindStock(string store, byte[] current)
    {
        if (U2cDongle.Catalog.IsStock(current))
            return current;
        return Stored(store).Select(b => b.Bank).FirstOrDefault(U2cDongle.Catalog.IsStock);
    }

    /// <summary>What installing these tweaks would write, from 8BitDo's 1.03.</summary>
    public static DonglePlan PlanInstall(byte[] current, byte[] stock, IReadOnlyList<string> keys)
    {
        byte[] bank;
        try
        {
            bank = U2cDongle.Catalog.Build(stock, keys);
        }
        catch (RecipeException e)
        {
            throw new OpException(e.Message + ". Nothing was written.");
        }
        var state = State(bank);
        if (!state.Known || !state.Recipes.OrderBy(k => k, StringComparer.Ordinal)
                .SequenceEqual(keys.Distinct().OrderBy(k => k, StringComparer.Ordinal), StringComparer.Ordinal))
            throw new OpException("The new dongle firmware doesn't match its known checksum. Nothing was written.");
        return Make(current, bank, $"This installs {Describe(state)} on the dongle.");
    }

    /// <summary>What restoring this backup's bank A would write.</summary>
    public static DonglePlan PlanRestore(byte[] current, DongleBackup backup) =>
        Make(current, backup.Bank,
            $"This restores the dongle's backup “{Path.GetFileName(backup.FilePath)}”, made on {BackupFile.Taken(backup.FilePath)}, with {Describe(backup.State, backup.Bank)}.");

    /// <summary>Why the app won't build Switch mode over the firmware the dongle has now, or null if it will.</summary>
    public static string? RefuseInstallOver(byte[] current)
    {
        if (State(current).Known)
            return null;
        var named = FirmwareHeader.Text(FirmwareHeader.Version(current));
        var version = U2cDongle.FirmwareVersion.ToString("0.00", CultureInfo.InvariantCulture);
        return named is null
            ? "The dongle has no complete firmware, so nothing was written. If an install was interrupted, use Restore to put back your backup."
            : $"The dongle has firmware {named}, which this app doesn't recognise, so nothing was written. Switch mode is built on " +
              $"8BitDo's {version}: update the dongle to {version} with 8BitDo's updater, back it up here again, then install.";
    }

    /// <summary>
    /// The backup Restore puts back: this dongle's newest with the original firmware, else its newest recognised one;
    /// with forceUnknown, else its newest whose bank holds a whole app (any version). Never a half-written bank.
    /// </summary>
    public static DongleBackup ChooseRestore(IReadOnlyList<DongleBackup> backups, bool forceUnknown)
    {
        var known = backups.FirstOrDefault(b => b.State.Known && b.State.Recipes.Count == 0)
                    ?? backups.FirstOrDefault(b => b.State.Known);
        if (known is not null)
            return known;

        var whole = backups.FirstOrDefault(b => FirmwareHeader.Version(b.Bank) is not null);
        if (whole is null)
            throw new OpException("None of this dongle's backups holds a complete firmware, so nothing was written.");
        if (forceUnknown)
            return whole;

        var version = FirmwareHeader.Version(whole.Bank);
        throw new UnrecognisedBackupException(
            $"This dongle's backups only hold {Describe(whole.State, whole.Bank)}, so nothing was written. " +
            "Restoring it needs your confirmation.",
            Path.GetFileName(whole.FilePath), version);
    }

    private static DonglePlan Make(byte[] current, byte[] bank, string what)
    {
        var diff = current.Zip(bank).Count(pair => pair.First != pair.Second);
        return new DonglePlan(bank, diff > 0, diff,
            diff == 0 ? what : $"{what} It changes {Plan.Count(diff, "byte")} of its firmware.");
    }

    /// <summary>
    /// In the dongle's bootloader: check it is this backup's dongle, then write bank A as described above. Leaves the
    /// restart to the caller.
    /// </summary>
    public static void Write(IChannel boot, byte[] unitBackup, byte[] bank, Action<string, int, int> progress,
        Action? markErasing = null)
    {
        if (bank.Length != U2cDongle.BankSize || unitBackup.Length != U2cDongle.FlashSize)
            throw new OpException("The dongle firmware to write isn't a whole bank A. Nothing was written.");
        try
        {
            if (BootProtocol.Identify(boot) != U2cDongle.BootIdentity)
                throw new OpException("The device in update mode isn't the dongle, so nothing was written.");
            if (!UnitOf(unitBackup).SequenceEqual(ReadUnit(boot, true)))
                throw new OpException("The dongle in update mode doesn't match the backup, so nothing was written.");
            if (Staged(Read(boot, true, U2cDongle.UpdateRecord, 0x24)))
                throw new OpException(StagedMessage);
        }
        catch (ProtocolException e)
        {
            throw new OpException($"{e.Message}. Nothing was written.");
        }

        const int start = U2cDongle.Base;
        const int end = U2cDongle.BankEnd;
        try
        {
            markErasing?.Invoke();
            BootProtocol.Erase(boot, start, U2cDongle.BankSize);
            var done = 0;
            for (var addr = start + Chunk; addr < end; addr += Chunk)   // everything but the header first
            {
                var block = bank[(addr - start)..(Math.Min(addr + Chunk, end) - start)];
                if (addr <= start || addr + block.Length > end)
                    throw new OpException("The app won't write outside the dongle's bank A.");
                if (!block.All(x => x == 0xFF))
                    BootProtocol.WriteChunk(boot, addr, U2cDongle.BankSize, block);
                done += block.Length;
                progress("write", done, U2cDongle.BankSize);
            }
            if (!Read(boot, true, start + Chunk, U2cDongle.BankSize - Chunk).SequenceEqual(bank[Chunk..]))
                throw new OpException("The dongle's firmware read back doesn't match what was written. " + InterruptedMessage);
            BootProtocol.WriteChunk(boot, start, U2cDongle.BankSize, bank[..Chunk]);   // the header last
            progress("write", U2cDongle.BankSize, U2cDongle.BankSize);
            if (!Read(boot, true, start, U2cDongle.BankSize).SequenceEqual(bank))
                throw new OpException("The dongle's firmware read back doesn't match what was written. " + InterruptedMessage);
        }
        catch (ProtocolException e)
        {
            throw new OpException($"{e.Message}. {InterruptedMessage}");
        }
    }

    private static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}
