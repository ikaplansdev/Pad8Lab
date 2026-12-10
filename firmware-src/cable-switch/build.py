#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""Build cable.bin from cable.s: assemble as Thumb-1 with keystone, then map each halfword to TC32.

    python3 build.py [OUT_DIR]     (default: src/Pad8Lab.Core/Firmware/Blobs, where the app embeds it)

The same toolchain as ../dongle-switch/build.py (whose helpers it uses): only 16-bit Thumb-1 encodings and BL, and the
literal pool and the hat table stay as they are. The code runs from flash, at its image address.
"""
import importlib.util
import re
import sys
from pathlib import Path

import keystone   # pip install capstone keystone-engine (unicorn too, for test_cable.py)

HERE = Path(__file__).resolve().parent
IMAGE = 0xEDE8        # where the code goes in the controller's image (1.09's D-input report builder)
RUN = IMAGE           # flash code: it runs where it is
SLOT_END = 0xEFE4     # the end of that builder, literal pool included
NAMES = ("cable_report", "cable_mode", ".Lep4_ctrl", "hats")

_spec = importlib.util.spec_from_file_location("dongle_build", HERE.parent / "dongle-switch" / "build.py")
tc32 = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(tc32)


def source(hats_flash: int) -> str:
    text = (HERE / "cable.s").read_text()
    equs = dict(re.findall(r"^\s*\.equ\s+(\w+),\s*(0x[0-9a-fA-F]+)", text, re.M))
    text = re.sub(r"^\s*\.equ.*$", "", text, flags=re.M)
    text = re.sub(r"\bbl\s+(\w+)\b", lambda m: f"bl #{equs[m.group(1)]}" if m.group(1) in equs else m.group(0), text)
    return tc32.local_labels(text.replace("HATS_FLASH", hex(hats_flash)))


def assemble(text: str) -> tuple[bytes, dict]:
    """The code, and each label's offset: the labels' addresses are appended as words, then cut off."""
    import struct
    ks = keystone.Ks(keystone.KS_ARCH_ARM, keystone.KS_MODE_THUMB)
    tail = "\n\t.align\t2\n" + "".join(f"\t.word\t{n}\n" for n in NAMES)
    code, _ = ks.asm(text + tail, RUN)
    code = bytes(code)
    words = struct.unpack_from(f"<{len(NAMES)}I", code, len(code) - 4 * len(NAMES))
    labels = {n: w - RUN for n, w in zip(NAMES, words)}
    body, _ = ks.asm(text, RUN)
    return bytes(body), labels


def build() -> tuple[bytes, dict]:
    tc32.RUN = RUN   # check_narrow disassembles at the run address
    text = source(0)
    _, labels = assemble(text)
    text = source(IMAGE + labels["hats"])
    thumb, labels2 = assemble(text)
    assert labels2 == labels
    code = labels[".Lep4_ctrl"]   # the literal pool and the table after it are data
    tc32.check_narrow(thumb, code)
    end = code
    while thumb[end - 2:end] == b"\x00\xbf":   # keystone pads to the pool's alignment with Thumb-2's nop: zeros instead
        end -= 2
    blob = tc32.to_tc32(thumb[:end]) + bytes(code - end) + thumb[code:]
    assert IMAGE + len(blob) <= SLOT_END, f"{len(blob)} bytes don't fit the slot"
    return blob, labels


if __name__ == "__main__":
    out = Path(sys.argv[1]) if len(sys.argv) > 1 else HERE.parents[1] / "src" / "Pad8Lab.Core" / "Firmware" / "Blobs"
    out.mkdir(parents=True, exist_ok=True)
    blob, labels = build()
    (out / "cable.bin").write_bytes(blob)
    print(f"cable.bin: {len(blob)} bytes at image {IMAGE:#x}; " +
          ", ".join(f"{k} at {IMAGE + v:#x}" for k, v in labels.items()))
