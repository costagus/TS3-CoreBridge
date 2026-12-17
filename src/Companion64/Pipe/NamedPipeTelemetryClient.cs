using System.IO.Pipes;
using Companion64.Protocol;
using Companion64.Telemetry;

namespace Companion64.Pipe;

public sealed class NamedPipeTelemetryClient : BackgroundService
{
    private readonly TelemetryAggregator _aggregator;
    private readonly ILogger<NamedPipeTelemetryClient> _logger;
    private readonly string _rawPipeName;
    private readonly string _serverName;
    private readonly string _shortPipeName;

    public NamedPipeTelemetryClient(
        TelemetryAggregator aggregator,
        ILogger<NamedPipeTelemetryClient> logger,
        string pipeName)
    {
        _aggregator = aggregator;
        _logger = logger;
        _rawPipeName = pipeName;
        (_serverName, _shortPipeName) = ParsePipePath(pipeName);
    }

    public static (string ServerName, string ShortPipeName) ParsePipePath(string pipeName)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
            return (".", "TS3CoreBridgeTelemetry");

        string normalized = pipeName.Trim().Replace('/', '\\');

        if (normalized.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            const string prefix = @"\\.\pipe\";
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return (".", normalized[prefix.Length..]);
        }

        if (normalized.StartsWith(@"\\", StringComparison.Ordinal))
        {
            int pipeMarker = normalized.IndexOf(@"\pipe\", StringComparison.OrdinalIgnoreCase);
            if (pipeMarker > 2)
            {
                string server = normalized[2..pipeMarker];
                string shortName = normalized[(pipeMarker + 6)..];
                if (!string.IsNullOrWhiteSpace(server) && !string.IsNullOrWhiteSpace(shortName))
                    return (server, shortName);
            }
        }

        return (".", normalized);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        byte[] headerBuf = new byte[TelemetryProtocol.HeaderSize];
        byte[] payloadBuf = new byte[TelemetryProtocol.MaxPayloadSize];

        _logger.LogInformation(
            "NamedPipeTelemetryClient started. Raw='{RawPipe}', Server='{Server}', Pipe='{ShortPipe}'",
            _rawPipeName,
            _serverName,
            _shortPipeName);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _aggregator.SetConnectionState(PipeConnectionState.Connecting);

                using var client = new NamedPipeClientStream(
                    _serverName,
                    _shortPipeName,
                    PipeDirection.In,
                    PipeOptions.Asynchronous);

                // Wait briefly so cancellation stays responsive, then retry on 500ms backoff if absent.
                await client.ConnectAsync(500, stoppingToken).ConfigureAwait(false);

                _aggregator.SetConnectionState(PipeConnectionState.Connected);
                _logger.LogInformation("Connected to telemetry pipe '{Pipe}'.", _rawPipeName);

                while (!stoppingToken.IsCancellationRequested && client.IsConnected)
                {
                    bool gotHeader = await ReadExactAsync(client, headerBuf, TelemetryProtocol.HeaderSize, stoppingToken)
                        .ConfigureAwait(false);
                    if (!gotHeader)
                        break;

                    if (!TelemetryProtocol.TryParseHeader(headerBuf, out var header))
                    {
                        _aggregator.RecordParseError();
                        _logger.LogWarning(
                            "Invalid telemetry header (Magic=0x{Magic:X8}, Ver={Ver}, Type={Type}, Size={Size}). Reconnecting...",
                            header.Magic,
                            header.Version,
                            (ushort)header.RecordType,
                            header.PayloadSize);
                        break;
                    }

                    int payloadLen = (int)header.PayloadSize;
                    if (payloadLen > 0)
                    {
                        bool gotPayload = await ReadExactAsync(client, payloadBuf, payloadLen, stoppingToken)
                            .ConfigureAwait(false);
                        if (!gotPayload)
                            break;
                    }

                    DispatchPacket(header, payloadBuf.AsSpan(0, payloadLen));
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (TimeoutException)
            {
                // Pipe server not listening yet; fall through to 500 ms backoff.
            }
            catch (IOException ex)
            {
                _logger.LogDebug(ex, "Telemetry pipe IO error; reconnecting in 500 ms.");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Unexpected error in telemetry pipe client; reconnecting in 500 ms.");
            }

            _aggregator.SetConnectionState(PipeConnectionState.Disconnected);

            try
            {
                await Task.Delay(500, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        _aggregator.SetConnectionState(PipeConnectionState.Disconnected);
    }

    private void DispatchPacket(in TelemetryHeader header, ReadOnlySpan<byte> payload)
    {
        switch (header.RecordType)
        {
            case TelemetryRecordType.SessionMeta:
                if (TelemetryProtocol.TryParseSessionMeta(payload, out var meta) && meta != null)
                    _aggregator.RecordSessionMeta(meta);
                else
                    _aggregator.RecordParseError();
                break;

            case TelemetryRecordType.FrameTick:
                if (TelemetryProtocol.TryParseFrameTick(payload, out var frame))
                    _aggregator.RecordFrameTick(frame);
                else
                    _aggregator.RecordParseError();
                break;

            case TelemetryRecordType.MemoryStats32:
                if (TelemetryProtocol.TryParseMemoryStats32(payload, out var mem))
                    _aggregator.RecordMemoryStats(mem);
                else
                    _aggregator.RecordParseError();
                break;

            case TelemetryRecordType.ProfileSample:
                if (TelemetryProtocol.TryParseProfileSample(payload, out var sample))
                    _aggregator.RecordProfileSample(sample);
                else
                    _aggregator.RecordParseError();
                break;

            case TelemetryRecordType.RouteEvent:
                if (TelemetryProtocol.TryParseRouteEvent(payload, out var route))
                    _aggregator.RecordRouteEvent(route);
                else
                    _aggregator.RecordParseError();
                break;

            default:
                _aggregator.RecordParseError();
                break;
        }
    }

    private static async Task<bool> ReadExactAsync(
        Stream stream,
        byte[] buffer,
        int count,
        CancellationToken ct)
    {
        int offset = 0;
        while (offset < count)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), ct)
                .ConfigureAwait(false);
            if (read == 0)
                return false;
            offset += read;
        }
        return true;
    }
}
