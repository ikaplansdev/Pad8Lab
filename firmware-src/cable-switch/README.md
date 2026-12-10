# Switch mode over the cable for the Ultimate 2C Wireless

The source of `src/Pad8Lab.Core/Firmware/Blobs/cable.bin`, the code behind the app's **Switch wired controller**
choice. With it installed, the controller plugged in by USB-C shows up as a **wired Switch controller**, with no
adapter and no pairing. It uses the same HORI-style identity as the adapter's Switch mode
([`../dongle-switch`](../dongle-switch)): `0f0d:0092`, an 8-byte report with no report ID.

**Status: experimental.** The patch is checked by emulation against 8BitDo's real 1.09 image (below). It has not
yet been confirmed on a controller, a Switch or a Switch 2. Always back up the controller first; Restore puts
8BitDo's firmware back.

## Using it

| Plugged in by cable | The controller is |
| --- | --- |
| as usual | a wired Switch controller (`0f0d:0092`) |
| holding **X** (the left face button) | the stock Xbox 360 pad (`2dc8:310a`), for that session; Pad8Lab can read and write it |
| holding **LB + RB**, turned off | in update mode, as always; Restore works from there |

Bluetooth and the 2.4 GHz adapter are not touched: the choice the firmware makes here is only the one it makes
when it starts by cable. In the app it's one of two presentations, with **Xbox controller** (`bt_xbox` and
`bt_rumble`); finer stick movement goes with either.

## What changes

The controller runs firmware **1.09** on a Telink TC32 core (Thumb-1 with each halfword's top nibble renumbered).
Bank A is `0x6000-0x18400`, and its code runs from flash at its image address. By cable, 1.09 has two USB modes,
the byte at `0x842e38`: 0 is X-input, 1 is D-input. The Wireless model never picks D-input, so the D-input path
(its descriptors, its report builder and the sender that calls it) is unused, and this patch takes it over.

Eight edits to bank A, each hash-checked against 8BitDo's bytes (`U2cFirmwareCatalog.cs`, `StockHashes.cs`,
`patch.py`). None overlaps another tweak.

| Image address | Size | Change |
| --- | --- | --- |
| `0xF068` | 4 | the cable's mode chooser calls `cable_mode` where it would call `set_xinput` |
| `0xEDE8` | 508 | `cable.bin` replaces 1.09's D-input report builder (`0xEDE8-0xEFE4`) |
| `0x17AFC`, `0x17984` | 4 each | the D-input device descriptors' VID/PID become `0f0d:0092` (one per model) |
| `0x179E1`, `0x17C18` | 1 each | the report map length, in the configuration and HID descriptors |
| `0x17B74` | 145 | the D-input report map becomes the HORI-style one (86 bytes, zero-padded) |
| `0xE82E` | 2 | `movs r3, #86` where the map is sent |

- `cable_mode` (offset `0x13C`) reads the buttons held at power-on (`0x84344c`). With X held it calls the stock
  `set_xinput` (`0xEFE4`), as 1.09 does; otherwise the stock `set_dinput` (`0xEFFC`). Both re-enumerate through the
  firmware's own routine.
- `cable_report` (offset 0) is what the stock D-input sender (`0xF158`) calls, with the controller's 20-byte packet
  passed by value. It maps the packet to the Switch report and writes it into endpoint 4. On a busy endpoint it
  sends nothing and returns 0, as the stock builder does, so the main loop sends again.

### Button mapping

The same as the adapter's:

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

## Build

```bash
python3 -m pip install capstone keystone-engine unicorn
```

```bash
python3 build.py
```

`build.py` reuses `../dongle-switch/build.py`'s TC32 conversion. It assembles `cable.s` as Thumb-1 with keystone,
refuses any 32-bit encoding other than BL, converts the code to TC32 and writes `cable.bin` (372 bytes) to
`src/Pad8Lab.Core/Firmware/Blobs`. The build is deterministic. `cable_mode` must stay at offset `0x13C`, which
`U2cFirmwareCatalog.CableModeOffset` names.

`python3 patch.py FIRMWARE OUT` writes the patched bank A on its own, for comparison.

## Test

```bash
python3 test_cable.py path/to/u2c-1.09.dat
```

FIRMWARE is 8BitDo's 1.09: the `.dat` from its update server, bank A, or a controller backup (the app's
`*.bin`). The test patches it as the app does and runs the result under unicorn, mapping each TC32 range to Thumb
as it executes. It covers three things:

- The stock D-input sender calls `cable_report`, and the bytes reach endpoint 4's FIFO. The neutral report, each
  button, every button at once, the unused bits, the hat, the stick edges and centre and the trigger threshold
  are checked, as is a busy endpoint.
- The stock mode chooser, on both models: Switch by default, Xbox with X held, and the wired model's own choices
  (its held buttons and its saved mode) unchanged.
- The stock descriptor getters in mode 1 return the new VID/PID and report map, and the X-input descriptors are
  unchanged.

The C# side has the same check: with `PAD8LAB_CONTROLLER_FIRMWARE` set to the same file,
`dotnet test tests/Pad8Lab.Core.Tests` confirms that `U2cFirmwareCatalog.Build` produces the bank `patch.py`
produces (SHA-256 `d25c7e20…`), and that the app recognises it alone and beside the other tweaks.
