#include "corebridge/aob_scanner.hpp"

#include <algorithm>
#include <cstring>
#include <sstream>

namespace corebridge {

namespace {

int HexVal(char c) {
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'a' && c <= 'f') return 10 + (c - 'a');
    if (c >= 'A' && c <= 'F') return 10 + (c - 'A');
    return -1;
}

} // namespace

bool ParseAobPattern(std::string_view patternStr, AobPattern& outPattern) {
    outPattern.bytes.clear();
    outPattern.mask.clear();

    size_t i = 0;
    const size_t n = patternStr.size();
    while (i < n) {
        while (i < n && (patternStr[i] == ' ' || patternStr[i] == '\t' || patternStr[i] == '\r' || patternStr[i] == '\n')) {
            ++i;
        }
        if (i >= n) break;

        if (patternStr[i] == '?') {
            outPattern.bytes.push_back(0);
            outPattern.mask.push_back(0);
            ++i;
            if (i < n && patternStr[i] == '?') ++i;
            continue;
        }

        if (i + 1 >= n) return false;
        int hi = HexVal(patternStr[i]);
        int lo = HexVal(patternStr[i + 1]);
        if (hi < 0 || lo < 0) return false;

        outPattern.bytes.push_back(static_cast<uint8_t>((hi << 4) | lo));
        outPattern.mask.push_back(1);
        i += 2;
    }

    return !outPattern.bytes.empty();
}

std::vector<const uint8_t*> FindPatternAll(const uint8_t* base, size_t size, std::string_view patternStr) {
    std::vector<const uint8_t*> hits;
    if (!base || size == 0) return hits;

    AobPattern pat;
    if (!ParseAobPattern(patternStr, pat)) return hits;

    const size_t patLen = pat.bytes.size();
    if (patLen > size) return hits;

    // Anchor on the first non-wildcard byte for fast scanning.
    size_t anchorIdx = patLen;
    for (size_t i = 0; i < patLen; ++i) {
        if (pat.mask[i] != 0) {
            anchorIdx = i;
            break;
        }
    }

    const size_t lastStart = size - patLen;
    if (anchorIdx == patLen) {
        for (size_t pos = 0; pos <= lastStart; ++pos) {
            hits.push_back(base + pos);
        }
        return hits;
    }

    const uint8_t anchorByte = pat.bytes[anchorIdx];
    const uint8_t* cur = base + anchorIdx;
    const uint8_t* endAnchor = base + lastStart + anchorIdx + 1;

    while (cur < endAnchor) {
        const void* found = std::memchr(cur, anchorByte, static_cast<size_t>(endAnchor - cur));
        if (!found) break;

        const uint8_t* anchorPtr = static_cast<const uint8_t*>(found);
        const uint8_t* candidate = anchorPtr - anchorIdx;

        bool match = true;
        for (size_t j = 0; j < patLen; ++j) {
            if (pat.mask[j] && candidate[j] != pat.bytes[j]) {
                match = false;
                break;
            }
        }
        if (match) {
            hits.push_back(candidate);
        }
        cur = anchorPtr + 1;
    }

    return hits;
}

const uint8_t* FindPatternUnique(const uint8_t* base, size_t size, std::string_view patternStr, size_t* outHitCount) {
    auto hits = FindPatternAll(base, size, patternStr);
    if (outHitCount) {
        *outHitCount = hits.size();
    }
    if (hits.size() == 1) {
        return hits[0];
    }
    return nullptr;
}

