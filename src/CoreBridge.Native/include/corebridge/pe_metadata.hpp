#pragma once

#include <Windows.h>
#include <cstddef>
#include <cstdint>
#include <string>

namespace corebridge {

// Fast (< 0.1 ms), bounds-checked in-memory PE/CLR metadata parser.
// Reads the ECMA-335 Assembly.Name from an unmapped DLL buffer (e.g. mono_image_open_from_data input).
bool TryReadClrAssemblyName(const uint8_t* data, size_t size, std::string& outAssemblyName);

// Dynamic PE Import Address Table (IAT) hook for loaded modules (32-bit x86).
// Matches targetDllName (case-insensitive) and targetFuncName (by ILT hint/name or resolved proc address).
bool PatchModuleIat(
    HMODULE module,
    const char* targetDllName,
    const char* targetFuncName,
    void* hookFunc,
    void** outOriginalFunc);

} // namespace corebridge
