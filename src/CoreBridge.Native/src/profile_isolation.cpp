#include "corebridge/profile_isolation.hpp"
#include "corebridge/minhook_compat.hpp"
#include "corebridge/pe_metadata.hpp"

#include <cstring>
#include <vector>

namespace corebridge {

namespace {

using ShGetFolderPathWFn = HRESULT(WINAPI*)(HWND hwnd, int csidl, HANDLE hToken, DWORD dwFlags, LPWSTR pszPath);

ShGetFolderPathWFn g_origIat = nullptr;
ShGetFolderPathWFn g_origInline = nullptr;
void* g_shell32Proc = nullptr;

bool EnsureDirectoryTreeExists(const std::wstring& dirPath) {
    if (dirPath.empty()) return false;

    DWORD attrs = GetFileAttributesW(dirPath.c_str());
    if (attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0) {
        return true;
    }

    std::wstring current;
    current.reserve(dirPath.size());

    size_t i = 0;
    // Preserve drive prefix (e.g. C:\) or UNC prefix (\\server\share)
    if (dirPath.size() >= 3 && dirPath[1] == L':' && (dirPath[2] == L'\\' || dirPath[2] == L'/')) {
        current = dirPath.substr(0, 3);
        i = 3;
    } else if (dirPath.size() >= 2 && dirPath[0] == L'\\' && dirPath[1] == L'\\') {
        current = L"\\\\";
        i = 2;
    }

    while (i < dirPath.size()) {
        size_t sep = dirPath.find_first_of(L"\\/", i);
        std::wstring part = (sep == std::wstring::npos) ? dirPath.substr(i) : dirPath.substr(i, sep - i);
        if (!part.empty()) {
            if (!current.empty() && current.back() != L'\\' && current.back() != L'/') {
                current.push_back(L'\\');
            }
            current += part;
            if (!CreateDirectoryW(current.c_str(), nullptr)) {
                DWORD err = GetLastError();
                if (err != ERROR_ALREADY_EXISTS) {
                    return false;
                }
            }
        }
        if (sep == std::wstring::npos) break;
        i = sep + 1;
    }

    attrs = GetFileAttributesW(dirPath.c_str());
    return attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0;
}

HRESULT WINAPI Hook_SHGetFolderPathW_Iat(HWND hwnd, int csidl, HANDLE hToken, DWORD dwFlags, LPWSTR pszPath) {
    HRESULT hr = S_OK;
    if (TryRedirectShGetFolderPathW(hwnd, csidl, hToken, dwFlags, pszPath, hr)) {
        return hr;
    }
    if (g_origIat) {
        if (g_origInline && reinterpret_cast<void*>(g_origIat) == g_shell32Proc) {
            return g_origInline(hwnd, csidl, hToken, dwFlags, pszPath);
        }
        return g_origIat(hwnd, csidl, hToken, dwFlags, pszPath);
    }
    return E_FAIL;
}

HRESULT WINAPI Hook_SHGetFolderPathW_Inline(HWND hwnd, int csidl, HANDLE hToken, DWORD dwFlags, LPWSTR pszPath) {
    HRESULT hr = S_OK;
    if (TryRedirectShGetFolderPathW(hwnd, csidl, hToken, dwFlags, pszPath, hr)) {
        return hr;
    }
    if (g_origInline) {
        return g_origInline(hwnd, csidl, hToken, dwFlags, pszPath);
    }
    return E_FAIL;
}

} // namespace

std::wstring GetConfiguredProfileDir() {
    DWORD needed = GetEnvironmentVariableW(L"TS3_COREBRIDGE_PROFILE_DIR", nullptr, 0);
    if (needed == 0) return {};
    std::vector<wchar_t> buf(needed);
    DWORD len = GetEnvironmentVariableW(L"TS3_COREBRIDGE_PROFILE_DIR", buf.data(), needed);
    if (len == 0 || len >= needed) return {};
    std::wstring res(buf.data(), len);
    while (!res.empty() && (res.back() == L'\\' || res.back() == L'/')) {
        if (res.size() == 3 && res[1] == L':') break;
        res.pop_back();
    }
    return res;
}

bool IsProfileIsolationActive() {
    return !GetConfiguredProfileDir().empty();
}

bool TryRedirectShGetFolderPathW(HWND /*hwnd*/, int csidl, HANDLE /*hToken*/, DWORD /*dwFlags*/, LPWSTR pszPath, HRESULT& outHr) {
    const int folderId = csidl & 0x00FF;
    if (folderId != CSIDL_PERSONAL) {
        return false;
    }

    const std::wstring profileDir = GetConfiguredProfileDir();
    if (profileDir.empty()) {
        return false;
    }

    if (!pszPath) {
        outHr = E_INVALIDARG;
        return true;
    }

    if ((csidl & CSIDL_FLAG_CREATE) != 0) {
        EnsureDirectoryTreeExists(profileDir);
    }

    if (profileDir.size() >= MAX_PATH) {
        outHr = HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER);
        return true;
    }

    std::wmemcpy(pszPath, profileDir.c_str(), profileDir.size() + 1);
    outHr = S_OK;
    return true;
}

ProfileIsolationStatus InstallProfileIsolationHooks(HMODULE targetModule) {
    ProfileIsolationStatus status{};
    if (!targetModule) {
        targetModule = GetModuleHandleW(nullptr);
    }

    void* origIatPtr = nullptr;
    if (PatchModuleIat(targetModule, "SHELL32.dll", "SHGetFolderPathW", reinterpret_cast<void*>(&Hook_SHGetFolderPathW_Iat), &origIatPtr)) {
        g_origIat = reinterpret_cast<ShGetFolderPathWFn>(origIatPtr);
        status.iatHookInstalled = true;
    }

    // Best-effort secondary inline detour on shell32.dll!SHGetFolderPathW
    HMODULE hShell32 = GetModuleHandleW(L"shell32.dll");
    if (!hShell32) {
        hShell32 = LoadLibraryW(L"shell32.dll");
    }
    if (hShell32) {
        FARPROC proc = GetProcAddress(hShell32, "SHGetFolderPathW");
        if (proc) {
            g_shell32Proc = reinterpret_cast<void*>(proc);
            void* origInlinePtr = nullptr;
            MH_STATUS createSt = MH_CreateHook(
                reinterpret_cast<LPVOID>(proc),
                reinterpret_cast<LPVOID>(&Hook_SHGetFolderPathW_Inline),
                &origInlinePtr);
            if (createSt == MH_OK) {
                g_origInline = reinterpret_cast<ShGetFolderPathWFn>(origInlinePtr);
                if (MH_EnableHook(reinterpret_cast<LPVOID>(proc)) == MH_OK) {
                    status.inlineHookInstalled = true;
                } else {
                    status.inlineHookSkipped = true;
                }
            } else {
                // Cleanly skip unrecognized API-set/jump-thunk prologues (FF 25, EB, etc.)
                status.inlineHookSkipped = true;
            }
        }
    }

    return status;
}

void UninstallProfileIsolationHooks(HMODULE targetModule) {
    if (!targetModule) {
        targetModule = GetModuleHandleW(nullptr);
    }
    if (g_origIat) {
        PatchModuleIat(targetModule, "SHELL32.dll", "SHGetFolderPathW", reinterpret_cast<void*>(g_origIat), nullptr);
        g_origIat = nullptr;
    }
    if (g_shell32Proc && g_origInline) {
        MH_DisableHook(g_shell32Proc);
        g_origInline = nullptr;
    }
}

} // namespace corebridge
