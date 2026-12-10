using Pad8Lab.Core.Firmware;
using Pad8Lab.Core.Hid;
using Pad8Lab.Core.Ops;
using Pad8Lab.Core.Profiles;
using Pad8Lab.Core.Protocol;

namespace Pad8Lab.Core;

/// <summary>The flashing operations the app offers, without any command line or Python.</summary>
public sealed class FlashService
{
    private const string Restarted = "The controller restarted with its new firmware.";
    private const string Replug =
        "The controller hasn't come back yet: unplug it, hold Home for about 12 seconds until it turns off, then connect it again.";
    private const string Installed =
        "Installed. {} If you changed how the controller connects, remove it in Windows Settings \u2192 Bluetooth & devices and pair it again.";
    private const string Restored =
        "Restored. {} If how the controller connects changed, remove it in Windows Settings \u2192 Bluetooth & devices and pair it again.";
    private const string SwitchInstalled =
        "Installed. {} By cable a Switch or Switch 2 now sees a wired controller. " +
        "To use it as an Xbox controller, or with this app again, hold X while plugging the cable in.";
    private const string SwitchPadFound =
        "A Switch-mode controller is connected. If it is the controller, unplug it and hold X while plugging the cable back in.";
    private const string NotEntered = "The controller didn't restart into update mode, so nothing was written. ";
    private const string InUpdateMode =
        "The controller is in update mode and nothing was written. Try again: the app installs and restores from there too.";
    private const string Unchanged = "The controller already has this firmware, so nothing was written.";
    private const string Checked = "The check passed and nothing was written.";

    private const int BootWait = 8;
    private const int BackWait = 10;
    private const double Step = 0.3;

    private readonly ProfileRegistry _registry;

    public string Store { get; }

    public FlashService(string? store = null, ProfileRegistry? registry = null)
    {
        Store = store ?? AppState.DefaultStore();
        _registry = registry ?? ProfileRegistry.Default;
    }

    // the disclaimer names every registered model, so a new profile needs no change here
    private string DisclaimerHelp =>
        "Read DISCLAIMER.md first. There's no warranty. Installing modified firmware probably voids the controller's warranty. " +
        string.Join(" or ", _registry.Profiles.Select(p => p.Disclaimer));

    public IReadOnlyList<Found> Find() => Devices.Find(_registry);

    /// <summary>The tweaks this model offers; falls back to the first registered profile when nothing is connected.</summary>
    public IReadOnlyList<string> SuggestedTweaks()
    {
        var found = Find().FirstOrDefault(f => ControllerProfile.IsUsbMode(f.Mode));
        return (found?.Profile ?? _registry.Profiles[0]).SuggestedTweaks;
    }

    /// <summary>Full read-only backup over the cable or in update mode.</summary>
    public void Backup(Action<string> log, Action<string, int, int> progress) => WithLock(() =>
    {
        var device = Pick(DeviceMode.Cable, DeviceMode.Cable360, DeviceMode.Boot);
        var protocol = device.Profile.Protocol;
        using var channel = Open(device.Info, protocol.IsBoot(device.Mode) ? protocol.BootReportId : protocol.AppReportId);
        var backup = BackupFile.Take(device.Profile, channel, device.Mode, Store, progress);
        var name = Path.GetFileName(backup.FilePath);
        LogFile.Write(Store, $"backup {name} sha256 {backup.Sha256}");
        log($"Backup saved as \u201c{name}\u201d. The controller has {BackupFile.Describe(backup.State)}.");
        log(backup.FilePath);
        log($"sha256 {backup.Sha256}");
    });

