#!/usr/bin/env python3
"""
ts3_pe_scan.py — Fast x86 PE / AOB signature & string cross-reference verifier for TS3W.exe.
Verifies AOB uniqueness across the entire .text section for 1.67/1.69-resilient Pattern Scanning.
"""

from __future__ import annotations

import argparse
import json
import re
import struct
from pathlib import Path
from typing import Dict, List, Optional, Tuple


class PEImage:
    def __init__(self, path: str | Path):
        self.path = Path(path)
        self.data = self.path.read_bytes()
        pe = struct.unpack_from("<I", self.data, 0x3C)[0]
        self.machine, self.nsect = struct.unpack_from("<HH", self.data, pe + 4)
        opt_sz, self.chars = struct.unpack_from("<HH", self.data, pe + 20)
        self.image_base = struct.unpack_from("<I", self.data, pe + 24 + 28)[0]
        self.entry_rva = struct.unpack_from("<I", self.data, pe + 24 + 16)[0]
        self.sections = []
        sect_off = pe + 24 + opt_sz
        for i in range(self.nsect):
            off = sect_off + i * 40
            name = self.data[off : off + 8].rstrip(b"\x00").decode("ascii", errors="replace")
            vsize, vaddr, rsize, raddr = struct.unpack_from("<IIII", self.data, off + 8)
            schars = struct.unpack_from("<I", self.data, off + 36)[0]
            self.sections.append((name, vaddr, vsize, raddr, rsize, schars))

    def va_to_fo(self, va: int) -> Optional[int]:
        rva = va - self.image_base
        for _, vaddr, vsize, raddr, rsize, _ in self.sections:
            if vaddr <= rva < vaddr + max(vsize, rsize):
                return raddr + (rva - vaddr)
        return None

    def fo_to_va(self, fo: int) -> Optional[int]:
        for _, vaddr, vsize, raddr, rsize, _ in self.sections:
            if raddr <= fo < raddr + rsize:
                return self.image_base + vaddr + (fo - raddr)
        return None

    def read_va(self, va: int, length: int) -> bytes:
        fo = self.va_to_fo(va)
        if fo is None:
            raise ValueError(f"VA 0x{va:08X} not mapped in file")
        return self.data[fo : fo + length]

    def scan_aob(self, pattern: str) -> List[int]:
        """Scan .text section for IDA-style AOB pattern (e.g. '55 8B EC ?? ?? E8'). Returns matching VAs."""
        tokens = pattern.strip().split()
        regex_parts = []
        for t in tokens:
            if t in ("?", "??"):
                regex_parts.append(b".")
            else:
                regex_parts.append(re.escape(bytes([int(t, 16)])))
        rx = re.compile(b"".join(regex_parts), re.DOTALL)
        results = []
        for name, vaddr, vsize, raddr, rsize, _ in self.sections:
            if name != ".text":
                continue
            chunk = self.data[raddr : raddr + rsize]
            for m in rx.finditer(chunk):
                results.append(self.image_base + vaddr + m.start())
        return results

    def parse_imports(self) -> Dict[str, List[Tuple[str, int]]]:
        """Parse PE Import Directory Table -> {dll_name: [(func_name, iat_va), ...]}."""
        pe = struct.unpack_from("<I", self.data, 0x3C)[0]
        imp_rva, imp_size = struct.unpack_from("<II", self.data, pe + 24 + 96 + 8)
        imp_fo = self.va_to_fo(self.image_base + imp_rva)
        if imp_fo is None:
            return {}
        imports: Dict[str, List[Tuple[str, int]]] = {}
        pos = imp_fo
        while True:
            orig_first, ts, fwd, name_rva, first_thunk = struct.unpack_from("<IIIII", self.data, pos)
            pos += 20
            if name_rva == 0:
                break
            nfo = self.va_to_fo(self.image_base + name_rva)
            end = self.data.index(b"\x00", nfo)
            dll_name = self.data[nfo:end].decode("ascii", errors="replace")
            thunk_rva = orig_first if orig_first else first_thunk
            tfo = self.va_to_fo(self.image_base + thunk_rva)
            funcs = []
            idx = 0
            while tfo is not None:
                val = struct.unpack_from("<I", self.data, tfo + idx * 4)[0]
                if val == 0:
                    break
                iat_va = self.image_base + first_thunk + idx * 4
                if val & 0x80000000:
                    funcs.append((f"Ordinal#{val & 0xFFFF}", iat_va))
                else:
                    hfo = self.va_to_fo(self.image_base + val)
                    if hfo is not None:
                        fend = self.data.index(b"\x00", hfo + 2)
                        fname = self.data[hfo + 2 : fend].decode("ascii", errors="replace")
                        funcs.append((fname, iat_va))
                idx += 1
            imports[dll_name] = funcs
        return imports


def main() -> None:
    p = argparse.ArgumentParser(description="TS3W.exe PE & AOB scanner")
    p.add_argument("exe", default=r"The Sims 3\Game\Bin\TS3W.exe", nargs="?")
    p.add_argument("--imports", action="store_true", help="Dump key Win32 imports & IAT VAs")
    p.add_argument("--scan", help="Scan IDA-style AOB pattern in .text")
    p.add_argument("--out", help="Write summary JSON")
    args = p.parse_args()

    img = PEImage(args.exe)
    if args.scan:
        hits = img.scan_aob(args.scan)
        print(f"Pattern '{args.scan}': {len(hits)} hit(s) -> {[hex(x) for x in hits[:10]]}")
    if args.imports:
        imps = img.parse_imports()
        key_names = {
            "SHGetFolderPathW", "SHGetFolderPathA", "SHGetKnownFolderPath",
            "VirtualAlloc", "VirtualFree", "VirtualQuery", "HeapAlloc", "HeapFree",
            "CreateFileW", "CreateFileA", "ReadFile", "WriteFile",
            "QueryPerformanceCounter", "QueryPerformanceFrequency", "Sleep",
            "Direct3DCreate9", "LoadLibraryW", "LoadLibraryA", "GetProcAddress",
        }
        found = {}
        for dll, flist in imps.items():
            for fn, iat in flist:
                if fn in key_names:
                    found[f"{dll}!{fn}"] = f"0x{iat:08X}"
        print(json.dumps({"dll_count": len(imps), "key_imports": found}, indent=2))
        if args.out:
            Path(args.out).write_text(json.dumps({"dll_count": len(imps), "key_imports": found}, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
