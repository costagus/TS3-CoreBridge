using Companion64.Export;
using Companion64.Pipe;
using Companion64.Telemetry;
using Companion64.Web;

namespace Companion64;

public sealed record CompanionOptions(
    string PipeName,
    int Port,
    string ExportDir,
    string? ExportOnExitLabel,
    bool HasExplicitUrls);

public static class Program
{
    public static int Main(string[] args)
    {
        if (!TryParseOptions(args, out var options, out string? parseError))
        {
            Console.Error.WriteLine($"[Companion64] Argument error: {parseError}");
            return 1;
        }

        var builder = WebApplication.CreateBuilder(args);

        if (!options.HasExplicitUrls)
        {
            builder.WebHost.UseUrls($"http://127.0.0.1:{options.Port}");
        }

        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(o =>
        {
            o.SingleLine = true;
            o.TimestampFormat = "HH:mm:ss ";
        });
        builder.Logging.SetMinimumLevel(LogLevel.Information);

        var aggregator = new TelemetryAggregator(options.PipeName);
        var exporter = new TelemetryExporter(options.ExportDir, aggregator);

        builder.Services.AddSingleton(aggregator);
        builder.Services.AddSingleton(exporter);
        builder.Services.AddHostedService(sp =>
            new NamedPipeTelemetryClient(
                sp.GetRequiredService<TelemetryAggregator>(),
                sp.GetRequiredService<ILogger<NamedPipeTelemetryClient>>(),
                options.PipeName));

        var app = builder.Build();

        if (!string.IsNullOrEmpty(options.ExportOnExitLabel))
        {
            string exitLabel = options.ExportOnExitLabel;
            app.Lifetime.ApplicationStopping.Register(() =>
            {
                try
                {
                    var result = exporter.Export(exitLabel);
                    app.Logger.LogInformation(
                        "Exported telemetry on exit to '{SummaryPath}', '{HotspotsPath}', '{FramesPath}'.",
                        result.SummaryPath,
                        result.HotspotsPath,
                        result.FramesPath);
                }
                catch (Exception ex)
                {
                    app.Logger.LogError(ex, "Failed to export telemetry on exit for label '{Label}'.", exitLabel);
                }
            });
        }

        app.MapGet("/", () => Results.Content(DashboardHtml.Content, "text/html; charset=utf-8"));

        app.MapGet("/health", () => Results.Json(new { status = "ok" }, TelemetryExporter.JsonOptions));

        app.MapGet("/api/telemetry", (HttpRequest req, TelemetryAggregator agg) =>
        {
            int topN = 24;
            if (req.Query.TryGetValue("topN", out var topNVal) && int.TryParse(topNVal.ToString(), out int parsedTopN))
            {
                topN = Math.Clamp(parsedTopN, 1, 1000);
            }

            var snapshot = agg.GetSnapshot(topN);
            return Results.Json(snapshot, TelemetryExporter.JsonOptions);
        });

        app.MapGet("/api/export", (HttpContext ctx, TelemetryExporter exp) =>
        {
            string format = ctx.Request.Query.TryGetValue("format", out var fmtVal)
                ? fmtVal.ToString().Trim().ToLowerInvariant()
                : "json";

            string label = ctx.Request.Query.TryGetValue("label", out var lblVal)
                ? lblVal.ToString()
                : string.Empty;

            string table = ctx.Request.Query.TryGetValue("table", out var tblVal)
                ? tblVal.ToString().Trim().ToLowerInvariant()
                : "hotspots";

            if (!TelemetryExporter.IsValidLabel(label))
            {
                return Results.BadRequest(new
                {
                    error = "Invalid 'label' query parameter. Must match ^[A-Za-z0-9_-]{1,64}$."
                });
            }

            if (format != "json" && format != "csv")
            {
                return Results.BadRequest(new
                {
                    error = "Invalid 'format' query parameter. Allowed values: 'json', 'csv'."
                });
            }

            if (table != "hotspots" && table != "frames")
            {
                return Results.BadRequest(new
                {
                    error = "Invalid 'table' query parameter. Allowed values: 'hotspots', 'frames'."
                });
            }

            var exportResult = exp.Export(label);

            if (format == "json")
            {
                return Results.Text(exportResult.SummaryJson, "application/json; charset=utf-8");
            }

            string csv = table == "frames" ? exportResult.FramesCsv : exportResult.HotspotsCsv;
            string fileName = table == "frames" ? $"{label}_frames.csv" : $"{label}_hotspots.csv";
            ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{fileName}\"";
            return Results.Text(csv, "text/csv; charset=utf-8");
        });

        app.Logger.LogInformation(
            "Companion64 listening on port {Port} | Pipe='{Pipe}' | ExportDir='{ExportDir}'",
            options.Port,
            options.PipeName,
            exporter.ExportDirectory);

        app.Run();
        return 0;
    }

