#include "corebridge/intro_movies.hpp"
#include "corebridge/crypto_hash.hpp"
#include "corebridge/profile_isolation.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstring>
#include <cwctype>
#include <fstream>
#include <intrin.h>

namespace corebridge {
namespace fs = std::filesystem;

bool SupportsIntroSkip(const fs::path& exe, std::string_view hash) {
    return _wcsicmp(exe.filename().c_str(), L"TS3W.exe") == 0 &&
        hash == "10b2423e2368e161774462b0ef1960231ad0af298d564a7bb6a6e78c5e880609";
}

const uint8_t* FindIntroMask(SectionRange text) {
    // Locate the writer and dispatcher independently. Validate entire bodies,
    // including the state factory's jump tables, before accepting the immediate.
    auto writer = FindPatternUnique(text.base, text.size,
        "56 57 6A 00 68 ?? ?? ?? ?? 8B F9 BE 7F 00 00 00 E8 ?? ?? ?? ?? 83 C4 08 84 C0 74 05 BE 60 00 00 00");
    auto dispatch = FindPatternUnique(text.base, text.size,
        "56 8B F1 8B 4E 04 85 C9 75 04 39 0E 74 2F 8B C1 F7 D8 23 C1 8B 0E");
    if (!writer || !dispatch) return nullptr;
    auto matches = [&](const uint8_t* ptr, size_t length, std::string_view expected) {
        std::string digest;
        return length <= text.size - static_cast<size_t>(ptr - text.base) &&
            Sha256Hex(ptr, length, digest) && digest == expected;
    };
    if (!matches(writer, 103, "6d24ed319ee7eac5b61b20eed713d6658bc49ee3fe460c071b5f913902e58c43") ||
        !matches(dispatch, 63, "db66c4295ccc5b6f7b4df647da54d5a34e0b897ec18dc4185bc0c71bcfb502e9"))
        return nullptr;

    auto callee = [&](const uint8_t* call, size_t length, std::string_view digest) {
        int32_t displacement;
        std::memcpy(&displacement, call + 1, sizeof displacement);
        const int64_t offset = static_cast<int64_t>(call - text.base) + 5 + displacement;
        return *call == 0xe8 && offset >= 0 && offset < static_cast<int64_t>(text.size) &&
            matches(text.base + static_cast<size_t>(offset), length, digest);
    };
    if (!callee(writer + 93, 10, "01caaa228fe4f4c7fe4269994a79702b290762107c5e6b67c17e8d8525fc7585") ||
        !callee(dispatch + 34, 424, "8087cfb9da09ea9375aa0194b2566c19384458a37a3f0a0f6ff6060103aaaae5") ||
        !callee(dispatch + 42, 211, "5ed5c59418038f0fe46375fcf05b2fd58f3d7d92e1caf934c7fedf969da70984"))
        return nullptr;
    return writer + 12;
}

namespace {
constexpr uint64_t MovieId(std::string_view name) {
    uint64_t h = 0xcbf29ce484222325ULL;
    for (char c : name) h = (h * 0x100000001b3ULL) ^ static_cast<uint8_t>(c);
    return h;
}

bool ContainsMovie(const fs::path& file) {
    constexpr std::array keys{
        MovieId("ealogo"), MovieId("maxislogo"), MovieId("sims3intro"),
        MovieId("sims3logo_eng"), MovieId("sims3logo_por"), MovieId("sims3logo_spa"),
        MovieId("sims3logo_fre"), MovieId("sims3logo_ger"), MovieId("sims3logo_dut"),
        MovieId("sims3logo_thai"), MovieId("sims3logo_jpn"), MovieId("sims3logo_chi_trad"),
        MovieId("sims3logo_chi_simp")
    };
    // Read only the DBPF index. Treat ambiguous inputs as a potential conflict.
    std::ifstream in(file, std::ios::binary);
    uint32_t header[24]{};
    if (!in.read(reinterpret_cast<char*>(header), sizeof header) ||
        std::memcmp(header, "DBPF", 4) != 0 || header[1] != 2) return true;
    const uint32_t count = header[9], size = header[11];
    if (size < 4 || size > 8 * 1024 * 1024 || size % 4) return true;
    in.seekg(header[16] ? header[16] : header[10]);
    std::vector<uint32_t> index(size / 4);
    if (!in.read(reinterpret_cast<char*>(index.data()), size)) return true;
    const auto flags = index[0];
    if (flags > 7) return true;
    const size_t shared = static_cast<size_t>(std::popcount(flags));
    const size_t stride = 8 - shared;
    if (index.size() < 1 + shared || count > (index.size() - 1 - shared) / stride) return true;
    size_t pos = 1;
    uint32_t common[3]{};
    for (unsigned k = 0; k < 3; ++k)
        if (flags & (1u << k)) common[k] = index[pos++];
    for (uint32_t j = 0; j < count; ++j, pos += stride) {
        size_t cursor = pos;
        const auto type = flags & 1 ? common[0] : index[cursor++];
        if (type != 0xb1cc1af6) continue;
        if (!(flags & 2)) ++cursor;
        const auto high = flags & 4 ? common[2] : index[cursor++];
        const uint64_t id = (static_cast<uint64_t>(high) << 32) | index[cursor];
        if (std::find(keys.begin(), keys.end(), id) != keys.end()) return true;
    }
    return false;
}
} // namespace

bool HasMovieOverride(const fs::path& mods) {
    if (!fs::exists(mods)) return false;
    for (const auto& entry : fs::recursive_directory_iterator(mods)) {
        const auto& path = entry.path();
        if (GetFileAttributesW(path.c_str()) & FILE_ATTRIBUTE_REPARSE_POINT) return true;
        if (entry.is_directory() || _wcsicmp(path.extension().c_str(), L".package") != 0) continue;
        std::wstring name;
        for (auto c : path.stem().wstring())
            if (iswalnum(c)) name.push_back(static_cast<wchar_t>(towlower(c)));
        if (name.find(L"nointro") != std::wstring::npos || ContainsMovie(path)) return true;
    }
    return false;
}

const char* TrySkipIntroMovies() noexcept {
    try {
        wchar_t path[MAX_PATH]{};
        const auto len = GetModuleFileNameW(nullptr, path, MAX_PATH);
        std::string hash;
        if (!len || len >= MAX_PATH || !Sha256FileHex(path, hash) || !SupportsIntroSkip(path, hash))
            return "WARN: skipIntroMovies skipped (unsupported executable or SHA-256)";
        auto docs = GetConfiguredProfileDir();
        if (docs.empty()) {
            wchar_t folder[MAX_PATH]{};
            if (FAILED(SHGetFolderPathW(nullptr, CSIDL_PERSONAL, nullptr, SHGFP_TYPE_CURRENT, folder)))
                return "WARN: skipIntroMovies skipped (unknown Documents path)";
            docs = folder;
        }
        const auto root = fs::path(path).parent_path().parent_path().parent_path();
        if (HasMovieOverride(fs::path(docs) / L"Electronic Arts/The Sims 3/Mods") ||
            HasMovieOverride(root / L"Mods"))
            return "WARN: skipIntroMovies skipped (NoIntro, movie override or unverifiable Mods index)";

        SectionRange text{};
        if (!GetLoadedModuleSection(GetModuleHandleW(nullptr), ".text", text))
            return "WARN: skipIntroMovies skipped (missing code section)";
        auto mask = const_cast<uint8_t*>(FindIntroMask(text));
        if (!mask) return "WARN: skipIntroMovies skipped (AOB or state layout mismatch)";

        // Change one immediate in the initial queue builder, never an active state.
        // If the writer already ran, the current boot continues normally.
        DWORD previous, ignored;
        if (!VirtualProtect(mask, 1, PAGE_EXECUTE_READWRITE, &previous))
            return "WARN: skipIntroMovies skipped (code page unavailable)";
        const bool changed = _InterlockedCompareExchange8(reinterpret_cast<volatile char*>(mask),
            kBootWithWarnings, 0x7f) == 0x7f;
        const BOOL flushed = FlushInstructionCache(GetCurrentProcess(), mask, 1);
        const BOOL restored = VirtualProtect(mask, 1, previous, &ignored);
        if (!restored || !flushed) return "WARN: skipIntroMovies page protection or instruction flush failed";
        return changed ? "FastLoad skipIntroMovies armed: initial mask 7F -> 61 (execution not observed)"
                       : "WARN: skipIntroMovies skipped (writer changed)";
    } catch (...) {
        return "WARN: skipIntroMovies skipped (preflight failed)";
    }
}

} // namespace corebridge
