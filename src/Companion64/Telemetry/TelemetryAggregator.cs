using System.Diagnostics;
using Companion64.Protocol;

namespace Companion64.Telemetry;

public enum PipeConnectionState
{
    Disconnected,
    Connecting,
    Connected
}

public readonly record struct FrameSampleRecord(
    long Index,
    long TimestampQpc,
    double FrameTimeMs,
    uint SimTickCount,
    uint LowLodWakeups,
    uint HighLodWakeups,
    uint IoReadUs);

public sealed record SessionMetaSnapshot(
    uint Pid,
    long QpcFrequency,
    long SessionStartUnixMs,
    uint Flags,
    bool HasApexRadiance,
    bool HasSmoothPatch,
    bool HasMonoPatcher,
    bool IsProfileIsolated,
    string ProfileName,
    string WorldName);

public sealed record FrameStatsSnapshot(
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double OnePercentLowMs,
    long SampleCount,
    double AvgMs,
    double MinMs,
    double MaxMs,
    double RollingP50Ms,
    double RollingP95Ms,
    double RollingP99Ms,
    double RollingOnePercentLowMs,
    int RollingSampleCount,
    ulong TotalLowLodWakeups,
    ulong TotalHighLodWakeups,
    double AvgIoReadUs);

public sealed record MemoryStatsSnapshot(
    double CurrentTotalVaMb,
    double CurrentCommittedMb,
    double CurrentFreeMb,
    double CurrentLargestFreeMb,
    double CurrentMonoUsedMb,
    double PeakCommittedMb,
    double MinLargestFreeMb,
    double CurrentMonoBytesPerSec,
    double AvgMonoBytesPerSec,
    long TotalPositiveMonoAllocBytes,
    long SampleCount);

public sealed record HotspotSnapshot(
    uint ProbeId,
    string Name,
    string Group,
    string Assembly,
    string HookMode,
    ulong CallCount,
    double TotalMs,
    double ExclusiveMs,
    double AvgMs,
    double MaxMs,
    double CallsPerSec,
    ulong HighLodSamples,
    ulong LowLodSamples);

public sealed record RouteActorSummary(
    string ActorIdHex,
    uint FailCount,
    uint GoHomeCount,
    uint TotalEvents);

public sealed record RouteSummarySnapshot(
    ulong RoutePlanCount,
    ulong RouteReplanCount,
    ulong RoutePlanFailures,
    double RoutePlanFailRate,
    ulong RouteFailEvents,
    ulong GoHomeEvents,
    int GoHomeStormActors,
    ulong HouseboatEvents,
    ulong SubwayStationEvents,
    ulong ElevatorSpinEvents,
    double ElevatorSpinDurationMs,
    ulong OffCameraFailures,
    IReadOnlyList<RouteActorSummary> TopFailingActors);

public sealed record TelemetrySnapshot(
    string ConnectionState,
    string PipeName,
    long PacketsReceived,
    long ParseErrors,
    DateTimeOffset? LastPacketUtc,
    SessionMetaSnapshot? SessionMeta,
    FrameStatsSnapshot FrameStats,
    MemoryStatsSnapshot MemoryStats,
    IReadOnlyList<HotspotSnapshot> TopHotspots,
    RouteSummarySnapshot RouteSummary);

public sealed class TelemetryAggregator
{
    private const int RollingWindowCapacity = 600;
    private const int MaxStoredFrames = 120_000;
    private const int MaxTrackedActors = 1024;
    private const int RecentMemRatesCapacity = 16;

    private readonly object _sync = new();
    private readonly string _pipeName;

    private PipeConnectionState _connectionState = PipeConnectionState.Disconnected;
    private long _packetsReceived;
    private long _parseErrors;
    private DateTimeOffset? _lastPacketUtc;
    private DateTimeOffset _sessionStartWallUtc = DateTimeOffset.UtcNow;

    private SessionMetaSnapshot? _sessionMeta;
    private long _qpcFrequency = Stopwatch.Frequency > 0 ? Stopwatch.Frequency : 10_000_000L;

    // Frame tracking (bounded ring buffer for exact session export + rolling window)
    private readonly FrameSampleRecord[] _frameRing = new FrameSampleRecord[MaxStoredFrames];
    private int _frameRingHead;
    private int _frameRingCount;
    private long _totalFrameSamples;
    private double _frameSumMs;
    private double _frameMinMs = double.PositiveInfinity;
    private double _frameMaxMs;
    private ulong _totalLowLodWakeups;
    private ulong _totalHighLodWakeups;
    private double _totalIoReadUs;

