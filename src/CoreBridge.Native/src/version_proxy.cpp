#include "game_host.hpp"
#include <atomic>
#include <string>

namespace {

constexpr size_t kExportCount = 17;

const char* const kExportNames[kExportCount] = {
    "GetFileVersionInfoA",
    "GetFileVersionInfoByHandle",
    "GetFileVersionInfoExA",
    "GetFileVersionInfoExW",
    "GetFileVersionInfoSizeA",
    "GetFileVersionInfoSizeExA",
    "GetFileVersionInfoSizeExW",
    "GetFileVersionInfoSizeW",
    "GetFileVersionInfoW",
    "VerFindFileA",
    "VerFindFileW",
    "VerInstallFileA",
    "VerInstallFileW",
    "VerLanguageNameA",
    "VerLanguageNameW",
    "VerQueryValueA",
    "VerQueryValueW",
};

INIT_ONCE g_initOnce = INIT_ONCE_STATIC_INIT;
HMODULE g_realVersionDll = nullptr;
std::atomic<bool> g_asiLoaded{ false };

BOOL CALLBACK InitRealVersionCallback(PINIT_ONCE, PVOID, PVOID*);

} // namespace

extern "C" {
FARPROC g_versionProcs[kExportCount] = {};

void __stdcall EnsureRealVersionLoaded() {
    InitOnceExecuteOnce(&g_initOnce, InitRealVersionCallback, nullptr, nullptr);
}
} // extern "C"

namespace {

BOOL CALLBACK InitRealVersionCallback(PINIT_ONCE, PVOID, PVOID*) {
    wchar_t sysDir[MAX_PATH]{};
    UINT len = GetSystemWow64DirectoryW(sysDir, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) {
        len = GetSystemDirectoryW(sysDir, MAX_PATH);
    }
    if (len > 0 && len < MAX_PATH) {
        std::wstring realPath(sysDir, len);
        if (realPath.back() != L'\\') realPath.push_back(L'\\');
        realPath += L"version.dll";
        g_realVersionDll = LoadLibraryW(realPath.c_str());
    }
    if (g_realVersionDll) {
        for (size_t i = 0; i < kExportCount; ++i) {
            g_versionProcs[i] = GetProcAddress(g_realVersionDll, kExportNames[i]);
        }
    }
    return TRUE;
}

DWORD WINAPI LoadCoreBridgeAsiWorker(LPVOID param) {
    EnsureRealVersionLoaded();

    // Launchers in Game\Bin also import version.dll.
    if (!corebridge::CurrentGameHost() || g_asiLoaded.exchange(true, std::memory_order_acq_rel)) {
        return 0;
    }

    HMODULE selfMod = static_cast<HMODULE>(param);
    wchar_t selfPath[MAX_PATH]{};
    DWORD n = GetModuleFileNameW(selfMod, selfPath, MAX_PATH);
    if (n > 0 && n < MAX_PATH) {
        std::wstring dir(selfPath, n);
        size_t slash = dir.find_last_of(L"\\/");
        if (slash != std::wstring::npos) {
            std::wstring asiPath = dir.substr(0, slash + 1) + L"CoreBridge.Native.asi";
            if (GetFileAttributesW(asiPath.c_str()) != INVALID_FILE_ATTRIBUTES) {
                LoadLibraryW(asiPath.c_str());
            }
        }
    }
    return 0;
}

} // namespace

extern "C" __declspec(naked) void CommonVersionProxyDispatch() {
    __asm {
        mov eax, [esp]
        mov eax, dword ptr [g_versionProcs + eax * 4]
        test eax, eax
        jnz ready
        push ecx
        push edx
        call EnsureRealVersionLoaded
        pop edx
        pop ecx
        mov eax, [esp]
        mov eax, dword ptr [g_versionProcs + eax * 4]
    ready:
        add esp, 4
        test eax, eax
        jz fail
        jmp eax
    fail:
        xor eax, eax
        ret
    }
}

#define DEFINE_VERSION_PROXY_STUB(idx, name) \
    extern "C" __declspec(naked) void Proxy_##name() { \
        __asm push (idx) __asm jmp CommonVersionProxyDispatch \
    }

DEFINE_VERSION_PROXY_STUB(0, GetFileVersionInfoA)
DEFINE_VERSION_PROXY_STUB(1, GetFileVersionInfoByHandle)
DEFINE_VERSION_PROXY_STUB(2, GetFileVersionInfoExA)
DEFINE_VERSION_PROXY_STUB(3, GetFileVersionInfoExW)
DEFINE_VERSION_PROXY_STUB(4, GetFileVersionInfoSizeA)
DEFINE_VERSION_PROXY_STUB(5, GetFileVersionInfoSizeExA)
DEFINE_VERSION_PROXY_STUB(6, GetFileVersionInfoSizeExW)
DEFINE_VERSION_PROXY_STUB(7, GetFileVersionInfoSizeW)
DEFINE_VERSION_PROXY_STUB(8, GetFileVersionInfoW)
DEFINE_VERSION_PROXY_STUB(9, VerFindFileA)
DEFINE_VERSION_PROXY_STUB(10, VerFindFileW)
DEFINE_VERSION_PROXY_STUB(11, VerInstallFileA)
DEFINE_VERSION_PROXY_STUB(12, VerInstallFileW)
DEFINE_VERSION_PROXY_STUB(13, VerLanguageNameA)
DEFINE_VERSION_PROXY_STUB(14, VerLanguageNameW)
DEFINE_VERSION_PROXY_STUB(15, VerQueryValueA)
DEFINE_VERSION_PROXY_STUB(16, VerQueryValueW)

BOOL APIENTRY DllMain(HMODULE hModule, DWORD ulReasonForCall, LPVOID /*lpReserved*/) {
    if (ulReasonForCall == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(hModule);
        // Never call LoadLibraryW or blocking I/O under Windows Loader Lock:
        // offload CoreBridge.Native.asi loading to a worker thread.
        HANDLE hThread = CreateThread(nullptr, 0, LoadCoreBridgeAsiWorker, hModule, 0, nullptr);
        if (hThread) {
            CloseHandle(hThread);
        }
    }
    return TRUE;
}
