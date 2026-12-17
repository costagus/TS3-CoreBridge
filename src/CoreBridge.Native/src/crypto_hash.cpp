#include "corebridge/crypto_hash.hpp"

#include <Windows.h>
#include <bcrypt.h>
#include <array>

namespace corebridge {

namespace {

INIT_ONCE g_sha256InitOnce = INIT_ONCE_STATIC_INIT;
BCRYPT_ALG_HANDLE g_sha256Alg = nullptr;
DWORD g_sha256ObjSize = 0;

BOOL CALLBACK InitSha256ProviderCallback(PINIT_ONCE, PVOID, PVOID*) {
    BCRYPT_ALG_HANDLE hAlg = nullptr;
    if (BCryptOpenAlgorithmProvider(&hAlg, BCRYPT_SHA256_ALGORITHM, nullptr, 0) < 0) {
        return FALSE;
    }

    DWORD objSize = 0;
    DWORD cbData = 0;
    if (BCryptGetProperty(hAlg, BCRYPT_OBJECT_LENGTH, reinterpret_cast<PUCHAR>(&objSize), sizeof(DWORD), &cbData, 0) < 0 ||
        objSize == 0) {
        BCryptCloseAlgorithmProvider(hAlg, 0);
        return FALSE;
    }

    g_sha256Alg = hAlg;
    g_sha256ObjSize = objSize;
    return TRUE;
}

bool EnsureSha256Provider(BCRYPT_ALG_HANDLE& outAlg, DWORD& outObjSize) {
    if (!InitOnceExecuteOnce(&g_sha256InitOnce, InitSha256ProviderCallback, nullptr, nullptr)) {
        return false;
    }
    if (!g_sha256Alg || g_sha256ObjSize == 0) return false;
    outAlg = g_sha256Alg;
    outObjSize = g_sha256ObjSize;
    return true;
}

} // namespace

bool Sha256Hex(const void* data, size_t size, std::string& outLowerHex) {
    outLowerHex.clear();

    BCRYPT_ALG_HANDLE hAlg = nullptr;
    DWORD hashObjSize = 0;
    if (!EnsureSha256Provider(hAlg, hashObjSize)) {
        return false;
    }

    std::array<uint8_t, 1024> stackObj{};
    std::vector<uint8_t> heapObj;
    uint8_t* objPtr = stackObj.data();
    if (hashObjSize > stackObj.size()) {
        heapObj.resize(hashObjSize);
        objPtr = heapObj.data();
    }

    BCRYPT_HASH_HANDLE hHash = nullptr;
    if (BCryptCreateHash(hAlg, &hHash, objPtr, hashObjSize, nullptr, 0, 0) < 0) {
        return false;
    }

    bool ok = false;
    const uint8_t* ptr = static_cast<const uint8_t*>(data);
    if (size == 0 || BCryptHashData(hHash, const_cast<PUCHAR>(ptr), static_cast<ULONG>(size), 0) >= 0) {
        std::array<uint8_t, 32> digest{};
        if (BCryptFinishHash(hHash, digest.data(), static_cast<ULONG>(digest.size()), 0) >= 0) {
            static constexpr char kHex[] = "0123456789abcdef";
            outLowerHex.reserve(64);
            for (uint8_t b : digest) {
                outLowerHex.push_back(kHex[(b >> 4) & 0x0Fu]);
                outLowerHex.push_back(kHex[b & 0x0Fu]);
            }
            ok = true;
        }
    }

    BCryptDestroyHash(hHash);
    return ok;
}

bool Sha256FileHex(const std::wstring& path, std::string& outLowerHex, std::vector<uint8_t>* outBytes) {
    outLowerHex.clear();
    HANDLE hFile = CreateFileW(
        path.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL | FILE_FLAG_SEQUENTIAL_SCAN,
        nullptr);
    if (hFile == INVALID_HANDLE_VALUE) return false;

    LARGE_INTEGER fileSize{};
    if (!GetFileSizeEx(hFile, &fileSize) || fileSize.QuadPart < 0 || fileSize.QuadPart > 128LL * 1024LL * 1024LL) {
        CloseHandle(hFile);
        return false;
    }

    std::vector<uint8_t> buf(static_cast<size_t>(fileSize.QuadPart));
    size_t totalRead = 0;
    while (totalRead < buf.size()) {
        DWORD chunk = 0;
        const DWORD toRead = static_cast<DWORD>(buf.size() - totalRead);
        if (!ReadFile(hFile, buf.data() + totalRead, toRead, &chunk, nullptr) || chunk == 0) {
            CloseHandle(hFile);
            return false;
        }
        totalRead += chunk;
    }
    CloseHandle(hFile);

    if (!Sha256Hex(buf.data(), buf.size(), outLowerHex)) return false;
    if (outBytes) *outBytes = std::move(buf);
    return true;
}

} // namespace corebridge