    private readonly double[] _rollingFrames = new double[RollingWindowCapacity];
    private int _rollingHead;
    private int _rollingCount;

    // Memory tracking
    private long _memSampleCount;
    private long _firstMemQpc;
    private long _prevMemQpc;
    private DateTimeOffset _firstMemWallUtc;
    private DateTimeOffset _prevMemWallUtc;
    private long _prevMonoUsedBytes;
    private long _totalPositiveMonoAllocBytes;
    private double _currentTotalVaMb;
    private double _currentCommittedMb;
    private double _currentFreeMb;
    private double _currentLargestFreeMb;
    private double _currentMonoUsedMb;
    private double _peakCommittedMb;
    private double _minLargestFreeMb = double.PositiveInfinity;
    private double _currentMonoBytesPerSec;
    private double _avgMonoBytesPerSec;
    private readonly (long PositiveDeltaBytes, double DeltaSeconds)[] _recentMemRates = new (long, double)[RecentMemRatesCapacity];
    private int _recentMemRateHead;
    private int _recentMemRateCount;

    // Hotspots (ProbeId -> mutable accumulator)
    private sealed class ProbeAccumulator
    {
        public required ProbeDefinition Definition;
        public ulong CallCount;
        public double TotalMs;
        public double ExclusiveMs;
        public double MaxMs;
        public ulong HighLodSamples;
        public ulong LowLodSamples;
    }

    private readonly Dictionary<uint, ProbeAccumulator> _probes = new();

    // Route summary
    private ulong _routePlanCount;
    private ulong _routeReplanCount;
    private ulong _routePlanFailures;
    private ulong _routeFailEvents;
    private ulong _goHomeEvents;
    private ulong _houseboatEvents;
    private ulong _subwayStationEvents;
    private ulong _elevatorSpinEvents;
    private double _elevatorSpinDurationMs;
    private ulong _offCameraFailures;

    private sealed class ActorRouteAccumulator
    {
        public uint FailCount;
        public uint GoHomeCount;
        public uint TotalEvents;
    }

    private readonly Dictionary<ulong, ActorRouteAccumulator> _actorRoutes = new();

    public TelemetryAggregator(string pipeName)
    {
        _pipeName = pipeName;
    }

    public void SetConnectionState(PipeConnectionState state)
    {
        lock (_sync)
        {
            _connectionState = state;
        }
    }

    public void RecordParseError()
    {
        lock (_sync)
        {
            _parseErrors++;
        }
    }

    // Called under _sync, the same lock used to copy a complete export snapshot.
    private void ResetSession()
    {
        _sessionMeta = null;
        _packetsReceived = _parseErrors = 0;
        _qpcFrequency = Stopwatch.Frequency > 0 ? Stopwatch.Frequency : 10_000_000L;

        // The rings hold value types. Resetting their cursors hides every old slot.
        _frameRingHead = _frameRingCount = _rollingHead = _rollingCount = 0;
        _totalFrameSamples = 0;
        _frameMinMs = double.PositiveInfinity;
        _frameMaxMs = _frameSumMs = _totalIoReadUs = 0;
        _totalLowLodWakeups = _totalHighLodWakeups = 0;

        _memSampleCount = _firstMemQpc = _prevMemQpc = 0;
        _firstMemWallUtc = _prevMemWallUtc = default;
        _prevMonoUsedBytes = _totalPositiveMonoAllocBytes = 0;
        _currentTotalVaMb = _currentCommittedMb = _currentFreeMb = 0;
        _currentLargestFreeMb = _currentMonoUsedMb = _peakCommittedMb = 0;
        _minLargestFreeMb = double.PositiveInfinity;
        _currentMonoBytesPerSec = _avgMonoBytesPerSec = 0;
        _recentMemRateHead = _recentMemRateCount = 0;

        _probes.Clear();
        _actorRoutes.Clear();
        _routePlanCount = _routeReplanCount = _routePlanFailures = 0;
        _routeFailEvents = _goHomeEvents = _houseboatEvents = 0;
        _subwayStationEvents = _elevatorSpinEvents = _offCameraFailures = 0;
        _elevatorSpinDurationMs = 0;
    }

