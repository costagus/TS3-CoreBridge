#pragma once

#include <Windows.h>
#include <ShlObj.h>
#include <string>

namespace corebridge {

struct ProfileIsolationStatus {
    bool iatHookInstalled = false;
    bool inlineHookInstalled = false;
    bool inlineHookSkipped = false;
};

// Pure testable handler for SHGetFolderPathW redirection.
// Returns true if redirected (with outHr set to S_OK or error HRESULT); returns false to delegate to original.
bool TryRedirectShGetFolderPathW(HWND hwnd, int csidl, HANDLE hToken, DWORD dwFlags, LPWSTR pszPath, HRESULT& outHr);

// Installs authoritative IAT hook on targetModule (typically GetModuleHandleW(nullptr)) for SHELL32.dll!SHGetFolderPathW,
// plus best-effort secondary inline detour on shell32.dll!SHGetFolderPathW (safely skipped if unrelocatable).
ProfileIsolationStatus InstallProfileIsolationHooks(HMODULE targetModule);

// Unhooks IAT and inline detour (primarily for clean test teardown).
void UninstallProfileIsolationHooks(HMODULE targetModule);

bool IsProfileIsolationActive();
std::wstring GetConfiguredProfileDir();

} // namespace corebridge
