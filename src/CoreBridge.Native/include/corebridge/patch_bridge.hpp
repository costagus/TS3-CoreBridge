#pragma once

#include "corebridge/aob_scanner.hpp"
#include "corebridge/manifest.hpp"

#include <Windows.h>
#include <string>

namespace corebridge {

struct PatchBridgeConfig {
    std::wstring nativeDir;
    std::wstring cacheDir;
    std::wstring manifestPath;
    std::wstring patcherExePath;
};

PatchBridgeConfig ResolvePatchBridgeConfig(HMODULE selfModule);

void LogNativeMessage(const std::wstring& cacheDir, const std::string& message);

bool InstallMonoPreloadHook(const MonoTargets& targets, const PatchBridgeConfig& config);
void UninstallMonoPreloadHook();

// Returns true once Mono VM has entered mono_image_open_from_data and InternalCalls are registered.
bool IsMonoRuntimeInitialized();

// Safe wrapper for MemoryStats32 background thread: returns 0 until Mono is initialized.
int64_t SafeGetMonoUsedBytes();

} // namespace corebridge