    public void RecordSessionMeta(in SessionMetaPacket packet)
    {
        lock (_sync)
        {
            // The native server resends SessionMeta on each pipe reconnect.
            if (_sessionMeta is not null && _sessionMeta.Pid != packet.Pid)
                ResetSession();

            _packetsReceived++;
            _lastPacketUtc = DateTimeOffset.UtcNow;

            if (packet.QpcFrequency > 0)
            {
                _qpcFrequency = packet.QpcFrequency;
            }

            if (_sessionMeta == null)
            {
                _sessionStartWallUtc = DateTimeOffset.UtcNow;
            }

            _sessionMeta = new SessionMetaSnapshot(
                packet.Pid,
                _qpcFrequency,
                packet.SessionStartUnixMs,
                (uint)packet.Flags,
                packet.Flags.HasFlag(SessionMetaFlags.ApexRadiance),
                packet.Flags.HasFlag(SessionMetaFlags.SmoothPatch),
                packet.Flags.HasFlag(SessionMetaFlags.MonoPatcher),
                packet.Flags.HasFlag(SessionMetaFlags.ProfileIsolated),
                packet.ProfileName,
                packet.WorldName);
        }
    }

    public void RecordFrameTick(in FrameTickPacket packet)
    {
        lock (_sync)
        {
            _packetsReceived++;
            _lastPacketUtc = DateTimeOffset.UtcNow;

            double ft = double.IsFinite(packet.FrameTimeMs) && packet.FrameTimeMs >= 0.0
                ? packet.FrameTimeMs
                : 0.0;

            long idx = _totalFrameSamples++;
            var record = new FrameSampleRecord(
                idx,
                packet.TimestampQpc,
                ft,
                packet.SimTickCount,
                packet.LowLodWakeups,
                packet.HighLodWakeups,
                packet.IoReadUs);

            _frameRing[_frameRingHead] = record;
            _frameRingHead = (_frameRingHead + 1) % MaxStoredFrames;
            if (_frameRingCount < MaxStoredFrames)
            {
                _frameRingCount++;
            }

            _rollingFrames[_rollingHead] = ft;
            _rollingHead = (_rollingHead + 1) % RollingWindowCapacity;
            if (_rollingCount < RollingWindowCapacity)
            {
                _rollingCount++;
            }

            _frameSumMs += ft;
            if (ft < _frameMinMs) _frameMinMs = ft;
            if (ft > _frameMaxMs) _frameMaxMs = ft;
            _totalLowLodWakeups += packet.LowLodWakeups;
            _totalHighLodWakeups += packet.HighLodWakeups;
            _totalIoReadUs += packet.IoReadUs;
        }
    }

    public void RecordMemoryStats(in MemoryStats32Packet packet)
    {
        lock (_sync)
        {
            _packetsReceived++;
            var nowUtc = DateTimeOffset.UtcNow;
            _lastPacketUtc = nowUtc;

            const double kbToMb = 1024.0;
            const double bytesToMb = 1024.0 * 1024.0;

            _currentTotalVaMb = packet.TotalVaKb / kbToMb;
            _currentCommittedMb = packet.CommittedVaKb / kbToMb;
            _currentFreeMb = packet.TotalFreeVaKb / kbToMb;
            _currentLargestFreeMb = packet.LargestFreeBlockKb / kbToMb;
            _currentMonoUsedMb = Math.Max(0L, packet.MonoUsedBytes) / bytesToMb;

            if (_currentCommittedMb > _peakCommittedMb)
            {
                _peakCommittedMb = _currentCommittedMb;
            }

            if (_currentLargestFreeMb < _minLargestFreeMb)
            {
                _minLargestFreeMb = _currentLargestFreeMb;
            }

            if (_memSampleCount == 0)
            {
                _firstMemQpc = packet.TimestampQpc;
                _prevMemQpc = packet.TimestampQpc;
                _firstMemWallUtc = nowUtc;
                _prevMemWallUtc = nowUtc;
                _prevMonoUsedBytes = Math.Max(0L, packet.MonoUsedBytes);
            }
            else
            {
                long currMono = Math.Max(0L, packet.MonoUsedBytes);
                long positiveDelta = Math.Max(0L, currMono - _prevMonoUsedBytes);
                _totalPositiveMonoAllocBytes += positiveDelta;
                _prevMonoUsedBytes = currMono;

                double intervalSec = ComputeElapsedSeconds(
                    _prevMemQpc,
                    packet.TimestampQpc,
                    _prevMemWallUtc,
                    nowUtc);

                double totalSec = ComputeElapsedSeconds(
                    _firstMemQpc,
                    packet.TimestampQpc,
                    _firstMemWallUtc,
                    nowUtc);

                _prevMemQpc = packet.TimestampQpc;
                _prevMemWallUtc = nowUtc;

                if (intervalSec > 0.0)
                {
                    _recentMemRates[_recentMemRateHead] = (positiveDelta, intervalSec);
                    _recentMemRateHead = (_recentMemRateHead + 1) % RecentMemRatesCapacity;
                    if (_recentMemRateCount < RecentMemRatesCapacity)
                    {
                        _recentMemRateCount++;
                    }

                    long recentBytes = 0;
                    double recentSec = 0;
                    for (int i = 0; i < _recentMemRateCount; i++)
                    {
                        recentBytes += _recentMemRates[i].PositiveDeltaBytes;
                        recentSec += _recentMemRates[i].DeltaSeconds;
                    }
                    _currentMonoBytesPerSec = recentSec > 0.0 ? recentBytes / recentSec : 0.0;
                }

                _avgMonoBytesPerSec = totalSec > 0.0
                    ? _totalPositiveMonoAllocBytes / totalSec
                    : 0.0;
            }

            _memSampleCount++;
        }
    }

