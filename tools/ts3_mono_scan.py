#!/usr/bin/env python3
"""
ts3_mono_scan.py — Fast direct binary cross-referencer for TS3W.exe (1.67 Steam x86).
Maps:
  1. Every ScriptCore.*::* / Sims3.*::* InternalCall string in .rdata -> .text PUSH site -> mono_add_internal_call VA
  2. Verified unique AOB patterns (with wildcards on rel32/disp32) for core hook targets
  3. Cross-check against Ghidra output
"""

from __future__ import annotations

import json
import re
import struct
from collections import Counter
from pathlib import Path

from ts3_pe_scan import PEImage


def find_all_icalls(img: PEImage) -> dict:
    # Locate .text and .rdata
    text_s = next(s for s in img.sections if s[0] == ".text")
    rdata_s = next(s for s in img.sections if s[0] == ".rdata")

    _, tvaddr, tvsize, traddr, trsize, _ = text_s
    _, rvaddr, rvsize, rraddr, rrsize, _ = rdata_s
    text_bytes = img.data[traddr : traddr + trsize]
    rdata_bytes = img.data[rraddr : rraddr + rrsize]

    # Find all ASCII null-terminated strings in .rdata matching "ScriptCore.*::*" or "Sims3.*::*"
    rx = re.compile(rb"((?:ScriptCore|Sims3|System)\.[A-Za-z0-9_.]+\:\:[A-Za-z0-9_]+)\x00")
    icalls = []
    call_targets = Counter()

    for m in rx.finditer(rdata_bytes):
        name = m.group(1).decode("ascii")
        str_va = img.image_base + rvaddr + m.start()
        # Look for x86 "push imm32" = 68 <str_va_le> in .text
        push_pat = b"\x68" + struct.pack("<I", str_va)
        pos = text_bytes.find(push_pat)
        reg_at = None
        add_icall_va = None
        native_fn_va = None

        if pos != -1:
            reg_at = img.image_base + tvaddr + pos
            # Search next 24 bytes for CALL rel32 (E8 xx xx xx xx)
            window_after = text_bytes[pos + 5 : pos + 32]
            for off in range(len(window_after) - 5):
                if window_after[off] == 0xE8:
                    rel = struct.unpack_from("<i", window_after, off + 1)[0]
                    target = reg_at + 5 + off + 5 + rel
                    if img.image_base + tvaddr <= target < img.image_base + tvaddr + tvsize:
                        add_icall_va = target
                        call_targets[target] += 1
                        break

            # Look for native handler ptr pushed right before or right after PUSH str_va
            # In cdecl: mono_add_internal_call(const char* name, gconstpointer method)
            # Right-to-left: PUSH method (68 <fn_va>) ; PUSH name (68 <str_va>) ; CALL mono_add_internal_call
            window_before = text_bytes[max(0, pos - 16) : pos]
            for off in range(len(window_before) - 5, -1, -1):
                if window_before[off] == 0x68:
                    cand = struct.unpack_from("<I", window_before, off + 1)[0]
                    if img.image_base + tvaddr <= cand < img.image_base + tvaddr + tvsize:
                        native_fn_va = cand
                        break

        icalls.append(
            {
                "name": name,
                "str_va": f"0x{str_va:08X}",
                "reg_at": f"0x{reg_at:08X}" if reg_at else None,
                "add_icall_va": f"0x{add_icall_va:08X}" if add_icall_va else None,
                "native_fn_va": f"0x{native_fn_va:08X}" if native_fn_va else None,
            }
        )

    # Also scan .rdata and .data for static registration tables: { const char* name; void* fn; }
    static_chunks = []
    for sname, vaddr, vsize, raddr, rsize, _ in img.sections:
        if sname in (".rdata", ".data"):
            static_chunks.append((img.image_base + vaddr, img.data[raddr : raddr + rsize]))

    text_lo = img.image_base + tvaddr
    text_hi = text_lo + tvsize
    table_resolved = 0
    for ic in icalls:
        if ic["native_fn_va"] is not None:
            continue
        sva = int(ic["str_va"], 16)
        pat = struct.pack("<I", sva)
        for base_va, chunk in static_chunks:
            idx = chunk.find(pat)
            if idx != -1:
                tbl_va = base_va + idx
                nxt = struct.unpack_from("<I", chunk, idx + 4)[0] if idx + 8 <= len(chunk) else 0
                prv = struct.unpack_from("<I", chunk, idx - 4)[0] if idx >= 4 else 0
                if text_lo <= nxt < text_hi:
                    ic["table_va"] = f"0x{tbl_va:08X}"
                    ic["native_fn_va"] = f"0x{nxt:08X}"
                    table_resolved += 1
                elif text_lo <= prv < text_hi:
                    ic["table_va"] = f"0x{tbl_va - 4:08X}"
                    ic["native_fn_va"] = f"0x{prv:08X}"
                    table_resolved += 1
                break

    top_add_icall = [
        {"va": f"0x{va:08X}", "count": cnt} for va, cnt in call_targets.most_common(10)
    ]

    # Group internal calls by class prefix
    by_class = Counter(ic["name"].split("::")[0] for ic in icalls)

    return {
        "total_icalls": len(icalls),
        "resolved_reg_sites": sum(1 for ic in icalls if ic["reg_at"]),
        "resolved_table_sites": table_resolved,
        "resolved_native_handlers": sum(1 for ic in icalls if ic["native_fn_va"]),
        "top_mono_add_internal_call_candidates": top_add_icall,
        "by_class": dict(by_class.most_common()),
        "icalls": icalls,
    }


