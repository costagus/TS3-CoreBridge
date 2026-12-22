#include "corebridge/patch_bridge.hpp"
#include "corebridge/crypto_hash.hpp"
#include "corebridge/intro_movies.hpp"
#include "corebridge/minhook_compat.hpp"
#include "corebridge/pe_metadata.hpp"
#include "corebridge/telemetry.hpp"

#include <atomic>
#include <cstring>
#include <mutex>
#include <sstream>
#include <vector>

namespace corebridge {

namespace {

MonoTargets g_targets{};
MonoTargets::MonoImageOpenFromDataFn g_origMonoImageOpenFromData = nullptr;
PatchBridgeConfig g_config{};
PatchManifestInfo g_manifest{};

std::once_flag g_icallOnce;
std::atomic<bool> g_monoInitialized{ false };
std::mutex g_logMutex;
std::mutex g_patcherMutex;

std::wstring GetEnvVarW(const wchar_t* name) {
    DWORD needed = GetEnvironmentVariableW(name, nullptr, 0);
    if (needed == 0) return {};
    std::vector<wchar_t> buf(needed);
    DWORD len = GetEnvironmentVariableW(name, buf.data(), needed);
    if (len == 0 || len >= needed) return {};
    return std::wstring(buf.data(), len);
}

std::wstring Utf8ToWide(const std::string& s) {
    if (s.empty()) return {};
    int needed = MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()), nullptr, 0);
    if (needed <= 0) return {};
    std::wstring w(static_cast<size_t>(needed), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()), w.data(), needed);
    return w;
}

bool FileExistsW(const std::wstring& path) {
    DWORD attrs = GetFileAttributesW(path.c_str());
    return attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) == 0;
}

bool EnsureDirRecursiveW(const std::wstring& dirPath) {
    if (dirPath.empty()) return false;
    DWORD attrs = GetFileAttributesW(dirPath.c_str());
    if (attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0) return true;

    std::wstring cur;
    size_t i = 0;
    if (dirPath.size() >= 3 && dirPath[1] == L':' && (dirPath[2] == L'\\' || dirPath[2] == L'/')) {
        cur = dirPath.substr(0, 3);
        i = 3;
    } else if (dirPath.size() >= 2 && dirPath[0] == L'\\' && dirPath[1] == L'\\') {
        cur = L"\\\\";
        i = 2;
    }

    while (i < dirPath.size()) {
        size_t sep = dirPath.find_first_of(L"\\/", i);
        std::wstring part = (sep == std::wstring::npos) ? dirPath.substr(i) : dirPath.substr(i, sep - i);
        if (!part.empty()) {
            if (!cur.empty() && cur.back() != L'\\' && cur.back() != L'/') cur.push_back(L'\\');
            cur += part;
            if (!CreateDirectoryW(cur.c_str(), nullptr)) {
                if (GetLastError() != ERROR_ALREADY_EXISTS) return false;
            }
        }
        if (sep == std::wstring::npos) break;
        i = sep + 1;
    }
    attrs = GetFileAttributesW(dirPath.c_str());
    return attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0;
}

bool ReadFileBytesW(const std::wstring& path, std::vector<uint8_t>& outBytes) {
    outBytes.clear();
    HANDLE hFile = CreateFileW(
        path.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL | FILE_FLAG_SEQUENTIAL_SCAN,
        nullptr);
    if (hFile == INVALID_HANDLE_VALUE) return false;

    LARGE_INTEGER sz{};
    if (!GetFileSizeEx(hFile, &sz) || sz.QuadPart <= 0 || sz.QuadPart > 256LL * 1024LL * 1024LL) {
        CloseHandle(hFile);
        return false;
    }

    const size_t fileBytes = static_cast<size_t>(sz.QuadPart);
    std::vector<uint8_t> buf(fileBytes);
    size_t total = 0;
    while (total < fileBytes) {
        DWORD readChunk = 0;
        if (!ReadFile(hFile, buf.data() + total, static_cast<DWORD>(fileBytes - total), &readChunk, nullptr) || readChunk == 0) {
            CloseHandle(hFile);
            return false;
        }
        total += readChunk;
    }
    CloseHandle(hFile);
    outBytes = std::move(buf);
    return true;
}