    public void RecordProfileSample(in ProfileSamplePacket packet)
    {
        lock (_sync)
        {
            _packetsReceived++;
            _lastPacketUtc = DateTimeOffset.UtcNow;

            if (!_probes.TryGetValue(packet.ProbeId, out var acc))
            {
                acc = new ProbeAccumulator
                {
                    Definition = ProbeRegistry.Resolve(packet.ProbeId)
                };
                _probes[packet.ProbeId] = acc;
            }

            ulong calls = packet.CallCount > 0 ? packet.CallCount : 1u;
            long deltaTicks = Math.Max(0L, packet.EndTicks - packet.StartTicks);
            double ms = _qpcFrequency > 0
                ? deltaTicks * 1000.0 / _qpcFrequency
                : 0.0;

            acc.CallCount += calls;
            acc.TotalMs += ms;
            acc.ExclusiveMs += ms;
            double perCallMs = calls > 0 ? ms / calls : ms;
            if (perCallMs > acc.MaxMs)
            {
                acc.MaxMs = perCallMs;
            }

            if (packet.ProbeId == 8)
            {
                if (packet.Tag != 0)
                    acc.HighLodSamples += calls;
                else
                    acc.LowLodSamples += calls;
            }
        }
    }

    public void RecordRouteEvent(in RouteEventPacket packet)
    {
        lock (_sync)
        {
            _packetsReceived++;
            _lastPacketUtc = DateTimeOffset.UtcNow;

            ushort resultType = packet.ResultType;
            bool isFailure = packet.EventKind == RouteEventKind.RouteFail
                || ((packet.EventKind == RouteEventKind.Plan || packet.EventKind == RouteEventKind.Replan) && resultType >= 2)
                || (packet.EventKind == RouteEventKind.GoHome && resultType >= 2);

            switch (packet.EventKind)
            {
                case RouteEventKind.Plan:
                    _routePlanCount++;
                    if (resultType >= 2) _routePlanFailures++;
                    break;
                case RouteEventKind.Replan:
                    _routeReplanCount++;
                    if (resultType >= 2) _routePlanFailures++;
                    break;
                case RouteEventKind.RouteFail:
                    _routeFailEvents++;
                    break;
                case RouteEventKind.GoHome:
                    _goHomeEvents++;
                    break;
                case RouteEventKind.Houseboat:
                    _houseboatEvents++;
                    break;
                case RouteEventKind.SubwayStation:
                    _subwayStationEvents++;
                    break;
                case RouteEventKind.ElevatorSpinWait:
                    _elevatorSpinEvents++;
                    if (_qpcFrequency > 0 && packet.DurationTicks > 0)
                    {
                        _elevatorSpinDurationMs += packet.DurationTicks * 1000.0 / _qpcFrequency;
                    }
                    break;
            }

            if (packet.IsOffCamera && isFailure)
            {
                _offCameraFailures++;
            }

            if (packet.ActorId != 0)
            {
                if (!_actorRoutes.TryGetValue(packet.ActorId, out var actorAcc))
                {
                    if (_actorRoutes.Count < MaxTrackedActors)
                    {
                        actorAcc = new ActorRouteAccumulator();
                        _actorRoutes[packet.ActorId] = actorAcc;
                    }
                }

                if (actorAcc != null)
                {
                    actorAcc.TotalEvents++;
                    if (isFailure) actorAcc.FailCount++;
                    if (packet.EventKind == RouteEventKind.GoHome) actorAcc.GoHomeCount++;
                }
            }
        }
    }

