#pragma once

#include <Windows.h>
#include <atomic>
#include <cstdint>
#include <string>
#include <vector>

namespace corebridge {

inline constexpr uint32_t kTelemetryMagic = 0x33535443u; // "CTS3" little-endian
inline constexpr uint16_t kTelemetryVersion = 1u;

enum class TelemetryRecordType : uint16_t {
    SessionMeta = 1,
    FrameTick = 2,
    MemoryStats32 = 3,
    ProfileSample = 4,
    RouteEvent = 5,
};

enum SessionFlags : uint32_t {
    kSessionFlagApexRadiance = 0x01u,
    kSessionFlagSmoothPatch = 0x02u,
    kSessionFlagMonoPatcher = 0x04u,
    kSessionFlagProfileIsolated = 0x08u,
};

#pragma pack(push, 1)
struct TelemetryHeader {
    uint32_t magic;
    uint16_t version;
    uint16_t recordType;
    uint32_t payloadSize;
    uint32_t sequence;
};

struct FrameTickPayload {
    int64_t timestampQpc;
    double frameTimeMs;
    uint32_t simTickCount;
    uint32_t lowLodWakeups;
    uint32_t highLodWakeups;
    uint32_t ioReadUs;
};

struct MemoryStats32Payload {
    int64_t timestampQpc;
    uint32_t totalVaKb;
    uint32_t committedVaKb;
    uint32_t largestFreeBlockKb;
    uint32_t totalFreeVaKb;
    int64_t monoUsedBytes;
};

struct ProfileSamplePayload {
    uint32_t probeId;
    uint32_t callCount;
    int64_t startTicks;
    int64_t endTicks;
    uint64_t tag;
    uint32_t flags;
    uint32_t reserved;
};

struct RouteEventPayload {
    int64_t timestampQpc;
    int64_t durationTicks;
    uint64_t actorId;
    uint64_t lotId;
    uint32_t eventKind;
    uint32_t resultAndFlags;
};
#pragma pack(pop)

static_assert(sizeof(TelemetryHeader) == 16, "TelemetryHeader must be 16 bytes");
static_assert(sizeof(FrameTickPayload) == 32, "FrameTickPayload must be 32 bytes");
static_assert(sizeof(MemoryStats32Payload) == 32, "MemoryStats32Payload must be 32 bytes");
static_assert(sizeof(ProfileSamplePayload) == 40, "ProfileSamplePayload must be 40 bytes");
static_assert(sizeof(RouteEventPayload) == 40, "RouteEventPayload must be 40 bytes");

struct SessionMetaConfig {
    uint32_t pid = 0;
    int64_t qpcFrequency = 0;
    int64_t sessionStartUnixMs = 0;
    uint32_t flags = 0;
    std::string profileName;
    std::string worldName;
};

using MonoGcUsedBytesCallback = int64_t(*)();

// Serialization helpers (also used by offline protocol tests)
std::vector<uint8_t> BuildSessionMetaPayload(const SessionMetaConfig& meta);
std::vector<uint8_t> BuildTelemetryPacket(TelemetryRecordType type, uint32_t sequence, const void* payload, uint32_t payloadSize);

// Measures 32-bit VA via VirtualQuery and queries monoUsedBytes via callback if provided.
void MeasureProcessMemoryStats32(
    uint32_t* outTotalVaKb,
    uint32_t* outCommittedVaKb,
    uint32_t* outLargestFreeKb,
    uint32_t* outTotalFreeKb,
    int64_t* outMonoUsedBytes,
    MonoGcUsedBytesCallback monoUsedFn);

// Lifecycle & telemetry API
std::wstring ResolveTelemetryPipeName();
void InitTelemetry(const SessionMetaConfig& meta, MonoGcUsedBytesCallback monoUsedFn);
void ShutdownTelemetry();

void SetTelemetryProfilerEnabled(bool enabled);
bool IsTelemetryProfilerEnabled();

int64_t GetQpcNowTicks();
int64_t GetQpcFrequencyValue();

void RecordProfileSample(uint32_t probeId, int64_t startTicks, int64_t endTicks, uint64_t tag, uint32_t flags);
void RecordRouteEvent(uint32_t eventKind, uint32_t resultType, int64_t durationTicks, uint64_t actorId, uint64_t lotId, uint32_t flags);
void RecordFrameTick(int64_t simTickCount, int64_t qpcTicks);

} // namespace corebridge
