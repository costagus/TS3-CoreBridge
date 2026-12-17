#include "corebridge/pe_metadata.hpp"

#include <algorithm>
#include <array>
#include <cstring>
#include <vector>

namespace corebridge {

namespace {

template <typename T>
bool ReadStruct(const uint8_t* base, size_t total, size_t offset, T& out) {
    if (offset > total || sizeof(T) > total - offset) return false;
    std::memcpy(&out, base + offset, sizeof(T));
    return true;
}

bool RvaToFileOffset(
    uint32_t rva,
    const std::vector<IMAGE_SECTION_HEADER>& sections,
    uint32_t sizeOfHeaders,
    size_t fileSize,
    size_t& outOffset) {
    if (rva < sizeOfHeaders && rva < fileSize) {
        outOffset = rva;
        return true;
    }
    for (const auto& s : sections) {
        const uint32_t span = (s.Misc.VirtualSize > s.SizeOfRawData) ? s.Misc.VirtualSize : s.SizeOfRawData;
        if (rva >= s.VirtualAddress && rva < s.VirtualAddress + span) {
            const uint32_t delta = rva - s.VirtualAddress;
            if (delta >= s.SizeOfRawData) return false;
            const size_t raw = static_cast<size_t>(s.PointerToRawData) + delta;
            if (raw >= fileSize) return false;
            outOffset = raw;
            return true;
        }
    }
    return false;
}

uint32_t CodedIndexSize(const std::array<uint32_t, 64>& rowCounts, const uint8_t* tables, size_t tableCount, uint32_t tagBits) {
    const uint32_t limit = 1u << (16u - tagBits);
    for (size_t i = 0; i < tableCount; ++i) {
        if (tables[i] < 64 && rowCounts[tables[i]] >= limit) {
            return 4u;
        }
    }
    return 2u;
}

uint32_t SimpleIndexSize(const std::array<uint32_t, 64>& rowCounts, uint8_t tableId) {
    return (tableId < 64 && rowCounts[tableId] >= 65536u) ? 4u : 2u;
}

uint32_t ComputeTableRowSize(
    uint8_t tableId,
    const std::array<uint32_t, 64>& rowCounts,
    uint32_t strSz,
    uint32_t guidSz,
    uint32_t blobSz) {
    static constexpr uint8_t tTypeDefOrRef[] = { 0x02, 0x01, 0x1B };
    static constexpr uint8_t tHasConstant[] = { 0x04, 0x08, 0x17 };
    static constexpr uint8_t tHasCustomAttr[] = {
        0x06, 0x04, 0x01, 0x02, 0x08, 0x09, 0x0A, 0x00, 0x0E, 0x17, 0x14,
        0x11, 0x1A, 0x1B, 0x20, 0x23, 0x26, 0x27, 0x28, 0x2A, 0x2C, 0x2B
    };
    static constexpr uint8_t tHasFieldMarshal[] = { 0x04, 0x08 };
    static constexpr uint8_t tHasDeclSecurity[] = { 0x02, 0x06, 0x20 };
    static constexpr uint8_t tMemberRefParent[] = { 0x02, 0x01, 0x1A, 0x06, 0x1B };
    static constexpr uint8_t tHasSemantics[] = { 0x14, 0x17 };
    static constexpr uint8_t tMethodDefOrRef[] = { 0x06, 0x0A };
    static constexpr uint8_t tMemberForwarded[] = { 0x04, 0x06 };
    static constexpr uint8_t tImplementation[] = { 0x26, 0x23, 0x27 };
    static constexpr uint8_t tCustomAttrType[] = { 0x06, 0x0A };
    static constexpr uint8_t tResolutionScope[] = { 0x00, 0x1A, 0x23, 0x01 };

    const uint32_t szTypeDefOrRef = CodedIndexSize(rowCounts, tTypeDefOrRef, std::size(tTypeDefOrRef), 2);
    const uint32_t szHasConstant = CodedIndexSize(rowCounts, tHasConstant, std::size(tHasConstant), 2);
    const uint32_t szHasCustomAttr = CodedIndexSize(rowCounts, tHasCustomAttr, std::size(tHasCustomAttr), 5);
    const uint32_t szHasFieldMarshal = CodedIndexSize(rowCounts, tHasFieldMarshal, std::size(tHasFieldMarshal), 1);
    const uint32_t szHasDeclSec = CodedIndexSize(rowCounts, tHasDeclSecurity, std::size(tHasDeclSecurity), 2);
    const uint32_t szMemberRefParent = CodedIndexSize(rowCounts, tMemberRefParent, std::size(tMemberRefParent), 3);
    const uint32_t szHasSemantics = CodedIndexSize(rowCounts, tHasSemantics, std::size(tHasSemantics), 1);
    const uint32_t szMethodDefOrRef = CodedIndexSize(rowCounts, tMethodDefOrRef, std::size(tMethodDefOrRef), 1);
    const uint32_t szMemberForwarded = CodedIndexSize(rowCounts, tMemberForwarded, std::size(tMemberForwarded), 1);
    (void)tImplementation;
    const uint32_t szCustomAttrType = CodedIndexSize(rowCounts, tCustomAttrType, std::size(tCustomAttrType), 3);
    const uint32_t szResolutionScope = CodedIndexSize(rowCounts, tResolutionScope, std::size(tResolutionScope), 2);

    switch (tableId) {
    case 0x00: return 2 + strSz + guidSz * 3;                                                 // Module
    case 0x01: return szResolutionScope + strSz * 2;                                          // TypeRef
    case 0x02: return 4 + strSz * 2 + szTypeDefOrRef + SimpleIndexSize(rowCounts, 0x04) + SimpleIndexSize(rowCounts, 0x06); // TypeDef
    case 0x03: return SimpleIndexSize(rowCounts, 0x04);                                       // FieldPtr
    case 0x04: return 2 + strSz + blobSz;                                                     // Field
    case 0x05: return SimpleIndexSize(rowCounts, 0x06);                                       // MethodPtr
    case 0x06: return 4 + 2 + 2 + strSz + blobSz + SimpleIndexSize(rowCounts, 0x08);          // MethodDef
    case 0x07: return SimpleIndexSize(rowCounts, 0x08);                                       // ParamPtr
    case 0x08: return 2 + 2 + strSz;                                                          // Param
    case 0x09: return SimpleIndexSize(rowCounts, 0x02) + szTypeDefOrRef;                      // InterfaceImpl
    case 0x0A: return szMemberRefParent + strSz + blobSz;                                     // MemberRef
    case 0x0B: return 2 + szHasConstant + blobSz;                                             // Constant
    case 0x0C: return szHasCustomAttr + szCustomAttrType + blobSz;                            // CustomAttribute
    case 0x0D: return szHasFieldMarshal + blobSz;                                             // FieldMarshal
    case 0x0E: return 2 + szHasDeclSec + blobSz;                                              // DeclSecurity
    case 0x0F: return 2 + 4 + SimpleIndexSize(rowCounts, 0x02);                               // ClassLayout
    case 0x10: return 4 + SimpleIndexSize(rowCounts, 0x04);                                   // FieldLayout
    case 0x11: return blobSz;                                                                 // StandAloneSig
    case 0x12: return SimpleIndexSize(rowCounts, 0x02) + SimpleIndexSize(rowCounts, 0x14);    // EventMap
    case 0x13: return SimpleIndexSize(rowCounts, 0x14);                                       // EventPtr
    case 0x14: return 2 + strSz + szTypeDefOrRef;                                             // Event
    case 0x15: return SimpleIndexSize(rowCounts, 0x02) + SimpleIndexSize(rowCounts, 0x17);    // PropertyMap
    case 0x16: return SimpleIndexSize(rowCounts, 0x17);                                       // PropertyPtr
    case 0x17: return 2 + strSz + blobSz;                                                     // Property
    case 0x18: return 2 + SimpleIndexSize(rowCounts, 0x06) + szHasSemantics;                  // MethodSemantics
    case 0x19: return SimpleIndexSize(rowCounts, 0x02) + szMethodDefOrRef * 2;                // MethodImpl
    case 0x1A: return strSz;                                                                  // ModuleRef
    case 0x1B: return blobSz;                                                                 // TypeSpec
    case 0x1C: return 2 + szMemberForwarded + strSz + SimpleIndexSize(rowCounts, 0x1A);       // ImplMap
    case 0x1D: return 4 + SimpleIndexSize(rowCounts, 0x04);                                   // FieldRVA
    case 0x1E: return 4 + 4;                                                                  // ENCLog
    case 0x1F: return 4;                                                                      // ENCMap
    case 0x20: return 4 + 2 * 4 + 4 + blobSz + strSz * 2;                                     // Assembly
    default: return 0;
    }
}

} // namespace

bool TryReadClrAssemblyName(const uint8_t* data, size_t size, std::string& outAssemblyName) {
    outAssemblyName.clear();
    if (!data || size < sizeof(IMAGE_DOS_HEADER)) return false;

    IMAGE_DOS_HEADER dos{};
    if (!ReadStruct(data, size, 0, dos) || dos.e_magic != IMAGE_DOS_SIGNATURE) return false;
    if (dos.e_lfanew <= 0 || static_cast<size_t>(dos.e_lfanew) + sizeof(DWORD) + sizeof(IMAGE_FILE_HEADER) > size) {
        return false;
    }

    DWORD ntSig = 0;
    IMAGE_FILE_HEADER fh{};
    if (!ReadStruct(data, size, static_cast<size_t>(dos.e_lfanew), ntSig) || ntSig != IMAGE_NT_SIGNATURE) {
        return false;
    }
    const size_t fhOff = static_cast<size_t>(dos.e_lfanew) + sizeof(DWORD);
    if (!ReadStruct(data, size, fhOff, fh)) return false;

    const size_t optOff = fhOff + sizeof(IMAGE_FILE_HEADER);
    WORD optMagic = 0;
    if (!ReadStruct(data, size, optOff, optMagic)) return false;

    uint32_t sizeOfHeaders = 0;
    IMAGE_DATA_DIRECTORY cliDir{};
    if (optMagic == IMAGE_NT_OPTIONAL_HDR32_MAGIC) {
        IMAGE_OPTIONAL_HEADER32 opt32{};
        if (!ReadStruct(data, size, optOff, opt32)) return false;
        sizeOfHeaders = opt32.SizeOfHeaders;
        if (opt32.NumberOfRvaAndSizes <= IMAGE_DIRECTORY_ENTRY_COM_DESCRIPTOR) return false;
        cliDir = opt32.DataDirectory[IMAGE_DIRECTORY_ENTRY_COM_DESCRIPTOR];
    } else if (optMagic == IMAGE_NT_OPTIONAL_HDR64_MAGIC) {
        IMAGE_OPTIONAL_HEADER64 opt64{};
        if (!ReadStruct(data, size, optOff, opt64)) return false;
        sizeOfHeaders = opt64.SizeOfHeaders;
        if (opt64.NumberOfRvaAndSizes <= IMAGE_DIRECTORY_ENTRY_COM_DESCRIPTOR) return false;
        cliDir = opt64.DataDirectory[IMAGE_DIRECTORY_ENTRY_COM_DESCRIPTOR];
    } else {
        return false;
    }

    if (cliDir.VirtualAddress == 0 || cliDir.Size < sizeof(IMAGE_COR20_HEADER)) return false;

    const size_t secOff = optOff + fh.SizeOfOptionalHeader;
    if (secOff > size || static_cast<size_t>(fh.NumberOfSections) * sizeof(IMAGE_SECTION_HEADER) > size - secOff) {
        return false;
    }
    std::vector<IMAGE_SECTION_HEADER> sections(fh.NumberOfSections);
    if (fh.NumberOfSections > 0) {
        std::memcpy(sections.data(), data + secOff, sections.size() * sizeof(IMAGE_SECTION_HEADER));
    }

    size_t cliOff = 0;
    if (!RvaToFileOffset(cliDir.VirtualAddress, sections, sizeOfHeaders, size, cliOff)) return false;

    IMAGE_COR20_HEADER cor{};
    if (!ReadStruct(data, size, cliOff, cor)) return false;
    if (cor.MetaData.VirtualAddress == 0 || cor.MetaData.Size < 16) return false;

    size_t mdRootOff = 0;
    if (!RvaToFileOffset(cor.MetaData.VirtualAddress, sections, sizeOfHeaders, size, mdRootOff)) return false;

    uint32_t bsjbSig = 0;
    if (!ReadStruct(data, size, mdRootOff, bsjbSig) || bsjbSig != 0x424A5342u) return false; // "BSJB"

    uint32_t verLen = 0;
    if (!ReadStruct(data, size, mdRootOff + 12, verLen)) return false;
    if (verLen > 256 || mdRootOff + 16 + verLen + 4 > size) return false;

    const size_t flagsOff = mdRootOff + 16 + ((verLen + 3u) & ~3u);
    uint16_t streamCount = 0;
    if (!ReadStruct(data, size, flagsOff + 2, streamCount)) return false;

    size_t cur = flagsOff + 4;
    size_t tablesStreamOff = 0;
    size_t tablesStreamSize = 0;
    size_t stringsStreamOff = 0;
    size_t stringsStreamSize = 0;

    for (uint16_t i = 0; i < streamCount; ++i) {
        uint32_t sOff = 0;
        uint32_t sSz = 0;
        if (!ReadStruct(data, size, cur, sOff) || !ReadStruct(data, size, cur + 4, sSz)) return false;
        cur += 8;

        size_t nameStart = cur;
        while (cur < size && data[cur] != 0 && (cur - nameStart) < 32) {
            ++cur;
        }
        if (cur >= size || data[cur] != 0) return false;
        std::string streamName(reinterpret_cast<const char*>(data + nameStart), cur - nameStart);
        ++cur;
        cur = (cur + 3u) & ~size_t(3);

        if (sOff > size || mdRootOff + sOff > size || sSz > size - (mdRootOff + sOff)) return false;
        if (streamName == "#~" || streamName == "#-") {
            tablesStreamOff = mdRootOff + sOff;
            tablesStreamSize = sSz;
        } else if (streamName == "#Strings") {
            stringsStreamOff = mdRootOff + sOff;
            stringsStreamSize = sSz;
        }
    }

    if (tablesStreamOff == 0 || tablesStreamSize < 24 || stringsStreamOff == 0 || stringsStreamSize == 0) {
        return false;
    }

    uint8_t heapSizes = 0;
    uint64_t validMask = 0;
    if (!ReadStruct(data, size, tablesStreamOff + 6, heapSizes)) return false;
    if (!ReadStruct(data, size, tablesStreamOff + 8, validMask)) return false;

    // Assembly table (0x20) must be present
    if ((validMask & (1ULL << 0x20)) == 0) return false;

    const uint32_t strSz = (heapSizes & 0x01u) ? 4u : 2u;
    const uint32_t guidSz = (heapSizes & 0x02u) ? 4u : 2u;
    const uint32_t blobSz = (heapSizes & 0x04u) ? 4u : 2u;

    std::array<uint32_t, 64> rowCounts{};
    size_t rowCountsPos = tablesStreamOff + 24;
    for (uint8_t t = 0; t < 64; ++t) {
        if ((validMask & (1ULL << t)) != 0) {
            uint32_t cnt = 0;
            if (!ReadStruct(data, size, rowCountsPos, cnt)) return false;
            rowCounts[t] = cnt;
            rowCountsPos += 4;
        }
    }

    if (rowCounts[0x20] == 0) return false;

    size_t tableDataPos = rowCountsPos;
    for (uint8_t t = 0; t < 0x20; ++t) {
        if ((validMask & (1ULL << t)) != 0 && rowCounts[t] > 0) {
            const uint32_t rowSz = ComputeTableRowSize(t, rowCounts, strSz, guidSz, blobSz);
            if (rowSz == 0) return false;
            const uint64_t bytes = static_cast<uint64_t>(rowSz) * rowCounts[t];
            if (bytes > (tablesStreamOff + tablesStreamSize) - tableDataPos) return false;
            tableDataPos += static_cast<size_t>(bytes);
        }
    }

    // Assembly row 0: HashAlgId(4) + Version(8) + Flags(4) + PublicKey(blobSz) + Name(strSz)
    const size_t nameFieldOff = tableDataPos + 16 + blobSz;
    uint32_t nameStrIdx = 0;
    if (strSz == 4) {
        if (!ReadStruct(data, size, nameFieldOff, nameStrIdx)) return false;
    } else {
        uint16_t idx16 = 0;
        if (!ReadStruct(data, size, nameFieldOff, idx16)) return false;
        nameStrIdx = idx16;
    }

    if (nameStrIdx >= stringsStreamSize) return false;
    const size_t strStart = stringsStreamOff + nameStrIdx;
    const size_t strMaxEnd = stringsStreamOff + stringsStreamSize;
    size_t strEnd = strStart;
    while (strEnd < strMaxEnd && data[strEnd] != 0) {
        ++strEnd;
    }
    if (strEnd == strStart || strEnd >= strMaxEnd) return false;

    outAssemblyName.assign(reinterpret_cast<const char*>(data + strStart), strEnd - strStart);
    return !outAssemblyName.empty();
}

bool PatchModuleIat(
    HMODULE module,
    const char* targetDllName,
    const char* targetFuncName,
    void* hookFunc,
    void** outOriginalFunc) {
    if (!module || !targetDllName || !targetFuncName || !hookFunc) return false;

    auto* base = reinterpret_cast<uint8_t*>(module);
    const auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return false;

    const auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS32*>(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return false;

    const auto& importDir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (importDir.VirtualAddress == 0 || importDir.Size == 0) return false;

    const auto* desc = reinterpret_cast<const IMAGE_IMPORT_DESCRIPTOR*>(base + importDir.VirtualAddress);
    const auto* descEnd = reinterpret_cast<const IMAGE_IMPORT_DESCRIPTOR*>(
        base + importDir.VirtualAddress + importDir.Size);

    for (; desc < descEnd && desc->Name != 0; ++desc) {
        const char* dllName = reinterpret_cast<const char*>(base + desc->Name);
        if (_stricmp(dllName, targetDllName) != 0) continue;

        auto* iat = reinterpret_cast<IMAGE_THUNK_DATA32*>(base + desc->FirstThunk);
        const auto* ilt = desc->OriginalFirstThunk
            ? reinterpret_cast<const IMAGE_THUNK_DATA32*>(base + desc->OriginalFirstThunk)
            : reinterpret_cast<const IMAGE_THUNK_DATA32*>(iat);

        FARPROC expectedProc = nullptr;
        if (!desc->OriginalFirstThunk) {
            if (HMODULE targetMod = GetModuleHandleA(dllName)) {
                expectedProc = GetProcAddress(targetMod, targetFuncName);
            }
        }

        for (; iat->u1.Function != 0; ++iat, ++ilt) {
            bool match = false;
            if (desc->OriginalFirstThunk && !IMAGE_SNAP_BY_ORDINAL32(ilt->u1.Ordinal)) {
                const auto* impByName = reinterpret_cast<const IMAGE_IMPORT_BY_NAME*>(base + ilt->u1.AddressOfData);
                if (std::strcmp(reinterpret_cast<const char*>(impByName->Name), targetFuncName) == 0) {
                    match = true;
                }
            } else if (expectedProc != nullptr) {
                if (reinterpret_cast<void*>(iat->u1.Function) == reinterpret_cast<void*>(expectedProc)) {
                    match = true;
                }
            }

            if (match) {
                DWORD oldProt = 0;
                if (!VirtualProtect(&iat->u1.Function, sizeof(iat->u1.Function), PAGE_READWRITE, &oldProt)) {
                    return false;
                }
                if (outOriginalFunc) {
                    *outOriginalFunc = reinterpret_cast<void*>(iat->u1.Function);
                }
                iat->u1.Function = reinterpret_cast<DWORD>(hookFunc);
                DWORD dummy = 0;
                VirtualProtect(&iat->u1.Function, sizeof(iat->u1.Function), oldProt, &dummy);
                return true;
            }
        }
    }

    return false;
}

} // namespace corebridge
