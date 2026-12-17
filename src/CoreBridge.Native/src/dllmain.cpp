#include "corebridge/aob_scanner.hpp"
#include "corebridge/minhook_compat.hpp"
#include "corebridge/patch_bridge.hpp"
#include "corebridge/pe_metadata.hpp"
#include "corebridge/profile_isolation.hpp"
#include "corebridge/telemetry.hpp"
#include "game_host.hpp"

#include <Windows.h>
#include <atomic>
#include <cstring>
#include <sstream>
#include <string>
#include <vector>

namespace {

std::atomic<bool> g_attachClaimed{ false };
std::atomic<bool> g_initialized{ false };
HANDLE g_singleInstanceMutex = nullptr;
HANDLE g_initThread = nullptr;

std::string WideToUtf8(const std::wstring& w) {
    if (w.empty()) return {};
    int needed = WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()), nullptr, 0, nullptr, nullptr);
    if (needed <= 0) return {};
    std::string s(static_cast<size_t>(needed), '\0');
    WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()), s.data(), needed, nullptr, nullptr);
    return s;
}

std::string GetEnvUtf8(const wchar_t* name, const char* fallback) {
    DWORD needed = GetEnvironmentVariableW(name, nullptr, 0);
    if (needed == 0) return fallback ? std::string(fallback) : std::string();
    std::vector<wchar_t> buf(needed);
    DWORD len = GetEnvironmentVariableW(name, buf.data(), needed);
    if (len == 0 || len >= needed) return fallback ? std::string(fallback) : std::string();
    return WideToUtf8(std::wstring(buf.data(), len));
}

int64_t GetCurrentUnixMs() {
    FILETIME ft{};
    GetSystemTimeAsFileTime(&ft);
    ULARGE_INTEGER uli{};
    uli.LowPart = ft.dwLowDateTime;
    uli.HighPart = ft.dwHighDateTime;
    constexpr uint64_t kEpochDiff100Ns = 116444736000000000ULL;
    if (uli.QuadPart < kEpochDiff100Ns) return 0;
    return static_cast<int64_t>((uli.QuadPart - kEpochDiff100Ns) / 10000ULL);
}

uint32_t DetectCoexistenceFlags() {
    uint32_t flags = 0;
    if (GetModuleHandleA("ApexRadiance.asi") != nullptr) flags |= corebridge::kSessionFlagApexRadiance;
    if (GetModuleHandleA("TS3Patch.asi") != nullptr) flags |= corebridge::kSessionFlagSmoothPatch;
    if (GetModuleHandleA("MonoPatcher.asi") != nullptr) flags |= corebridge::kSessionFlagMonoPatcher;
    if (corebridge::IsProfileIsolationActive()) flags |= corebridge::kSessionFlagProfileIsolated;
    return flags;
}

DWORD WINAPI CoreBridgeInitWorker(LPVOID param) {
    const char* host = corebridge::CurrentGameHost();
    if (!host) return 0;
    HMODULE selfMod = static_cast<HMODULE>(param);

    MH_Initialize();

    HMODULE hostExe = GetModuleHandleW(nullptr);
    corebridge::ProfileIsolationStatus isoStatus = corebridge::InstallProfileIsolationHooks(hostExe);
    corebridge::PatchBridgeConfig cfg = corebridge::ResolvePatchBridgeConfig(selfMod);

    corebridge::SessionMetaConfig meta{};
    meta.pid = GetCurrentProcessId();
    meta.qpcFrequency = corebridge::GetQpcFrequencyValue();
    meta.sessionStartUnixMs = GetCurrentUnixMs();
    meta.flags = DetectCoexistenceFlags();
    meta.profileName = GetEnvUtf8(L"TS3_COREBRIDGE_PROFILE_NAME", "default");
    meta.worldName = GetEnvUtf8(L"TS3_COREBRIDGE_WORLD_NAME", "");

    corebridge::InitTelemetry(meta, &corebridge::SafeGetMonoUsedBytes);

    corebridge::MonoTargets targets{};
    std::string aobDiag;
    const bool aobOk = corebridge::ResolveMonoTargetsForModule(hostExe, targets, &aobDiag);
    bool hookOk = false;
    if (aobOk) {
        hookOk = corebridge::InstallMonoPreloadHook(targets, cfg);
    }

    std::ostringstream oss;
    oss << "CoreBridge.Native initialized: pid=" << meta.pid
        << " host=" << host
        << " flags=0x" << std::hex << meta.flags << std::dec
        << " iatIso=" << (isoStatus.iatHookInstalled ? "1" : "0")
        << " inlineIso=" << (isoStatus.inlineHookInstalled ? "1" : (isoStatus.inlineHookSkipped ? "skipped" : "0"))
        << " aobOk=" << (aobOk ? "1" : "0")
        << " monoHook=" << (hookOk ? "1" : "0")
        << " [" << aobDiag << "]";
    corebridge::LogNativeMessage(cfg.cacheDir, oss.str());

    g_initialized.store(true, std::memory_order_release);
    return 0;
}

} // namespace