    /// <summary>Check (write: false) or install the chosen tweaks.</summary>
    public void Install(IReadOnlyList<string> tweaks, bool write, bool disclaimerAccepted,
        Action<string> log, Action<string, int, int> progress, Action<Plan>? planned = null) => WithLock(() =>
    {
        NeedAccept(write, disclaimerAccepted);
        var device = Pick(DeviceMode.Boot, DeviceMode.Cable, DeviceMode.Cable360);
        LogFile.Write(Store, write ? "command patch" : "command check");

        var keys = tweaks.Where(k => k.Length > 0).ToList();
        if (keys.Count > 0)   // every install also adds the model's implicit tweaks
        {
            foreach (var implicitKey in device.Profile.ImplicitTweaks)
            {
                if (!keys.Contains(implicitKey))
                    keys.Add(implicitKey);
            }
        }

        byte[]? stock = null;
        Plan MakePlan(IChannel channel, string mode)
        {
            var backup = BackupFor(device.Profile, channel, mode, recognised: false);
            stock ??= StockFor(device.Profile, backup);
            return Patch.PlanPatch(device.Profile, channel, backup, stock, keys, mode);
        }

        var done = keys.Contains(U2cFirmwareCatalog.CableSwitch) ? SwitchInstalled : Installed;
        PlanAndWrite(device, write, MakePlan, done, log, progress, planned);
    });

    /// <summary>Restore this unit's newest recognised backup.</summary>
    public void Restore(string source, bool write, bool forceUnknown, bool disclaimerAccepted,
        Action<string> log, Action<string, int, int> progress, Action<Plan>? planned = null) => WithLock(() =>
    {
        NeedAccept(write, disclaimerAccepted);
        if (source != "backup")
            throw new OpException("This app restores the controller's own backup.");
        var device = Pick(DeviceMode.Boot, DeviceMode.Cable, DeviceMode.Cable360);
        LogFile.Write(Store, "command restore");

        Plan MakePlan(IChannel channel, string mode)
        {
            var backup = BackupFor(device.Profile, channel, mode, recognised: true);
            return Ops.Restore.PlanRestore(device.Profile, channel, backup, source, null, forceUnknown, mode);
        }

        PlanAndWrite(device, write, MakePlan, Restored, log, progress, planned);
    });

    private const string DongleAlone =
        "Turn the controller off, so the dongle is connected on its own, then try again. Nothing was written.";
    private const string DongleRestarted = "The dongle restarted with its new firmware.";
    private const string DongleReplug = "Unplug the dongle and plug it back in.";
    private const string DongleInstalled =
        "Installed. {} Turn the controller on: with the dongle in a Switch or Switch 2, the console sees a wired controller.";
    private const string DongleRestored = "Restored. {} Turn the controller on to use it as before.";

    /// <summary>Full read-only backup of the 2.4 GHz dongle, connected on its own (or in its update mode).</summary>
    public void DongleBackup(Action<string> log, Action<string, int, int> progress) => WithLock(() =>
    {
        var (device, boot) = PickDongle();
        var protocol = device.Profile.Protocol;
        using var channel = Open(device.Info, boot ? protocol.BootReportId : protocol.AppReportId);
        var backup = Dongle.Take(channel, boot, Store, progress);
        var name = Path.GetFileName(backup.FilePath);
        LogFile.Write(Store, $"dongle backup {name} sha256 {backup.Sha256}");
        log($"Backup saved as “{name}”. The dongle has {Dongle.Describe(backup.State, backup.Bank)}.");
        log(backup.FilePath);
        log($"sha256 {backup.Sha256}");
    });

    /// <summary>Check (write: false) or install the dongle's tweaks, made from 8BitDo's 1.03 in one of the backups.</summary>
    public void DongleInstall(IReadOnlyList<string> tweaks, bool write, bool disclaimerAccepted,
        Action<string> log, Action<string, int, int> progress, Action<DonglePlan>? planned = null) => WithLock(() =>
    {
        NeedAccept(write, disclaimerAccepted);
        LogFile.Write(Store, write ? "command dongle patch" : "command dongle check");
        DongleChange(write, (current, _) =>
        {
            // only over 1.03 (with or without Switch mode): never over a version this app doesn't know, from another dongle's 1.03
            if (Dongle.RefuseInstallOver(current) is { } refused)
                throw new OpException(refused);
            var stock = Dongle.FindStock(Store, current)
                        ?? throw new OpException($"None of your dongle backups holds the original firmware {U2cDongle.FirmwareVersion:0.00}, " +
                                                 "so nothing was written. Back up a dongle that still has it first.");
            return Dongle.PlanInstall(current, stock, tweaks);
        }, DongleInstalled, log, progress, planned);
    });

