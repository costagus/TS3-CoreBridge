#pragma once

#include "corebridge/aob_scanner.hpp"
#include <filesystem>
#include <string_view>

namespace corebridge {

inline constexpr uint8_t kMovieBits = 0x02 | 0x04 | 0x08 | 0x10;
inline constexpr uint8_t kBootWithWarnings = 0x7f & ~kMovieBits;

bool SupportsIntroSkip(const std::filesystem::path& exe, std::string_view hash);
const uint8_t* FindIntroMask(SectionRange text);
bool HasMovieOverride(const std::filesystem::path& mods);
const char* TrySkipIntroMovies() noexcept;

} // namespace corebridge
