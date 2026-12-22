#include "corebridge/aob_scanner.hpp"
#include "corebridge/crypto_hash.hpp"
#include "corebridge/manifest.hpp"
#include "corebridge/intro_movies.hpp"
#include "corebridge/patch_bridge.hpp"
#include "corebridge/minhook_compat.hpp"
#include "corebridge/pe_metadata.hpp"
#include "corebridge/profile_isolation.hpp"
#include "corebridge/telemetry.hpp"
#include "game_host.hpp"

#include <Windows.h>
#include <ShlObj.h>
#include <cassert>
#include <cstring>
#include <iostream>
#include <string>
#include <vector>

namespace {

int g_failures = 0;

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::cerr << "[FAIL] " << msg << "\n";
        ++g_failures;
    } else {
        std::cout << "[PASS] " << msg << "\n";
    }
}

volatile int g_sampleBias = 1;

__declspec(noinline) int __cdecl SampleTargetAdd(int a, int b) {
    return a + b + g_sampleBias;
}

using SampleTargetAddFn = int(__cdecl*)(int, int);
SampleTargetAddFn g_origSampleAdd = nullptr;

int __cdecl Hook_SampleTargetAdd(int a, int b) {
    return g_origSampleAdd(a, b) + 100;
}

bool ReadWholeFileW(const std::wstring& path, std::vector<uint8_t>& out) {
    out.clear();
    HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    LARGE_INTEGER sz{};
    if (!GetFileSizeEx(h, &sz) || sz.QuadPart <= 0) {
        CloseHandle(h);
        return false;
    }
    out.resize(static_cast<size_t>(sz.QuadPart));
    DWORD total = 0;
    while (total < out.size()) {
        DWORD chunk = 0;
        if (!ReadFile(h, out.data() + total, static_cast<DWORD>(out.size() - total), &chunk, nullptr) || chunk == 0) {
            CloseHandle(h);
            return false;
        }
        total += chunk;
    }
    CloseHandle(h);
    return true;
}

void TestAobScannerSynthetic() {
    // Build synthetic .text-like buffer containing all 3 patterns + E9 rel32 target
    std::vector<uint8_t> buf(512, 0xCC);

    // 1. mono_image_open_from_data at +32
    const uint8_t p1[] = {
        0x8B, 0x44, 0x24, 0x10, 0x8B, 0x4C, 0x24, 0x0C,
        0x8B, 0x54, 0x24, 0x08, 0x6A, 0x00, 0x50, 0x8B,
        0x44, 0x24, 0x0C, 0x51, 0x52, 0x50, 0xE8, 0x11,
        0x22, 0x33, 0x44, 0x83, 0xC4, 0x14, 0xC3
    };
    std::memcpy(buf.data() + 32, p1, sizeof(p1));

    // 2. mono_add_internal_call at +128
    const uint8_t p2[] = {
        0xE8, 0xCB, 0x2A, 0x00, 0x00, 0x8B, 0x44, 0x24,
        0x08, 0x8B, 0x4C, 0x24, 0x04, 0x6A, 0x00, 0x50,
        0x51, 0xE8, 0x2A, 0x5B, 0xFC, 0xFF, 0x8B, 0x15,
        0x6C, 0x43, 0x1F, 0x01, 0x83, 0xC4, 0x04, 0x50,
        0x52, 0xE8, 0x11, 0x22, 0x33, 0x44, 0x83, 0xC4,
        0x10, 0xE9, 0x55, 0x66, 0x77, 0x88
    };
    std::memcpy(buf.data() + 128, p2, sizeof(p2));

    // 3. ves_icall_System_GC_GetTotalMemory at +256 jumping E9 +40 bytes forward (from 256+26=282 -> 322)
    uint8_t p3[] = {
        0x80, 0x7C, 0x24, 0x04, 0x00, 0x74, 0x0E, 0xE8,
        0x01, 0x02, 0x03, 0x04, 0x50, 0xE8, 0x05, 0x06,
        0x07, 0x08, 0x83, 0xC4, 0x04, 0xE9, 40, 0, 0, 0
    };
    std::memcpy(buf.data() + 256, p3, sizeof(p3));

    corebridge::MonoTargets targets{};
    std::string diag;
    bool ok = corebridge::ResolveMonoTargetsInSection(buf.data(), buf.size(), targets, &diag);
    Check(ok, "AOB synthetic ResolveMonoTargetsInSection succeeds");
    Check(reinterpret_cast<const uint8_t*>(targets.monoImageOpenFromData) == buf.data() + 32, "AOB synthetic mono_image_open_from_data offset");
    Check(reinterpret_cast<const uint8_t*>(targets.monoAddInternalCall) == buf.data() + 128, "AOB synthetic mono_add_internal_call offset");
    Check(reinterpret_cast<const uint8_t*>(targets.monoGcGetUsedSize) == buf.data() + 322, "AOB synthetic ves_icall -> mono_gc_get_used_size rel32 resolution");
}

