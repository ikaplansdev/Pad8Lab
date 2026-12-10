# Switch mode for the Ultimate 2C 2.4 GHz adapter

The source of `src/Pad8Lab.Core/Firmware/Blobs/switch.bin`, the code behind the app's **2.4 GHz adapter** tab.
With Switch mode installed, the adapter that comes with the Ultimate 2C Wireless (PC SKU) shows up as a **wired
Switch controller** once the controller links to it. It uses the HORI-style identity the Nintendo Switch and Switch 2
accept without pairing: `0f0d:0092`, an 8-byte report with no report ID.

**Status: experimental.** The patch is checked by emulation against the real 1.03 image (below). It has not yet
been confirmed on every console and adapter. Always back up the adapter first; Restore puts 8BitDo's firmware back.

## What changes

The adapter runs firmware **1.03** on a Telink TC32 core (Thumb-1 with each halfword's top nibble renumbered). Its
128 KB flash holds the bootloader (`0x0000-0x6000`), the app in bank A (`0x6000-0x10000`), an update record
(`0x12000`), a second bank (`0x13000`) and the calibration and unit data (`0x1E000`, `0x1F000`). Only bank A is
ever written.

Seven edits to bank A, each hash-checked against 8BitDo's bytes (`DongleCatalog.cs`, `patch.py`):

| Image address | Size | Change |
| --- | --- | --- |
| `0x6940` | 4 | the link-up handler calls `switch_link` instead of the XInput setup |
| `0x74E8` | 464 | `switch.bin` replaces 1.03's D-input report builder (RAM code, run `0x14E8`) |
| `0xF2F0` | 4 | the D-input device descriptor's VID/PID becomes `0f0d:0092` |
| `0xF201`, `0xF3D8` | 1 each | the report map length, in the configuration and HID descriptors |
| `0xF334` | 145 | the D-input report map becomes the HORI-style one (86 bytes, zero-padded) |
| `0xDAF2` | 2 | `movs r3, #86` where the map is sent |

- `switch_link` puts the adapter in its D-input USB mode (1) at every link-up, through the firmware's own
  re-enumeration, and stays idle while pairing, as the stock setup does.
- `switch_report` replaces the D-input builder that the stock D-input sender calls. It reads the controller's packet,
  maps it to the Switch report and sends it with the stock endpoint routine, returning that routine's result so a
  busy endpoint is retried.

### Button mapping

| 2C | Switch |
| --- | --- |
| Bottom / right / left / top face | B / A / Y / X (by position) |
| LB / RB | L / R |
| LT / RT | ZL / ZR (analog triggers count at 25 % travel) |
| Back / Start | − / + |
| Home | Home |
| L4 / R4 (back paddles) | Capture |
| LS / RS click | LS / RS |
| D-pad | hat |
| Sticks | 0–255, centre 128 (0 is left and up) |

Without a controller linked, the adapter stays in its idle mode (`2dc8:301c`), where the app can read and write it.

## Build

```bash
python3 -m pip install capstone keystone-engine unicorn
```

```bash
python3 build.py
```

`build.py` assembles `switch.s` as Thumb-1 with keystone, refuses any 32-bit encoding other than BL, converts the
code to TC32 and writes `switch.bin` (356 bytes) to `src/Pad8Lab.Core/Firmware/Blobs`. The build is deterministic.
`switch_link` must stay at offset `0x120`, which `DongleCatalog.SwitchLinkOffset` names.

## Test

```bash
python3 test_switch.py path/to/dongle-backup.bin
```

It needs a backup of an adapter on 1.03 (the app's `dongle-*.bin`). The test runs the patched image under unicorn,
mapping each TC32 range to Thumb as it executes. It covers three things:

- The stock D-input sender calls the patched builder, and the bytes reach the endpoint FIFO. Buttons, the hat, the
  triggers, the stick edges and the centre are checked. On a busy endpoint the builder sends nothing and returns 0,
  so the main loop sends again.
- `switch_link` sets mode 1 and re-enumerates, or goes idle while pairing.
- The stock descriptor getters return the new VID/PID and report map.

The C# side has the same check: with `PAD8LAB_DONGLE_IMAGE` set to that backup,
`dotnet test tests/Pad8Lab.Core.Tests` confirms that `DongleCatalog.Build` produces the image `patch.py` produces
(SHA-256 `03a17156…`).
