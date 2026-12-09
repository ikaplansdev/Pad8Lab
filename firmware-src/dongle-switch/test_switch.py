#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""Run the patched dongle firmware's own code in an emulator and check what the Switch would see.

    python3 test_switch.py DONGLE_BACKUP

DONGLE_BACKUP is a 128 KB backup of a dongle on 8BitDo's firmware 1.03, as the app saves it (dongle-*.bin). The test
patches it as the app does, then runs, with unicorn, the stock D-input sender (run 0x173c) -> switch_report -> the stock endpoint
send (run 0x1288), capturing the bytes the send writes into the endpoint FIFO; the link-up handler's call into
switch_link; and the stock descriptor getters in mode 1. Code is run as decoded: each executed range's halfwords are
mapped TC32 -> Thumb in the emulator's memory, while literal pools, descriptors and the hat table stay raw.
"""
import hashlib
import struct
import sys

import unicorn
from unicorn import arm_const as A

import build
import patch

T2T = build.TC32_TO_THUMB
STOCK_BANK_SHA256 = "15caaa7c705629c768dc7c22417abf047cb06b499376c5c8b8fe14c0f606028c"
PACKET, PAIRING, MODE = 0x8430F4, 0x842F14, 0x842D41
FIFO, BUSY = 0x80011C, 0x800124
RET = 0xFFF0
SRAM = 0x840000


class Dongle:
    def __init__(self, image: bytes, code_ranges):
        self.image = image
        self.mu = unicorn.Uc(unicorn.UC_ARCH_ARM, unicorn.UC_MODE_THUMB)
        mu = self.mu
        mu.mem_map(0, 0x20000)                       # RAM code at 0-0x6000 (image 0x6000-), flash from 0x6000
        mu.mem_write(0, image[0x6000:0xC000])
        mu.mem_write(0x6000, image[0x6000:0x20000])
        mu.mem_map(SRAM, 0x10000)
        mu.mem_map(0x800000, 0x1000)
        for start, end in code_ranges:               # run addresses of the code we execute
            src = start + 0x6000 if start < 0x6000 else start
            raw = image[src:src + end - start]
            thumb = b"".join(struct.pack("<H", T2T[h >> 12] << 12 | h & 0xFFF)
                             for (h,) in struct.iter_unpack("<H", raw))
            mu.mem_write(start, thumb)
        self.fifo = []
        self.stubs = {}
        mu.hook_add(unicorn.UC_HOOK_MEM_WRITE, self._write, begin=FIFO, end=FIFO)
        mu.hook_add(unicorn.UC_HOOK_CODE, self._code)

    def _write(self, mu, access, address, size, value, _):
        self.fifo.append(value & 0xFF)

    def _code(self, mu, address, size, _):
        if address in self.stubs:
            self.stubs[address](mu)
            mu.reg_write(A.UC_ARM_REG_PC, mu.reg_read(A.UC_ARM_REG_LR) | 1)

    def call(self, run, *args):
        mu = self.mu
        for reg, value in zip((A.UC_ARM_REG_R0, A.UC_ARM_REG_R1, A.UC_ARM_REG_R2, A.UC_ARM_REG_R3), args):
            mu.reg_write(reg, value)
        mu.reg_write(A.UC_ARM_REG_SP, SRAM + 0xF000)
        mu.reg_write(A.UC_ARM_REG_LR, RET | 1)
        mu.emu_start(run | 1, RET, count=20000)
        return mu.reg_read(A.UC_ARM_REG_R0)

    def poke(self, addr, data):
        self.mu.mem_write(addr, bytes(data))

    def peek(self, addr, n):
        return bytes(self.mu.mem_read(addr, n))


def memcpy(mu):
    dst, src, n = (mu.reg_read(r) for r in (A.UC_ARM_REG_R0, A.UC_ARM_REG_R1, A.UC_ARM_REG_R2))
    mu.mem_write(dst, bytes(mu.mem_read(src, n)))


def packet(buttons=0, lx=0x7FFF, ly=0x7FFF, rx=0x7FFF, ry=0x7FFF, lt=0, rt=0):
    return bytes([0x8D, 0, 0]) + struct.pack("<IHHHHBB", buttons, lx, ly, rx, ry, lt, rt) + bytes(3)


def report(d: Dongle, pkt, busy=0):
    d.poke(MODE, [1])
    d.poke(BUSY, [busy])
    d.poke(PACKET, pkt)
    d.fifo = []
    sent = d.call(0x173C)
    return sent, bytes(d.fifo)


def main(path):
    stock = open(path, "rb").read()
    assert len(stock) == 0x20000, "a 128 KB dongle image"
    assert hashlib.sha256(stock[0x6000:0x10000]).hexdigest() == STOCK_BANK_SHA256, "8BitDo's 1.03"
    blob, labels = build.build()
    link_run = build.RUN + labels["switch_link"]
    image = bytearray(stock)
    for addr, old, new in patch.edits(stock, blob, link_run):
        assert len(old) == len(new)
        image[addr:addr + len(new)] = new
    image = bytes(image)

    ranges = [(0x173C, 0x17B8), (0x1288, 0x12DC), (build.RUN, build.RUN + labels[".Lpacket"]), (0x920, 0x954),
              (0xDA3C, 0xDA60), (0xDA70, 0xDA9E), (0xDAB4, 0xDB04), (0xDB20, 0xDB44)]
    d = Dongle(image, ranges)
    calls = []
    d.stubs = {0xCBC4: memcpy, 0xC50C: lambda mu: None,
               0xDC9C: lambda mu: calls.append("reenum"), 0xDDF8: lambda mu: calls.append("init_idle"),
               0x6E5C: lambda mu: calls.append("6e5c"), 0xCE5C: lambda mu: calls.append("ce5c")}
    failures = []

    def check(name, got, want):
        if got != want:
            failures.append(f"{name}: got {got!r}, want {want!r}")

    # --- the report
    sent, rep = report(d, packet())
    check("neutral", (sent, rep.hex(" ")), (1, "00 00 08 80 80 80 80 00"))
    sw = {12: 0x0004, 13: 0x0002, 4: 0x0001, 5: 0x0008, 10: 0x0010, 11: 0x0020, 14: 0x0040, 15: 0x0080,
          3: 0x0100, 0: 0x0200, 1: 0x0400, 2: 0x0800, 17: 0x1000, 25: 0x2000, 26: 0x2000}
    for bit, mask in sw.items():
        sent, rep = report(d, packet(1 << bit))
        check(f"button bit {bit}", (sent, rep[0] | rep[1] << 8, rep[2:]), (1, mask, bytes.fromhex("0880808080 00")))
    for bit in (16, 18, 19, 20, 21, 22, 23, 24, 27, 28, 29, 30, 31):   # bits the Switch report has no use for
        sent, rep = report(d, packet(1 << bit))
        check(f"unused bit {bit}", rep[:3], bytes([0, 0, 8]))
    sent, rep = report(d, packet(0xFFFFFFFF & ~(0xF << 6)))
    check("every button", rep[0] | rep[1] << 8, 0x3FFF)
    up, down, left, right = 1 << 9, 1 << 8, 1 << 7, 1 << 6
    for name, bits, hat in (("up", up, 0), ("up-right", up | right, 1), ("right", right, 2), ("down-right", down | right, 3),
                            ("down", down, 4), ("down-left", down | left, 5), ("left", left, 6), ("up-left", up | left, 7),
                            ("up+down", up | down, 8), ("left+right", left | right, 8), ("all", up | down | left | right, 8)):
        sent, rep = report(d, packet(bits))
        check(f"hat {name}", (rep[0], rep[1], rep[2]), (0, 0, hat))
    for name, kw, idx, want in (("left X full right (0)", dict(lx=0), 3, 0xFF), ("left X full left", dict(lx=0xFFFF), 3, 0x00),
                                ("left Y up (0)", dict(ly=0), 4, 0x00), ("left Y down", dict(ly=0xFFFF), 4, 0xFF),
                                ("right X right", dict(rx=0), 5, 0xFF), ("right X left", dict(rx=0xFFFF), 5, 0x00),
                                ("right Y up", dict(ry=0), 6, 0x00), ("right Y down", dict(ry=0xFFFF), 6, 0xFF),
                                ("left X centre 0x8000", dict(lx=0x8000), 3, 0x80), ("left Y centre 0x8000", dict(ly=0x8000), 4, 0x80),
                                ("left X quarter", dict(lx=0x3FFF), 3, 0xC0), ("left Y quarter", dict(ly=0x3FFF), 4, 0x40)):
        sent, rep = report(d, packet(**kw))
        check(name, rep[idx], want)
    for lt, rt, want in ((0x3F, 0x3F, 0), (0x40, 0, 0x40), (0, 0x40, 0x80), (0xFF, 0xFF, 0xC0)):
        sent, rep = report(d, packet(lt=lt, rt=rt))
        check(f"triggers {lt:#x} {rt:#x}", rep[0], want)
    sent, rep = report(d, packet(1 << 12), busy=1)
    check("busy endpoint", (sent, rep), (0, b""))
    d.poke(MODE, [0])
    d.fifo = []
    check("not in mode 1", (d.call(0x173C), bytes(d.fifo)), (0, b""))

    # --- link-up: the patched call goes to switch_link
    target = None
    a, b = struct.unpack_from("<HH", image, patch.LINK_CALL)
    a, b = T2T[a >> 12] << 12 | a & 0xFFF, T2T[b >> 12] << 12 | b & 0xFFF
    off = (a & 0x7FF) << 12 | (b & 0x7FF) << 1
    target = 0x944 + off - (off & 1 << 22) * 2
    check("link-up call", target, link_run)
    for pairing, mode, want_calls, want_mode in ((1, 4, ["init_idle"], 4), (0, 4, ["reenum"], 1), (0, 0, ["reenum"], 1),
                                                 (0, 1, [], 1)):
        d.poke(PAIRING, [pairing])
        d.poke(MODE, [mode])
        calls.clear()
        d.call(link_run)
        check(f"link pairing={pairing} mode={mode}", (calls[:], d.peek(MODE, 1)[0]), (want_calls, want_mode))

    # --- the descriptors the stock getters hand out in mode 1
    d.poke(MODE, [1])
    length = SRAM + 0x100

    def get(run, *extra):
        d.poke(length, [0, 0])
        ptr = d.call(run, length, *extra)
        n = struct.unpack("<H", d.peek(length, 2))[0]
        return ptr, n, d.peek(ptr, n)

    ptr, n, dev = get(0xDB20)
    check("device descriptor", (n, dev[8:12].hex()), (18, "0d0f9200"))
    ptr, n, cfg = get(0xDA3C)
    check("configuration", (n, cfg[25], cfg[24]), (0x29, 86, 0x22))
    ptr, n, hid = get(0xDA70)
    check("HID descriptor block", (n, hid[16], hid[15]), (0x20, 86, 0x22))
    ptr, n, rmap = get(0xDAB4, 0)
    check("report map", (n, rmap), (86, patch.SWITCH_REPORT_MAP))
    d.poke(MODE, [0])
    ptr, n, dev = get(0xDB20)
    check("X-input device descriptor untouched", dev, stock[0xF1A0:0xF1B2])
    d.poke(MODE, [4])
    ptr, n, dev = get(0xDB20)
    check("idle device descriptor untouched", dev, stock[0xF2D4:0xF2E6])

    for f in failures:
        print("FAIL", f)
    print(f"{'FAILED' if failures else 'passed'}: switch.bin {len(blob)} bytes, {len(failures)} failure(s)")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