bool GetLoadedModuleSection(HMODULE module, const char* sectionName, SectionRange& outRange) {
    outRange = {};
    if (!module || !sectionName) return false;

    const auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(module);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return false;

    const auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS32*>(
        reinterpret_cast<const uint8_t*>(module) + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return false;

    const IMAGE_SECTION_HEADER* sec = IMAGE_FIRST_SECTION(nt);
    const size_t nameLen = std::strlen(sectionName);

    for (WORD i = 0; i < nt->FileHeader.NumberOfSections; ++i) {
        char buf[9] = {};
        std::memcpy(buf, sec[i].Name, 8);
        if (nameLen <= 8 && std::strcmp(buf, sectionName) == 0) {
            const uint8_t* base = reinterpret_cast<const uint8_t*>(module) + sec[i].VirtualAddress;
            const size_t vsize = sec[i].Misc.VirtualSize ? sec[i].Misc.VirtualSize : sec[i].SizeOfRawData;
            outRange.base = base;
            outRange.size = vsize;
            outRange.virtualBase = reinterpret_cast<uintptr_t>(base);
            return vsize > 0;
        }
    }
    return false;
}

bool GetPeFileSection(const uint8_t* fileBytes, size_t fileSize, const char* sectionName, SectionRange& outRange) {
    outRange = {};
    if (!fileBytes || fileSize < sizeof(IMAGE_DOS_HEADER) || !sectionName) return false;

    const auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(fileBytes);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return false;
    if (dos->e_lfanew <= 0 || static_cast<size_t>(dos->e_lfanew) + sizeof(IMAGE_NT_HEADERS32) > fileSize) {
        return false;
    }

    const auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS32*>(fileBytes + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return false;

    const size_t firstSecOffset = static_cast<size_t>(dos->e_lfanew) +
        FIELD_OFFSET(IMAGE_NT_HEADERS32, OptionalHeader) + nt->FileHeader.SizeOfOptionalHeader;
    const size_t secTableBytes = static_cast<size_t>(nt->FileHeader.NumberOfSections) * sizeof(IMAGE_SECTION_HEADER);
    if (firstSecOffset + secTableBytes > fileSize) return false;

    const auto* sec = reinterpret_cast<const IMAGE_SECTION_HEADER*>(fileBytes + firstSecOffset);
    const size_t nameLen = std::strlen(sectionName);

    for (WORD i = 0; i < nt->FileHeader.NumberOfSections; ++i) {
        char buf[9] = {};
        std::memcpy(buf, sec[i].Name, 8);
        if (nameLen <= 8 && std::strcmp(buf, sectionName) == 0) {
            const size_t rawOff = sec[i].PointerToRawData;
            const size_t rawSz = sec[i].SizeOfRawData;
            if (rawOff > fileSize || rawSz > fileSize - rawOff) return false;
            outRange.base = fileBytes + rawOff;
            outRange.size = rawSz;
            outRange.virtualBase = static_cast<uintptr_t>(nt->OptionalHeader.ImageBase) + sec[i].VirtualAddress;
            return rawSz > 0;
        }
    }
    return false;
}

const uint8_t* ResolveRel32Jump(const uint8_t* matchPtr, size_t matchSize, size_t instructionOffset) {
    if (!matchPtr || instructionOffset + 5 > matchSize) return nullptr;
    if (matchPtr[instructionOffset] != 0xE9 && matchPtr[instructionOffset] != 0xE8) return nullptr;

    int32_t rel32 = 0;
    std::memcpy(&rel32, matchPtr + instructionOffset + 1, sizeof(int32_t));
    const uintptr_t nextIp = reinterpret_cast<uintptr_t>(matchPtr) + instructionOffset + 5;
    const uintptr_t target = static_cast<uintptr_t>(static_cast<intptr_t>(nextIp) + static_cast<intptr_t>(rel32));
    return reinterpret_cast<const uint8_t*>(target);
}

bool ResolveMonoTargetsInSection(const uint8_t* textBase, size_t textSize, MonoTargets& outTargets, std::string* outDiag) {
    outTargets = {};
    if (!textBase || textSize == 0) {
        if (outDiag) *outDiag = "Empty .text section";
        return false;
    }

    size_t openHits = 0;
    const uint8_t* openMatch = FindPatternUnique(textBase, textSize, kAobMonoImageOpenFromData, &openHits);

    size_t icallHits = 0;
    const uint8_t* icallMatch = FindPatternUnique(textBase, textSize, kAobMonoAddInternalCall, &icallHits);

    size_t gcHits = 0;
    const uint8_t* gcMatch = FindPatternUnique(textBase, textSize, kAobVesIcallGcGetTotalMemory, &gcHits);

    const uint8_t* gcUsedPtr = nullptr;
    if (gcMatch && static_cast<size_t>((textBase + textSize) - gcMatch) >= 26) {
        // E9 rel32 at offset +21 inside ves_icall_System_GC_GetTotalMemory
        gcUsedPtr = ResolveRel32Jump(gcMatch, 26, 21);
    }

    if (outDiag) {
        std::ostringstream oss;
        oss << "mono_image_open_from_data hits=" << openHits
            << ", mono_add_internal_call hits=" << icallHits
            << ", ves_icall_System_GC_GetTotalMemory hits=" << gcHits;
        *outDiag = oss.str();
    }

    if (!openMatch || !icallMatch || !gcMatch || !gcUsedPtr) {
        return false;
    }

    outTargets.monoImageOpenFromData = reinterpret_cast<MonoTargets::MonoImageOpenFromDataFn>(const_cast<uint8_t*>(openMatch));
    outTargets.monoAddInternalCall = reinterpret_cast<MonoTargets::MonoAddInternalCallFn>(const_cast<uint8_t*>(icallMatch));
    outTargets.vesIcallGcGetTotalMemory = const_cast<uint8_t*>(gcMatch);
    outTargets.monoGcGetUsedSize = reinterpret_cast<MonoTargets::MonoGcGetUsedSizeFn>(const_cast<uint8_t*>(gcUsedPtr));
    return true;
}

bool ResolveMonoTargetsForModule(HMODULE module, MonoTargets& outTargets, std::string* outDiag) {
    SectionRange text{};
    if (!GetLoadedModuleSection(module, ".text", text)) {
        if (outDiag) *outDiag = "Failed to locate .text section in target module";
        return false;
    }
    return ResolveMonoTargetsInSection(text.base, text.size, outTargets, outDiag);
}

} // namespace corebridge
