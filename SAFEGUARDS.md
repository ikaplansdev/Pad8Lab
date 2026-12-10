# Safeguards

These are the checks the app makes before and while it writes to the controller. They are enforced in the code, not just recommended. For the warranty and the risks, see the [disclaimer](DISCLAIMER.md).

## The controller

- **Protected memory.** The app writes nothing below `0x6000`, where the bootloader lives, or at or above `0x73000`, where the configuration, the MAC address, the calibration and the Bluetooth pairings live. The bootloader is what runs update mode, so you can always restore.
- **A backup of the same controller.** A write needs a backup of that very unit: its bootloader must match, and so must its MAC address, allowing for the small change each new pairing makes.
- **The right firmware.** The controller must be running the original firmware 1.09, with or without the tweaks. A different known version is refused; an unknown version is refused too.
- **A pending update.** If the controller has a firmware update pending, the app refuses to install or restore over it, because it could replace what was written at the next start.
- **Never the dongle.** The controller's steps never write to the dongle; only the adapter tab does, with the checks below. The app tells them apart by the bootloader's identity, the USB version and how the flash reads back.
- **Xbox or Switch, not both.** The app installs at most one of the two presentations. The Switch one (by cable) keeps a way back: holding X while plugging in gives the stock Xbox mode, where the app can reach the controller, and update mode is unchanged.
- **Checked edits.** Each tweak is a set of byte edits to the original firmware 1.09, and every edit checks the SHA-256 of the original bytes it replaces before writing.
- **Restoring your backup.** The app picks the newest backup of the same controller that still holds the original firmware 1.09, so restoring really undoes the tweaks. If no backup has it, it uses the newest recognised one.
- **Check first, write second.** *Check (no write)* reads the controller by cable and leaves it running. To write, the app first confirms the device is not the dongle, then puts the controller in update mode and checks everything again there, through the bootloader, before it erases anything.
- **Verified writes.** After writing, the app reads the firmware back and compares it with what it wrote. It only restarts the controller when the comparison matches.
- **An interrupted write.** If a write stops after erasing, the controller stays in update mode, the app says so, and *Restore backup* still works there. Unplugging the cable does not leave update mode; holding Home for about 12 seconds with the cable out does.
- **One unit at a time.** A lock file stops two copies of the app, or the app and the console tool, from interleaving requests to the same controller.

## The 2.4 GHz adapter (Switch mode)

- **Only its app.** The app writes only the adapter's bank A (`0x6000-0x10000`). The bootloader, the second bank, the update record, the calibration and the unit data are never written, so update mode and Restore always remain.
- **On its own.** The adapter must be connected without the controller linked to it. If two adapters are connected, the app refuses.
- **A backup of the same adapter.** A write needs a backup of that very unit: its bootloader and calibration must match. The bootloader checks this again in update mode, after confirming its identity is the adapter's (`0x301c`), before anything is erased.
- **The right firmware.** Switch mode is built from 8BitDo's 1.03, found in one of your backups and checked against its SHA-256. Each of the seven edits checks the SHA-256 of the bytes it replaces, and the result must be recognised as 1.03 with Switch mode before it's written.
- **Only over 1.03.** The adapter itself must have 1.03, with or without Switch mode. Over any other version (the app reads it from the firmware's header and shows it), the install is refused, even when another adapter's 1.03 backup is at hand.
- **Restoring an unrecognised version.** *Restore* prefers the adapter's own original 1.03, then any recognised backup. If its only backups hold a version the app doesn't recognise, it asks first, and it never puts back a backup without a whole firmware (one whose header is missing).
- **A staged update.** If the adapter has an update staged that its next start would install, the app refuses to write.
- **Header last.** The app erases bank A, writes everything but its first 46 bytes, reads it back, then writes the header and reads the whole bank back. Until the header is written, the bootloader finds no app and stays in update mode. An interrupted write is never restarted, so *Restore* in the same tab can put back your backup.

## What this app does not do

- It does not download firmware from 8BitDo's servers. *Restore backup* puts back the backup you made, so keep that file safe.
- It does not write to the 2.4 GHz dongle, except from the adapter tab.
- It does not touch the Home ring, the settings records or the safety features of the original toolkit.
