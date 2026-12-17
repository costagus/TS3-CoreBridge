#pragma once

#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

namespace corebridge {

bool Sha256Hex(const void* data, size_t size, std::string& outLowerHex);
bool Sha256FileHex(const std::wstring& path, std::string& outLowerHex, std::vector<uint8_t>* outBytes = nullptr);

} // namespace corebridge