    /// <summary>
    /// Restore this dongle's newest backup with the original firmware, or else its newest recognised one. With
    /// forceUnknown, and only when it has no recognised backup, its newest whole one of any version (8BitDo's 1.00, say).
    /// </summary>
    public void DongleRestore(bool write, bool disclaimerAccepted,
        Action<string> log, Action<string, int, int> progress, Action<DonglePlan>? planned = null, bool forceUnknown = false) => WithLock(() =>
    {
        NeedAccept(write, disclaimerAccepted);
        LogFile.Write(Store, forceUnknown ? "command dongle restore unrecognised" : "command dongle restore");
        DongleChange(write, (current, backups) =>
            Dongle.PlanRestore(current, Dongle.ChooseRestore(backups, forceUnknown)), DongleRestored, log, progress, planned);
    });

    /// <summary>
    /// The firmware version on each connected controller and dongle, from its bank header (16 bytes, read-only).
    /// Never sends more than the app's own session request, and gives nothing while another operation holds the device.
    /// </summary>
    public IReadOnlyList<DeviceFirmware> FirmwareVersions()
    {
        var lockFile = AppState.LockDevice(Store);
        if (lockFile is null)
            return Array.Empty<DeviceFirmware>();
        try
        {
            var output = new List<DeviceFirmware>();
            foreach (var found in Find())
            {
                if (found.Mode is not (DeviceMode.Cable or DeviceMode.Cable360 or DeviceMode.Dongle or DeviceMode.Boot))
                    continue;
                var protocol = found.Profile.Protocol;
                var boot = protocol.IsBoot(found.Mode);
                try
                {
                    var dongle = found.Mode == DeviceMode.Dongle || (boot && IsDongleBoot(found));
                    var at = dongle ? U2cDongle.Base : found.Profile.Layout.Base;
                    using var channel = Open(found.Info, boot ? protocol.BootReportId : protocol.AppReportId);
                    byte[]? head;
                    if (boot)
                        head = BootProtocol.Read(channel, at, FirmwareHeader.Size);
                    else
                    {
                        head = AppProtocol.Read(channel, at, FirmwareHeader.Size, tries: 2);
                        if (head is null && !dongle && AppProtocol.OpenSession(channel, unprotect: false) is not null)
                            head = AppProtocol.Read(channel, at, FirmwareHeader.Size, tries: 2);
                    }
                    if (head is not null)
                        output.Add(new DeviceFirmware(found.Mode, dongle, FirmwareHeader.Version(head)));
                }
                catch (Exception e) when (e is IOException or PermissionDeniedException or ProtocolException or OpException)
                {
                    // a device that won't say is shown as not read; it mustn't stop the others
                }
            }
            return output;
        }
        finally
        {
            AppState.UnlockDevice(lockFile);
        }
    }

