using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Companion64.Telemetry;

namespace Companion64.Export;

public sealed record SummaryExportReport(
    int SchemaVersion,
    string Label,
    DateTimeOffset ExportedAtUtc,
    IReadOnlyList<string> ExportedFiles,
    SessionMetaSnapshot? SessionMeta,
    FrameStatsSnapshot FrameStats,
    MemoryStatsSnapshot MemoryStats,
    IReadOnlyList<HotspotSnapshot> TopHotspots,
    RouteSummarySnapshot RouteSummary);

public sealed record ExportResult(
    SummaryExportReport Summary,
    string SummaryJson,
    string HotspotsCsv,
    string FramesCsv,
    string SummaryPath,
    string HotspotsPath,
    string FramesPath);

public sealed partial class TelemetryExporter
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly string _exportDir;
    private readonly TelemetryAggregator _aggregator;

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex LabelPattern();

    public TelemetryExporter(string exportDir, TelemetryAggregator aggregator)
    {
        _exportDir = Path.GetFullPath(string.IsNullOrWhiteSpace(exportDir) ? "reports" : exportDir);
        _aggregator = aggregator;
    }

    public string ExportDirectory => _exportDir;

    public static bool IsValidLabel(string? label)
    {
        return !string.IsNullOrEmpty(label) && LabelPattern().IsMatch(label);
    }

    public ExportResult Export(string label, int topN = 24)
    {
        if (!IsValidLabel(label))
            throw new ArgumentException("Label must match ^[A-Za-z0-9_-]{1,64}$.", nameof(label));

        Directory.CreateDirectory(_exportDir);

        var (snapshot, frames, allHotspots) = _aggregator.GetExportSnapshot(topN);

        string summaryFileName = $"{label}_summary.json";
        string hotspotsFileName = $"{label}_hotspots.csv";
        string framesFileName = $"{label}_frames.csv";

        string summaryPath = Path.Combine(_exportDir, summaryFileName);
        string hotspotsPath = Path.Combine(_exportDir, hotspotsFileName);
        string framesPath = Path.Combine(_exportDir, framesFileName);

        var exportedFiles = new[] { summaryFileName, hotspotsFileName, framesFileName };

        var report = new SummaryExportReport(
            SchemaVersion: 1,
            Label: label,
            ExportedAtUtc: DateTimeOffset.UtcNow,
            ExportedFiles: exportedFiles,
            SessionMeta: snapshot.SessionMeta,
            FrameStats: snapshot.FrameStats,
            MemoryStats: snapshot.MemoryStats,
            TopHotspots: snapshot.TopHotspots,
            RouteSummary: snapshot.RouteSummary);

        string summaryJson = JsonSerializer.Serialize(report, JsonOptions);
        string hotspotsCsv = BuildHotspotsCsv(allHotspots);
        string framesCsv = BuildFramesCsv(frames);

        File.WriteAllText(summaryPath, summaryJson, Utf8NoBom);
        File.WriteAllText(hotspotsPath, hotspotsCsv, Utf8NoBom);
        File.WriteAllText(framesPath, framesCsv, Utf8NoBom);

        return new ExportResult(
            report,
            summaryJson,
            hotspotsCsv,
            framesCsv,
            summaryPath,
            hotspotsPath,
            framesPath);
    }

    private static string BuildHotspotsCsv(IReadOnlyList<HotspotSnapshot> hotspots)
    {
        var sb = new StringBuilder(Math.Max(256, hotspots.Count * 96));
        sb.Append("probeId,name,group,assembly,hookMode,callCount,totalMs,exclusiveMs,avgMs,maxMs,callsPerSec,highLodSamples,lowLodSamples\n");

        foreach (var h in hotspots)
        {
            sb.Append(h.ProbeId.ToString(CultureInfo.InvariantCulture)).Append(',');
            AppendCsvField(sb, h.Name).Append(',');
            AppendCsvField(sb, h.Group).Append(',');
            AppendCsvField(sb, h.Assembly).Append(',');
            AppendCsvField(sb, h.HookMode).Append(',');
            sb.Append(h.CallCount.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(h.TotalMs.ToString("F4", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(h.ExclusiveMs.ToString("F4", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(h.AvgMs.ToString("F4", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(h.MaxMs.ToString("F4", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(h.CallsPerSec.ToString("F2", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(h.HighLodSamples.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(h.LowLodSamples.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        return sb.ToString();
    }

    private static string BuildFramesCsv(IReadOnlyList<FrameSampleRecord> frames)
    {
        var sb = new StringBuilder(Math.Max(256, frames.Count * 64));
        sb.Append("index,timestampQpc,frameTimeMs,simTickCount,lowLodWakeups,highLodWakeups,ioReadUs\n");

        foreach (var f in frames)
        {
            sb.Append(f.Index.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(f.TimestampQpc.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(f.FrameTimeMs.ToString("F4", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(f.SimTickCount.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(f.LowLodWakeups.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(f.HighLodWakeups.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(f.IoReadUs.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        return sb.ToString();
    }

    private static StringBuilder AppendCsvField(StringBuilder sb, string value)
    {
        if (string.IsNullOrEmpty(value))
            return sb;

        if (value.IndexOfAny([',', '"', '\r', '\n']) >= 0)
        {
            sb.Append('"');
            sb.Append(value.Replace("\"", "\"\""));
            sb.Append('"');
        }
        else
        {
            sb.Append(value);
        }

        return sb;
    }
}
