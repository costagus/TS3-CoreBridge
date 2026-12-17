#include "corebridge/telemetry.hpp"

#include <algorithm>
#include <array>
#include <cstring>
#include <mutex>

namespace corebridge {

namespace {

constexpr size_t kRingCapacity = 16384;
constexpr size_t kMaxFixedPayloadSize = 64;

struct RingSlot {
    uint16_t recordType = 0;
    uint16_t payloadSize = 0;
    uint8_t payload[kMaxFixedPayloadSize]{};
};

std::mutex g_ringMutex;
std::array<RingSlot, kRingCapacity> g_ring{};
size_t g_ringHead = 0;
size_t g_ringTail = 0;
size_t g_ringCount = 0;

std::atomic<bool> g_running{ false };
std::atomic<bool> g_clientConnected{ false };
std::atomic<bool> g_profilerEnabled{ true };
std::atomic<uint32_t> g_sequence{ 1 };

std::atomic<int64_t> g_lastSimTickCount{ -1 };
std::atomic<int64_t> g_prevFrameQpc{ 0 };
std::atomic<uint32_t> g_lowLodWakeups{ 0 };
std::atomic<uint32_t> g_highLodWakeups{ 0 };

SessionMetaConfig g_sessionMeta{};
MonoGcUsedBytesCallback g_monoUsedFn = nullptr;
int64_t g_cachedQpcFreq = 0;

HANDLE g_stopEvent = nullptr;
HANDLE g_dataEvent = nullptr;
HANDLE g_pipeThread = nullptr;
HANDLE g_memThread = nullptr;

int64_t QueryQpcFrequencyInit() {
    LARGE_INTEGER li{};
    QueryPerformanceFrequency(&li);
    return (li.QuadPart > 0) ? li.QuadPart : 10000000LL;
}

void EnqueueFixedRecord(TelemetryRecordType type, const void* payload, uint16_t payloadSize) {
    if (!g_running.load(std::memory_order_acquire)) return;
    if (!g_clientConnected.load(std::memory_order_relaxed)) return;
    if (payloadSize > kMaxFixedPayloadSize) return;

    {
        std::lock_guard<std::mutex> lock(g_ringMutex);
        if (g_ringCount == kRingCapacity) {
            // Drop oldest to stay bounded and non-blocking
            g_ringHead = (g_ringHead + 1) % kRingCapacity;
            --g_ringCount;
        }
        RingSlot& slot = g_ring[g_ringTail];
        slot.recordType = static_cast<uint16_t>(type);
        slot.payloadSize = payloadSize;
        if (payload && payloadSize > 0) {
            std::memcpy(slot.payload, payload, payloadSize);
        }
        g_ringTail = (g_ringTail + 1) % kRingCapacity;
        ++g_ringCount;
    }

    if (g_dataEvent) {
        SetEvent(g_dataEvent);
    }
}

bool DequeueFixedRecord(RingSlot& outSlot) {
    std::lock_guard<std::mutex> lock(g_ringMutex);
    if (g_ringCount == 0) return false;
    outSlot = g_ring[g_ringHead];
    g_ringHead = (g_ringHead + 1) % kRingCapacity;
    --g_ringCount;
    return true;
}

void ClearRingBuffer() {
    std::lock_guard<std::mutex> lock(g_ringMutex);
    g_ringHead = 0;
    g_ringTail = 0;
    g_ringCount = 0;
}

bool WriteAllOverlapped(HANDLE hPipe, const uint8_t* data, DWORD len, HANDLE stopEvent) {
    DWORD writtenTotal = 0;
    while (writtenTotal < len) {
        OVERLAPPED ov{};
        ov.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        if (!ov.hEvent) return false;

        DWORD chunk = 0;
        BOOL ok = WriteFile(hPipe, data + writtenTotal, len - writtenTotal, &chunk, &ov);
        if (!ok) {
            DWORD err = GetLastError();
            if (err == ERROR_IO_PENDING) {
                HANDLE waits[2] = { stopEvent, ov.hEvent };
                DWORD w = WaitForMultipleObjects(2, waits, FALSE, 2000);
                if (w != WAIT_OBJECT_0 + 1) {
                    CancelIo(hPipe);
                    CloseHandle(ov.hEvent);
                    return false;
                }
                if (!GetOverlappedResult(hPipe, &ov, &chunk, FALSE)) {
                    CloseHandle(ov.hEvent);
                    return false;
                }
            } else {
                CloseHandle(ov.hEvent);
                return false;
            }
        }
        CloseHandle(ov.hEvent);
        if (chunk == 0) return false;
        writtenTotal += chunk;
    }
    return true;
}

DWORD WINAPI PipeWriterThreadProc(LPVOID) {
    const std::wstring pipeName = ResolveTelemetryPipeName();
    const std::vector<uint8_t> sessionPayload = BuildSessionMetaPayload(g_sessionMeta);

    while (g_running.load(std::memory_order_acquire)) {
        HANDLE hPipe = CreateNamedPipeW(
            pipeName.c_str(),
            PIPE_ACCESS_OUTBOUND | FILE_FLAG_OVERLAPPED,
            PIPE_TYPE_BYTE | PIPE_WAIT,
            1,
            256 * 1024,
            4096,
            0,
            nullptr);

        if (hPipe == INVALID_HANDLE_VALUE) {
            if (WaitForSingleObject(g_stopEvent, 250) == WAIT_OBJECT_0) break;
            continue;
        }

        OVERLAPPED connOv{};
        connOv.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        bool connected = false;

        if (connOv.hEvent) {
            BOOL ok = ConnectNamedPipe(hPipe, &connOv);
            if (ok) {
                connected = true;
            } else {
                DWORD err = GetLastError();
                if (err == ERROR_PIPE_CONNECTED) {
                    connected = true;
                } else if (err == ERROR_IO_PENDING) {
                    HANDLE waits[2] = { g_stopEvent, connOv.hEvent };
                    DWORD w = WaitForMultipleObjects(2, waits, FALSE, INFINITE);
                    if (w == WAIT_OBJECT_0 + 1) {
                        DWORD dummy = 0;
                        connected = GetOverlappedResult(hPipe, &connOv, &dummy, FALSE) != FALSE;
                    } else {
                        CancelIo(hPipe);
                    }
                }
            }
            CloseHandle(connOv.hEvent);
        }

        if (!connected || !g_running.load(std::memory_order_acquire)) {
            CloseHandle(hPipe);
            continue;
        }

        ClearRingBuffer();

        // Immediately send SessionMeta on every connect/reconnect
        const uint32_t metaSeq = g_sequence.fetch_add(1, std::memory_order_relaxed);
        std::vector<uint8_t> metaPkt = BuildTelemetryPacket(
            TelemetryRecordType::SessionMeta,
            metaSeq,
            sessionPayload.data(),
            static_cast<uint32_t>(sessionPayload.size()));

        if (!WriteAllOverlapped(hPipe, metaPkt.data(), static_cast<DWORD>(metaPkt.size()), g_stopEvent)) {
            DisconnectNamedPipe(hPipe);
            CloseHandle(hPipe);
            continue;
        }

        g_clientConnected.store(true, std::memory_order_release);

        std::vector<uint8_t> batchBuf;
        batchBuf.reserve(16 * 1024);

        while (g_running.load(std::memory_order_acquire)) {
            batchBuf.clear();
            RingSlot slot{};
            int drained = 0;
            while (drained < 256 && DequeueFixedRecord(slot)) {
                const uint32_t seq = g_sequence.fetch_add(1, std::memory_order_relaxed);
                TelemetryHeader hdr{};
                hdr.magic = kTelemetryMagic;
                hdr.version = kTelemetryVersion;
                hdr.recordType = slot.recordType;
                hdr.payloadSize = slot.payloadSize;
                hdr.sequence = seq;

                const size_t oldSz = batchBuf.size();
                batchBuf.resize(oldSz + sizeof(TelemetryHeader) + slot.payloadSize);
                std::memcpy(batchBuf.data() + oldSz, &hdr, sizeof(TelemetryHeader));
                if (slot.payloadSize > 0) {
                    std::memcpy(batchBuf.data() + oldSz + sizeof(TelemetryHeader), slot.payload, slot.payloadSize);
                }
                ++drained;
            }

            if (!batchBuf.empty()) {
                if (!WriteAllOverlapped(hPipe, batchBuf.data(), static_cast<DWORD>(batchBuf.size()), g_stopEvent)) {
                    break;
                }
                continue;
            }

            HANDLE waits[2] = { g_stopEvent, g_dataEvent };
            DWORD w = WaitForMultipleObjects(2, waits, FALSE, 250);
            if (w == WAIT_OBJECT_0) {
                break;
            }
        }

        g_clientConnected.store(false, std::memory_order_release);
        FlushFileBuffers(hPipe);
        DisconnectNamedPipe(hPipe);
        CloseHandle(hPipe);
    }

    return 0;
}

DWORD WINAPI MemorySamplerThreadProc(LPVOID) {
    while (g_running.load(std::memory_order_acquire)) {
        if (WaitForSingleObject(g_stopEvent, 250) == WAIT_OBJECT_0) {
            break;
        }
        if (!g_clientConnected.load(std::memory_order_relaxed)) {
            continue;
        }

        MemoryStats32Payload stats{};
        stats.timestampQpc = GetQpcNowTicks();
        MeasureProcessMemoryStats32(
            &stats.totalVaKb,
            &stats.committedVaKb,
            &stats.largestFreeBlockKb,
            &stats.totalFreeVaKb,
            &stats.monoUsedBytes,
            g_monoUsedFn);

        EnqueueFixedRecord(TelemetryRecordType::MemoryStats32, &stats, sizeof(stats));
    }
    return 0;
}

} // namespace

std::vector<uint8_t> BuildSessionMetaPayload(const SessionMetaConfig& meta) {
    const uint16_t profileLen = static_cast<uint16_t>((std::min<size_t>)(meta.profileName.size(), 1024));
    const uint16_t worldLen = static_cast<uint16_t>((std::min<size_t>)(meta.worldName.size(), 1024));

    std::vector<uint8_t> out;
    out.resize(4 + 8 + 8 + 4 + 2 + profileLen + 2 + worldLen);

    size_t pos = 0;
    auto writePod = [&](const void* src, size_t sz) {
        std::memcpy(out.data() + pos, src, sz);
        pos += sz;
    };

    writePod(&meta.pid, sizeof(uint32_t));
    writePod(&meta.qpcFrequency, sizeof(int64_t));
    writePod(&meta.sessionStartUnixMs, sizeof(int64_t));
    writePod(&meta.flags, sizeof(uint32_t));
    writePod(&profileLen, sizeof(uint16_t));
    if (profileLen > 0) writePod(meta.profileName.data(), profileLen);
    writePod(&worldLen, sizeof(uint16_t));
    if (worldLen > 0) writePod(meta.worldName.data(), worldLen);

    return out;
}

std::vector<uint8_t> BuildTelemetryPacket(TelemetryRecordType type, uint32_t sequence, const void* payload, uint32_t payloadSize) {
    TelemetryHeader hdr{};
    hdr.magic = kTelemetryMagic;
    hdr.version = kTelemetryVersion;
    hdr.recordType = static_cast<uint16_t>(type);
    hdr.payloadSize = payloadSize;
    hdr.sequence = sequence;

    std::vector<uint8_t> pkt(sizeof(TelemetryHeader) + payloadSize);
    std::memcpy(pkt.data(), &hdr, sizeof(TelemetryHeader));
    if (payload && payloadSize > 0) {
        std::memcpy(pkt.data() + sizeof(TelemetryHeader), payload, payloadSize);
    }
    return pkt;
}

void MeasureProcessMemoryStats32(
    uint32_t* outTotalVaKb,
    uint32_t* outCommittedVaKb,
    uint32_t* outLargestFreeKb,
    uint32_t* outTotalFreeKb,
    int64_t* outMonoUsedBytes,
    MonoGcUsedBytesCallback monoUsedFn) {
    SYSTEM_INFO si{};
    GetSystemInfo(&si);

    const uintptr_t maxAddr = reinterpret_cast<uintptr_t>(si.lpMaximumApplicationAddress);
    uintptr_t addr = 0;

    uint64_t totalBytes = 0;
    uint64_t committedBytes = 0;
    uint64_t freeBytes = 0;
    uint64_t largestFree = 0;

    MEMORY_BASIC_INFORMATION mbi{};
    while (addr < maxAddr) {
        if (VirtualQuery(reinterpret_cast<LPCVOID>(addr), &mbi, sizeof(mbi)) == 0) {
            break;
        }
        const uint64_t regionSize = static_cast<uint64_t>(mbi.RegionSize);
        totalBytes += regionSize;

        if (mbi.State == MEM_COMMIT) {
            committedBytes += regionSize;
        } else if (mbi.State == MEM_FREE) {
            freeBytes += regionSize;
            if (regionSize > largestFree) {
                largestFree = regionSize;
            }
        }

        const uintptr_t next = reinterpret_cast<uintptr_t>(mbi.BaseAddress) + mbi.RegionSize;
        if (next <= addr) break;
        addr = next;
    }

    if (outTotalVaKb) *outTotalVaKb = static_cast<uint32_t>(totalBytes >> 10);
    if (outCommittedVaKb) *outCommittedVaKb = static_cast<uint32_t>(committedBytes >> 10);
    if (outLargestFreeKb) *outLargestFreeKb = static_cast<uint32_t>(largestFree >> 10);
    if (outTotalFreeKb) *outTotalFreeKb = static_cast<uint32_t>(freeBytes >> 10);
    if (outMonoUsedBytes) {
        *outMonoUsedBytes = monoUsedFn ? monoUsedFn() : 0;
    }
}

std::wstring ResolveTelemetryPipeName() {
    wchar_t buf[512]{};
    DWORD n = GetEnvironmentVariableW(L"TS3_COREBRIDGE_PIPE_NAME", buf, static_cast<DWORD>(std::size(buf)));
    if (n > 0 && n < std::size(buf)) {
        return std::wstring(buf, n);
    }
    return L"\\\\.\\pipe\\TS3CoreBridgeTelemetry";
}

void InitTelemetry(const SessionMetaConfig& meta, MonoGcUsedBytesCallback monoUsedFn) {
    if (g_running.exchange(true)) return;

    g_cachedQpcFreq = (meta.qpcFrequency > 0) ? meta.qpcFrequency : QueryQpcFrequencyInit();
    g_sessionMeta = meta;
    g_sessionMeta.qpcFrequency = g_cachedQpcFreq;
    g_monoUsedFn = monoUsedFn;

    g_lastSimTickCount.store(-1, std::memory_order_relaxed);
    g_prevFrameQpc.store(0, std::memory_order_relaxed);
    g_lowLodWakeups.store(0, std::memory_order_relaxed);
    g_highLodWakeups.store(0, std::memory_order_relaxed);
    g_sequence.store(1, std::memory_order_relaxed);
    ClearRingBuffer();

    wchar_t enabledBuf[16]{};
    DWORD enLen = GetEnvironmentVariableW(L"TS3_COREBRIDGE_PROFILER_ENABLED", enabledBuf, static_cast<DWORD>(std::size(enabledBuf)));
    if (enLen > 0 && enabledBuf[0] == L'0') {
        g_profilerEnabled.store(false, std::memory_order_relaxed);
    }

    g_stopEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    g_dataEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);

