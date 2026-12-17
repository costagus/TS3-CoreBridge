namespace Companion64.Web;

public static class DashboardHtml
{
    public const string Content = """
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>Companion64 — TS3 Engine-Bridge Telemetry</title>
  <style>
    :root {
      --bg: #0b0f17;
      --panel: #121826;
      --panel-alt: #182032;
      --border: #253047;
      --text: #e6edf7;
      --muted: #8b9bb4;
      --accent: #38bdf8;
      --ok: #34d399;
      --warn: #fbbf24;
      --danger: #f87171;
      --mono: "Cascadia Code", "JetBrains Mono", Consolas, monospace;
      --sans: "Segoe UI", system-ui, -apple-system, sans-serif;
    }
    * { box-sizing: border-box; }
    body {
      margin: 0;
      padding: 20px;
      background: var(--bg);
      color: var(--text);
      font-family: var(--sans);
      font-size: 14px;
      line-height: 1.45;
    }
    header {
      display: flex;
      flex-wrap: wrap;
      justify-content: space-between;
      align-items: center;
      gap: 12px;
      padding-bottom: 16px;
      border-bottom: 1px solid var(--border);
      margin-bottom: 18px;
    }
    .title-block h1 {
      margin: 0;
      font-size: 20px;
      letter-spacing: 0.3px;
    }
    .subtitle {
      color: var(--muted);
      font-size: 12px;
      font-family: var(--mono);
    }
    .status-row {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 8px;
    }
    .badge {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      padding: 4px 10px;
      border-radius: 999px;
      font-size: 12px;
      font-weight: 600;
      background: var(--panel-alt);
      border: 1px solid var(--border);
    }
    .badge.ok { color: var(--ok); border-color: rgba(52, 211, 153, 0.4); }
    .badge.warn { color: var(--warn); border-color: rgba(251, 191, 36, 0.4); }
    .badge.danger { color: var(--danger); border-color: rgba(248, 113, 113, 0.4); }
    .grid-4 {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(210px, 1fr));
      gap: 12px;
      margin-bottom: 16px;
    }
    .grid-2 {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(380px, 1fr));
      gap: 16px;
      margin-bottom: 16px;
    }
    .card {
      background: var(--panel);
      border: 1px solid var(--border);
      border-radius: 10px;
      padding: 14px 16px;
    }
    .card h2 {
      margin: 0 0 10px 0;
      font-size: 13px;
      text-transform: uppercase;
      letter-spacing: 0.7px;
      color: var(--muted);
    }
    .metric-label {
      font-size: 12px;
      color: var(--muted);
    }
    .metric-value {
      font-size: 24px;
      font-weight: 700;
      font-family: var(--mono);
      margin: 4px 0;
    }
    .metric-sub {
      font-size: 12px;
      color: var(--muted);
      font-family: var(--mono);
    }
    .kv-grid {
      display: grid;
      grid-template-columns: 1fr auto;
      gap: 6px 12px;
      font-size: 13px;
    }
    .kv-grid .k { color: var(--muted); }
    .kv-grid .v { font-family: var(--mono); text-align: right; }
    table {
      width: 100%;
      border-collapse: collapse;
      font-size: 12.5px;
    }
    th, td {
      padding: 8px 10px;
      border-bottom: 1px solid var(--border);
      text-align: left;
    }
    th {
      color: var(--muted);
      font-weight: 600;
      font-size: 11.5px;
      text-transform: uppercase;
      letter-spacing: 0.4px;
    }
    td.num, th.num {
      text-align: right;
      font-family: var(--mono);
    }
    tbody tr:hover {
      background: var(--panel-alt);
    }
    .export-bar {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 8px;
      margin-bottom: 16px;
      background: var(--panel);
      border: 1px solid var(--border);
      border-radius: 10px;
      padding: 12px 16px;
    }
    input[type="text"] {
      background: var(--bg);
      color: var(--text);
      border: 1px solid var(--border);
      border-radius: 6px;
      padding: 7px 10px;
      font-family: var(--mono);
      font-size: 13px;
      min-width: 220px;
    }
    button {
      background: var(--panel-alt);
      color: var(--text);
      border: 1px solid var(--border);
      border-radius: 6px;
      padding: 7px 12px;
      cursor: pointer;
      font-weight: 600;
      font-size: 12.5px;
    }
    button.primary {
      background: #0ea5e9;
      border-color: #38bdf8;
      color: #04101c;
    }
    button:hover { filter: brightness(1.12); }
    #exportStatus {
      font-family: var(--mono);
      font-size: 12px;
      color: var(--muted);
      margin-left: auto;
    }
    .text-ok { color: var(--ok); }
    .text-warn { color: var(--warn); }
    .text-danger { color: var(--danger); }
  </style>
</head>
<body>
  <header>
    <div class="title-block">
      <h1>Companion64 — TS3 Engine-Bridge Zero-Placebo Profiler</h1>
      <div class="subtitle" id="metaLine">Waiting for TS3W.exe telemetry pipe...</div>
    </div>
    <div class="status-row">
      <span class="badge danger" id="connBadge">Disconnected</span>
      <span class="badge" id="pktBadge">0 packets</span>
      <span class="badge" id="compatFlags">Flags: -</span>
    </div>
  </header>

  <div class="export-bar">
    <label for="exportLabel" class="metric-label">Report Label:</label>
    <input type="text" id="exportLabel" value="baseline" pattern="[A-Za-z0-9_-]{1,64}" title="Alphanumeric, underscore, or hyphen (1-64 chars)" />
    <button class="primary" onclick="runExport('json')">Export Summary JSON</button>
    <button onclick="runExport('csv', 'hotspots')">Export Hotspots CSV</button>
    <button onclick="runExport('csv', 'frames')">Export Frames CSV</button>
    <span id="exportStatus">Ready</span>
  </div>

  <div class="grid-4">
    <div class="card">
      <div class="metric-label">Frame Time P50 (Session / Rolling)</div>
      <div class="metric-value" id="p50Val">0.00 ms</div>
      <div class="metric-sub" id="p50Sub">Rolling: 0.00 ms | Samples: 0</div>
    </div>
    <div class="card">
      <div class="metric-label">Frame Time P95 / P99</div>
      <div class="metric-value" id="p95Val">0.00 / 0.00 ms</div>
      <div class="metric-sub" id="p95Sub">Rolling: 0.00 / 0.00 ms</div>
    </div>
    <div class="card">
      <div class="metric-label">1% Low (Worst 1% Mean)</div>
      <div class="metric-value" id="low1Val">0.00 ms</div>
      <div class="metric-sub" id="low1Sub">Rolling 1% Low: 0.00 ms | Max: 0.00 ms</div>
    </div>
    <div class="card">
      <div class="metric-label">32-bit VA Largest Free Block</div>
      <div class="metric-value" id="largestFreeVal">0.0 MB</div>
      <div class="metric-sub" id="vaSub">Committed: 0.0 MB | Min Free: 0.0 MB</div>
    </div>
  </div>

  <div class="grid-2">
    <div class="card">
      <h2>32-bit Virtual Address Space &amp; Mono Boehm GC</h2>
      <div class="kv-grid">
        <span class="k">Committed VA (Current / Peak)</span><span class="v" id="memCommitted">0.0 / 0.0 MB</span>
        <span class="k">Total Free VA (Current)</span><span class="v" id="memFree">0.0 MB</span>
        <span class="k">Largest Contiguous Free Block (Current / Min)</span><span class="v" id="memLargestFree">0.0 / 0.0 MB</span>
        <span class="k">Mono Heap Used (Boehm)</span><span class="v" id="monoUsed">0.00 MB</span>
        <span class="k">Mono Allocation Rate (Live / Session Avg)</span><span class="v" id="monoRate">0 / 0 B/s</span>
        <span class="k">Sim Wakeups (LowLOD / HighLOD)</span><span class="v" id="wakeups">0 / 0</span>
        <span class="k">Avg DBPF I/O Read per Tick</span><span class="v" id="ioReadUs">0.0 us</span>
      </div>
    </div>

    <div class="card">
      <h2>Routing Failures &amp; Spin-Waits (Isla Paradiso / Bridgeport)</h2>
      <div class="kv-grid">
        <span class="k">Route Plan / Replan Total</span><span class="v" id="rtPlans">0 / 0</span>
        <span class="k">Route Plan Failures / Fail Rate</span><span class="v" id="rtFailRate">0 (0.00%)</span>
        <span class="k">RouteFail Events (DoRouteFailureBehavior)</span><span class="v" id="rtFailEvents">0</span>
        <span class="k">GoHome Events / Storm Actors (&ge;3)</span><span class="v" id="rtGoHome">0 / 0</span>
        <span class="k">Houseboat Events (Isla Paradiso)</span><span class="v" id="rtHouseboat">0</span>
        <span class="k">Subway Station Checks (Bridgeport)</span><span class="v" id="rtSubway">0</span>
        <span class="k">Elevator Spin-Waits (Count / Duration)</span><span class="v" id="rtElevator">0 (0.0 ms)</span>
        <span class="k">Off-Camera Route Failures</span><span class="v" id="rtOffCam">0</span>
      </div>
    </div>
  </div>

  <div class="card">
    <h2>Top-N C# &amp; Native Bridge Hotspots (ProbeId 1..24)</h2>
    <table>
      <thead>
        <tr>
          <th>ID</th>
          <th>Probe Name</th>
          <th>Group</th>
          <th>Assembly</th>
          <th class="num">Calls</th>
          <th class="num">Total (ms)</th>
          <th class="num">Excl (ms)</th>
          <th class="num">Avg (ms)</th>
          <th class="num">Max (ms)</th>
          <th class="num">Calls/s</th>
        </tr>
      </thead>
      <tbody id="hotspotsBody">
        <tr><td colspan="10" style="color:var(--muted);text-align:center;">No hotspot samples received yet.</td></tr>
      </tbody>
    </table>
  </div>

  <script>
    function fmt(n, digits = 2) {
      return Number.isFinite(n) ? n.toFixed(digits) : "0.00";
    }

    function fmtBytesPerSec(bps) {
      if (!Number.isFinite(bps) || bps <= 0) return "0 B/s";
      if (bps >= 1048576) return (bps / 1048576).toFixed(2) + " MB/s";
      if (bps >= 1024) return (bps / 1024).toFixed(1) + " KB/s";
      return bps.toFixed(0) + " B/s";
    }

    function setCell(tr, text, cls) {
      const td = document.createElement("td");
      if (cls) td.className = cls;
      td.textContent = text;
      tr.appendChild(td);
    }

    async function refreshTelemetry() {
      try {
        const res = await fetch("/api/telemetry", { cache: "no-store" });
        if (!res.ok) return;
        const data = await res.json();

        const badge = document.getElementById("connBadge");
        badge.textContent = data.connectionState || "Disconnected";
        badge.className = "badge " + (
          data.connectionState === "Connected" ? "ok" :
          data.connectionState === "Connecting" ? "warn" : "danger"
        );

        document.getElementById("pktBadge").textContent =
          `${data.packetsReceived} pkts` + (data.parseErrors > 0 ? ` (${data.parseErrors} err)` : "");

        const meta = data.sessionMeta;
        if (meta) {
          document.getElementById("metaLine").textContent =
            `PID ${meta.pid} | Pipe: ${data.pipeName} | Profile: ${meta.profileName || "(default)"} | World: ${meta.worldName || "(none)"}`;
          const flags = [];
          if (meta.hasApexRadiance) flags.push("ApexRadiance");
          if (meta.hasSmoothPatch) flags.push("SmoothPatch");
          if (meta.hasMonoPatcher) flags.push("MonoPatcher");
          if (meta.isProfileIsolated) flags.push("Isolated");
          document.getElementById("compatFlags").textContent =
            "Flags: " + (flags.length > 0 ? flags.join(", ") : "Clean");
        } else {
          document.getElementById("metaLine").textContent = `Pipe: ${data.pipeName} | Waiting for SessionMeta...`;
        }

        const fs = data.frameStats;
        document.getElementById("p50Val").textContent = `${fmt(fs.p50Ms)} ms`;
        document.getElementById("p50Sub").textContent = `Rolling: ${fmt(fs.rollingP50Ms)} ms | Samples: ${fs.sampleCount}`;
        document.getElementById("p95Val").textContent = `${fmt(fs.p95Ms)} / ${fmt(fs.p99Ms)} ms`;
        document.getElementById("p95Sub").textContent = `Rolling: ${fmt(fs.rollingP95Ms)} / ${fmt(fs.rollingP99Ms)} ms`;
        document.getElementById("low1Val").textContent = `${fmt(fs.onePercentLowMs)} ms`;
        document.getElementById("low1Sub").textContent = `Rolling 1% Low: ${fmt(fs.rollingOnePercentLowMs)} ms | Max: ${fmt(fs.maxMs)} ms`;

        const ms = data.memoryStats;
        const largestEl = document.getElementById("largestFreeVal");
        largestEl.textContent = `${fmt(ms.currentLargestFreeMb, 1)} MB`;
        largestEl.className = "metric-value " + (
          ms.sampleCount === 0 ? "" :
          ms.currentLargestFreeMb < 250 ? "text-danger" :
          ms.currentLargestFreeMb < 450 ? "text-warn" : "text-ok"
        );
        document.getElementById("vaSub").textContent =
          `Committed: ${fmt(ms.currentCommittedMb, 1)} MB | Min Free: ${fmt(ms.minLargestFreeMb, 1)} MB`;

        document.getElementById("memCommitted").textContent = `${fmt(ms.currentCommittedMb, 1)} / ${fmt(ms.peakCommittedMb, 1)} MB`;
        document.getElementById("memFree").textContent = `${fmt(ms.currentFreeMb, 1)} MB`;
        document.getElementById("memLargestFree").textContent = `${fmt(ms.currentLargestFreeMb, 1)} / ${fmt(ms.minLargestFreeMb, 1)} MB`;
        document.getElementById("monoUsed").textContent = `${fmt(ms.currentMonoUsedMb, 2)} MB`;
        document.getElementById("monoRate").textContent = `${fmtBytesPerSec(ms.currentMonoBytesPerSec)} / ${fmtBytesPerSec(ms.avgMonoBytesPerSec)}`;
        document.getElementById("wakeups").textContent = `${fs.totalLowLodWakeups} / ${fs.totalHighLodWakeups}`;
        document.getElementById("ioReadUs").textContent = `${fmt(fs.avgIoReadUs, 1)} us`;

        const rs = data.routeSummary;
        document.getElementById("rtPlans").textContent = `${rs.routePlanCount} / ${rs.routeReplanCount}`;
        document.getElementById("rtFailRate").textContent = `${rs.routePlanFailures} (${fmt(rs.routePlanFailRate * 100.0, 2)}%)`;
        document.getElementById("rtFailEvents").textContent = `${rs.routeFailEvents}`;
        document.getElementById("rtGoHome").textContent = `${rs.goHomeEvents} / ${rs.goHomeStormActors}`;
        document.getElementById("rtHouseboat").textContent = `${rs.houseboatEvents}`;
        document.getElementById("rtSubway").textContent = `${rs.subwayStationEvents}`;
        document.getElementById("rtElevator").textContent = `${rs.elevatorSpinEvents} (${fmt(rs.elevatorSpinDurationMs, 1)} ms)`;
        document.getElementById("rtOffCam").textContent = `${rs.offCameraFailures}`;

        const tbody = document.getElementById("hotspotsBody");
        tbody.innerHTML = "";
        const hotspots = data.topHotspots || [];
        if (hotspots.length === 0) {
          const tr = document.createElement("tr");
          const td = document.createElement("td");
          td.colSpan = 10;
          td.style.color = "var(--muted)";
          td.style.textAlign = "center";
          td.textContent = "No hotspot samples received yet.";
          tr.appendChild(td);
          tbody.appendChild(tr);
        } else {
          for (const h of hotspots) {
            const tr = document.createElement("tr");
            setCell(tr, String(h.probeId), "num");
            setCell(tr, h.name || "");
            setCell(tr, h.group || "");
            setCell(tr, h.assembly || "");
            setCell(tr, String(h.callCount), "num");
            setCell(tr, fmt(h.totalMs, 3), "num");
            setCell(tr, fmt(h.exclusiveMs, 3), "num");
            setCell(tr, fmt(h.avgMs, 4), "num");
            setCell(tr, fmt(h.maxMs, 3), "num");
            setCell(tr, fmt(h.callsPerSec, 1), "num");
            tbody.appendChild(tr);
          }
        }
      } catch (err) {
        // Ignore transient poll errors while shutting down
      }
    }

    async function runExport(format, table) {
      const label = document.getElementById("exportLabel").value.trim();
      const status = document.getElementById("exportStatus");
      if (!/^[A-Za-z0-9_-]{1,64}$/.test(label)) {
        status.textContent = "Invalid label (use A-Z, a-z, 0-9, _, -)";
        status.style.color = "var(--danger)";
        return;
      }

      let url = `/api/export?format=${encodeURIComponent(format)}&label=${encodeURIComponent(label)}`;
      if (table) url += `&table=${encodeURIComponent(table)}`;

      try {
        const res = await fetch(url);
        if (!res.ok) {
          const errText = await res.text();
          status.textContent = `Export failed (${res.status}): ${errText}`;
          status.style.color = "var(--danger)";
          return;
        }
        const blob = await res.blob();
        const dlUrl = URL.createObjectURL(blob);
        const a = document.createElement("a");
        a.href = dlUrl;
        a.download = format === "json"
          ? `${label}_summary.json`
          : `${label}_${table || "hotspots"}.csv`;
        document.body.appendChild(a);
        a.click();
        a.remove();
        URL.revokeObjectURL(dlUrl);
        status.textContent = `Exported ${label} (${format.toUpperCase()})`;
        status.style.color = "var(--ok)";
      } catch (err) {
        status.textContent = `Export error: ${err}`;
        status.style.color = "var(--danger)";
      }
    }

    refreshTelemetry();
    setInterval(refreshTelemetry, 500);
  </script>
</body>
</html>
""";
}