bool WriteFileBytesW(const std::wstring& path, const uint8_t* data, size_t size) {
    HANDLE hFile = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (hFile == INVALID_HANDLE_VALUE) return false;

    size_t written = 0;
    while (written < size) {
        DWORD chunk = 0;
        if (!WriteFile(hFile, data + written, static_cast<DWORD>(size - written), &chunk, nullptr) || chunk == 0) {
            CloseHandle(hFile);
            return false;
        }
        written += chunk;
    }
    CloseHandle(hFile);
    return true;
}

bool LooksLikeValidPe(const std::vector<uint8_t>& bytes) {
    return bytes.size() >= 64 && bytes[0] == 'M' && bytes[1] == 'Z';
}

// ============================================================================
// 7 InternalCalls (__cdecl, strictly primitive/pointer types, x86 Mono 2.x)
// ============================================================================

int64_t __cdecl ICall_QpcNowTicks() {
    return GetQpcNowTicks();
}

int64_t __cdecl ICall_QpcFrequency() {
    return GetQpcFrequencyValue();
}

int32_t __cdecl ICall_IsProfilerEnabled() {
    return IsTelemetryProfilerEnabled() ? 1 : 0;
}

void __cdecl ICall_EmitProfileSample(uint32_t probeId, int64_t startTicks, int64_t endTicks, uint64_t tag, uint32_t flags) {
    RecordProfileSample(probeId, startTicks, endTicks, tag, flags);
}

void __cdecl ICall_EmitRouteEvent(uint32_t eventKind, uint32_t resultType, int64_t durationTicks, uint64_t actorId, uint64_t lotId, uint32_t flags) {
    RecordRouteEvent(eventKind, resultType, durationTicks, actorId, lotId, flags);
}

void __cdecl ICall_EmitFrameTick(int64_t simTickCount, int64_t qpcTicks) {
    RecordFrameTick(simTickCount, qpcTicks);
}

void __cdecl ICall_GetProcessMemoryStats32(
    uint32_t* outTotalVaKb,
    uint32_t* outCommittedVaKb,
    uint32_t* outLargestFreeKb,
    uint32_t* outTotalFreeKb,
    int64_t* outMonoUsedBytes) {
    MeasureProcessMemoryStats32(
        outTotalVaKb,
        outCommittedVaKb,
        outLargestFreeKb,
        outTotalFreeKb,
        outMonoUsedBytes,
        &SafeGetMonoUsedBytes);
}

void RegisterInternalCalls(const std::string& triggerAsm) {
    if (!g_targets.monoAddInternalCall) return;

    struct ICallEntry {
        const char* methodName;
        const void* fn;
    };

    static const ICallEntry kEntries[] = {
        { "QpcNowTicks", reinterpret_cast<const void*>(&ICall_QpcNowTicks) },
        { "QpcFrequency", reinterpret_cast<const void*>(&ICall_QpcFrequency) },
        { "IsProfilerEnabled", reinterpret_cast<const void*>(&ICall_IsProfilerEnabled) },
        { "EmitProfileSample", reinterpret_cast<const void*>(&ICall_EmitProfileSample) },
        { "EmitRouteEvent", reinterpret_cast<const void*>(&ICall_EmitRouteEvent) },
        { "EmitFrameTick", reinterpret_cast<const void*>(&ICall_EmitFrameTick) },
        { "GetProcessMemoryStats32", reinterpret_cast<const void*>(&ICall_GetProcessMemoryStats32) },
    };

    static const char* kNamespaces[] = {
        "CoreBridge.Injected.NativeStub::",
        "CoreBridge.Managed.NativeBridge::",
    };

    for (const char* ns : kNamespaces) {
        for (const auto& entry : kEntries) {
            std::string fullName = std::string(ns) + entry.methodName;
            g_targets.monoAddInternalCall(fullName.c_str(), entry.fn);
        }
    }

    bool firstTime = !g_monoInitialized.exchange(true, std::memory_order_acq_rel);
    if (firstTime) {
        LogNativeMessage(g_config.cacheDir, "INFO: Registered 14 CoreBridge InternalCalls (trigger=" + triggerAsm + ")");
    }
}

