#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""The dongle_switch edits for the Ultimate 2C dongle's firmware 1.03, as (image address, 8BitDo's bytes, Switch's)."""
import struct
from pathlib import Path

HERE = Path(__file__).resolve().parent

# HORI-style gamepad report descriptor: 16 buttons, hat, X/Y/Z/Rz, a vendor byte in; 8 bytes out. No report ID.
SWITCH_REPORT_MAP = bytes.fromhex(
    "05 01 09 05 a1 01"                      # Generic Desktop, Game Pad, Application
    "15 00 25 01 35 00 45 01 75 01 95 10"    # 16 one-bit buttons
    "05 09 19 01 29 10 81 02"
    "05 01 25 07 46 3b 01 75 04 95 01 65 14 09 39 81 42"   # the hat, 0-7 with a null state
    "65 00 95 01 81 01"                      # 4 bits of padding
    "26 ff 00 46 ff 00 09 30 09 31 09 32 09 35 75 08 95 04 81 02"   # X, Y, Z, Rz: 0-255
    "06 00 ff 09 20 95 01 81 02"             # the vendor byte
    "0a 21 26 95 08 91 02"                   # 8 output bytes
    "c0")
assert len(SWITCH_REPORT_MAP) == 86

SLOT = (0x74E8, 0x76B8)       # 1.03's D-input report builder, RAM code
LINK_CALL = 0x6940            # the link-up handler's bl init_usb_xinput (RAM code, run 0x940)
STOCK_REPORT_MAP = (0xF334, 0x91)


def bl(at_run: int, to_run: int) -> bytes:
    """A TC32 BL from one run address to another."""
    off = (to_run - (at_run + 4)) >> 1
    hi = 0xF000 | (off >> 11) & 0x7FF
    lo = 0xF800 | off & 0x7FF
    tc32 = {0xF: 0x9}   # Thumb's top nibble F is TC32's 9, for both halves
    return struct.pack("<HH", tc32[hi >> 12] << 12 | hi & 0xFFF, tc32[lo >> 12] << 12 | lo & 0xFFF)


def edits(stock: bytes, blob: bytes, link_run: int):
    """(address, 8BitDo's bytes, Switch's) over the whole 128 KB image."""
    def at(a, n):
        return stock[a:a + n]
    slot = SLOT[1] - SLOT[0]
    return [
        (LINK_CALL, at(LINK_CALL, 4), bl(LINK_CALL - 0x6000, link_run)),       # link-up: switch_link, not init_usb_xinput
        (SLOT[0], at(SLOT[0], slot), blob.ljust(slot, b"\0")),                  # switch_report and switch_link
        (0xF2F0, at(0xF2F0, 4), bytes.fromhex("0d0f9200")),                     # D-input device descriptor: 0f0d:0092
        (0xF201, at(0xF201, 1), bytes([len(SWITCH_REPORT_MAP)])),               # its configuration's report map length
        (0xF3D8, at(0xF3D8, 1), bytes([len(SWITCH_REPORT_MAP)])),               # the HID descriptor's copy of it
        (STOCK_REPORT_MAP[0], at(*STOCK_REPORT_MAP), SWITCH_REPORT_MAP.ljust(STOCK_REPORT_MAP[1], b"\0")),
        (0xDAF2, at(0xDAF2, 2), bytes([len(SWITCH_REPORT_MAP), 0xA3])),         # movs r3, #len where the map is sent
    ]