    g_pipeThread = CreateThread(nullptr, 0, PipeWriterThreadProc, nullptr, 0, nullptr);
    g_memThread = CreateThread(nullptr, 0, MemorySamplerThreadProc, nullptr, 0, nullptr);
}

void ShutdownTelemetry() {
    if (!g_running.exchange(false)) return;

    g_clientConnected.store(false, std::memory_order_release);
    if (g_stopEvent) SetEvent(g_stopEvent);

    if (g_pipeThread) {
        WaitForSingleObject(g_pipeThread, 3000);
        CloseHandle(g_pipeThread);
        g_pipeThread = nullptr;
    }
    if (g_memThread) {
        WaitForSingleObject(g_memThread, 3000);
        CloseHandle(g_memThread);
        g_memThread = nullptr;
    }
    if (g_stopEvent) {
        CloseHandle(g_stopEvent);
        g_stopEvent = nullptr;
    }
    if (g_dataEvent) {
        CloseHandle(g_dataEvent);
        g_dataEvent = nullptr;
    }
    ClearRingBuffer();
}

void SetTelemetryProfilerEnabled(bool enabled) {
    g_profilerEnabled.store(enabled, std::memory_order_release);
}

bool IsTelemetryProfilerEnabled() {
    return g_profilerEnabled.load(std::memory_order_acquire);
}

