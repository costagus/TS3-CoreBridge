#pragma once

#include <string>
#include <string_view>
#include <vector>

namespace corebridge {

struct PatchManifestInfo {
    bool loaded = false;
    bool enabled = true;
    bool skipIntroMovies = false;
    std::wstring manifestPath;
    std::string manifestSha256;
    std::vector<std::string> targetAssemblies; // e.g. "ScriptCore.dll", "Sims3GameplaySystems.dll"

    // Matches CLR Assembly.Name (e.g. "ScriptCore") or file name (e.g. "ScriptCore.dll"), case-insensitively.
    // If matched, outCanonicalName receives the configured entry from targetAssemblies (e.g. "ScriptCore.dll").
    bool MatchesTargetAssembly(std::string_view assemblyName, std::string& outCanonicalName) const;
};

bool ParsePatchManifestJson(std::string_view jsonText, PatchManifestInfo& outInfo);
bool LoadPatchManifestFile(const std::wstring& manifestPath, PatchManifestInfo& outInfo);

} // namespace corebridge