    // reads the dongle where it is, plans, and only to write restarts it into its bootloader, which checks it all again
    private void DongleChange(bool write, Func<byte[], IReadOnlyList<DongleBackup>, DonglePlan> makePlan, string doneTemplate,
        Action<string> log, Action<string, int, int> progress, Action<DonglePlan>? planned)
    {
        var (device, boot) = PickDongle();
        var protocol = device.Profile.Protocol;
        byte[] unit;
        byte[] current;
        byte[] record;
        using (var channel = Open(device.Info, boot ? protocol.BootReportId : protocol.AppReportId))
        {
            unit = Dongle.ReadUnit(channel, boot);
            try
            {
                current = Dongle.Read(channel, boot, U2cDongle.Base, U2cDongle.BankSize);
                record = Dongle.Read(channel, boot, U2cDongle.UpdateRecord, 0x24);
            }
            catch (ProtocolException e)
            {
                throw new OpException(e.Message);
            }
        }
        if (Dongle.Staged(record))
            throw new OpException(Dongle.StagedMessage);
        var backups = Dongle.UnitBackups(Store, unit);
        if (backups.Count == 0)
            throw new OpException("There's no backup of this dongle. Back it up first, with the dongle connected on its own.");

        var plan = makePlan(current, backups);
        planned?.Invoke(plan);
        if (!plan.Changes)
        {
            log("The dongle already has this firmware, so nothing was written.");
            return;
        }
        if (!write)
        {
            log($"{Checked} {plan.Summary}");
            return;
        }
        log(plan.Summary + " The app restarts the dongle into update mode to write, and checks it there again before erasing anything.");

        var info = device.Info;
        if (!boot)
        {
            using (var channel = Open(device.Info, protocol.AppReportId))
            {
                try
                {
                    protocol.EnterUpdateMode(channel);
                }
                catch (IOException)
                {
                    // the dongle may drop off before it acknowledges; only finding its bootloader below counts
                }
            }
            info = WaitForMode(protocol.BootMode, BootWait)?.Info
                   ?? throw new OpException("The dongle didn't restart into update mode, so nothing was written. Unplug it and plug it back in.");
        }

        IChannel bootChannel;
        try
        {
            bootChannel = Open(info, protocol.BootReportId);
        }
        catch (Exception e) when (e is IOException or PermissionDeniedException)
        {
            throw new OpException($"{e.Message}. The dongle is in update mode and nothing was written. Unplug it and plug it back in.");
        }

        var erasing = false;
        var wrote = false;
        try
        {
            Dongle.Write(bootChannel, backups[0].Data, plan.Bank, progress, () => erasing = true);
            wrote = true;
        }
        finally
        {
            try
            {
                if (wrote || (!boot && !erasing))   // never restart a half-written bank: the bootloader keeps update mode for Restore
                    protocol.Restart(bootChannel);
            }
            catch (Exception)
            {
                // not coming back is said below; it mustn't hide what happened
            }
            finally
            {
                bootChannel.Dispose();
            }
        }

        var back = WaitForMode(DeviceMode.Dongle, BackWait) is not null;
        log(doneTemplate.Replace("{}", back ? DongleRestarted : DongleReplug));
    }

    // the dongle on its own: idle (2dc8:301c), or a bootloader that says it is the dongle's
    private (Found Device, bool Boot) PickDongle()
    {
        var present = Find().Where(f => ControllerProfile.IsUsbMode(f.Mode)).ToList();
        if (present.Any(f => f.Mode == DeviceMode.DonglePaired))
            throw new OpException(DongleAlone);
        var dongles = present.Where(f => f.Mode == DeviceMode.Dongle || (f.Mode == DeviceMode.Boot && IsDongleBoot(f))).ToList();
        if (dongles.Count > 1)
            throw new OpException("More than one dongle is connected. Unplug all but one.");
        if (dongles.Count == 0)
            throw new OpException("No dongle found on its own. Plug the dongle into this PC and turn the controller off, then try again.");
        return (dongles[0], dongles[0].Mode == DeviceMode.Boot);
    }

    private static bool IsDongleBoot(Found found)
    {
        try
        {
            using var channel = Open(found.Info, found.Profile.Protocol.BootReportId);
            return found.Profile.Protocol.Identify(channel) == U2cDongle.BootIdentity;
        }
        catch (Exception e) when (e is IOException or PermissionDeniedException or ProtocolException)
        {
            return false;
        }
    }

