#pragma once

#include <Windows.h>
#include <cwchar>

namespace corebridge {

inline const char* GameHostName(const wchar_t* path) {
    const auto slash = std::wcsrchr(path, L'\\');
    const auto name = slash ? slash + 1 : path;
    if (_wcsicmp(name, L"TS3W.exe") == 0) return "TS3W.exe";
    if (_wcsicmp(name, L"TS3.exe") == 0) return "TS3.exe";
    return nullptr;
}

inline const char* CurrentGameHost() {
    wchar_t path[MAX_PATH]{};
    const DWORD length = GetModuleFileNameW(nullptr, path, MAX_PATH);
    return length && length < MAX_PATH ? GameHostName(path) : nullptr;
}

} // namespace corebridge
