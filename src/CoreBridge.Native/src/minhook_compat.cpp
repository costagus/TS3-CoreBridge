#include "corebridge/minhook_compat.hpp"

#if !defined(COREBRIDGE_USE_EXTERNAL_MINHOOK)

#include <algorithm>
#include <array>
#include <cstring>
#include <mutex>
#include <vector>

namespace {

enum class DecodeKind {
    Normal,
    Rel32Call,
    Rel32Jmp,
    Unsupported
};

struct DecodedInsn {
    uint8_t length = 0;
    DecodeKind kind = DecodeKind::Normal;
    uint8_t opcodeOffset = 0;
};

bool IsPrefixByte(uint8_t b) {
    switch (b) {
    case 0xF0: case 0xF2: case 0xF3:
    case 0x2E: case 0x36: case 0x3E: case 0x26: case 0x64: case 0x65:
    case 0x66: case 0x67:
        return true;
    default:
        return false;
    }
}

bool DecodeModRm(const uint8_t* code, size_t maxLen, size_t& pos, bool addr16, uint8_t* outReg = nullptr) {
    if (pos >= maxLen) return false;
    uint8_t modrm = code[pos++];
    uint8_t mod = (modrm >> 6) & 0x03;
    uint8_t reg = (modrm >> 3) & 0x07;
    uint8_t rm = modrm & 0x07;
    if (outReg) *outReg = reg;

    if (mod == 3) return true;

    if (addr16) {
        if (mod == 0 && rm == 6) {
            if (pos + 2 > maxLen) return false;
            pos += 2;
        } else if (mod == 1) {
            if (pos + 1 > maxLen) return false;
            pos += 1;
        } else if (mod == 2) {
            if (pos + 2 > maxLen) return false;
            pos += 2;
        }
        return true;
    }

    bool hasSib = (rm == 4);
    uint8_t sibBase = 0;
    if (hasSib) {
        if (pos >= maxLen) return false;
        uint8_t sib = code[pos++];
        sibBase = sib & 0x07;
    }

    if (mod == 0) {
        if (rm == 5 || (hasSib && sibBase == 5)) {
            if (pos + 4 > maxLen) return false;
            pos += 4;
        }
    } else if (mod == 1) {
        if (pos + 1 > maxLen) return false;
        pos += 1;
    } else if (mod == 2) {
        if (pos + 4 > maxLen) return false;
        pos += 4;
    }
    return true;
}

DecodedInsn DecodeX86Insn(const uint8_t* code, size_t maxLen) {
    DecodedInsn res{};
    if (!code || maxLen == 0) {
        res.kind = DecodeKind::Unsupported;
        return res;
    }

    size_t pos = 0;
    bool op16 = false;
    bool addr16 = false;
    while (pos < maxLen && pos < 4 && IsPrefixByte(code[pos])) {
        if (code[pos] == 0x66) op16 = true;
        if (code[pos] == 0x67) addr16 = true;
        ++pos;
    }
    if (pos >= maxLen) {
        res.kind = DecodeKind::Unsupported;
        return res;
    }

    res.opcodeOffset = static_cast<uint8_t>(pos);
    const uint8_t op = code[pos++];
    const uint8_t immWord = op16 ? 2 : 4;

    if (op == 0x0F) {
        if (pos >= maxLen) {
            res.kind = DecodeKind::Unsupported;
            return res;
        }
        const uint8_t op2 = code[pos++];
        // Jcc rel32 (0F 80..8F)
        if (op2 >= 0x80 && op2 <= 0x8F) {
            res.kind = DecodeKind::Unsupported;
            return res;
        }
        // Common 2-byte instructions with ModRM (movzx, movsx, cmov, bsf, bsr, imul, etc.)
        if ((op2 >= 0x10 && op2 <= 0x1F) || (op2 >= 0x40 && op2 <= 0x4F) ||
            (op2 >= 0x90 && op2 <= 0x9F) || (op2 >= 0xB6 && op2 <= 0xBF) ||
            op2 == 0xAF || op2 == 0xA3 || op2 == 0xAB || op2 == 0xB3 || op2 == 0xBB) {
            if (!DecodeModRm(code, maxLen, pos, addr16)) {
                res.kind = DecodeKind::Unsupported;
                return res;
            }
            res.length = static_cast<uint8_t>(pos);
            return res;
        }
        if (op2 == 0xA4 || op2 == 0xAC || op2 == 0xBA) {
            if (!DecodeModRm(code, maxLen, pos, addr16) || pos + 1 > maxLen) {
                res.kind = DecodeKind::Unsupported;
                return res;
            }
            pos += 1;
            res.length = static_cast<uint8_t>(pos);
            return res;
        }
        res.kind = DecodeKind::Unsupported;
        return res;
    }

    // Explicitly reject short/indirect/ret prologues (API-set / jump thunks like EB, FF 25, 7x, C3)
    if (op == 0xEB || (op >= 0x70 && op <= 0x7F) || (op >= 0xE0 && op <= 0xE3) ||
        op == 0xC2 || op == 0xC3 || op == 0xCA || op == 0xCB || op == 0xEA || op == 0x9A ||
        op == 0xCC || op == 0xF4) {
        res.kind = DecodeKind::Unsupported;
        return res;
    }

    if (op == 0xE8 || op == 0xE9) {
        if (pos + 4 > maxLen) {
            res.kind = DecodeKind::Unsupported;
            return res;
        }
        res.kind = (op == 0xE8) ? DecodeKind::Rel32Call : DecodeKind::Rel32Jmp;
        pos += 4;
        res.length = static_cast<uint8_t>(pos);
        return res;
    }

    // 1-byte opcodes with no ModRM and no immediate
    if ((op >= 0x40 && op <= 0x5F) || op == 0x90 || op == 0x99 || op == 0x9C || op == 0x9D ||
        op == 0xC9 || op == 0xFC || op == 0xFD || op == 0xF8 || op == 0xF9 ||
        (op & 0xE7) == 0x06) {
        res.length = static_cast<uint8_t>(pos);
        return res;
    }

    // 1-byte imm8 (push imm8, int imm8, al/eax op imm8)
    if (op == 0x6A || op == 0xCD || op == 0xA8 ||
        (op & 0xC7) == 0x04) {
        if (pos + 1 > maxLen) {
            res.kind = DecodeKind::Unsupported;
            return res;
        }
        pos += 1;
        res.length = static_cast<uint8_t>(pos);
        return res;
    }

    // 1-byte immWord (push imm32, mov reg, imm32, eax op imm32, test eax, imm32)
    if (op == 0x68 || op == 0xA9 || (op >= 0xB8 && op <= 0xBF) || (op & 0xC7) == 0x05) {
        if (pos + immWord > maxLen) {
            res.kind = DecodeKind::Unsupported;
            return res;
        }
        pos += immWord;
        res.length = static_cast<uint8_t>(pos);
        return res;
    }

    // mov r8, imm8 (B0..B7)
    if (op >= 0xB0 && op <= 0xB7) {
        if (pos + 1 > maxLen) {
            res.kind = DecodeKind::Unsupported;
            return res;
        }
        pos += 1;
        res.length = static_cast<uint8_t>(pos);
        return res;
    }

    // mov al/eax, moffs (A0..A3)
    if (op >= 0xA0 && op <= 0xA3) {
        const size_t addrSz = addr16 ? 2 : 4;
        if (pos + addrSz > maxLen) {
            res.kind = DecodeKind::Unsupported;
            return res;
        }
        pos += addrSz;
        res.length = static_cast<uint8_t>(pos);
        return res;
    }

    // Group opcodes with ModRM + imm8: 80, 82, 83, C0, C1, C6, 6B
    if (op == 0x80 || op == 0x82 || op == 0x83 || op == 0xC0 || op == 0xC1 || op == 0xC6 || op == 0x6B) {
        if (!DecodeModRm(code, maxLen, pos, addr16) || pos + 1 > maxLen) {
            res.kind = DecodeKind::Unsupported;
            return res;
        }
        pos += 1;
        res.length = static_cast<uint8_t>(pos);
        return res;
    }

    // Group opcodes with ModRM + immWord: 81, C7, 69
    if (op == 0x81 || op == 0xC7 || op == 0x69) {
        if (!DecodeModRm(code, maxLen, pos, addr16) || pos + immWord > maxLen) {
            res.kind = DecodeKind::Unsupported;
            return res;
        }
        pos += immWord;
        res.length = static_cast<uint8_t>(pos);
        return res;
    }

    // F6 / F7 (test/not/neg/mul/div): reg==0 or reg==1 has immediate
    if (op == 0xF6 || op == 0xF7) {
        uint8_t reg = 0;
        if (!DecodeModRm(code, maxLen, pos, addr16, &reg)) {
            res.kind = DecodeKind::Unsupported;
            return res;
        }
        if (reg == 0 || reg == 1) {
            const size_t immSz = (op == 0xF6) ? 1 : immWord;
            if (pos + immSz > maxLen) {
                res.kind = DecodeKind::Unsupported;
                return res;
            }
            pos += immSz;
        }
        res.length = static_cast<uint8_t>(pos);
        return res;
    }

    // FF (inc/dec/call/jmp/push): reject call/jmp indirect in prologue (reg 2,3,4,5 - e.g. FF 25)
    if (op == 0xFF) {
        uint8_t reg = 0;
        if (!DecodeModRm(code, maxLen, pos, addr16, &reg)) {
            res.kind = DecodeKind::Unsupported;
            return res;
        }
        if (reg >= 2 && reg <= 5) {
            res.kind = DecodeKind::Unsupported;
            return res;
        }
        res.length = static_cast<uint8_t>(pos);
        return res;
    }

    // Standard ALU / MOV / LEA / XCHG / TEST / CMP / POP / Shift-by-1 / Shift-by-CL with ModRM and no imm
    if ((op & 0xC4) == 0x00 || (op >= 0x84 && op <= 0x8F) ||
        op == 0xD0 || op == 0xD1 || op == 0xD2 || op == 0xD3 || op == 0xFE) {
        if (!DecodeModRm(code, maxLen, pos, addr16)) {
            res.kind = DecodeKind::Unsupported;
            return res;
        }
        res.length = static_cast<uint8_t>(pos);
        return res;
    }

    res.kind = DecodeKind::Unsupported;
    return res;
}

struct HookEntry {
    uint8_t* target = nullptr;
    uint8_t* detour = nullptr;
    uint8_t* trampoline = nullptr;
    std::array<uint8_t, 5> origBytes{};
    bool enabled = false;
};

struct TrampolineBlock {
    uint8_t* memory = nullptr;
    size_t used = 0;
    size_t capacity = 0;
};

std::mutex g_mhMutex;
bool g_mhInitialized = false;
std::vector<HookEntry> g_hooks;
std::vector<TrampolineBlock> g_blocks;

uint8_t* AllocTrampoline(size_t size) {
    constexpr size_t kBlockSize = 4096;
    for (auto& blk : g_blocks) {
        if (blk.used + size <= blk.capacity) {
            uint8_t* ptr = blk.memory + blk.used;
            blk.used += size;
            return ptr;
        }
    }
    void* mem = VirtualAlloc(nullptr, kBlockSize, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
    if (!mem) return nullptr;
    TrampolineBlock blk{ static_cast<uint8_t*>(mem), size, kBlockSize };
    g_blocks.push_back(blk);
    return blk.memory;
}

bool IsExecutableAddress(const void* addr) {
    MEMORY_BASIC_INFORMATION mbi{};
    if (VirtualQuery(addr, &mbi, sizeof(mbi)) == 0) return false;
    if (mbi.State != MEM_COMMIT) return false;
    constexpr DWORD kExecMask = PAGE_EXECUTE | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY;
    return (mbi.Protect & kExecMask) != 0;
}

MH_STATUS PatchTargetBytes(uint8_t* target, const uint8_t* bytes, size_t len) {
    DWORD oldProt = 0;
    if (!VirtualProtect(target, len, PAGE_EXECUTE_READWRITE, &oldProt)) {
        return MH_ERROR_MEMORY_PROTECT;
    }
    std::memcpy(target, bytes, len);
    FlushInstructionCache(GetCurrentProcess(), target, len);
    DWORD dummy = 0;
    VirtualProtect(target, len, oldProt, &dummy);
    return MH_OK;
}

MH_STATUS ApplyEnable(HookEntry& h, bool enable) {
    if (h.enabled == enable) return enable ? MH_ERROR_ENABLED : MH_ERROR_DISABLED;
    if (enable) {
        uint8_t jmpPatch[5]{};
        jmpPatch[0] = 0xE9;
        const int32_t rel = static_cast<int32_t>(
            reinterpret_cast<intptr_t>(h.detour) - (reinterpret_cast<intptr_t>(h.target) + 5));
        std::memcpy(jmpPatch + 1, &rel, 4);
        MH_STATUS st = PatchTargetBytes(h.target, jmpPatch, 5);
        if (st == MH_OK) h.enabled = true;
        return st;
    } else {
        MH_STATUS st = PatchTargetBytes(h.target, h.origBytes.data(), 5);
        if (st == MH_OK) h.enabled = false;
        return st;
    }
}

} // namespace

MH_STATUS WINAPI MH_Initialize(VOID) {
    std::lock_guard<std::mutex> lock(g_mhMutex);
    if (g_mhInitialized) return MH_ERROR_ALREADY_INITIALIZED;
    g_mhInitialized = true;
    return MH_OK;
}

MH_STATUS WINAPI MH_Uninitialize(VOID) {
    std::lock_guard<std::mutex> lock(g_mhMutex);
    if (!g_mhInitialized) return MH_ERROR_NOT_INITIALIZED;
    for (auto& h : g_hooks) {
        if (h.enabled) {
            ApplyEnable(h, false);
        }
    }
    g_hooks.clear();
    for (auto& blk : g_blocks) {
        if (blk.memory) {
            VirtualFree(blk.memory, 0, MEM_RELEASE);
        }
    }
    g_blocks.clear();
    g_mhInitialized = false;
    return MH_OK;
}

MH_STATUS WINAPI MH_CreateHook(LPVOID pTarget, LPVOID pDetour, LPVOID* ppOriginal) {
    std::lock_guard<std::mutex> lock(g_mhMutex);
    if (!g_mhInitialized) return MH_ERROR_NOT_INITIALIZED;
    if (!pTarget || !pDetour) return MH_ERROR_UNSUPPORTED_FUNCTION;
    if (!IsExecutableAddress(pTarget) || !IsExecutableAddress(pDetour)) return MH_ERROR_NOT_EXECUTABLE;

    uint8_t* target = static_cast<uint8_t*>(pTarget);
    for (const auto& existing : g_hooks) {
        if (existing.target == target) return MH_ERROR_ALREADY_CREATED;
    }

    // Decode at least 5 bytes of complete instructions cleanly
    size_t copyLen = 0;
    struct CopySpan {
        size_t srcOff;
        DecodedInsn insn;
    };
    std::vector<CopySpan> spans;

    while (copyLen < 5) {
        DecodedInsn insn = DecodeX86Insn(target + copyLen, 32 - copyLen);
        if (insn.kind == DecodeKind::Unsupported || insn.length == 0) {
            return MH_ERROR_UNSUPPORTED_FUNCTION;
        }
        spans.push_back({ copyLen, insn });
        copyLen += insn.length;
        if (copyLen > 24) return MH_ERROR_UNSUPPORTED_FUNCTION;
    }

    // Allocate 64-byte aligned trampoline slot
    uint8_t* tramp = AllocTrampoline(64);
    if (!tramp) return MH_ERROR_MEMORY_ALLOC;

    size_t trampPos = 0;
    for (const auto& sp : spans) {
        const uint8_t* src = target + sp.srcOff;
        std::memcpy(tramp + trampPos, src, sp.insn.length);
        if (sp.insn.kind == DecodeKind::Rel32Call || sp.insn.kind == DecodeKind::Rel32Jmp) {
            const size_t relOff = sp.insn.opcodeOffset + 1;
            int32_t oldRel = 0;
            std::memcpy(&oldRel, src + relOff, 4);
            const intptr_t absTarget = reinterpret_cast<intptr_t>(src + sp.insn.length) + oldRel;
            const intptr_t newNext = reinterpret_cast<intptr_t>(tramp + trampPos + sp.insn.length);
            const int32_t newRel = static_cast<int32_t>(absTarget - newNext);
            std::memcpy(tramp + trampPos + relOff, &newRel, 4);
        }
        trampPos += sp.insn.length;
    }

    // Append E9 rel32 back to (target + copyLen)
    tramp[trampPos] = 0xE9;
    const int32_t backRel = static_cast<int32_t>(
        reinterpret_cast<intptr_t>(target + copyLen) - reinterpret_cast<intptr_t>(tramp + trampPos + 5));
    std::memcpy(tramp + trampPos + 1, &backRel, 4);
    FlushInstructionCache(GetCurrentProcess(), tramp, 64);

    HookEntry entry{};
    entry.target = target;
    entry.detour = static_cast<uint8_t*>(pDetour);
    entry.trampoline = tramp;
    std::memcpy(entry.origBytes.data(), target, 5);
    entry.enabled = false;
    g_hooks.push_back(entry);

    if (ppOriginal) {
        *ppOriginal = tramp;
    }
    return MH_OK;
}

MH_STATUS WINAPI MH_EnableHook(LPVOID pTarget) {
    std::lock_guard<std::mutex> lock(g_mhMutex);
    if (!g_mhInitialized) return MH_ERROR_NOT_INITIALIZED;
    if (pTarget == MH_ALL_HOOKS) {
        for (auto& h : g_hooks) {
            if (!h.enabled) ApplyEnable(h, true);
        }
        return MH_OK;
    }
    for (auto& h : g_hooks) {
        if (h.target == pTarget) {
            return ApplyEnable(h, true);
        }
    }
    return MH_ERROR_NOT_CREATED;
}

MH_STATUS WINAPI MH_DisableHook(LPVOID pTarget) {
    std::lock_guard<std::mutex> lock(g_mhMutex);
    if (!g_mhInitialized) return MH_ERROR_NOT_INITIALIZED;
    if (pTarget == MH_ALL_HOOKS) {
        for (auto& h : g_hooks) {
            if (h.enabled) ApplyEnable(h, false);
        }
        return MH_OK;
    }
    for (auto& h : g_hooks) {
        if (h.target == pTarget) {
            return ApplyEnable(h, false);
        }
    }
    return MH_ERROR_NOT_CREATED;
}

#endif
