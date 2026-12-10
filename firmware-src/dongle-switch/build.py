#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""Build switch.bin from switch.s: assemble as Thumb-1 with keystone, then map each halfword to TC32.

    python3 build.py [OUT_DIR]     (default: src/Pad8Lab.Core/Firmware/Blobs, where the app embeds it)

TC32 is Thumb-1 with the top nibble of every halfword renumbered (TC32_TO_THUMB below), so Thumb-1 encodings map one
to one. The script refuses any 32-bit encoding but BL, which TC32 shares with Thumb-1 (the two halves of BL keep
their meaning, only their top nibbles change).
"""
import re
import struct
import sys
from pathlib import Path

import capstone   # pip install capstone keystone-engine (unicorn too, for test_switch.py)
import keystone

HERE = Path(__file__).resolve().parent
IMAGE = 0x74E8        # where the code goes in the dongle's image (1.03's D-input report builder)
RUN = IMAGE - 0x6000  # ... and where it runs, from RAM
SLOT_END = 0x76B8     # the end of that builder

TC32_TO_THUMB = {0x0: 0x4, 0x1: 0x5, 0x2: 0x8, 0x3: 0x9, 0x4: 0x7, 0x5: 0x6, 0x6: 0xB, 0x7: 0xA,
                 0x8: 0xE, 0x9: 0xF, 0xA: 0x2, 0xB: 0x3, 0xC: 0xD, 0xD: 0xC, 0xE: 0x1, 0xF: 0x0}
THUMB_TO_TC32 = {v: k for k, v in TC32_TO_THUMB.items()}


def source(hats_flash: int) -> str:
    text = (HERE / "switch.s").read_text()
    # keystone takes BL to an absolute address as "bl #addr"; give it the .equ values directly
    equs = dict(re.findall(r"^\s*\.equ\s+(\w+),\s*(0x[0-9a-fA-F]+)", text, re.M))
    text = re.sub(r"^\s*\.equ.*$", "", text, flags=re.M)
    text = re.sub(r"\bbl\s+(\w+)\b", lambda m: f"bl #{equs[m.group(1)]}" if m.group(1) in equs else m.group(0), text)
    return local_labels(text.replace("HATS_FLASH", hex(hats_flash)))


def local_labels(text: str) -> str:
    """GNU numeric local labels (1:, 1f, 1b), which keystone lacks, as unique names."""
    lines = text.splitlines()
    defs = {}   # line index -> (digit, unique name)
    count = 0
    for i, line in enumerate(lines):
        m = re.match(r"^(\d):", line)
        if m:
            count += 1
            defs[i] = (m.group(1), f"L{m.group(1)}_{count}")
    out = []
    for i, line in enumerate(lines):
        if i in defs:
            line = defs[i][1] + ":" + line[2:]

        def ref(m, i=i):
            digit, way = m.group(1), m.group(2)
            spots = sorted(defs) if way == "f" else sorted(defs, reverse=True)
            for j in spots:
                if defs[j][0] == digit and (j > i if way == "f" else j <= i):
                    return defs[j][1]
            raise SystemExit(f"no label {digit}{way} for line {i + 1}")
        code, _, comment = line.partition("@")
        out.append(re.sub(r"\b(\d)([fb])\b", ref, code) + ("@" + comment if comment else ""))
    return "\n".join(out)


def assemble(text: str) -> tuple[bytes, dict]:
    """The code, and each label's offset: the labels' addresses are appended as words, then cut off."""
    names = ("switch_report", "switch_link", ".Lpacket", "hats")
    ks = keystone.Ks(keystone.KS_ARCH_ARM, keystone.KS_MODE_THUMB)
    tail = "\n\t.align\t2\n" + "".join(f"\t.word\t{n}\n" for n in names)
    code, _ = ks.asm(text + tail, RUN)
    code = bytes(code)
    words = struct.unpack_from(f"<{len(names)}I", code, len(code) - 4 * len(names))
    labels = {n: w - RUN for n, w in zip(names, words)}
    body, _ = ks.asm(text, RUN)
    return bytes(body), labels


def to_tc32(thumb: bytes) -> bytes:
    out = bytearray()
    i = 0
    while i < len(thumb):
        hw = struct.unpack_from("<H", thumb, i)[0]
        out += struct.pack("<H", THUMB_TO_TC32[hw >> 12] << 12 | hw & 0xFFF)
        i += 2
    return bytes(out)


def check_narrow(thumb: bytes, code_len: int):
    """Every instruction in the code part is 16-bit Thumb-1, or a BL."""
    md = capstone.Cs(capstone.CS_ARCH_ARM, capstone.CS_MODE_THUMB)
    for ins in md.disasm(thumb[:code_len], RUN):
        if ins.size == 4 and ins.mnemonic != "bl":
            raise SystemExit(f"32-bit encoding at {ins.address:#x}: {ins.mnemonic} {ins.op_str}")


def build() -> tuple[bytes, dict]:
    # two passes: the hat table's flash address depends on where it lands
    text = source(0)
    _, labels = assemble(text)
    hats_flash = IMAGE + labels["hats"]
    text = source(hats_flash)
    thumb, labels2 = assemble(text)
    assert labels2 == labels
    code = labels[".Lpacket"]   # the literal pool and the table after it are data
    check_narrow(thumb, code)
    end = code
    while thumb[end - 2:end] == b"\x00\xbf":   # keystone pads to the pool's alignment with Thumb-2's nop: zeros instead
        end -= 2
    tc32 = to_tc32(thumb[:end]) + bytes(code - end) + thumb[code:]
    assert IMAGE + len(tc32) <= SLOT_END, f"{len(tc32)} bytes don't fit the slot"
    return tc32, labels


if __name__ == "__main__":
    out = Path(sys.argv[1]) if len(sys.argv) > 1 else HERE.parents[1] / "src" / "Pad8Lab.Core" / "Firmware" / "Blobs"
    out.mkdir(parents=True, exist_ok=True)
    blob, labels = build()
    (out / "switch.bin").write_bytes(blob)
    print(f"switch.bin: {len(blob)} bytes at image {IMAGE:#x}; " +
          ", ".join(f"{k} at image {IMAGE + v:#x} (run {RUN + v:#x})" for k, v in labels.items()))