    // prints each device with the mode the toolkit sees
    public IReadOnlyList<string> DescribeDevices()
    {
        var lines = new List<string>();
        foreach (var found in Find())
        {
            var info = found.Info;
            lines.Add($"{found.Mode,-15} {info.Vendor:x4}:{info.Product:x4} \"{info.Name}\"");
            if (found.Profile.Protocol.IsBoot(found.Mode))
            {
                using var channel = Open(info, found.Profile.Protocol.BootReportId);
                var who = found.Profile.Protocol.Identify(channel);
                lines.Add(who is not null
                    ? $"{new string(' ', 15)} identifies as 0x{who:x4}"
                    : $"{new string(' ', 15)} doesn't answer the identity query");
            }
        }
        return lines;
    }

    // runs the plan once over the cable, and only then enters update mode to write; the bootloader starts the firmware again
    private void PlanAndWrite(Found device, bool write, Func<IChannel, string, Plan> makePlan, string doneTemplate,
        Action<string> log, Action<string, int, int> progress, Action<Plan>? planned = null)
    {
        var profile = device.Profile;
        if (!profile.Protocol.IsBoot(device.Mode))
        {
            Plan first;
            using (var cable = Open(device.Info, profile.Protocol.AppReportId))
            {
                Probe.CheckDevice(profile, cable, device.Mode, null);
                first = makePlan(cable, device.Mode);
            }
            planned?.Invoke(first);

            if (!write || (!first.BankA && first.OtherSectors.Count == 0))
            {
                WritePlan(profile, false, null, first, log, progress);
                return;
            }
        }

        var entered = !profile.Protocol.IsBoot(device.Mode);
        var info = entered ? IntoUpdateMode(device) : device.Info;
        IChannel bootChannel;
        try
        {
            bootChannel = Open(info, profile.Protocol.BootReportId);
        }
        catch (Exception e) when (e is IOException or PermissionDeniedException)
        {
            throw new OpException(entered ? $"{e.Message}. {InUpdateMode}" : e.Message);
        }

        var erasing = false;
        var wrote = false;
        var restart = false;
        try
        {
            var plan = makePlan(bootChannel, profile.Protocol.BootMode);
            planned?.Invoke(plan);
            wrote = WritePlan(profile, write, bootChannel, plan, log, progress, () => erasing = true);
            restart = entered || wrote;
        }
        catch
        {
            restart = entered && !erasing;
            throw;
        }
        finally
        {
            try
            {
                if (restart)
                    profile.Protocol.Restart(bootChannel);
            }
            catch (Exception)
            {
                // not coming back is said below; it mustn't hide what happened
            }
            finally
            {
                bootChannel.Dispose();
            }
        }

        var cameBack = restart && Back();
        if (wrote)
            log(doneTemplate.Replace("{}", cameBack ? Restarted : Replug));
    }

    // writes the plan unless it is a check or changes nothing; returns whether it wrote
    private static bool WritePlan(ControllerProfile profile, bool write, IChannel? channel, Plan plan, Action<string> log,
        Action<string, int, int> progress, Action? markErasing = null)
    {
        if (!plan.BankA && plan.OtherSectors.Count == 0)
        {
            log(Unchanged);
            return false;
        }
        if (!write)
        {
            log($"{Checked} {plan.Summary}");
            return false;
        }

        log(plan.Summary);
        markErasing?.Invoke();
        Plan.Apply(profile, channel!, plan, progress);
        return true;
    }

    // by cable: restart the controller into update mode, once the update channel shows it isn't the dongle
    private DeviceInfo IntoUpdateMode(Found device)
    {
        using (var channel = Open(device.Info, device.Profile.Protocol.AppReportId))
        {
            Probe.CheckDevice(device.Profile, channel, device.Mode, null);
            device.Profile.Protocol.EnterUpdateMode(channel);
        }

        var boot = WaitForMode(device.Profile.Protocol.BootMode, BootWait);
        return boot?.Info ?? throw new OpException(NotEntered + device.Profile.BootHelp);
    }