    private static bool TryParseOptions(string[] args, out CompanionOptions options, out string? error)
    {
        error = null;

        string pipeName = Environment.GetEnvironmentVariable("TS3_COREBRIDGE_PIPE_NAME")
            is { Length: > 0 } envPipe
            ? envPipe
            : @"\\.\pipe\TS3CoreBridgeTelemetry";

        int port = 5064;
        if (Environment.GetEnvironmentVariable("TS3_COREBRIDGE_HTTP_PORT") is { Length: > 0 } envPortStr)
        {
            if (!int.TryParse(envPortStr, out int envPort) || envPort is < 1 or > 65535)
            {
                options = null!;
                error = $"Invalid TS3_COREBRIDGE_HTTP_PORT value '{envPortStr}'.";
                return false;
            }
            port = envPort;
        }

        string exportDir = Environment.GetEnvironmentVariable("TS3_COREBRIDGE_EXPORT_DIR")
            is { Length: > 0 } envExportDir
            ? envExportDir
            : "reports";

        string? exportOnExitLabel = null;
        bool hasExplicitUrls = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS"));

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--pipe":
                    if (i + 1 >= args.Length)
                    {
                        options = null!;
                        error = "Missing value for --pipe.";
                        return false;
                    }
                    pipeName = args[++i];
                    break;

                case "--port":
                    if (i + 1 >= args.Length)
                    {
                        options = null!;
                        error = "Missing value for --port.";
                        return false;
                    }
                    if (!int.TryParse(args[++i], out int cliPort) || cliPort is < 1 or > 65535)
                    {
                        options = null!;
                        error = $"Invalid --port value '{args[i]}'.";
                        return false;
                    }
                    port = cliPort;
                    break;

                case "--export-dir":
                    if (i + 1 >= args.Length)
                    {
                        options = null!;
                        error = "Missing value for --export-dir.";
                        return false;
                    }
                    exportDir = args[++i];
                    break;

                case "--export-on-exit":
                    if (i + 1 >= args.Length)
                    {
                        options = null!;
                        error = "Missing value for --export-on-exit.";
                        return false;
                    }
                    exportOnExitLabel = args[++i];
                    if (!TelemetryExporter.IsValidLabel(exportOnExitLabel))
                    {
                        options = null!;
                        error = $"Invalid --export-on-exit label '{exportOnExitLabel}'. Must match ^[A-Za-z0-9_-]{{1,64}}$.";
                        return false;
                    }
                    break;

                case "--urls":
                    hasExplicitUrls = true;
                    if (i + 1 < args.Length) i++;
                    break;

                default:
                    if (arg.StartsWith("--urls=", StringComparison.OrdinalIgnoreCase))
                    {
                        hasExplicitUrls = true;
                    }
                    break;
            }
        }

        options = new CompanionOptions(pipeName, port, exportDir, exportOnExitLabel, hasExplicitUrls);
        return true;
    }
}