    public TelemetrySnapshot GetSnapshot(int topN = 24)
    {
        return GetSnapshotWithFrames(topN, includeFrames: false).Snapshot;
    }

    public (TelemetrySnapshot Snapshot, IReadOnlyList<FrameSampleRecord> Frames, IReadOnlyList<HotspotSnapshot> AllHotspots)
        GetExportSnapshot(int topN = 24)
    {
        return GetSnapshotWithFrames(topN, includeFrames: true);
    }

    private (TelemetrySnapshot Snapshot, IReadOnlyList<FrameSampleRecord> Frames, IReadOnlyList<HotspotSnapshot> AllHotspots)
        GetSnapshotWithFrames(int topN, bool includeFrames)
    {
        lock (_sync)
        {
            double[] sessionValues = new double[_frameRingCount];
            FrameSampleRecord[]? frameRecords = includeFrames ? new FrameSampleRecord[_frameRingCount] : null;

            int startIdx = _frameRingCount < MaxStoredFrames ? 0 : _frameRingHead;
            for (int i = 0; i < _frameRingCount; i++)
            {
                int ringIdx = (startIdx + i) % MaxStoredFrames;
                var rec = _frameRing[ringIdx];
                sessionValues[i] = rec.FrameTimeMs;
                if (frameRecords != null)
                {
                    frameRecords[i] = rec;
                }
            }

            double[] rollingValues = new double[_rollingCount];
            int rollingStart = _rollingCount < RollingWindowCapacity ? 0 : _rollingHead;
            for (int i = 0; i < _rollingCount; i++)
            {
                int idx = (rollingStart + i) % RollingWindowCapacity;
                rollingValues[i] = _rollingFrames[idx];
            }

            var (p50, p95, p99, onePctLow) = ComputeFramePercentiles(sessionValues);
            var (rP50, rP95, rP99, rOnePctLow) = ComputeFramePercentiles(rollingValues);

            double avgMs = _totalFrameSamples > 0 ? _frameSumMs / _totalFrameSamples : 0.0;
            double minMs = _totalFrameSamples > 0 && double.IsFinite(_frameMinMs) ? _frameMinMs : 0.0;
            double avgIoUs = _totalFrameSamples > 0 ? _totalIoReadUs / _totalFrameSamples : 0.0;

            var frameStats = new FrameStatsSnapshot(
                Math.Round(p50, 4),
                Math.Round(p95, 4),
                Math.Round(p99, 4),
                Math.Round(onePctLow, 4),
                _totalFrameSamples,
                Math.Round(avgMs, 4),
                Math.Round(minMs, 4),
                Math.Round(_frameMaxMs, 4),
                Math.Round(rP50, 4),
                Math.Round(rP95, 4),
                Math.Round(rP99, 4),
                Math.Round(rOnePctLow, 4),
                _rollingCount,
                _totalLowLodWakeups,
                _totalHighLodWakeups,
                Math.Round(avgIoUs, 2));

            var memStats = new MemoryStatsSnapshot(
                Math.Round(_currentTotalVaMb, 2),
                Math.Round(_currentCommittedMb, 2),
                Math.Round(_currentFreeMb, 2),
                Math.Round(_currentLargestFreeMb, 2),
                Math.Round(_currentMonoUsedMb, 2),
                Math.Round(_peakCommittedMb, 2),
                Math.Round(_memSampleCount > 0 && double.IsFinite(_minLargestFreeMb) ? _minLargestFreeMb : 0.0, 2),
                Math.Round(_currentMonoBytesPerSec, 2),
                Math.Round(_avgMonoBytesPerSec, 2),
                _totalPositiveMonoAllocBytes,
                _memSampleCount);

            double sessionElapsedSec = Math.Max(0.001, (DateTimeOffset.UtcNow - _sessionStartWallUtc).TotalSeconds);
            var allHotspots = _probes.Values
                .Select(p =>
                {
                    double avg = p.CallCount > 0 ? p.TotalMs / p.CallCount : 0.0;
                    double cps = p.CallCount / sessionElapsedSec;
                    return new HotspotSnapshot(
                        p.Definition.ProbeId,
                        p.Definition.Name,
                        p.Definition.Group,
                        p.Definition.Assembly,
                        p.Definition.HookMode,
                        p.CallCount,
                        Math.Round(p.TotalMs, 4),
                        Math.Round(p.ExclusiveMs, 4),
                        Math.Round(avg, 4),
                        Math.Round(p.MaxMs, 4),
                        Math.Round(cps, 2),
                        p.HighLodSamples,
                        p.LowLodSamples);
                })
                .OrderByDescending(h => h.TotalMs)
                .ThenByDescending(h => h.CallCount)
                .ThenBy(h => h.ProbeId)
                .ToList();

            var topHotspots = topN > 0 && allHotspots.Count > topN
                ? allHotspots.Take(topN).ToList()
                : allHotspots;

            ulong totalPlans = _routePlanCount + _routeReplanCount;
            double failRate = totalPlans > 0 ? (double)_routePlanFailures / totalPlans : 0.0;
            int goHomeStormActors = _actorRoutes.Values.Count(a => a.GoHomeCount >= 3);
            var topFailingActors = _actorRoutes
                .Where(kv => kv.Value.FailCount > 0 || kv.Value.GoHomeCount > 0)
                .OrderByDescending(kv => kv.Value.FailCount + kv.Value.GoHomeCount)
                .Take(10)
                .Select(kv => new RouteActorSummary(
                    $"0x{kv.Key:X16}",
                    kv.Value.FailCount,
                    kv.Value.GoHomeCount,
                    kv.Value.TotalEvents))
                .ToList();

            var routeSummary = new RouteSummarySnapshot(
                _routePlanCount,
                _routeReplanCount,
                _routePlanFailures,
                Math.Round(failRate, 6),
                _routeFailEvents,
                _goHomeEvents,
                goHomeStormActors,
                _houseboatEvents,
                _subwayStationEvents,
                _elevatorSpinEvents,
                Math.Round(_elevatorSpinDurationMs, 3),
                _offCameraFailures,
                topFailingActors);

            var snapshot = new TelemetrySnapshot(
                _connectionState.ToString(),
                _pipeName,
                _packetsReceived,
                _parseErrors,
                _lastPacketUtc,
                _sessionMeta,
                frameStats,
                memStats,
                topHotspots,
                routeSummary);

            return (snapshot, frameRecords ?? Array.Empty<FrameSampleRecord>(), allHotspots);
        }
    }

