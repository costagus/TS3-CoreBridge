using System.Buffers.Binary;
using System.Text;

namespace Companion64.Protocol;

public enum TelemetryRecordType : ushort
{
    SessionMeta = 1,
    FrameTick = 2,
    MemoryStats32 = 3,
    ProfileSample = 4,
    RouteEvent = 5
}

[Flags]
public enum SessionMetaFlags : uint
{
    None = 0,
    ApexRadiance = 0x01,
    SmoothPatch = 0x02,
    MonoPatcher = 0x04,
    ProfileIsolated = 0x08
}

public enum RouteEventKind : uint
{
    Plan = 1,
    Replan = 2,
    RouteFail = 3,
    GoHome = 4,
    Houseboat = 5,
    SubwayStation = 6,
    ElevatorSpinWait = 7
}

public readonly record struct TelemetryHeader(
    uint Magic,
    ushort Version,
    TelemetryRecordType RecordType,
    uint PayloadSize,
    uint Sequence);

public sealed record SessionMetaPacket(
    uint Pid,
    long QpcFrequency,
    long SessionStartUnixMs,
    SessionMetaFlags Flags,
    string ProfileName,
    string WorldName);

public readonly record struct FrameTickPacket(
    long TimestampQpc,
    double FrameTimeMs,
    uint SimTickCount,
    uint LowLodWakeups,
    uint HighLodWakeups,
    uint IoReadUs);

public readonly record struct MemoryStats32Packet(
    long TimestampQpc,
    uint TotalVaKb,
    uint CommittedVaKb,
    uint LargestFreeBlockKb,
    uint TotalFreeVaKb,
    long MonoUsedBytes);

public readonly record struct ProfileSamplePacket(
    uint ProbeId,
    uint CallCount,
    long StartTicks,
    long EndTicks,
    ulong Tag,
    uint Flags,
    uint Reserved);

public readonly record struct RouteEventPacket(
    long TimestampQpc,
    long DurationTicks,
    ulong ActorId,
    ulong LotId,
    RouteEventKind EventKind,
    uint ResultAndFlags)
{
    public ushort ResultType => (ushort)(ResultAndFlags & 0xFFFFu);
    public bool IsOffCamera => (ResultAndFlags & 0x10000u) != 0;
}

public static class TelemetryProtocol
{
    public const uint Magic = 0x33535443u; // "CTS3" in little-endian
    public const ushort Version = 1;
    public const int HeaderSize = 16;
    public const uint MaxPayloadSize = 65536u;

    public const int FrameTickPayloadSize = 32;
    public const int MemoryStats32PayloadSize = 32;
    public const int ProfileSamplePayloadSize = 40;
    public const int RouteEventPayloadSize = 40;

    public static bool TryParseHeader(ReadOnlySpan<byte> buffer, out TelemetryHeader header)
    {
        if (buffer.Length < HeaderSize)
        {
            header = default;
            return false;
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buffer[0..4]);
        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(buffer[4..6]);
        ushort recordType = BinaryPrimitives.ReadUInt16LittleEndian(buffer[6..8]);
        uint payloadSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer[8..12]);
        uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(buffer[12..16]);

        header = new TelemetryHeader(
            magic,
            version,
            (TelemetryRecordType)recordType,
            payloadSize,
            sequence);

