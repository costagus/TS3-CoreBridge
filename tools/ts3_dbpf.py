#!/usr/bin/env python3
"""
ts3_dbpf.py — Zero-dependency DBPF v2.0 + RefPack/QFS + S3SA toolkit for The Sims 3.

Supports:
  - list <package> [--limit N]
  - extract-s3sa <package> <out_dir>
  - catalog <package> <out_json> [--extract-xml <out_dir>]
  - pack <out_package> <manifest_json>

Designed for automated Phase 0 reverse engineering and Phase 1+ build pipelines.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import struct
import sys
from dataclasses import dataclass
from pathlib import Path
from typing import Dict, List, Optional, Tuple


TYPE_NAMES: Dict[int, str] = {
    0x073FAA07: "S3SA",
    0x0333406C: "_XML",
    0x03B33DDF: "ITUN",
    0x025ED6F4: "_INI",
    0x220557DA: "STBL",
    0x0166038C: "_KEY",
    0x02DC343F: "LAYO",
    0x2F7D0004: "IMAG_PNG",
    0x00B2D882: "DDS",
    0x73E93EEB: "_MANIFEST",
}


@dataclass
class DBPFEntry:
    type_id: int
    group_id: int
    instance_id: int
    offset: int
    file_size: int
    mem_size: int
    compressed: int
    unknown2: int

    @property
    def tgi_str(self) -> str:
        return f"0x{self.type_id:08X}-0x{self.group_id:08X}-0x{self.instance_id:016X}"


def fnv64(text: str) -> int:
    """Sims 3 FNV-1 64-bit hash (lowercase ASCII)."""
    h = 0xCBF29CE484222325
    for b in text.lower().encode("utf-8"):
        h = (h * 0x100000001B3) & 0xFFFFFFFFFFFFFFFF
        h ^= b
    return h


def fnv32(text: str) -> int:
    """Sims 3 FNV-1 32-bit hash (lowercase ASCII)."""
    h = 0x811C9DC5
    for b in text.lower().encode("utf-8"):
        h = (h * 0x01000193) & 0xFFFFFFFF
        h ^= b
    return h


def decompress_refpack(data: bytes, expected_size: Optional[int] = None) -> bytes:
    """Decompress EA RefPack / QFS compressed stream (used in TS3 DBPF)."""
    if len(data) < 5:
        raise ValueError(f"RefPack stream too short ({len(data)} bytes)")

    pos = 0
    b0 = data[pos]
    b1 = data[pos + 1]
    pos += 2

    if b1 != 0xFB:
        # Some TS3 streams prefix a 4-byte uncompressed length before 0x10FB
        if len(data) >= 6 and data[5] == 0xFB:
            b0 = data[4]
            b1 = data[5]
            pos = 6
        else:
            raise ValueError(f"Invalid RefPack signature: {b0:02X} {b1:02X}")

    # Bit 7 (0x80): 4-byte sizes instead of 3-byte
    size_bytes = 4 if (b0 & 0x80) else 3
    # Bit 4 (0x10): compressed size field precedes uncompressed size? Actually in EA QFS:
    # 0x10FB = standard 3-byte uncompressed size (no compressed size header).
    # 0x90FB = 4-byte uncompressed size.
    # If bit 0 (0x01) is set, skip compressed size field first.
    if b0 & 0x01:
        pos += size_bytes

    uncompressed_size = int.from_bytes(data[pos : pos + size_bytes], "big")
    pos += size_bytes

    out = bytearray()
    n = len(data)

    while pos < n:
        c0 = data[pos]
        pos += 1

        if (c0 & 0x80) == 0:
            # 2-byte command: 0DDRRRPP DDDDDDDD
            c1 = data[pos]
            pos += 1
            plain_len = c0 & 0x03
            copy_len = ((c0 & 0x1C) >> 2) + 3
            copy_off = ((c0 & 0x60) << 3) + c1 + 1
        elif (c0 & 0x40) == 0:
            # 3-byte command: 10RRRRRR PPDDDDDD DDDDDDDD
            c1 = data[pos]
            c2 = data[pos + 1]
            pos += 2
            plain_len = (c1 & 0xC0) >> 6
            copy_len = (c0 & 0x3F) + 4
            copy_off = ((c1 & 0x3F) << 8) + c2 + 1
        elif (c0 & 0x20) == 0:
            # 4-byte command: 110DRRPP DDDDDDDD DDDDDDDD RRRRRRRR
            c1 = data[pos]
            c2 = data[pos + 1]
            c3 = data[pos + 2]
            pos += 3
            plain_len = c0 & 0x03
            copy_len = ((c0 & 0x0C) << 6) + c3 + 5
            copy_off = ((c0 & 0x10) << 12) + (c1 << 8) + c2 + 1
        else:
            # 1-byte literal or stop command
            if c0 >= 0xFC:
                plain_len = c0 & 0x03
                if plain_len:
                    out.extend(data[pos : pos + plain_len])
                    pos += plain_len
                break
            plain_len = ((c0 & 0x1F) + 1) * 4
            out.extend(data[pos : pos + plain_len])
            pos += plain_len
            continue

        if plain_len:
            out.extend(data[pos : pos + plain_len])
            pos += plain_len

        if copy_len:
            src_start = len(out) - copy_off
            if src_start < 0:
                raise ValueError(
                    f"RefPack backreference out of bounds: off={copy_off}, out_len={len(out)}"
                )
            if copy_off >= copy_len:
                out.extend(out[src_start : src_start + copy_len])
            else:
                for i in range(copy_len):
                    out.append(out[src_start + i])

    if expected_size is not None and len(out) != expected_size:
        if len(out) != uncompressed_size:
            raise ValueError(
                f"Decompressed size mismatch: got {len(out)}, expected {expected_size} (hdr {uncompressed_size})"
            )
    return bytes(out)


class DBPFPackage:
    def __init__(self, path: str | Path):
        self.path = Path(path)
        self.entries: List[DBPFEntry] = []
        self._fp = open(self.path, "rb")
        self._parse_header_and_index()

    def close(self) -> None:
        if self._fp and not self._fp.closed:
            self._fp.close()

    def __enter__(self) -> "DBPFPackage":
        return self

    def __exit__(self, *args) -> None:
        self.close()

    def _parse_header_and_index(self) -> None:
        self._fp.seek(0)
        hdr = self._fp.read(96)
        if len(hdr) < 96 or hdr[0:4] != b"DBPF":
            raise ValueError(f"Not a valid DBPF file: {self.path}")
        major, minor = struct.unpack_from("<II", hdr, 4)
        if major != 2:
            raise ValueError(f"Unsupported DBPF major version {major}.{minor} in {self.path}")

        idx_count = struct.unpack_from("<I", hdr, 36)[0]
        idx_size = struct.unpack_from("<I", hdr, 44)[0]
        idx_offset = struct.unpack_from("<I", hdr, 64)[0]
        if idx_offset == 0:
            # Older v2.0 fallback field at offset 40
            idx_offset = struct.unpack_from("<I", hdr, 40)[0]

        self._fp.seek(idx_offset)
        idx_data = self._fp.read(idx_size)
        pos = 0
        flags = struct.unpack_from("<I", idx_data, pos)[0]
        pos += 4

        const_type = None
        const_group = None
        const_inst_hi = None

        if flags & 0x1:
            const_type = struct.unpack_from("<I", idx_data, pos)[0]
            pos += 4
        if flags & 0x2:
            const_group = struct.unpack_from("<I", idx_data, pos)[0]
            pos += 4
        if flags & 0x4:
            const_inst_hi = struct.unpack_from("<I", idx_data, pos)[0]
            pos += 4

        for _ in range(idx_count):
            if const_type is None:
                type_id = struct.unpack_from("<I", idx_data, pos)[0]
                pos += 4
            else:
                type_id = const_type

            if const_group is None:
                group_id = struct.unpack_from("<I", idx_data, pos)[0]
                pos += 4
            else:
                group_id = const_group

            if const_inst_hi is None:
                inst_hi = struct.unpack_from("<I", idx_data, pos)[0]
                pos += 4
            else:
                inst_hi = const_inst_hi

            inst_lo, offset, raw_fsize, mem_size, compressed, unk2 = struct.unpack_from(
                "<IIIIHH", idx_data, pos
            )
            pos += 20

            file_size = raw_fsize & 0x7FFFFFFF
            instance_id = (inst_hi << 32) | inst_lo
            self.entries.append(
                DBPFEntry(
                    type_id=type_id,
                    group_id=group_id,
                    instance_id=instance_id,
                    offset=offset,
                    file_size=file_size,
                    mem_size=mem_size,
                    compressed=compressed,
                    unknown2=unk2,
                )
            )

    def read_entry(self, entry: DBPFEntry) -> bytes:
        self._fp.seek(entry.offset)
        raw = self._fp.read(entry.file_size)
        if entry.compressed == 0xFFFF:
            return decompress_refpack(raw, expected_size=entry.mem_size)
        elif entry.compressed == 0x0000:
            return raw
        else:
            raise ValueError(f"Unsupported compression flag 0x{entry.compressed:04X} on {entry.tgi_str}")


def parse_s3sa(blob: bytes) -> Tuple[str, bytes, dict]:
    """
    Parse and decrypt Sims 3 S3SA (0x073FAA07) binary resource.
    Verified directly against TS3W.exe 1.67 Steam (0x0076B9D0..0x0076BD27):
      - uint8 version (1 or 2)
      - if version == 2: uint32 charCount + UTF-16LE gameVersion string
      - uint32 keyId (0x2BC4F79F for EA signed core assemblies)
      - byte[64] RSA-512 signature
      - uint16 sectorCount (output DLL length = sectorCount * 512)
      - uint64[sectorCount] keyTable (kt_len = sectorCount * 8 bytes)
        * bit 0 of keyTable[i] == 1 -> 512-byte zero sector (not stored on disk)
        * bit 0 of keyTable[i] == 0 -> 512-byte XOR-encrypted sector stored sequentially
      - Decryption state: ebp = (sum(low32(keyTable[i]))) & (kt_len - 1)
        For each non-zero sector byte c:
          plain = c ^ kt_bytes[ebp]
          ebp = (ebp + c) % kt_len
    Also handles unencrypted community S3SA blobs (version + length + MZ header).
    """
    if len(blob) < 8:
        raise ValueError(f"S3SA blob too short ({len(blob)} bytes)")

    ver = blob[0]
    pos = 1
    game_ver = ""
    if ver == 2:
        clen = struct.unpack_from("<I", blob, pos)[0]
        pos += 4
        game_ver = blob[pos : pos + clen * 2].decode("utf-16le", errors="replace")
        pos += clen * 2

    # Detect standard EA sector-encrypted S3SA (version 1 or 2 with keyId + 64-byte sig + uint16 sectors)
    if ver in (1, 2) and pos + 70 <= len(blob):
        key_id = struct.unpack_from("<I", blob, pos)[0]
        sig = blob[pos + 4 : pos + 68]
        sectors = struct.unpack_from("<H", blob, pos + 68)[0]
        kt_len = sectors * 8
        kt_start = pos + 70
        if sectors > 0 and kt_start + kt_len <= len(blob):
            kt = blob[kt_start : kt_start + kt_len]
            data_pos = kt_start + kt_len
            out = bytearray(sectors * 512)
            sum_lo = 0
            nonzero_sectors = 0
            for i in range(sectors):
                k = struct.unpack_from("<Q", kt, i * 8)[0]
                sum_lo = (sum_lo + (k & 0xFFFFFFFF)) & 0xFFFFFFFF
                if (k & 1) == 0:
                    nonzero_sectors += 1
                    out[i * 512 : (i + 1) * 512] = blob[data_pos : data_pos + 512]
                    data_pos += 512

            # Fast decrypt only if keyTable is non-zero (community mods sometimes zero keyTable)
            if any(kt):
                ebp = sum_lo & (kt_len - 1)
                for i in range(sectors):
                    k = struct.unpack_from("<Q", kt, i * 8)[0]
                    if (k & 1) == 0:
                        base = i * 512
                        for j in range(512):
                            c = out[base + j]
                            out[base + j] = c ^ kt[ebp]
                            ebp = (ebp + c) % kt_len

            dll_bytes = bytes(out)
            if dll_bytes[:2] == b"MZ":
                asm_name = extract_clr_assembly_name(dll_bytes)
                meta = {
                    "s3sa_version": ver,
                    "game_version": game_ver,
                    "key_id": f"0x{key_id:08X}",
                    "sectors": sectors,
                    "nonzero_sectors": nonzero_sectors,
                    "dll_size": len(dll_bytes),
                    "sha256": hashlib.sha256(dll_bytes).hexdigest(),
                }
                return asm_name, dll_bytes, meta

    # Fallback: raw unencrypted MZ inside blob
    mz_idx = blob.find(b"MZ\x90\x00")
    if mz_idx == -1:
        raise ValueError(f"Failed to parse/decrypt S3SA blob (len={len(blob)}, head={blob[:32].hex()})")
    dll_bytes = blob[mz_idx:]
    asm_name = extract_clr_assembly_name(dll_bytes)
    meta = {
        "s3sa_version": ver,
        "game_version": game_ver,
        "dll_size": len(dll_bytes),
        "sha256": hashlib.sha256(dll_bytes).hexdigest(),
    }
    return asm_name, dll_bytes, meta


def extract_clr_assembly_name(pe: bytes) -> str:
    """Extract the .NET Assembly name from PE CLR metadata (or fallback)."""
    # Quick PE section lookup for BSJB (#Strings) metadata
    bsjb = pe.find(b"BSJB")
    if bsjb != -1:
        # Find "#Strings\0" stream header
        s_idx = pe.find(b"#Strings\x00", bsjb)
        if s_idx != -1 and s_idx >= bsjb + 8:
            stream_off, stream_size = struct.unpack_from("<II", pe, s_idx - 8)
            strings_start = bsjb + stream_off
            strings_blob = pe[strings_start : strings_start + min(stream_size, 4096)]
            # Usually the first or second non-empty string in #Strings is "<Module>" then "AssemblyName.dll"
            parts = [p.decode("ascii", errors="ignore") for p in strings_blob.split(b"\x00") if p]
            for p in parts[:15]:
                if p.lower().endswith(".dll") or p.lower().endswith(".exe"):
                    return p
    # Fallback regex search
    m = re.search(rb"([A-Za-z0-9_.]+\.dll)\x00", pe)
    if m:
        return m.group(1).decode("ascii")
    return "UnknownAssembly.dll"


def write_dbpf(out_path: Path, resources: List[Tuple[int, int, int, bytes]]) -> None:
    """Write an uncompressed DBPF v2.0 package from a list of (type_id, group_id, instance_id, data)."""
    header_size = 96
    chunks = bytearray()
    index_records = []
    offset = header_size

    for type_id, group_id, instance_id, data in resources:
        size = len(data)
        chunks.extend(data)
        index_records.append((type_id, group_id, instance_id, offset, size))
        offset += size

    idx_offset = offset
    idx_buf = bytearray()
    # flags = 0 (explicit Type, Group, InstanceHi for every entry — maximally compatible)
    idx_buf.extend(struct.pack("<I", 0))
    for type_id, group_id, instance_id, off, size in index_records:
        inst_hi = (instance_id >> 32) & 0xFFFFFFFF
        inst_lo = instance_id & 0xFFFFFFFF
        idx_buf.extend(
            struct.pack(
                "<IIIIIIIHH",
                type_id,
                group_id,
                inst_hi,
                inst_lo,
                off,
                size | 0x80000000,
                size,
                0x0000,  # uncompressed
                0x0001,
            )
        )

    hdr = bytearray(96)
    hdr[0:4] = b"DBPF"
    struct.pack_into("<II", hdr, 4, 2, 0)  # v2.0
    struct.pack_into("<I", hdr, 36, len(index_records))
    struct.pack_into("<I", hdr, 44, len(idx_buf))
    struct.pack_into("<I", hdr, 60, 3)  # index version 3
    struct.pack_into("<I", hdr, 64, idx_offset)

    out_path.parent.mkdir(parents=True, exist_ok=True)
    with open(out_path, "wb") as f:
        f.write(hdr)
        f.write(chunks)
        f.write(idx_buf)


def cmd_list(args: argparse.Namespace) -> None:
    with DBPFPackage(args.package) as pkg:
        print(f"{args.package}: {len(pkg.entries)} entries")
        counts: Dict[str, int] = {}
        for e in pkg.entries:
            tn = TYPE_NAMES.get(e.type_id, f"0x{e.type_id:08X}")
            counts[tn] = counts.get(tn, 0) + 1
        print("Type summary:", json.dumps(counts, indent=2))
        for i, e in enumerate(pkg.entries[: args.limit]):
            tn = TYPE_NAMES.get(e.type_id, f"0x{e.type_id:08X}")
            print(
                f"  [{i:4d}] {tn:10s} {e.tgi_str} off={e.offset} fsize={e.file_size} msize={e.mem_size} comp=0x{e.compressed:04X}"
            )


def cmd_extract_s3sa(args: argparse.Namespace) -> None:
    out_dir = Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    manifest = []
    with DBPFPackage(args.package) as pkg:
        for e in pkg.entries:
            if e.type_id != 0x073FAA07:
                continue
            blob = pkg.read_entry(e)
            asm_name, dll_bytes, meta = parse_s3sa(blob)
            out_file = out_dir / asm_name
            out_file.write_bytes(dll_bytes)
            rec = {
                "source_package": str(args.package),
                "tgi": e.tgi_str,
                "instance_id": f"0x{e.instance_id:016X}",
                "assembly_name": asm_name,
                "output_path": str(out_file),
                "compressed_size": e.file_size,
                "uncompressed_size": e.mem_size,
                **meta,
            }
            manifest.append(rec)
            print(f"[S3SA] {asm_name:32s} ({len(dll_bytes):>10,d} bytes) <- {Path(args.package).name} [{e.tgi_str}]")

    if args.manifest:
        mpath = Path(args.manifest)
        existing = []
        if mpath.exists():
            existing = json.loads(mpath.read_text(encoding="utf-8"))
        existing.extend(manifest)
        mpath.parent.mkdir(parents=True, exist_ok=True)
        mpath.write_text(json.dumps(existing, indent=2), encoding="utf-8")


def cmd_catalog(args: argparse.Namespace) -> None:
    """Catalog GameplayData.package (or any package), optionally extracting named XML/ITUN resources."""
    key_map: Dict[int, str] = {}
    summary: Dict[str, int] = {}
    items = []

    extract_dir = Path(args.extract_xml) if args.extract_xml else None
    if extract_dir:
        extract_dir.mkdir(parents=True, exist_ok=True)

    with DBPFPackage(args.package) as pkg:
        # First pass: parse _KEY (0x0166038C) name map if present
        for e in pkg.entries:
            if e.type_id == 0x0166038C:
                blob = pkg.read_entry(e)
                if len(blob) >= 8:
                    ver, count = struct.unpack_from("<II", blob, 0)
                    pos = 8
                    for _ in range(count):
                        if pos + 12 > len(blob):
                            break
                        iid, slen = struct.unpack_from("<QI", blob, pos)
                        pos += 12
                        name = blob[pos : pos + slen].decode("utf-8", errors="replace")
                        pos += slen
                        key_map[iid] = name

        for e in pkg.entries:
            tn = TYPE_NAMES.get(e.type_id, f"0x{e.type_id:08X}")
            summary[tn] = summary.get(tn, 0) + 1
            name = key_map.get(e.instance_id, "")
            items.append(
                {
                    "type": tn,
                    "tgi": e.tgi_str,
                    "name": name,
                    "mem_size": e.mem_size,
                    "file_size": e.file_size,
                }
            )
            if extract_dir and e.type_id in (0x0333406C, 0x03B33DDF):
                if not args.filter or (args.filter.lower() in name.lower()):
                    data = pkg.read_entry(e)
                    safe_name = re.sub(r"[^A-Za-z0-9_.-]+", "_", name) if name else f"{e.instance_id:016X}"
                    ext = ".xml" if e.type_id == 0x0333406C else ".itun.xml"
                    (extract_dir / f"{safe_name}_{e.instance_id:016X}{ext}").write_bytes(data)

    out_json = Path(args.out_json)
    out_json.parent.mkdir(parents=True, exist_ok=True)
    out_json.write_text(
        json.dumps(
            {
                "package": str(args.package),
                "total_entries": len(items),
                "named_entries": len(key_map),
                "type_summary": summary,
                "entries": items,
            },
            indent=2,
        ),
        encoding="utf-8",
    )
    print(f"[CATALOG] {args.package}: {len(items)} entries ({len(key_map)} named) -> {out_json}")


def cmd_pack(args: argparse.Namespace) -> None:
    spec = json.loads(Path(args.manifest_json).read_text(encoding="utf-8"))
    resources = []
    for item in spec["resources"]:
        t = int(item["type_id"], 16) if isinstance(item["type_id"], str) else int(item["type_id"])
        g = int(item.get("group_id", "0"), 16) if isinstance(item.get("group_id", 0), str) else int(item.get("group_id", 0))
        if "instance_name" in item:
            iid = fnv64(item["instance_name"])
        else:
            iid = int(item["instance_id"], 16) if isinstance(item["instance_id"], str) else int(item["instance_id"])
        data = Path(item["file"]).read_bytes()
        if item.get("wrap_s3sa"):
            # Wrap raw DLL into standard Sims 3 S3SA v1 container (zeroed keyTable = unencrypted)
            padded_len = ((len(data) + 511) // 512) * 512
            sectors = padded_len // 512
            padded = data + b"\x00" * (padded_len - len(data))
            # version(1)=1, keyId(4)=0, sig(64)=0, sectors(2), keyTable(sectors*8)=0, padded DLL
            data = struct.pack("<BI64sH", 1, 0, b"\x00" * 64, sectors) + (b"\x00" * (sectors * 8)) + padded
        resources.append((t, g, iid, data))
    write_dbpf(Path(args.out_package), resources)
    print(f"[PACK] Wrote {len(resources)} resources -> {args.out_package}")


def main() -> None:
    p = argparse.ArgumentParser(description="The Sims 3 DBPF v2.0 / RefPack / S3SA CLI tool")
    sub = p.add_subparsers(dest="cmd", required=True)

    p_list = sub.add_parser("list", help="List entries in a .package file")
    p_list.add_argument("package")
    p_list.add_argument("--limit", type=int, default=30)
    p_list.set_defaults(func=cmd_list)

    p_ext = sub.add_parser("extract-s3sa", help="Extract S3SA .NET assemblies from a .package file")
    p_ext.add_argument("package")
    p_ext.add_argument("out_dir")
    p_ext.add_argument("--manifest", help="Append extraction metadata to JSON manifest")
    p_ext.set_defaults(func=cmd_extract_s3sa)

    p_cat = sub.add_parser("catalog", help="Catalog entries and optionally extract XML/ITUN resources")
    p_cat.add_argument("package")
    p_cat.add_argument("out_json")
    p_cat.add_argument("--extract-xml", help="Directory to extract _XML and ITUN files")
    p_cat.add_argument("--filter", help="Substring filter on resource name when extracting")
    p_cat.set_defaults(func=cmd_catalog)

    p_pack = sub.add_parser("pack", help="Pack resources from JSON manifest into a DBPF v2.0 .package")
    p_pack.add_argument("out_package")
    p_pack.add_argument("manifest_json")
    p_pack.set_defaults(func=cmd_pack)

    args = p.parse_args()
    args.func(args)


if __name__ == "__main__":
    main()