bool IsBclAssemblyName(const std::string& name) {
    return _stricmp(name.c_str(), "mscorlib") == 0
        || _stricmp(name.c_str(), "System") == 0
        || _stricmp(name.c_str(), "System.Xml") == 0;
}

bool RunPatcherCommand(const std::wstring& arguments, DWORD& outExitCode) {
    outExitCode = static_cast<DWORD>(-1);
    if (!FileExistsW(g_config.patcherExePath)) return false;
    std::wstring cmdLine = L"\"" + g_config.patcherExePath + L"\" " + arguments;
    std::vector<wchar_t> cmdBuf(cmdLine.begin(), cmdLine.end());
    cmdBuf.push_back(L'\0');

    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};

    if (!CreateProcessW(
            g_config.patcherExePath.c_str(),
            cmdBuf.data(),
            nullptr,
            nullptr,
            FALSE,
            CREATE_NO_WINDOW,
            nullptr,
            g_config.nativeDir.empty() ? nullptr : g_config.nativeDir.c_str(),
            &si,
            &pi)) {
        return false;
    }

    DWORD waitRes = WaitForSingleObject(pi.hProcess, 15000);
    bool ok = false;
    if (waitRes == WAIT_OBJECT_0) {
        if (GetExitCodeProcess(pi.hProcess, &outExitCode) && outExitCode == 0) {
            ok = true;
        }
    } else {
        TerminateProcess(pi.hProcess, 1);
    }

    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return ok;
}

bool g_modular = false;
std::once_flag g_planOnce;

void ResolveModulePlan() {
    if (!EnsureDirRecursiveW(g_config.cacheDir)) return;
    const auto snapshot = g_config.cacheDir + L"\\plan_" + std::to_wstring(GetCurrentProcessId()) + L".json";
    DWORD code;
    if (!RunPatcherCommand(L"resolve \"" + g_config.manifestPath + L"\" \"" + snapshot + L"\"", code)
        || !LoadPatchManifestFile(snapshot, g_manifest)) {
        g_manifest = {};
        SetTelemetryProfilerEnabled(false);
        LogNativeMessage(g_config.cacheDir, "WARN: Invalid module plan; using original images");
    } else if (!g_manifest.enabled) {
        SetTelemetryProfilerEnabled(false);
    }
}