void TestSha256AndManifest() {
    std::string hex;
    bool ok = corebridge::Sha256Hex("abc", 3, hex);
    Check(ok && hex == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", "CNG BCrypt SHA-256 test vector");

    const char* sampleJson = R"({
      // Leading single-line comment with "quotes" and {braces}
      "schemaVersion": 1, // trailing comment
      "enabled": /* inline block comment */ true,
      "targetAssemblies": [
        // comment inside array
        "ScriptCore.dll",
        "Sims3GameplaySystems.dll" // trailing array comment
      ],
      "probes": [
        // commented-out probe { "probeId": 99 }
        { "probeId": 1, "group": "http://not-a-comment" }
      ]
    })";

    corebridge::PatchManifestInfo mf{};
    Check(corebridge::ParsePatchManifestJson(sampleJson, mf), "Manifest JSON with // and /* */ comments parses cleanly");
    std::string canonical;
    Check(mf.MatchesTargetAssembly("ScriptCore", canonical) && canonical == "ScriptCore.dll", "Manifest matches CLR AssemblyName 'ScriptCore'");
    Check(mf.MatchesTargetAssembly("Sims3GameplaySystems.dll", canonical) && canonical == "Sims3GameplaySystems.dll", "Manifest matches 'Sims3GameplaySystems.dll'");
    Check(!mf.MatchesTargetAssembly("UI", canonical), "Manifest rejects non-target 'UI'");
}