int64_t GetQpcNowTicks() {
    LARGE_INTEGER li{};
    QueryPerformanceCounter(&li);
    return li.QuadPart;
}

int64_t GetQpcFrequencyValue() {
    if (g_cachedQpcFreq <= 0) {
        g_cachedQpcFreq = QueryQpcFrequencyInit();
    }
    return g_cachedQpcFreq;
}

void RecordProfileSample(uint32_t probeId, int64_t startTicks, int64_t endTicks, uint64_t tag, uint32_t flags) {
    if (!g_profilerEnabled.load(std::memory_order_relaxed)) return;

    // ProbeId 8 (SimUpdate.Simulate) drives LowLOD vs HighLOD wakeup counters drained by FrameTick
    if (probeId == 8) {
        if (tag != 0) {
            g_highLodWakeups.fetch_add(1, std::memory_order_relaxed);
        } else {
            g_lowLodWakeups.fetch_add(1, std::memory_order_relaxed);
        }
    }

    ProfileSamplePayload p{};
    p.probeId = probeId;
    p.callCount = 1;
    p.startTicks = startTicks;
    p.endTicks = endTicks;
    p.tag = tag;
    p.flags = flags;
    p.reserved = 0;

    EnqueueFixedRecord(TelemetryRecordType::ProfileSample, &p, sizeof(p));
}