void* __cdecl Hook_mono_image_open_from_data(char* data, uint32_t data_len, int need_copy, int* status) {
    if (!data || data_len < 64) {
        return g_origMonoImageOpenFromData(data, data_len, need_copy, status);
    }

    // Fast filter (< 0.1 ms): inspect CLR Assembly.Name before doing SHA-256 hashing
    std::string asmName;
    if (!TryReadClrAssemblyName(reinterpret_cast<const uint8_t*>(data), data_len, asmName)) {
        return g_origMonoImageOpenFromData(data, data_len, need_copy, status);
    }

    // Register InternalCalls AFTER BCL (mscorlib/System/System.Xml) so mono_icall_init has already
    // created icall_hash (0x011F436C). Idempotent via g_hash_table_insert across game assemblies.
    if (!IsBclAssemblyName(asmName)) {
        RegisterInternalCalls(asmName);
    }

    // Resolve once, outside hook installation. No raw base.json cache key is valid.
    if (g_modular) {
        if (IsBclAssemblyName(asmName)) return g_origMonoImageOpenFromData(data, data_len, need_copy, status);
        std::call_once(g_planOnce, ResolveModulePlan);
    }
    if (!g_manifest.loaded || !g_manifest.enabled) {
        return g_origMonoImageOpenFromData(data, data_len, need_copy, status);
    }

    std::string canonicalAsmName;
    if (!g_manifest.MatchesTargetAssembly(asmName, canonicalAsmName)) {
        return g_origMonoImageOpenFromData(data, data_len, need_copy, status);
    }

    std::string origSha256;
    if (!Sha256Hex(data, data_len, origSha256)) {
        LogNativeMessage(g_config.cacheDir, "WARN: BCrypt SHA-256 failed for " + canonicalAsmName + "; loading unpatched");
        return g_origMonoImageOpenFromData(data, data_len, need_copy, status);
    }

    const std::string cacheKey = origSha256 + "_" + g_manifest.manifestSha256;
    const std::wstring cacheFile = g_config.cacheDir + L"\\" + Utf8ToWide(cacheKey) + L".dll";

    // Cache Hit path (< 10 ms)
    // Pre-guard native caches may contain rewritten core mods.
    const bool managedCache = g_modular || _stricmp(asmName.c_str(), "Sims3GameplaySystems") == 0;
    std::vector<uint8_t> patchedBytes;
    if (!managedCache && ReadFileBytesW(cacheFile, patchedBytes) && LooksLikeValidPe(patchedBytes)) {
        return g_origMonoImageOpenFromData(
            reinterpret_cast<char*>(patchedBytes.data()),
            static_cast<uint32_t>(patchedBytes.size()),
            1,
            status);
    }

    // Cache Miss path
    std::lock_guard<std::mutex> patchLock(g_patcherMutex);

    // Re-check cache after acquiring lock in case another thread populated it
    if (!managedCache && ReadFileBytesW(cacheFile, patchedBytes) && LooksLikeValidPe(patchedBytes)) {
        return g_origMonoImageOpenFromData(
            reinterpret_cast<char*>(patchedBytes.data()),
            static_cast<uint32_t>(patchedBytes.size()),
            1,
            status);
    }

    if (!EnsureDirRecursiveW(g_config.cacheDir)) {
        LogNativeMessage(g_config.cacheDir, "WARN: Failed to create cache directory for " + canonicalAsmName);
        return g_origMonoImageOpenFromData(data, data_len, need_copy, status);
    }

    const DWORD pid = GetCurrentProcessId();
    const DWORD tid = GetCurrentThreadId();
    std::wostringstream prefix;
    prefix << g_config.cacheDir << L"\\tmp_" << pid << L"_" << tid;
    const std::wstring tmpIn = prefix.str() + L".in.dll";
    const std::wstring tmpOut = prefix.str() + L".out.dll";

    if (!WriteFileBytesW(tmpIn, reinterpret_cast<const uint8_t*>(data), data_len)) {
        LogNativeMessage(g_config.cacheDir, "WARN: Failed writing tmp input DLL for " + canonicalAsmName);
        return g_origMonoImageOpenFromData(data, data_len, need_copy, status);
    }

    DWORD exitCode = 0;
    auto args = L"patch --input \"" + tmpIn + L"\" --output \"" + tmpOut +
        L"\" --manifest \"" + g_manifest.manifestPath + L"\" --assembly-name \"" + Utf8ToWide(canonicalAsmName) + L"\"";
    if (managedCache) {
        args += L" --plan-sha " + Utf8ToWide(g_manifest.manifestSha256) +
            L" --cache-dir \"" + g_config.cacheDir + (g_modular ? L"\\modules-v2\"" : L"\\legacy-guard-v1\"");
    }
    const auto diagnostics = prefix.str() + L".warnings";
    DeleteFileW(diagnostics.c_str());
    args += L" --diagnostics \"" + diagnostics + L"\"";
    bool ran = RunPatcherCommand(args, exitCode);
    std::vector<uint8_t> messages;
    if (ReadFileBytesW(diagnostics, messages)) {
        LogNativeMessage(g_config.cacheDir, canonicalAsmName + ": " + std::string(messages.begin(), messages.end()));
    }
    DeleteFileW(diagnostics.c_str());
    DeleteFileW(tmpIn.c_str());

    if (ran && ReadFileBytesW(tmpOut, patchedBytes) && LooksLikeValidPe(patchedBytes)) {
        if (patchedBytes.size() == data_len && std::memcmp(data, patchedBytes.data(), data_len) == 0) {
            DeleteFileW(tmpOut.c_str());
            LogNativeMessage(g_config.cacheDir, "INFO: Original image retained " + canonicalAsmName + " key=" + cacheKey);
            return g_origMonoImageOpenFromData(data, data_len, need_copy, status);
        }
        if (managedCache || !MoveFileExW(tmpOut.c_str(), cacheFile.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) {
            DeleteFileW(tmpOut.c_str());
        }
        LogNativeMessage(g_config.cacheDir, "INFO: Loaded patch output " + canonicalAsmName + " key=" + cacheKey);
        return g_origMonoImageOpenFromData(
            reinterpret_cast<char*>(patchedBytes.data()),
            static_cast<uint32_t>(patchedBytes.size()),
            1,
            status);
    }

    DeleteFileW(tmpOut.c_str());
    std::ostringstream errOss;
    errOss << "WARN: Patcher fallback for " << canonicalAsmName << " (ran=" << (ran ? "true" : "false") << ", exitCode=" << exitCode << ")";
    LogNativeMessage(g_config.cacheDir, errOss.str());

    return g_origMonoImageOpenFromData(data, data_len, need_copy, status);
}

} // namespace

