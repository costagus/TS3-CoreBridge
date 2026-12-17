#!/usr/bin/env python3
"""
verify_native_pe.py — Verifies Win32 x86 PE structure, version.dll exports,
absence of hardcoded TS3W.exe VA literals in binaries/sources, absence of d3d9.dll imports,
and SPEC.md AOB signature uniqueness against the selected game executable.
"""

from __future__ import annotations

from dataclasses import dataclass
from pathlib import Path
import re
import struct
import sys


FORBIDDEN_VAS = {
    "0x00E84860": 0x00E84860,
    "0x00E82550": 0x00E82550,
    "0x00F957BC": 0x00F957BC,
    "0x00E786D0": 0x00E786D0,
    "0x00E69670": 0x00E69670,
}

EXPECTED_VERSION_EXPORTS = {
    "GetFileVersionInfoA",
    "GetFileVersionInfoW",
    "GetFileVersionInfoSizeA",
    "GetFileVersionInfoSizeW",
    "VerQueryValueA",
    "VerQueryValueW",
}


@dataclass
class PESection:
    name: str
    virtual_size: int
    virtual_address: int
    raw_size: int
    raw_ptr: int


class PEFile:
    def __init__(self, path: Path):
        self.path = path
        self.data = path.read_bytes()
        if len(self.data) < 0x100 or self.data[:2] != b"MZ":
            raise ValueError(f"{path}: Invalid DOS MZ header")

        pe_off = struct.unpack_from("<I", self.data, 0x3C)[0]
        if self.data[pe_off : pe_off + 4] != b"PE\x00\x00":
            raise ValueError(f"{path}: Invalid PE signature")

        coff_off = pe_off + 4
        (
            self.machine,
            num_sections,
            _ts,
            _sym_ptr,
            _num_syms,
            opt_size,
            self.characteristics,
        ) = struct.unpack_from("<HHIIIHH", self.data, coff_off)

        opt_off = coff_off + 20
        self.opt_magic = struct.unpack_from("<H", self.data, opt_off)[0]
        if self.opt_magic != 0x010B:
            raise ValueError(f"{path}: Expected PE32 optional magic 0x010B, got 0x{self.opt_magic:04X}")

        self.image_base = struct.unpack_from("<I", self.data, opt_off + 28)[0]
        num_rva_and_sizes = struct.unpack_from("<I", self.data, opt_off + 92)[0]
        dd_off = opt_off + 96
        self.data_dirs = []
        for i in range(min(num_rva_and_sizes, 16)):
            rva, size = struct.unpack_from("<II", self.data, dd_off + i * 8)
            self.data_dirs.append((rva, size))

        sec_off = opt_off + opt_size
        self.sections: list[PESection] = []
        for i in range(num_sections):
            s_off = sec_off + i * 40
            raw_name = self.data[s_off : s_off + 8].split(b"\x00", 1)[0].decode("ascii", errors="ignore")
            vsize, va, rsize, rptr = struct.unpack_from("<IIII", self.data, s_off + 8)
            self.sections.append(PESection(raw_name, vsize, va, rsize, rptr))

    def rva_to_offset(self, rva: int) -> int:
        for s in self.sections:
            span = max(s.virtual_size, s.raw_size)
            if s.virtual_address <= rva < s.virtual_address + span:
                return s.raw_ptr + (rva - s.virtual_address)
        raise ValueError(f"{self.path}: Cannot map RVA 0x{rva:08X} to file offset")

    def read_cstr_at_rva(self, rva: int) -> str:
        off = self.rva_to_offset(rva)
        end = self.data.find(b"\x00", off)
        if end == -1:
            end = len(self.data)
        return self.data[off:end].decode("ascii", errors="replace")

    def get_exports(self) -> list[str]:
        if len(self.data_dirs) < 1 or self.data_dirs[0][0] == 0:
            return []
        exp_rva, _ = self.data_dirs[0]
        exp_off = self.rva_to_offset(exp_rva)
        num_names = struct.unpack_from("<I", self.data, exp_off + 24)[0]
        addr_of_names_rva = struct.unpack_from("<I", self.data, exp_off + 32)[0]
        names_off = self.rva_to_offset(addr_of_names_rva)
        names = []
        for i in range(num_names):
            name_rva = struct.unpack_from("<I", self.data, names_off + i * 4)[0]
            names.append(self.read_cstr_at_rva(name_rva))
        return names

    def get_imported_dlls(self) -> list[str]:
        if len(self.data_dirs) < 2 or self.data_dirs[1][0] == 0:
            return []
        imp_rva, _ = self.data_dirs[1]
        imp_off = self.rva_to_offset(imp_rva)
        dlls = []
        pos = imp_off
        while pos + 20 <= len(self.data):
            ilt, ts, fwd, name_rva, iat = struct.unpack_from("<IIIII", self.data, pos)
            if ilt == 0 and name_rva == 0 and iat == 0:
                break
            dlls.append(self.read_cstr_at_rva(name_rva))
            pos += 20
        return dlls


def strip_cpp_comments(src: str) -> str:
    src = re.sub(r"/\*.*?\*/", "", src, flags=re.DOTALL)
    src = re.sub(r"//[^\r\n]*", "", src)
    return src