def verify_aobs(img: PEImage, mono_add_icall_va: int) -> list:
    """Build and verify unique AOB signatures for core Phase 1 hook targets."""
    targets = [
        {
            "name": "ScriptCore::LoadAssemblyFromResource (S3SA -> mono_image_open_from_data)",
            "va": 0x00D78760,
            "aob": "51 53 55 8B D9 E8 ?? ?? ?? ?? 8B 6C 24 10 6A 00 6A 00 6A 00 6A 00 8D 4C 24 18 C7 44 24 18 00 00 00 00",
        },
        {
            "name": "ScriptCore::LoadAssembly callsite to mono_image_open_from_data",
            "va": 0x00D787B8,
            "aob": "8B 4E 30 8B 46 2C 57 8D 54 24 18 52 6A 01 51 50 E8 ?? ?? ?? ?? 8B F8 83 C4 10",
        },
        {
            "name": "ScriptResource::Load (0x073FAA07 S3SA Decryptor)",
            "va": 0x0076B9D0,
            "aob": "81 EC AC 00 00 00 53 8B 9C 24 B4 00 00 00 55 8B E9 6A 01 53 8D 4C 24 1C",
        },
        {
            "name": "ScriptCore::GetOrLoadAssembly (0x00D79C60)",
            "va": 0x00D79C60,
            "aob": "56 57 8B 7C 24 0C 8B F1 57 8D 44 24 10 50 8D 8E D0 0A 00 00 E8 ?? ?? ?? ??",
        },
        {
            "name": "mono_image_open_from_data (0x00E84860)",
            "va": 0x00E84860,
            "aob": "8B 44 24 10 8B 4C 24 0C 8B 54 24 08 6A 00 50 8B 44 24 0C 51 52 50 E8 ?? ?? ?? ?? 83 C4 14 C3",
        },
        {
            "name": "mono_add_internal_call",
            "va": mono_add_icall_va,
            "aob": "E8 ?? ?? ?? ?? 8B 44 24 08 8B 4C 24 04 6A 00 50 51 E8 ?? ?? ?? ?? 8B 15 ?? ?? ?? ?? 83 C4 04 50 52 E8 ?? ?? ?? ?? 83 C4 10 E9 ?? ?? ?? ??",
        },
    ]

    results = []
    for t in targets:
        raw24 = img.read_va(t["va"], 32)
        raw_hex = " ".join(f"{b:02X}" for b in raw24)
        aob = t["aob"] or " ".join(f"{b:02X}" for b in raw24[:20])
        hits = img.scan_aob(aob)
        results.append(
            {
                "name": t["name"],
                "expected_va": f"0x{t['va']:08X}",
                "raw_bytes_32": raw_hex,
                "aob_pattern": aob,
                "hit_count": len(hits),
                "hits": [f"0x{h:08X}" for h in hits[:5]],
                "unique_match": len(hits) == 1 and hits[0] == t["va"],
            }
        )
    return results


def main() -> None:
    img = PEImage(r"The Sims 3\Game\Bin\TS3W.exe")
    icall_data = find_all_icalls(img)
    top_icall_va = int(icall_data["top_mono_add_internal_call_candidates"][0]["va"], 16)
    aobs = verify_aobs(img, top_icall_va)

    out = {
        "exe": r"The Sims 3\Game\Bin\TS3W.exe",
        "image_base": f"0x{img.image_base:08X}",
        "aob_verification": aobs,
        "internal_calls_summary": {
            "total_icalls": icall_data["total_icalls"],
            "resolved_reg_sites": icall_data["resolved_reg_sites"],
            "resolved_native_handlers": icall_data["resolved_native_handlers"],
            "top_mono_add_internal_call_candidates": icall_data["top_mono_add_internal_call_candidates"],
            "by_class": icall_data["by_class"],
        },
        "internal_calls": icall_data["icalls"],
    }
    Path("re_ghidra").mkdir(exist_ok=True)
    Path("re_ghidra/ts3_mono_bridge.json").write_text(json.dumps(out, indent=2), encoding="utf-8")

    print(f"Total InternalCalls mapped: {icall_data['total_icalls']} (reg_sites={icall_data['resolved_reg_sites']}, native_handlers={icall_data['resolved_native_handlers']})")
    print("Top mono_add_internal_call candidates:", icall_data["top_mono_add_internal_call_candidates"][:3])
    print("\nAOB Verification:")
    for a in aobs:
        print(f"  [{'OK' if a['unique_match'] else 'CHECK'}] {a['name']} @ {a['expected_va']} (hits={a['hit_count']})")


if __name__ == "__main__":
    main()