PatchBridgeConfig ResolvePatchBridgeConfig(HMODULE selfModule) {
    PatchBridgeConfig cfg{};

    wchar_t modPath[MAX_PATH]{};
    if (GetModuleFileNameW(selfModule, modPath, MAX_PATH) > 0) {
        std::wstring full(modPath);
        size_t slash = full.find_last_of(L"\\/");
        if (slash != std::wstring::npos) {
            cfg.nativeDir = full.substr(0, slash);
        }
    }

    std::wstring cacheEnv = GetEnvVarW(L"TS3_COREBRIDGE_CACHE_DIR");
    if (!cacheEnv.empty()) {
        cfg.cacheDir = cacheEnv;
    } else {
        std::wstring profileEnv = GetEnvVarW(L"TS3_COREBRIDGE_PROFILE_DIR");
        if (!profileEnv.empty()) {
            cfg.cacheDir = profileEnv + L"\\CoreBridgeCache";
        } else if (!cfg.nativeDir.empty()) {
            cfg.cacheDir = cfg.nativeDir + L"\\CoreBridgeCache";
        }
    }

    std::wstring manifestEnv = GetEnvVarW(L"TS3_COREBRIDGE_MANIFEST");
    if (!manifestEnv.empty()) {
        cfg.manifestPath = manifestEnv;
    } else if (!cfg.nativeDir.empty()) {
        const auto base = cfg.nativeDir + L"\\CoreBridge\\base.json";
        cfg.manifestPath = FileExistsW(base) ? base : cfg.nativeDir + L"\\corebridge_patches.json";
    }

    std::wstring patcherEnv = GetEnvVarW(L"TS3_COREBRIDGE_PATCHER_EXE");
    if (!patcherEnv.empty()) {
        cfg.patcherExePath = patcherEnv;
    } else if (!cfg.nativeDir.empty()) {
        std::wstring sub = cfg.nativeDir + L"\\CoreBridge.Patcher\\CoreBridge.Patcher.exe";
        if (FileExistsW(sub)) {
            cfg.patcherExePath = sub;
        } else {
            cfg.patcherExePath = cfg.nativeDir + L"\\CoreBridge.Patcher.exe";
        }
    }

    return cfg;
}