    private Found? WaitForMode(string mode, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            var found = Find().FirstOrDefault(f => f.Mode == mode);
            if (found is not null)
                return found;
            Thread.Sleep(TimeSpan.FromSeconds(Step));
        }
        return null;
    }

    // whether the controller came back by cable after the bootloader restarted it
    private bool Back()
    {
        var end = DateTime.UtcNow.AddSeconds(BackWait);
        while (DateTime.UtcNow < end)
        {
            // with cable_switch it comes back as a Switch pad unless X is held
            if (Find().Any(f => ControllerProfile.IsCableMode(f.Mode) || f.Mode == DeviceMode.SwitchPad))
                return true;
            Thread.Sleep(TimeSpan.FromSeconds(Step));
        }
        return false;
    }

    private Found Pick(params string[] modes)
    {
        var present = Find().Where(f => ControllerProfile.IsUsbMode(f.Mode)).ToList();
        if (present.Count > 1)
            throw new OpException("More than one device is connected. Unplug all but one controller.");
        if (present.Count == 0 || !modes.Contains(present[0].Mode))
        {
            if (present.Count > 0 && ControllerProfile.IsDongleMode(present[0].Mode))
                throw new OpException("That is a wireless adapter, not the controller. Connect the controller by cable.");
            if (present.Count == 0 && Find().Any(f => f.Mode == DeviceMode.SwitchPad))
                throw new OpException(SwitchPadFound);
            var help = string.Join(" ", _registry.Profiles.Select(p => p.BootHelp).Distinct());
            var want = modes.Contains(DeviceMode.Cable) ? "by cable" : "in update mode. " + help;
            throw new OpException($"No controller found {want}");
        }
        return present[0];
    }

    // the backup named or the newest of this unit; recognised: the newest whose firmware the app recognises
    private Backup BackupFor(ControllerProfile profile, IChannel channel, string mode, bool recognised)
    {
        var bootloader = Probe.Read(profile, channel, mode, 0, profile.Layout.BootEnd);
        var mac = Probe.Read(profile, channel, mode, profile.Layout.MacSector, profile.Layout.Sector);
        var found = BackupFile.FindBackups(profile, Store, bootloader, mac);
        if (found.Count == 0)
            throw new OpException("There's no backup of this controller. Back it up first, connected by cable.");
        if (!recognised)
            return found[0];
        return BackupFile.Restorable(found)
               ?? throw new OpException("None of this controller's backups has firmware this app recognises, so nothing was written. " +
                                        $"You can restore the original firmware {profile.Primary.Version:0.00} instead.");
    }

    private byte[] StockFor(ControllerProfile profile, Backup backup) =>
        BackupFile.FindOriginal(profile, backup, Store)
        ?? throw new OpException($"None of your backups contains the original firmware {profile.Primary.Version:0.00}. " +
                                 $"Download it from {profile.Vendor}'s server instead.");

    private void NeedAccept(bool write, bool accepted)
    {
        if (!write)
            return;
        if (!AppState.Accepted(Store))
        {
            if (!accepted)
                throw new OpException("You haven't accepted the disclaimer yet. " + DisclaimerHelp);
            AppState.Accept(Store);
        }
    }

    private void WithLock(Action action)
    {
        var lockFile = AppState.LockDevice(Store);
        if (lockFile is null)
            throw new OpException("Another copy of the app, or the command line, is using the controller. Wait until it finishes, then try again.");
        try
        {
            action();
        }
        finally
        {
            AppState.UnlockDevice(lockFile);
        }
    }

    private static IChannel Open(DeviceInfo info, int reportId) => HidTransport.OpenChannel(info, reportId);
}

/// <summary>One connected device's firmware version, read from its bank header; null if it has no whole app (update mode
/// after an interrupted write, say).</summary>
public sealed record DeviceFirmware(string Mode, bool Dongle, double? Version);
