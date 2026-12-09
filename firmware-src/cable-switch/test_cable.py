#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""Run the patched controller firmware's own code in an emulator and check what the Switch would see.

    python3 test_cable.py FIRMWARE

FIRMWARE is 8BitDo's v1.09 for the Ultimate 2C (the .dat from its update server, bank A, or a controller backup).
The test patches it as the app does, then runs with unicorn: the stock D-input sender (0xf158) -> cable_report,
capturing the bytes written into endpoint 4's FIFO; the cable's stock mode chooser (0xf014) -> cable_mode or its
own button checks -> the stock mode setters; and the stock descriptor getters in mode 1. Code is run as decoded:
each executed range's halfwords are mapped TC32 -> Thumb in the emulator's memory, while literal pools,
descriptors and the hat table stay raw.
"""
import importlib.util
import struct
import sys
from pathlib import Path

import unicorn
from unicorn import arm_const as A

HERE = Path(__file__).resolve().parent


def _load(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


build = _load("cable_build", HERE / "build.py")
patch = _load("cable_patch", HERE / "patch.py")
T2T = build.tc32.TC32_TO_THUMB

MODE, D8, D9 = 0x842E38, 0x8434D8, 0x8434D9
BUTTONS, HELD, SAVED = 0x84342C, 0x84344C, 0x843910 + 5
LX, LY, RX, RY, LT, RT = 0x8433EC, 0x8433F6, 0x8433E4, 0x8433E6, 0x84340E, 0x8433E8
FIFO, BUSY = 0x80011C, 0x800124
RET = 0x1FFF0
SRAM = 0x840000


class Controller:
    def __init__(self, image: bytes, code_ranges):
        self.mu = unicorn.Uc(unicorn.UC_ARCH_ARM, unicorn.UC_MODE_THUMB)
        mu = self.mu
        mu.mem_map(0, 0x20000)
        mu.mem_write(0, image)
        mu.mem_map(SRAM, 0x10000)
        mu.mem_map(0x800000, 0x1000)
        for start, end in code_ranges:
            raw = image[start:end]
            thumb = b"".join(struct.pack("<H", T2T[h >> 12] << 12 | h & 0xFFF) for (h,) in struct.iter_unpack("<H", raw))
            mu.mem_write(start, thumb)
        self.fifo = []
        self.stubs = {}
        mu.hook_add(unicorn.UC_HOOK_MEM_WRITE, self._write, begin=FIFO, end=FIFO)
        mu.hook_add(unicorn.UC_HOOK_CODE, self._code)

    def _write(self, mu, access, address, size, value, _):
        self.fifo.append(value & 0xFF)

    def _code(self, mu, address, size, _):
        if address in self.stubs:
            result = self.stubs[address](mu)
            if result is not None:
                mu.reg_write(A.UC_ARM_REG_R0, result)
            mu.reg_write(A.UC_ARM_REG_PC, mu.reg_read(A.UC_ARM_REG_LR) | 1)

    def call(self, run, *args):
        mu = self.mu
        for reg, value in zip((A.UC_ARM_REG_R0, A.UC_ARM_REG_R1, A.UC_ARM_REG_R2, A.UC_ARM_REG_R3), args):
            mu.reg_write(reg, value)
        sp = SRAM + 0xF000
        mu.reg_write(A.UC_ARM_REG_SP, sp)
        mu.reg_write(A.UC_ARM_REG_LR, RET | 1)
        mu.emu_start(run | 1, RET, count=20000)
        assert mu.reg_read(A.UC_ARM_REG_SP) == sp, "the stack is balanced"
        return mu.reg_read(A.UC_ARM_REG_R0)

    def poke(self, addr, data):
        self.mu.mem_write(addr, bytes(data))

    def peek(self, addr, n):
        return bytes(self.mu.mem_read(addr, n))


def memset(mu):
    dst, value, n = (mu.reg_read(r) for r in (A.UC_ARM_REG_R0, A.UC_ARM_REG_R1, A.UC_ARM_REG_R2))
    mu.mem_write(dst, bytes([value & 0xFF]) * n)


def report(c: Controller, buttons=0, lx=0x7FFF, ly=0x7FFF, rx=0x7FFF, ry=0x7FFF, lt=0, rt=0, busy=0, mode=1):
    c.poke(MODE, [mode])
    c.poke(BUSY, [busy])
    c.poke(BUTTONS, struct.pack("<I", buttons))
    for addr, value in ((LX, lx), (LY, ly), (RX, rx), (RY, ry), (LT, lt), (RT, rt)):
        c.poke(addr, struct.pack("<H", value))
    c.fifo = []
    sent = c.call(0xF158)
    return sent, bytes(c.fifo)


def main(path):
    stock = patch.bank_a(Path(path).read_bytes())
    blob, labels = build.build()
    mode_run = build.IMAGE + labels["cable_mode"]
    image = bytes(patch.BASE) + patch.patched(stock, blob, mode_run)
    stock_image = bytes(patch.BASE) + stock

    ranges = [(0xF158, 0xF1D4), (build.IMAGE, build.IMAGE + labels[".Lep4_ctrl"]), (0xF014, 0xF09C),
              (0xEFE4, 0xEFF8), (0xEFFC, 0xF010), (0xE7C4, 0xE7DC), (0xE7E8, 0xE800), (0xE80C, 0xE848),
              (0xE860, 0xE886)]
    c = Controller(image, ranges)
    calls = []
    wired_model = [0]
    c.stubs = {0xAAA8: lambda mu: None, 0x1007C: lambda mu: None, 0x10144: lambda mu: None, 0xD84: lambda mu: 0,
               0xDC4: lambda mu: None, 0xD7C8: lambda mu: wired_model[0],
               0xE9E8: lambda mu: calls.append("reenum"), 0xD538: lambda mu: calls.append("save"),
               0x103F8: memset}   # the stock builder's, so the test can tell it apart
    failures = []

    def check(name, got, want):
        if got != want:
            failures.append(f"{name}: got {got!r}, want {want!r}")

    # --- the report
    sent, rep = report(c)
    check("neutral", (sent, rep.hex(" ")), (1, "00 00 08 80 80 80 80 00"))
    sw = {12: 0x0004, 13: 0x0002, 4: 0x0001, 5: 0x0008, 10: 0x0010, 11: 0x0020, 14: 0x0040, 15: 0x0080,
          3: 0x0100, 0: 0x0200, 1: 0x0400, 2: 0x0800, 17: 0x1000, 25: 0x2000, 26: 0x2000}
    for bit, mask in sw.items():
        sent, rep = report(c, 1 << bit)
        check(f"button bit {bit}", (sent, rep[0] | rep[1] << 8, rep[2:]), (1, mask, bytes.fromhex("0880808080 00")))
    for bit in (16, 18, 19, 20, 21, 22, 23, 24, 27, 28, 29, 30, 31):
        sent, rep = report(c, 1 << bit)
        check(f"unused bit {bit}", rep[:3], bytes([0, 0, 8]))
    sent, rep = report(c, 0xFFFFFFFF & ~(0xF << 6))
    check("every button", rep[0] | rep[1] << 8, 0x3FFF)
    up, down, left, right = 1 << 9, 1 << 8, 1 << 7, 1 << 6
    for name, bits, hat in (("up", up, 0), ("up-right", up | right, 1), ("right", right, 2), ("down-right", down | right, 3),
                            ("down", down, 4), ("down-left", down | left, 5), ("left", left, 6), ("up-left", up | left, 7),
                            ("up+down", up | down, 8), ("left+right", left | right, 8), ("all", up | down | left | right, 8)):
        sent, rep = report(c, bits)
        check(f"hat {name}", (rep[0], rep[1], rep[2]), (0, 0, hat))
    for name, kw, idx, want in (("left X full right (0)", dict(lx=0), 3, 0xFF), ("left X full left", dict(lx=0xFFFF), 3, 0x00),
                                ("left Y up (0)", dict(ly=0), 4, 0x00), ("left Y down", dict(ly=0xFFFF), 4, 0xFF),
                                ("right X right", dict(rx=0), 5, 0xFF), ("right X left", dict(rx=0xFFFF), 5, 0x00),
                                ("right Y up", dict(ry=0), 6, 0x00), ("right Y down", dict(ry=0xFFFF), 6, 0xFF),
                                ("left X centre 0x8000", dict(lx=0x8000), 3, 0x80), ("left Y centre 0x8000", dict(ly=0x8000), 4, 0x80),
                                ("left X quarter", dict(lx=0x3FFF), 3, 0xC0), ("left Y quarter", dict(ly=0x3FFF), 4, 0x40)):
        sent, rep = report(c, **kw)
        check(name, rep[idx], want)
    for lt, rt, want in ((0x3F, 0x3F, 0), (0x40, 0, 0x40), (0, 0x40, 0x80), (0xFF, 0xFF, 0xC0)):
        sent, rep = report(c, lt=lt, rt=rt)
        check(f"triggers {lt:#x} {rt:#x}", rep[0], want)
    sent, rep = report(c, 1 << 12, busy=1)
    check("busy endpoint", (sent, rep), (0, b""))
    check("endpoint sent", c.peek(BUSY, 1)[0], 1)
    sent, rep = report(c, 1 << 12, mode=0)
    check("not in mode 1", (sent, rep), (0, b""))

    # --- the mode chooser at power-on with the cable in
    for wired, held, saved, want in ((0, 0, 0, (["reenum"], 1)), (0, 1 << 4, 0, (["reenum"], 0)),
                                     (0, 1 << 12, 0, (["reenum"], 1)), (0, (1 << 4) | (1 << 12), 0, (["reenum"], 0)),
                                     (1, 0, 0, (["reenum"], 1)), (1, 0, 1, (["reenum"], 1)),
                                     (1, 1 << 4, 1, (["reenum", "save"], 0)), (1, 1 << 12, 0, (["reenum", "save"], 1))):
        wired_model[0] = wired
        c.poke(HELD, struct.pack("<I", held))
        c.poke(SAVED, [saved])
        c.poke(MODE, [0x0F])   # the boot value
        calls.clear()
        c.call(0xF014)
        check(f"chooser wired={wired} held={held:#x} saved={saved}", (calls[:], c.peek(MODE, 1)[0]), want)
    wired_model[0] = 0

    # --- the descriptors the stock getters hand out in mode 1
    c.poke(MODE, [1])
    length = SRAM + 0x100

    def get(run, *extra):
        c.poke(length, [0, 0])
        ptr = c.call(run, length, *extra)
        n = struct.unpack("<H", c.peek(length, 2))[0]
        return ptr, n, c.peek(ptr, n)

    for wired in (0, 1):
        wired_model[0] = wired
        ptr, n, dev = get(0xE860)
        check(f"device descriptor (wired model {wired})", (n, dev[8:12].hex()), (18, "0d0f9200"))
    wired_model[0] = 0
    ptr, n, cfg = get(0xE7C4)
    check("configuration", (n, cfg[25], cfg[24]), (0x29, 86, 0x22))
    ptr, n, hid = get(0xE7E8)
    check("interface block", (n, hid[16], hid[15]), (0x20, 86, 0x22))
    c.poke(D8, [0])
    c.poke(D9, [0])
    ptr, n, rmap = get(0xE80C, 0)
    check("report map", (n, rmap), (86, patch.SWITCH_REPORT_MAP))
    check("report map read marks the interface ready", (c.peek(D8, 1)[0], c.peek(D9, 1)[0]), (2, 2))
    c.poke(MODE, [0])
    ptr, n, dev = get(0xE860)
    check("X-input device descriptor untouched", dev, stock_image[0x17990:0x179A2])
    ptr, n, cfg = get(0xE7C4)
    check("X-input configuration untouched", cfg, stock_image[0x17A50:0x17A50 + 0x6A])

    for f in failures:
        print("FAIL", f)
    print(f"{'FAILED' if failures else 'passed'}: cable.bin {len(blob)} bytes, {len(failures)} failure(s)")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