void LogNativeMessage(const std::wstring& cacheDir, const std::string& message) {
    if (cacheDir.empty()) return;
    std::lock_guard<std::mutex> lock(g_logMutex);
    EnsureDirRecursiveW(cacheDir);
    std::wstring logPath = cacheDir + L"\\corebridge_native.log";
    HANDLE hFile = CreateFileW(logPath.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (hFile == INVALID_HANDLE_VALUE) return;

    SYSTEMTIME st{};
    GetLocalTime(&st);
    char prefix[64]{};
    int n = wsprintfA(prefix, "[%04u-%02u-%02u %02u:%02u:%02u.%03u] ",
        st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, st.wMilliseconds);
    std::string line;
    if (n > 0) line.assign(prefix, static_cast<size_t>(n));
    line += message;
    line += "\r\n";

    DWORD written = 0;
    WriteFile(hFile, line.data(), static_cast<DWORD>(line.size()), &written, nullptr);
    CloseHandle(hFile);
}

bool InstallMonoPreloadHook(const MonoTargets& targets, const PatchBridgeConfig& config) {
    g_targets = targets;
    g_config = config;

    if (!g_config.manifestPath.empty()) {
        const auto path = g_config.manifestPath;
        const auto leaf = path.substr(path.find_last_of(L"\\/") + 1);
        g_modular = _wcsicmp(leaf.c_str(), L"base.json") == 0;
        if (!g_modular && !LoadPatchManifestFile(path, g_manifest)) {
            LogNativeMessage(g_config.cacheDir, "WARN: Patch manifest not loaded; IL patching disabled (InternalCalls will still register)");
        } else if (!g_manifest.enabled) {
            SetTelemetryProfilerEnabled(false);
        }
    }

    if (!g_targets.monoImageOpenFromData) {
        return false;
    }

    void* origPtr = nullptr;
    MH_STATUS st = MH_CreateHook(
        reinterpret_cast<LPVOID>(g_targets.monoImageOpenFromData),
        reinterpret_cast<LPVOID>(&Hook_mono_image_open_from_data),
        &origPtr);
    if (st != MH_OK) {
        return false;
    }

    g_origMonoImageOpenFromData = reinterpret_cast<MonoTargets::MonoImageOpenFromDataFn>(origPtr);
    if (MH_EnableHook(reinterpret_cast<LPVOID>(g_targets.monoImageOpenFromData)) != MH_OK) {
        return false;
    }

    // Movies precede the first managed image. Share the same immutable snapshot
    // with the Mono callback, after enabling that hook to avoid missing assemblies.
    if (g_modular) std::call_once(g_planOnce, ResolveModulePlan);
    if (g_manifest.loaded && g_manifest.enabled && g_manifest.skipIntroMovies) {
        LogNativeMessage(g_config.cacheDir, TrySkipIntroMovies());
    }
    return true;
}

void UninstallMonoPreloadHook() {
    if (g_targets.monoImageOpenFromData && g_origMonoImageOpenFromData) {
        MH_DisableHook(reinterpret_cast<LPVOID>(g_targets.monoImageOpenFromData));
        g_origMonoImageOpenFromData = nullptr;
    }
}

bool IsMonoRuntimeInitialized() {
    return g_monoInitialized.load(std::memory_order_acquire);
}

int64_t SafeGetMonoUsedBytes() {
    if (!g_monoInitialized.load(std::memory_order_acquire)) {
        return 0;
    }
    if (!g_targets.monoGcGetUsedSize) {
        return 0;
    }
    return g_targets.monoGcGetUsedSize();
}

} // namespace corebridge