def scan_aob(blob: bytes, pattern: str) -> list[int]:
    tokens = pattern.split()
    pat_bytes = []
    mask = []
    for tok in tokens:
        if tok in ("?", "??"):
            pat_bytes.append(0)
            mask.append(False)
        else:
            pat_bytes.append(int(tok, 16))
            mask.append(True)
    n = len(pat_bytes)
    hits = []
    first = pat_bytes[0]
    first_masked = mask[0]
    limit = len(blob) - n + 1
    i = 0
    while i < limit:
        if first_masked:
            idx = blob.find(first, i, limit)
            if idx == -1:
                break
            i = idx
        match = True
        for j in range(n):
            if mask[j] and blob[i + j] != pat_bytes[j]:
                match = False
                break
        if match:
            hits.append(i)
        i += 1
    return hits


def main() -> int:
    workspace = Path(__file__).resolve().parent.parent
    native_dir = workspace / "build" / "native-x86"
    asi_path = native_dir / "CoreBridge.Native.asi"
    proxy_path = native_dir / "version.dll"

    for p in (asi_path, proxy_path):
        if not p.is_file():
            raise FileNotFoundError(f"Missing built x86 binary: {p}")
        pe = PEFile(p)
        if pe.machine != 0x014C:
            raise AssertionError(f"{p.name}: Expected Machine 0x014C (x86), got 0x{pe.machine:04X}")
        if (pe.characteristics & 0x2000) == 0:
            raise AssertionError(f"{p.name}: Expected IMAGE_FILE_DLL (0x2000) characteristic")

        imports = [d.lower() for d in pe.get_imported_dlls()]
        if "d3d9.dll" in imports:
            raise AssertionError(f"{p.name}: Forbidden d3d9.dll import detected!")

        # Check compiled binary for little-endian hardcoded VA literals
        for va_name, va_val in FORBIDDEN_VAS.items():
            le_bytes = struct.pack("<I", va_val)
            if le_bytes in pe.data:
                raise AssertionError(f"{p.name}: Hardcoded VA literal {va_name} bytes found in compiled binary!")

        print(f"[PASS] {p.name}: Valid Win32 x86 DLL (Machine=0x014C, PE32, no d3d9.dll import, no hardcoded VA bytes)")

    proxy_pe = PEFile(proxy_path)
    exports = set(proxy_pe.get_exports())
    missing_exports = EXPECTED_VERSION_EXPORTS - exports
    if missing_exports:
        raise AssertionError(f"version.dll missing expected forwarder exports: {sorted(missing_exports)}")
    print(f"[PASS] version.dll exports verified ({len(exports)} total exports including all required version.dll forwarders)")

    # Check CoreBridge.Native C++ sources for hardcoded VA literals (excluding comments)
    src_native = workspace / "src" / "CoreBridge.Native"
    if not src_native.is_dir():
        raise FileNotFoundError(f"Missing source directory: {src_native}")

    bad_hex_re = re.compile(r"0x0*(?:E84860|E82550|F957BC|E786D0|E69670)\b", re.IGNORECASE)
    for ext in ("*.c", "*.cc", "*.cpp", "*.cxx", "*.h", "*.hpp"):
        for src_file in src_native.rglob(ext):
            stripped = strip_cpp_comments(src_file.read_text(encoding="utf-8", errors="ignore"))
            m = bad_hex_re.search(stripped)
            if m:
                raise AssertionError(f"{src_file}: Hardcoded forbidden VA literal '{m.group(0)}' found in non-comment code")
    print("[PASS] src/CoreBridge.Native sources contain zero hardcoded TS3W.exe VA literals")

    game_dir = workspace / "The Sims 3" / "Game" / "Bin"
    game_path = Path(sys.argv[1]) if len(sys.argv) > 1 else game_dir / "TS3W.exe"
    if len(sys.argv) == 1 and not game_path.is_file():
        game_path = game_dir / "TS3.exe"
    if len(sys.argv) > 1 or game_path.is_file():
        game = PEFile(game_path)
        text_sec = next((s for s in game.sections if s.name == ".text"), None)
        if text_sec is None:
            raise AssertionError(f"{game_path.name} missing .text section")
        text_bytes = game.data[text_sec.raw_ptr : text_sec.raw_ptr + text_sec.raw_size]
        aobs = {
            "mono_image_open_from_data": "8B 44 24 10 8B 4C 24 0C 8B 54 24 08 6A 00 50 8B 44 24 0C 51 52 50 E8 ?? ?? ?? ?? 83 C4 14 C3",
            "mono_add_internal_call": "E8 ?? ?? ?? ?? 8B 44 24 08 8B 4C 24 04 6A 00 50 51 E8 ?? ?? ?? ?? 8B 15 ?? ?? ?? ?? 83 C4 04 50 52 E8 ?? ?? ?? ?? 83 C4 10 E9 ?? ?? ?? ??",
            "ves_icall_System_GC_GetTotalMemory": "80 7C 24 04 00 74 0E E8 ?? ?? ?? ?? 50 E8 ?? ?? ?? ?? 83 C4 04 E9 ?? ?? ?? ??",
        }
        for name, pat in aobs.items():
            hits = scan_aob(text_bytes, pat)
            if len(hits) != 1:
                raise AssertionError(f"{game_path.name} AOB '{name}' expected 1 unique hit, got {len(hits)}")
        print(f"[PASS] Verified all 3 SPEC.md AOB signatures uniquely match {game_path.name} .text (hits=1)")

    return 0


if __name__ == "__main__":
    sys.exit(main())