void RecordRouteEvent(uint32_t eventKind, uint32_t resultType, int64_t durationTicks, uint64_t actorId, uint64_t lotId, uint32_t flags) {
    if (!g_profilerEnabled.load(std::memory_order_relaxed)) return;

    RouteEventPayload p{};
    p.timestampQpc = GetQpcNowTicks();
    p.durationTicks = durationTicks;
    p.actorId = actorId;
    p.lotId = lotId;
    p.eventKind = eventKind;
    p.resultAndFlags = (resultType & 0xFFFFu) | (flags & 0xFFFF0000u);

    EnqueueFixedRecord(TelemetryRecordType::RouteEvent, &p, sizeof(p));
}

void RecordFrameTick(int64_t simTickCount, int64_t qpcTicks) {
    if (!g_profilerEnabled.load(std::memory_order_relaxed)) return;

    int64_t prev = g_lastSimTickCount.load(std::memory_order_relaxed);
    while (simTickCount > prev) {
        if (g_lastSimTickCount.compare_exchange_weak(prev, simTickCount, std::memory_order_acq_rel)) {
            const int64_t prevQpc = g_prevFrameQpc.exchange(qpcTicks, std::memory_order_acq_rel);
            double frameMs = 0.0;
            const int64_t freq = GetQpcFrequencyValue();
            if (prevQpc > 0 && qpcTicks > prevQpc && freq > 0) {
                frameMs = static_cast<double>(qpcTicks - prevQpc) * 1000.0 / static_cast<double>(freq);
            }

            const uint32_t lowWake = g_lowLodWakeups.exchange(0, std::memory_order_acq_rel);
            const uint32_t highWake = g_highLodWakeups.exchange(0, std::memory_order_acq_rel);

            FrameTickPayload p{};
            p.timestampQpc = qpcTicks;
            p.frameTimeMs = frameMs;
            p.simTickCount = static_cast<uint32_t>(simTickCount);
            p.lowLodWakeups = lowWake;
            p.highLodWakeups = highWake;
            p.ioReadUs = 0;

            EnqueueFixedRecord(TelemetryRecordType::FrameTick, &p, sizeof(p));
            break;
        }
    }
}

} // namespace corebridge
