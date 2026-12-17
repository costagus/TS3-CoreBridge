#pragma once

#include <Windows.h>
#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace corebridge {

struct SectionRange {
    const uint8_t* base = nullptr;
    size_t size = 0;
    uintptr_t virtualBase = 0;
};

struct AobPattern {
    std::vector<uint8_t> bytes;
    std::vector<uint8_t> mask; // 1 = exact match, 0 = wildcard ('??')
};

struct MonoTargets {
    using MonoImageOpenFromDataFn = void*(__cdecl*)(char* data, uint32_t data_len, int need_copy, int* status);
    using MonoAddInternalCallFn = void(__cdecl*)(const char* name, const void* method);
    using MonoGcGetUsedSizeFn = int64_t(__cdecl*)();

    MonoImageOpenFromDataFn monoImageOpenFromData = nullptr;
    MonoAddInternalCallFn monoAddInternalCall = nullptr;
    void* vesIcallGcGetTotalMemory = nullptr;
    MonoGcGetUsedSizeFn monoGcGetUsedSize = nullptr;
};

bool ParseAobPattern(std::string_view patternStr, AobPattern& outPattern);

std::vector<const uint8_t*> FindPatternAll(const uint8_t* base, size_t size, std::string_view patternStr);
const uint8_t* FindPatternUnique(const uint8_t* base, size_t size, std::string_view patternStr, size_t* outHitCount = nullptr);

// Dynamically locates a named section (e.g., ".text") in a loaded module.
bool GetLoadedModuleSection(HMODULE module, const char* sectionName, SectionRange& outRange);

// Dynamically locates a named section in a raw PE file buffer on disk.
bool GetPeFileSection(const uint8_t* fileBytes, size_t fileSize, const char* sectionName, SectionRange& outRange);

// Resolves E9 rel32 jump target at instructionOffset inside matchPtr:
// target = (matchPtr + instructionOffset + 5) + *(const int32_t*)(matchPtr + instructionOffset + 1)
const uint8_t* ResolveRel32Jump(const uint8_t* matchPtr, size_t matchSize, size_t instructionOffset);

// Canonical AOB pattern strings (TS3 1.67 + 1.69 verified)
inline constexpr const char* kAobMonoImageOpenFromData =
    "8B 44 24 10 8B 4C 24 0C 8B 54 24 08 6A 00 50 8B 44 24 0C 51 52 50 E8 ?? ?? ?? ?? 83 C4 14 C3";

inline constexpr const char* kAobMonoAddInternalCall =
    "E8 ?? ?? ?? ?? 8B 44 24 08 8B 4C 24 04 6A 00 50 51 E8 ?? ?? ?? ?? 8B 15 ?? ?? ?? ?? 83 C4 04 50 52 E8 ?? ?? ?? ?? 83 C4 10 E9 ?? ?? ?? ??";

inline constexpr const char* kAobVesIcallGcGetTotalMemory =
    "80 7C 24 04 00 74 0E E8 ?? ?? ?? ?? 50 E8 ?? ?? ?? ?? 83 C4 04 E9 ?? ?? ?? ??";

bool ResolveMonoTargetsInSection(const uint8_t* textBase, size_t textSize, MonoTargets& outTargets, std::string* outDiag = nullptr);
bool ResolveMonoTargetsForModule(HMODULE module, MonoTargets& outTargets, std::string* outDiag = nullptr);

} // namespace corebridge
