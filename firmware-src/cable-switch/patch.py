#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""The cable_switch edits for the Ultimate 2C Wireless's firmware 1.09, as (image address, 8BitDo's bytes, Switch's).

    python3 patch.py FIRMWARE OUT     (FIRMWARE: 8BitDo's v1.09 .dat, its bank A, or a controller backup)

Writes OUT, bank A (0x6000-0x18400) with Switch mode over the cable, and prints its SHA-256.
"""
import hashlib
import importlib.util
import struct
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
_spec = importlib.util.spec_from_file_location("dongle_patch", HERE.parent / "dongle-switch" / "patch.py")
_dongle = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_dongle)

SWITCH_REPORT_MAP = _dongle.SWITCH_REPORT_MAP      # the same HORI-style map as the adapter's
BASE, BANK_SIZE = 0x6000, 0x12400
STOCK_BANK_SHA256 = "dfd443c77f831008aa453ee2c1c9cb6871c36f8947c548e61d4387fba0a9da70"
STOCK_DAT_SHA256 = "87349e603bb92d6ae9ff6defb6f32b10de2f2d3252fe4e442fa7993f982f2a5a"

SLOT = (0xEDE8, 0xEFE4)       # 1.09's D-input report builder, flash code
MODE_CALL = 0xF068            # the cable's mode chooser: bl set_xinput, its default
STOCK_REPORT_MAP = (0x17B74, 0x91)


def bl(at: int, to: int) -> bytes:
    """A TC32 BL between two flash addresses."""
    off = (to - (at + 4)) >> 1
    hi = 0xF000 | (off >> 11) & 0x7FF
    lo = 0xF800 | off & 0x7FF
    tc32 = {0xF: 0x9}   # Thumb's top nibble F is TC32's 9, for both halves
    return struct.pack("<HH", tc32[hi >> 12] << 12 | hi & 0xFFF, tc32[lo >> 12] << 12 | lo & 0xFFF)


def bank_a(data: bytes) -> bytes:
    """Bank A of 8BitDo's 1.09, from the .dat, the bank itself or a full 512 KB backup."""
    if hashlib.sha256(data).hexdigest() == STOCK_DAT_SHA256:
        data = data[0x1C:]
    elif len(data) == 0x80000:
        data = data[BASE:BASE + BANK_SIZE]
    if len(data) != BANK_SIZE or hashlib.sha256(data).hexdigest() != STOCK_BANK_SHA256:
        raise SystemExit("not 8BitDo's firmware 1.09")
    return data


def edits(image: bytes, blob: bytes, mode_run: int):
    """(address, 8BitDo's bytes, Switch's) over an image that holds bank A at its own addresses."""
    def at(a, n):
        return image[a:a + n]
    slot = SLOT[1] - SLOT[0]
    n = len(SWITCH_REPORT_MAP)
    return [
        (MODE_CALL, at(MODE_CALL, 4), bl(MODE_CALL, mode_run)),                 # the chooser's default: cable_mode
        (SLOT[0], at(SLOT[0], slot), blob.ljust(slot, b"\0")),                  # cable_report and cable_mode
        (0x17AFC, at(0x17AFC, 4), bytes.fromhex("0d0f9200")),                   # D-input device descriptor: 0f0d:0092
        (0x17984, at(0x17984, 4), bytes.fromhex("0d0f9200")),                   # ... and the 2C Wired's
        (0x179E1, at(0x179E1, 1), bytes([n])),                                  # its configuration's report map length
        (0x17C18, at(0x17C18, 1), bytes([n])),                                  # the interface block's copy of it
        (STOCK_REPORT_MAP[0], at(*STOCK_REPORT_MAP), SWITCH_REPORT_MAP.ljust(STOCK_REPORT_MAP[1], b"\0")),
        (0xE82E, at(0xE82E, 2), bytes([n, 0xA3])),                              # movs r3, #len where the map is sent
    ]


def patched(bank: bytes, blob: bytes, mode_run: int) -> bytes:
    image = bytearray(BASE) + bytearray(bank)
    for addr, old, new in edits(bytes(image), blob, mode_run):
        assert len(old) == len(new)
        image[addr:addr + len(new)] = new
    return bytes(image[BASE:])


if __name__ == "__main__":
    _bspec = importlib.util.spec_from_file_location("cable_build", HERE / "build.py")
    build = importlib.util.module_from_spec(_bspec)
    _bspec.loader.exec_module(build)
    blob, labels = build.build()
    out = patched(bank_a(Path(sys.argv[1]).read_bytes()), blob, build.IMAGE + labels["cable_mode"])
    Path(sys.argv[2]).write_bytes(out)
    print(hashlib.sha256(out).hexdigest())