// Clean diagnostic / offline test-callable C exports
extern "C" {

int __cdecl CoreBridge_GetAbiVersion() {
    return 1;
}

int __cdecl CoreBridge_FindAobInBuffer(
    const uint8_t* buffer,
    uint32_t bufferSize,
    const char* pattern,
    uint32_t* outFirstOffset,
    uint32_t* outHitCount) {
    if (!buffer || bufferSize == 0 || !pattern) return 0;
    auto hits = corebridge::FindPatternAll(buffer, bufferSize, pattern);
    if (outHitCount) *outHitCount = static_cast<uint32_t>(hits.size());
    if (outFirstOffset) {
        *outFirstOffset = hits.empty() ? 0u : static_cast<uint32_t>(hits[0] - buffer);
    }
    return hits.size() == 1 ? 1 : 0;
}

int __cdecl CoreBridge_ReadClrAssemblyName(
    const uint8_t* buffer,
    uint32_t bufferSize,
    char* outName,
    uint32_t outCapacity) {
    if (!buffer || bufferSize == 0 || !outName || outCapacity == 0) return 0;
    std::string name;
    if (!corebridge::TryReadClrAssemblyName(buffer, bufferSize, name)) return 0;
    if (name.size() + 1 > outCapacity) return 0;
    std::memcpy(outName, name.c_str(), name.size() + 1);
    return 1;
}

HRESULT __stdcall CoreBridge_TestRedirectShGetFolderPathW(
    HWND hwnd,
    int csidl,
    HANDLE hToken,
    DWORD dwFlags,
    LPWSTR pszPath) {
    HRESULT hr = E_NOTIMPL;
    if (corebridge::TryRedirectShGetFolderPathW(hwnd, csidl, hToken, dwFlags, pszPath, hr)) {
        return hr;
    }
    return S_FALSE;
}

} // extern "C"

BOOL APIENTRY DllMain(HMODULE hModule, DWORD ulReasonForCall, LPVOID lpReserved) {
    if (ulReasonForCall == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(hModule);

        if (g_attachClaimed.exchange(true, std::memory_order_acq_rel)) {
            return TRUE;
        }

        wchar_t mutexName[128]{};
        wsprintfW(mutexName, L"Local\\TS3CoreBridgeNative_%lu", GetCurrentProcessId());
        HANDLE hMutex = CreateMutexW(nullptr, FALSE, mutexName);
        if (hMutex == nullptr || GetLastError() == ERROR_ALREADY_EXISTS) {
            if (hMutex) CloseHandle(hMutex);
            return TRUE;
        }
        g_singleInstanceMutex = hMutex;

        // Spawn initialization off a worker thread — never block or load DLLs under Loader Lock.
        g_initThread = CreateThread(nullptr, 0, CoreBridgeInitWorker, hModule, 0, nullptr);
    } else if (ulReasonForCall == DLL_PROCESS_DETACH) {
        if (lpReserved == nullptr) {
            if (g_initThread) {
                WaitForSingleObject(g_initThread, 3000);
                CloseHandle(g_initThread);
                g_initThread = nullptr;
            }
            if (g_initialized.load(std::memory_order_acquire)) {
                corebridge::UninstallMonoPreloadHook();
                corebridge::UninstallProfileIsolationHooks(GetModuleHandleW(nullptr));
                corebridge::ShutdownTelemetry();
                MH_Uninitialize();
            }
            if (g_singleInstanceMutex) {
                CloseHandle(g_singleInstanceMutex);
                g_singleInstanceMutex = nullptr;
            }
        }
    }
    return TRUE;
}