        return magic == Magic
            && version == Version
            && payloadSize <= MaxPayloadSize
            && Enum.IsDefined(typeof(TelemetryRecordType), recordType);
    }

    public static bool TryParseSessionMeta(ReadOnlySpan<byte> payload, out SessionMetaPacket? packet)
    {
        packet = null;
        if (payload.Length < 28)
            return false;

        uint pid = BinaryPrimitives.ReadUInt32LittleEndian(payload[0..4]);
        long qpcFreq = BinaryPrimitives.ReadInt64LittleEndian(payload[4..12]);
        long startUnixMs = BinaryPrimitives.ReadInt64LittleEndian(payload[12..20]);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(payload[20..24]);
        ushort profileLen = BinaryPrimitives.ReadUInt16LittleEndian(payload[24..26]);

        int offset = 26;
        if (offset + profileLen + 2 > payload.Length)
            return false;

        string profileName = profileLen > 0
            ? Encoding.UTF8.GetString(payload.Slice(offset, profileLen))
            : string.Empty;
        offset += profileLen;

        ushort worldLen = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(offset, 2));
        offset += 2;

        if (offset + worldLen > payload.Length)
            return false;

        string worldName = worldLen > 0
            ? Encoding.UTF8.GetString(payload.Slice(offset, worldLen))
            : string.Empty;

        packet = new SessionMetaPacket(
            pid,
            qpcFreq,
            startUnixMs,
            (SessionMetaFlags)flags,
            profileName,
            worldName);
        return true;
    }

    public static bool TryParseFrameTick(ReadOnlySpan<byte> payload, out FrameTickPacket packet)
    {
        if (payload.Length < FrameTickPayloadSize)
        {
            packet = default;
            return false;
        }

        long timestampQpc = BinaryPrimitives.ReadInt64LittleEndian(payload[0..8]);
        double frameTimeMs = BinaryPrimitives.ReadDoubleLittleEndian(payload[8..16]);
        uint simTickCount = BinaryPrimitives.ReadUInt32LittleEndian(payload[16..20]);
        uint lowLodWakeups = BinaryPrimitives.ReadUInt32LittleEndian(payload[20..24]);
        uint highLodWakeups = BinaryPrimitives.ReadUInt32LittleEndian(payload[24..28]);
        uint ioReadUs = BinaryPrimitives.ReadUInt32LittleEndian(payload[28..32]);

        packet = new FrameTickPacket(
            timestampQpc,
            frameTimeMs,
            simTickCount,
            lowLodWakeups,
            highLodWakeups,
            ioReadUs);
        return true;
    }

    public static bool TryParseMemoryStats32(ReadOnlySpan<byte> payload, out MemoryStats32Packet packet)
    {
        if (payload.Length < MemoryStats32PayloadSize)
        {
            packet = default;
            return false;
        }

        long timestampQpc = BinaryPrimitives.ReadInt64LittleEndian(payload[0..8]);
        uint totalVaKb = BinaryPrimitives.ReadUInt32LittleEndian(payload[8..12]);
        uint committedVaKb = BinaryPrimitives.ReadUInt32LittleEndian(payload[12..16]);
        uint largestFreeBlockKb = BinaryPrimitives.ReadUInt32LittleEndian(payload[16..20]);
        uint totalFreeVaKb = BinaryPrimitives.ReadUInt32LittleEndian(payload[20..24]);
        long monoUsedBytes = BinaryPrimitives.ReadInt64LittleEndian(payload[24..32]);

        packet = new MemoryStats32Packet(
            timestampQpc,
            totalVaKb,
            committedVaKb,
            largestFreeBlockKb,
            totalFreeVaKb,
            monoUsedBytes);
        return true;
    }

    public static bool TryParseProfileSample(ReadOnlySpan<byte> payload, out ProfileSamplePacket packet)
    {
        if (payload.Length < ProfileSamplePayloadSize)
        {
            packet = default;
            return false;
        }

        uint probeId = BinaryPrimitives.ReadUInt32LittleEndian(payload[0..4]);
        uint callCount = BinaryPrimitives.ReadUInt32LittleEndian(payload[4..8]);
        long startTicks = BinaryPrimitives.ReadInt64LittleEndian(payload[8..16]);
        long endTicks = BinaryPrimitives.ReadInt64LittleEndian(payload[16..24]);
        ulong tag = BinaryPrimitives.ReadUInt64LittleEndian(payload[24..32]);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(payload[32..36]);
        uint reserved = BinaryPrimitives.ReadUInt32LittleEndian(payload[36..40]);

        packet = new ProfileSamplePacket(
            probeId,
            callCount,
            startTicks,
            endTicks,
            tag,
            flags,
            reserved);
        return true;
    }

    public static bool TryParseRouteEvent(ReadOnlySpan<byte> payload, out RouteEventPacket packet)
    {
        if (payload.Length < RouteEventPayloadSize)
        {
            packet = default;
            return false;
        }

        long timestampQpc = BinaryPrimitives.ReadInt64LittleEndian(payload[0..8]);
        long durationTicks = BinaryPrimitives.ReadInt64LittleEndian(payload[8..16]);
        ulong actorId = BinaryPrimitives.ReadUInt64LittleEndian(payload[16..24]);
        ulong lotId = BinaryPrimitives.ReadUInt64LittleEndian(payload[24..32]);
        uint eventKind = BinaryPrimitives.ReadUInt32LittleEndian(payload[32..36]);
        uint resultAndFlags = BinaryPrimitives.ReadUInt32LittleEndian(payload[36..40]);

        packet = new RouteEventPacket(
            timestampQpc,
            durationTicks,
            actorId,
            lotId,
            (RouteEventKind)eventKind,
            resultAndFlags);
        return true;
    }
}