void TestMinHookCompat() {
    Check(MH_Initialize() == MH_OK, "MH_Initialize succeeds");

    SampleTargetAddFn volatile callTarget = &SampleTargetAdd;
    int before = callTarget(2, 3);
    Check(before == 6, "SampleTargetAdd baseline == 6");

    void* orig = nullptr;
    Check(MH_CreateHook(reinterpret_cast<LPVOID>(&SampleTargetAdd), reinterpret_cast<LPVOID>(&Hook_SampleTargetAdd), &orig) == MH_OK,
        "MH_CreateHook on SampleTargetAdd succeeds");
    g_origSampleAdd = reinterpret_cast<SampleTargetAddFn>(orig);
    Check(MH_EnableHook(reinterpret_cast<LPVOID>(&SampleTargetAdd)) == MH_OK, "MH_EnableHook succeeds");
    Check(callTarget(2, 3) == 106, "Detoured SampleTargetAdd returns 106");
    Check(MH_DisableHook(reinterpret_cast<LPVOID>(&SampleTargetAdd)) == MH_OK, "MH_DisableHook succeeds");
    Check(callTarget(2, 3) == 6, "Restored SampleTargetAdd returns 6");

    // Verify FF 25 jump-thunk prologue is safely rejected without modifying bytes
    void* stubPage = VirtualAlloc(nullptr, 64, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
    Check(stubPage != nullptr, "Allocated synthetic executable page");
    if (stubPage) {
        uint8_t* p = static_cast<uint8_t*>(stubPage);
        p[0] = 0xFF; p[1] = 0x25; p[2] = 0x00; p[3] = 0x10; p[4] = 0x40; p[5] = 0x00;
        void* dummyOrig = nullptr;
        MH_STATUS st = MH_CreateHook(p, reinterpret_cast<LPVOID>(&Hook_SampleTargetAdd), &dummyOrig);
        Check(st == MH_ERROR_UNSUPPORTED_FUNCTION, "FF 25 prologue cleanly returns MH_ERROR_UNSUPPORTED_FUNCTION");
        Check(p[0] == 0xFF && p[1] == 0x25, "FF 25 prologue bytes remain untouched");

        p[0] = 0xEB; p[1] = 0x05;
        st = MH_CreateHook(p, reinterpret_cast<LPVOID>(&Hook_SampleTargetAdd), &dummyOrig);
        Check(st == MH_ERROR_UNSUPPORTED_FUNCTION, "EB short-jmp prologue cleanly returns MH_ERROR_UNSUPPORTED_FUNCTION");
        VirtualFree(stubPage, 0, MEM_RELEASE);
    }

    Check(MH_Uninitialize() == MH_OK, "MH_Uninitialize succeeds");
}

void TestProfileIsolationIat() {
    // Prepare isolated temp folder
    wchar_t tempBase[MAX_PATH]{};
    GetTempPathW(MAX_PATH, tempBase);
    std::wstring isoDir = std::wstring(tempBase) + L"CoreBridgeNativeTestProfile_" + std::to_wstring(GetCurrentProcessId());
    std::wstring subCreateDir = isoDir + L"\\Documents";
    SetEnvironmentVariableW(L"TS3_COREBRIDGE_PROFILE_DIR", subCreateDir.c_str());

    // Reference SHGetFolderPathW directly in this binary so SHELL32.dll!SHGetFolderPathW is in our IAT!
    wchar_t realWinDir[MAX_PATH]{};
    HRESULT hrWinBefore = SHGetFolderPathW(nullptr, CSIDL_WINDOWS, nullptr, SHGFP_TYPE_CURRENT, realWinDir);
    Check(SUCCEEDED(hrWinBefore), "Baseline SHGetFolderPathW(CSIDL_WINDOWS) succeeds");

    Check(MH_Initialize() == MH_OK, "MH_Initialize for isolation test");
    corebridge::ProfileIsolationStatus iso = corebridge::InstallProfileIsolationHooks(GetModuleHandleW(nullptr));
    Check(iso.iatHookInstalled, "IAT hook installed on SHELL32.dll!SHGetFolderPathW");

    wchar_t outDocs[MAX_PATH]{};
    HRESULT hrDocs = SHGetFolderPathW(nullptr, CSIDL_PERSONAL | CSIDL_FLAG_CREATE, nullptr, SHGFP_TYPE_CURRENT, outDocs);
    Check(hrDocs == S_OK, "Redirected SHGetFolderPathW(CSIDL_PERSONAL | CSIDL_FLAG_CREATE) returns S_OK");
    Check(subCreateDir == outDocs, "Redirected path matches TS3_COREBRIDGE_PROFILE_DIR");

    DWORD attrs = GetFileAttributesW(subCreateDir.c_str());
    Check(attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0,
        "CSIDL_FLAG_CREATE created isolated directory");

    wchar_t outWinAfter[MAX_PATH]{};
    HRESULT hrWinAfter = SHGetFolderPathW(nullptr, CSIDL_WINDOWS, nullptr, SHGFP_TYPE_CURRENT, outWinAfter);
    Check(hrWinAfter == hrWinBefore && std::wcscmp(realWinDir, outWinAfter) == 0,
        "Non-CSIDL_PERSONAL CSIDL_WINDOWS delegates untouched");

    corebridge::UninstallProfileIsolationHooks(GetModuleHandleW(nullptr));
    MH_Uninitialize();
    SetEnvironmentVariableW(L"TS3_COREBRIDGE_PROFILE_DIR", nullptr);
    RemoveDirectoryW(subCreateDir.c_str());
    RemoveDirectoryW(isoDir.c_str());
}

void TestTelemetryFraming() {
    corebridge::SessionMetaConfig meta{};
    meta.pid = 1234;
    meta.qpcFrequency = 10000000;
    meta.sessionStartUnixMs = 1700000000000LL;
    meta.flags = corebridge::kSessionFlagApexRadiance | corebridge::kSessionFlagProfileIsolated;
    meta.profileName = "clean";
    meta.worldName = "SunsetValley";

    auto payload = corebridge::BuildSessionMetaPayload(meta);
    auto pkt = corebridge::BuildTelemetryPacket(corebridge::TelemetryRecordType::SessionMeta, 42, payload.data(), static_cast<uint32_t>(payload.size()));
    Check(pkt.size() == 16 + 28 + 5 + 12, "SessionMeta packet byte size matches exact spec");

    corebridge::TelemetryHeader hdr{};
    std::memcpy(&hdr, pkt.data(), sizeof(hdr));
    Check(hdr.magic == 0x33535443u && hdr.version == 1 && hdr.recordType == 1 && hdr.sequence == 42,
        "TelemetryHeader CTS3 magic/version/type/sequence verified");

    uint32_t tot = 0, comm = 0, lg = 0, fr = 0;
    int64_t monoUsed = -1;
    corebridge::MeasureProcessMemoryStats32(&tot, &comm, &lg, &fr, &monoUsed, nullptr);
    Check(tot > 0 && comm > 0 && lg > 0 && fr > 0 && monoUsed == 0,
        "MeasureProcessMemoryStats32 VirtualQuery walk returns valid 32-bit VA stats");
}

void TestIntroPlan() {
    corebridge::PatchManifestInfo info{};
    auto enabled = [&](const char* json) {
        return corebridge::ParsePatchManifestJson(json, info) && info.loaded && info.skipIntroMovies;
    };
    Check(enabled(R"({"planVersion":"base2/test/fastload@2/simfluidity@1","skipIntroMovies":true})"), "FastLoad v2 opt-in");
    Check(!enabled(R"({"planVersion":"base2/test/fastload@2","skipIntroMovies":false})") &&
          !enabled(R"({"planVersion":"base2/test/fastload@20","skipIntroMovies":true})") &&
          !enabled(R"({"skipIntroMovies":true})") &&
          !enabled(R"({"planVersion":"base2/test/fastload@2","enabled":false,"skipIntroMovies":true})"),
          "Off, wrong revision, legacy and disabled plans keep stock movies");
    Check(corebridge::kBootWithWarnings == 0x61 && (corebridge::kBootWithWarnings & 0xe0) == 0x60,
          "Preserve warnings, gameplay, startup and special-mode masks");
}

void TestIntroWriter(const std::wstring& path, const std::vector<uint8_t>& pe, corebridge::SectionRange text) {
    std::string hash;
    Check(corebridge::Sha256Hex(pe.data(), pe.size(), hash), "Hash game executable");
    Check(!corebridge::SupportsIntroSkip(L"TS3.exe", hash) &&
          !corebridge::SupportsIntroSkip(L"TS3W.exe", "unknown"), "No blind fallback on other builds");
    if (!corebridge::SupportsIntroSkip(path, hash)) return;
    std::vector<uint8_t> data(text.base, text.base + text.size);
    corebridge::SectionRange copy{data.data(), data.size()};
    auto mask = corebridge::FindIntroMask(copy);
    Check(mask && *mask == 0x7f, "Resolve boot writer, dispatch, factory and transition");
    if (!mask) return;
    const auto offset = static_cast<size_t>(mask - data.data());
    data[offset] = corebridge::kBootWithWarnings;
    Check(!corebridge::FindIntroMask(copy), "Reject replaced movie mask");
    data[offset] = 0x7f;
    data[offset + 40] ^= 1;
    Check(!corebridge::FindIntroMask(copy), "Reject writer drift beyond signature");
    data[offset + 40] ^= 1;
    const auto dispatch = corebridge::FindPatternUnique(data.data(), data.size(),
        "56 8B F1 8B 4E 04 85 C9 75 04 39 0E 74 2F 8B C1 F7 D8 23 C1 8B 0E");
    if (dispatch) data[static_cast<size_t>(dispatch - data.data()) + 34] ^= 1;
    Check(dispatch && !corebridge::FindIntroMask(copy), "Reject altered factory call");
}

void OptionalRealAssetChecks(int argc, wchar_t** argv) {
    for (int i = 1; i + 1 < argc; ++i) {
        const std::wstring wpath = argv[i + 1];
        if (std::wcscmp(argv[i], L"--game") == 0 || std::wcscmp(argv[i], L"--ts3w") == 0) {
            std::vector<uint8_t> pe;
            Check(ReadWholeFileW(wpath, pe), "Read game executable for offline AOB scan");
            corebridge::SectionRange text{};
            Check(corebridge::GetPeFileSection(pe.data(), pe.size(), ".text", text), "Locate game .text section");
            if (text.base) TestIntroWriter(wpath, pe, text);
            corebridge::MonoTargets targets{};
            std::string diag;
            Check(corebridge::ResolveMonoTargetsInSection(text.base, text.size, targets, &diag), "Resolve all 3 Mono AOBs in game executable");
            std::cout << diag << "\n";
        } else if (std::wcscmp(argv[i], L"--dll") == 0) {
            std::vector<uint8_t> dll;
            Check(ReadWholeFileW(wpath, dll), "Read CLR DLL for metadata inspection");
            std::string asmName;
            bool readOk = corebridge::TryReadClrAssemblyName(dll.data(), dll.size(), asmName) && !asmName.empty();
            Check(readOk, ("Read CLR AssemblyName: " + asmName).c_str());
        }
    }
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    if (argc == 3 && std::wcscmp(argv[1], L"--expect-manifest") == 0) {
        const auto config = corebridge::ResolvePatchBridgeConfig(GetModuleHandleW(nullptr));
        Check(_wcsicmp(config.manifestPath.c_str(), argv[2]) == 0, "Native manifest discovery");
        return g_failures;
    }
    Check(corebridge::GameHostName(L"C:\\Game\\Bin\\TS3W.exe") != nullptr, "Recognize TS3W.exe");
    Check(corebridge::GameHostName(L"C:\\Game\\Bin\\ts3.EXE") != nullptr, "Recognize TS3.exe");
    Check(!corebridge::GameHostName(L"Sims3LauncherW.exe"), "Ignore launcher");
    if (argc == 4 && std::wcscmp(argv[1], L"--intro-mods") == 0)
        return corebridge::HasMovieOverride(argv[2]) == (std::wcscmp(argv[3], L"skip") == 0) ? 0 : 1;
    TestIntroPlan();
    TestAobScannerSynthetic();
    TestSha256AndManifest();
    TestMinHookCompat();
    TestProfileIsolationIat();
    TestTelemetryFraming();
    OptionalRealAssetChecks(argc, argv);

    if (g_failures == 0) {
        std::cout << "ALL CoreBridge.Native.Tests PASSED\n";
        return 0;
    }
    std::cerr << g_failures << " TEST(S) FAILED\n";
    return 1;
}
