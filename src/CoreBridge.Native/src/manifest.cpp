#include "corebridge/manifest.hpp"
#include "corebridge/crypto_hash.hpp"

#include <algorithm>
#include <cctype>

namespace corebridge {

namespace {

std::string ToLowerAscii(std::string_view s) {
    std::string r;
    r.reserve(s.size());
    for (unsigned char c : s) {
        r.push_back(static_cast<char>(std::tolower(c)));
    }
    return r;
}

std::string StripDllSuffixLower(std::string_view s) {
    std::string lower = ToLowerAscii(s);
    if (lower.size() > 4 && lower.compare(lower.size() - 4, 4, ".dll") == 0) {
        lower.resize(lower.size() - 4);
    }
    return lower;
}

void SkipWs(std::string_view s, size_t& i) {
    while (i < s.size()) {
        if (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n') {
            ++i;
            continue;
        }
        // Single-line // comments (matching System.Text.Json JsonCommentHandling.Skip)
        if (i + 1 < s.size() && s[i] == '/' && s[i + 1] == '/') {
            i += 2;
            while (i < s.size() && s[i] != '\n') {
                ++i;
            }
            continue;
        }
        // Multi-line /* ... */ comments
        if (i + 1 < s.size() && s[i] == '/' && s[i + 1] == '*') {
            i += 2;
            while (i + 1 < s.size() && !(s[i] == '*' && s[i + 1] == '/')) {
                ++i;
            }
            if (i + 1 < s.size()) {
                i += 2;
            } else {
                i = s.size();
            }
            continue;
        }
        break;
    }
}

bool ParseJsonString(std::string_view s, size_t& i, std::string& out) {
    out.clear();
    SkipWs(s, i);
    if (i >= s.size() || s[i] != '"') return false;
    ++i;
    while (i < s.size()) {
        char c = s[i++];
        if (c == '"') return true;
        if (c == '\\') {
            if (i >= s.size()) return false;
            char esc = s[i++];
            switch (esc) {
            case '"': out.push_back('"'); break;
            case '\\': out.push_back('\\'); break;
            case '/': out.push_back('/'); break;
            case 'b': out.push_back('\b'); break;
            case 'f': out.push_back('\f'); break;
            case 'n': out.push_back('\n'); break;
            case 'r': out.push_back('\r'); break;
            case 't': out.push_back('\t'); break;
            default: out.push_back(esc); break;
            }
        } else {
            out.push_back(c);
        }
    }
    return false;
}

bool SkipJsonValue(std::string_view s, size_t& i) {
    SkipWs(s, i);
    if (i >= s.size()) return false;
    char c = s[i];
    if (c == '"') {
        std::string tmp;
        return ParseJsonString(s, i, tmp);
    }
    if (c == '{' || c == '[') {
        char openCh = c;
        char closeCh = (c == '{') ? '}' : ']';
        int depth = 1;
        ++i;
        while (i < s.size() && depth > 0) {
            if (s[i] == '"') {
                std::string tmp;
                if (!ParseJsonString(s, i, tmp)) return false;
                continue;
            }
            if (i + 1 < s.size() && s[i] == '/' && (s[i + 1] == '/' || s[i + 1] == '*')) {
                SkipWs(s, i);
                continue;
            }
            if (s[i] == openCh) ++depth;
            else if (s[i] == closeCh) --depth;
            ++i;
        }
        return depth == 0;
    }
    while (i < s.size() && s[i] != ',' && s[i] != '}' && s[i] != ']' &&
           s[i] != '/' && s[i] != ' ' && s[i] != '\t' && s[i] != '\r' && s[i] != '\n') {
        ++i;
    }
    return true;
}

} // namespace

bool PatchManifestInfo::MatchesTargetAssembly(std::string_view assemblyName, std::string& outCanonicalName) const {
    outCanonicalName.clear();
    if (!loaded || !enabled || assemblyName.empty()) return false;

    const std::string needle = StripDllSuffixLower(assemblyName);
    for (const auto& entry : targetAssemblies) {
        if (StripDllSuffixLower(entry) == needle) {
            outCanonicalName = entry;
            return true;
        }
    }
    return false;
}

bool ParsePatchManifestJson(std::string_view jsonText, PatchManifestInfo& outInfo) {
    outInfo.loaded = false;
    outInfo.enabled = true;
    outInfo.skipIntroMovies = false;
    bool requested = false, seenFlag = false, seenVersion = false;
    std::string plan;
    auto finish = [&](size_t end) {
        SkipWs(jsonText, end);
        if (end != jsonText.size()) return false;
        outInfo.loaded = true;
        outInfo.skipIntroMovies = requested && outInfo.enabled &&
            (plan + "/").find("/fastload@2/") != std::string::npos;
        return true;
    };
    outInfo.targetAssemblies.clear();

    // Strip UTF-8 BOM if present
    if (jsonText.size() >= 3 &&
        static_cast<unsigned char>(jsonText[0]) == 0xEF &&
        static_cast<unsigned char>(jsonText[1]) == 0xBB &&
        static_cast<unsigned char>(jsonText[2]) == 0xBF) {
        jsonText.remove_prefix(3);
    }

    size_t i = 0;
    SkipWs(jsonText, i);
    if (i >= jsonText.size() || jsonText[i] != '{') return false;
    ++i;

    while (i < jsonText.size()) {
        SkipWs(jsonText, i);
        if (i < jsonText.size() && jsonText[i] == '}') {
            return finish(i + 1);
        }

        std::string key;
        if (!ParseJsonString(jsonText, i, key)) return false;

        SkipWs(jsonText, i);
        if (i >= jsonText.size() || jsonText[i] != ':') return false;
        ++i;
        SkipWs(jsonText, i);

        if (key == "planVersion") {
            if (seenVersion) return false;
            seenVersion = true;
            if (jsonText.substr(i, 4) == "null") i += 4;
            else if (!ParseJsonString(jsonText, i, plan)) return false;
        } else if (key == "skipIntroMovies") {
            if (seenFlag) return false;
            seenFlag = true;
            if (jsonText.substr(i, 4) == "true") { requested = true; i += 4; }
            else if (jsonText.substr(i, 5) == "false") i += 5;
            else return false;
        } else if (key == "enabled") {
            if (jsonText.substr(i, 4) == "true") {
                outInfo.enabled = true;
                i += 4;
            } else if (jsonText.substr(i, 5) == "false") {
                outInfo.enabled = false;
                i += 5;
            } else {
                return false;
            }
        } else if (key == "targetAssemblies") {
            if (i >= jsonText.size() || jsonText[i] != '[') return false;
            ++i;
            while (i < jsonText.size()) {
                SkipWs(jsonText, i);
                if (i < jsonText.size() && jsonText[i] == ']') {
                    ++i;
                    break;
                }
                std::string asmName;
                if (!ParseJsonString(jsonText, i, asmName)) return false;
                if (!asmName.empty()) {
                    outInfo.targetAssemblies.push_back(asmName);
                }
                SkipWs(jsonText, i);
                if (i < jsonText.size() && jsonText[i] == ',') {
                    ++i;
                } else if (i < jsonText.size() && jsonText[i] == ']') {
                    ++i;
                    break;
                } else {
                    return false;
                }
            }
        } else {
            if (!SkipJsonValue(jsonText, i)) return false;
        }

        SkipWs(jsonText, i);
        if (i < jsonText.size() && jsonText[i] == ',') {
            ++i;
        } else if (i < jsonText.size() && jsonText[i] == '}') {
            return finish(i + 1);
        } else {
            return false;
        }
    }

    return false;
}

bool LoadPatchManifestFile(const std::wstring& manifestPath, PatchManifestInfo& outInfo) {
    outInfo = {};
    outInfo.manifestPath = manifestPath;

    std::vector<uint8_t> bytes;
    if (!Sha256FileHex(manifestPath, outInfo.manifestSha256, &bytes)) {
        return false;
    }

    std::string_view text(reinterpret_cast<const char*>(bytes.data()), bytes.size());
    if (!ParsePatchManifestJson(text, outInfo)) {
        outInfo = {};
        return false;
    }
    return true;
}

} // namespace corebridge