    private double ComputeElapsedSeconds(
        long startQpc,
        long endQpc,
        DateTimeOffset startWall,
        DateTimeOffset endWall)
    {
        if (_qpcFrequency > 0 && endQpc > startQpc)
        {
            return (endQpc - startQpc) / (double)_qpcFrequency;
        }

        double wallSec = (endWall - startWall).TotalSeconds;
        return wallSec > 0.0 ? wallSec : 0.0;
    }

    private static (double P50, double P95, double P99, double OnePercentLow) ComputeFramePercentiles(double[] values)
    {
        int n = values.Length;
        if (n == 0)
            return (0.0, 0.0, 0.0, 0.0);

        Array.Sort(values);

        double p50 = PercentileSortedAscending(values, 0.50);
        double p95 = PercentileSortedAscending(values, 0.95);
        double p99 = PercentileSortedAscending(values, 0.99);

        // 1% Low = arithmetic mean of the worst 1% of frameTimeMs samples (sorted descending, top max(1, ceil(N * 0.01)))
        int worstCount = Math.Max(1, (int)Math.Ceiling(n * 0.01));
        if (worstCount > n) worstCount = n;

        double worstSum = 0.0;
        for (int i = n - worstCount; i < n; i++)
        {
            worstSum += values[i];
        }
        double onePercentLow = worstSum / worstCount;

        return (p50, p95, p99, onePercentLow);
    }

    private static double PercentileSortedAscending(double[] sorted, double p)
    {
        int n = sorted.Length;
        if (n == 1)
            return sorted[0];

        double rank = p * (n - 1);
        int lo = (int)Math.Floor(rank);
        int hi = (int)Math.Ceiling(rank);
        if (lo == hi)
            return sorted[lo];

        double frac = rank - lo;
        return sorted[lo] + (sorted[hi] - sorted[lo]) * frac;
    }
}
