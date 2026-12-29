import { RingChart } from "./canvasChart.js";
import { getLang, t } from "./i18n.js";
import {
  applyPaletteToRoot,
  getFrequencyStyle,
  getTemperatureColor,
  hexToRgba,
  resolvePalette
} from "./themeEngine.js";
import { WallpaperEngine } from "./wallpaperEngine.js";

// 预缓存所有需要高频直写的 DOM 节点，杜绝重复 querySelector
const el = {
  clockTime: document.getElementById("clock-time"),
  clockDate: document.getElementById("clock-date"),
  gamePill: document.getElementById("game-pill"),
  gamePillText: document.getElementById("game-pill-text"),
  netUp: document.getElementById("net-up"),
  netDown: document.getElementById("net-down"),
  netAdapter: document.getElementById("net-adapter"),
  btnWinSettings: document.getElementById("btn-win-settings"),
  btnWinHide: document.getElementById("btn-win-hide"),
  btnWinClose: document.getElementById("btn-win-close"),

  cardCpu: document.getElementById("card-cpu"),
  cpuName: document.getElementById("cpu-name"),
  cpuTemp: document.getElementById("cpu-temp"),
  cpuPower: document.getElementById("cpu-power"),
  cpuUsage: document.getElementById("cpu-usage"),
  cpuUsageLabel: document.getElementById("cpu-usage-label"),
  cpuUsageLegend: document.getElementById("cpu-usage-legend"),
  cpuLast60s: document.getElementById("cpu-last60s"),
  cpuFreq: document.getElementById("cpu-freq"),
  cpuFreqCap: document.getElementById("cpu-freq-cap"),
  cpuTempLegend: document.getElementById("cpu-temp-legend"),

  cardGpu: document.getElementById("card-gpu"),
  gpuName: document.getElementById("gpu-name"),
  gpuTemp: document.getElementById("gpu-temp"),
  gpuPower: document.getElementById("gpu-power"),
  gpuUsage: document.getElementById("gpu-usage"),
  gpuUsageLabel: document.getElementById("gpu-usage-label"),
  gpuUsageLegend: document.getElementById("gpu-usage-legend"),
  gpuTempLegend: document.getElementById("gpu-temp-legend"),
  gpuFreq: document.getElementById("gpu-freq"),
  gpuFreqCap: document.getElementById("gpu-freq-cap"),
  gpuVramLabel: document.getElementById("gpu-vram-label"),
  gpuVramText: document.getElementById("gpu-vram-text"),
  gpuVramBar: document.getElementById("gpu-vram-bar"),
  gpuFan: document.getElementById("gpu-fan"),

  fpsTitle: document.getElementById("fps-title"),
  fpsModeLabel: document.getElementById("fps-mode-label"),
  primaryHz: document.getElementById("primary-hz"),
  fpsValue: document.getElementById("fps-value"),
  fpsStatusSub: document.getElementById("fps-status-sub"),
  fpsSecondaryValue: document.getElementById("fps-secondary-value"),
  fpsSecondaryLabel: document.getElementById("fps-secondary-label"),
  fpsDetailText: document.getElementById("fps-detail-text"),
  fpsChartLegend: document.getElementById("fps-chart-legend"),

  memTitle: document.getElementById("mem-title"),
  memText: document.getElementById("mem-text"),
  memPercent: document.getElementById("mem-percent"),
  memBar: document.getElementById("mem-bar"),

  diskTitle: document.getElementById("disk-title"),
  diskCount: document.getElementById("disk-count"),
  diskList: document.getElementById("disk-list")
};

let currentConfig = {
  language: "zh",
  refreshIntervalMs: 1000,
  cpuMaxFreqMhz: null,
  gpuMaxFreqMhz: null,
  cpuTempWarnC: 85,
  gpuTempWarnC: 78,
  cpuSensorMode: "none",
  enableEtwFps: true,
  themeId: "obsidian",
  customColors: null,
  wallpaper: {
    fileName: null,
    mediaType: "none",
    fitMode: "cover",
    cardOpacity: 72,
    borderOpacity: 45,
    dimOpacity: 35,
    textShadow: true,
    pauseOnGame: true
  }
};

let palette = resolvePalette("obsidian", null);
let wasFpsActive = false;
let telemetryAckSent = 0;
let lastSnapshot = null;

function tr() {
  return t(currentConfig.language);
}

const wallpaperEngine = new WallpaperEngine(
  document.getElementById("wallpaper-img"),
  document.getElementById("wallpaper-video")
);

const cpuChart = new RingChart(
  document.getElementById("chart-cpu-bg"),
  document.getElementById("chart-cpu-fg"),
  {
    capacity: 60,
    min: 0,
    max: 100,
    secondaryMin: 25,
    secondaryMax: 105,
    secondaryDashed: true,
    primaryColor: palette.cpuAccent,
    secondaryColor: hexToRgba(palette.tempWarm, 0.8),
    fillAlpha: 0.2
  }
);

const gpuChart = new RingChart(
  document.getElementById("chart-gpu-bg"),
  document.getElementById("chart-gpu-fg"),
  {
    capacity: 60,
    min: 0,
    max: 100,
    secondaryMin: 25,
    secondaryMax: 100,
    secondaryDashed: true,
    primaryColor: palette.gpuAccent,
    secondaryColor: hexToRgba(palette.tempWarm, 0.8),
    fillAlpha: 0.2
  }
);

const fpsChart = new RingChart(
  document.getElementById("chart-combo-bg"),
  document.getElementById("chart-combo-fg"),
  {
    capacity: 60,
    min: 0,
    max: 120,
    autoScalePrimary: true,
    secondaryMin: 0,
    secondaryMax: 40,
    secondaryDashed: true,
    primaryColor: palette.fpsAccent,
    secondaryColor: hexToRgba(palette.freqTier3, 0.8),
    fillAlpha: 0.16
  }
);

const diskRows = new Map();

function formatSpeed(bytesPerSec) {
  const b = Math.max(0, bytesPerSec || 0);
  if (b >= 1024 * 1024 * 1024) {
    return `${(b / (1024 * 1024 * 1024)).toFixed(2)} GB/s`;
  }
  if (b >= 1024 * 1024) {
    return `${(b / (1024 * 1024)).toFixed(1)} MB/s`;
  }
  return `${(b / 1024).toFixed(0)} KB/s`;
}

function formatUptime(seconds) {
  const s = Math.max(0, Math.floor(seconds || 0));
  const days = Math.floor(s / 86400);
  const hours = Math.floor((s % 86400) / 3600);
  const mins = Math.floor((s % 3600) / 60);
  if (days > 0) return tr().uptimeDays(days, hours);
  return `${String(hours).padStart(2, "0")}:${String(mins).padStart(2, "0")}`;
}

function formatCpuSensorBadge(status) {
  const L = tr();
  switch (status) {
    case "needs_elevation": return L.sensorNeedsElev;
    case "hwinfo_not_running": return L.sensorNoHwinfo;
    case "unavailable": return L.sensorUnavailable;
    default: return L.sensorDisabled;
  }
}

function applyStaticLabels() {
  const L = tr();
  document.documentElement.lang = getLang(currentConfig.language);
  document.title = L.pageTitleDashboard;
  if (el.btnWinSettings) el.btnWinSettings.title = L.openSettingsBtn;
  el.btnWinHide.title = L.hideToTray;
  el.btnWinClose.title = L.closeMonitor;
  el.cpuUsageLabel.textContent = L.cpuUsageLabel;
  el.cpuUsageLegend.textContent = L.usageLegend;
  el.cpuLast60s.textContent = L.last60s;
  el.gpuUsageLabel.textContent = L.gpuUsageLabel;
  el.gpuUsageLegend.textContent = L.usageLegend;
  el.gpuTempLegend.textContent = L.tempLabel;
  el.gpuVramLabel.textContent = L.vramUsage;
  el.fpsTitle.textContent = L.fpsTitle;
  el.memTitle.textContent = L.ramTitle;
  el.diskTitle.textContent = L.diskTitle;

  for (const rowObj of diskRows.values()) {
    rowObj.readLbl.textContent = L.diskRead;
    rowObj.writeLbl.textContent = L.diskWrite;
  }
  renderClockNow();
}

function renderClockNow() {
  const now = new Date();
  const hh = String(now.getHours()).padStart(2, "0");
  const mm = String(now.getMinutes()).padStart(2, "0");
  const ss = String(now.getSeconds()).padStart(2, "0");
  el.clockTime.textContent = `${hh}:${mm}:${ss}`;
  const L = tr();
  el.clockDate.textContent = L.dateFmt(now.getMonth() + 1, now.getDate(), L.weekdays[now.getDay()]);
}

function updateClock() {
  renderClockNow();
  const now = new Date();
  const delay = 1000 - now.getMilliseconds() + 8;
  setTimeout(updateClock, delay);
}

function applyConfig(cfg) {
  if (!cfg) return;
  const langChanged = cfg.language !== currentConfig.language;
  currentConfig = cfg;
  palette = resolvePalette(cfg.themeId, cfg.customColors);
  applyPaletteToRoot(palette, cfg.wallpaper);
  wallpaperEngine.applyConfig(cfg.wallpaper);

  const gridColor = hexToRgba(palette.textMuted, 0.22);
  cpuChart.setColors(palette.cpuAccent, hexToRgba(palette.tempWarm, 0.8), gridColor);
  gpuChart.setColors(palette.gpuAccent, hexToRgba(palette.tempWarm, 0.8), gridColor);
  fpsChart.setColors(palette.fpsAccent, hexToRgba(palette.freqTier3, 0.8), gridColor);

  const capacity = Math.max(30, Math.round(60000 / (cfg.refreshIntervalMs || 1000)));
  cpuChart.setCapacity(capacity);
  gpuChart.setCapacity(capacity);
  fpsChart.setCapacity(capacity);

  applyStaticLabels();
  if (langChanged && lastSnapshot) {
    renderTelemetry(lastSnapshot, /* advanceCharts */ false);
  }
}

function updateDisks(disks) {
  const L = tr();
  const list = Array.isArray(disks) ? disks : [];
  el.diskCount.textContent = L.diskCount(list.length);

  if (list.length === 0) {
    diskRows.clear();
    el.diskList.innerHTML = `<div class="disk-empty">${L.diskEmpty}</div>`;
    return;
  }

  const seen = new Set();
  for (const disk of list) {
    seen.add(disk.name);
    let rowObj = diskRows.get(disk.name);
    if (!rowObj) {
      if (diskRows.size === 0) {
        el.diskList.innerHTML = "";
      }
      const row = document.createElement("div");
      row.className = "disk-row";
      row.innerHTML = `
        <span class="disk-name"></span>
        <div class="disk-bar-wrap">
          <div class="progress-track"><div class="progress-fill fill-cpu" style="width:0%"></div></div>
          <span class="disk-load-text">0%</span>
        </div>
        <span class="disk-speed"><span></span><b>0 KB/s</b></span>
        <span class="disk-speed"><span></span><b>0 KB/s</b></span>
      `;
      el.diskList.appendChild(row);
      const speedLabels = row.querySelectorAll(".disk-speed span");
      const speedNodes = row.querySelectorAll(".disk-speed b");
      rowObj = {
        row,
        nameEl: row.querySelector(".disk-name"),
        barEl: row.querySelector(".progress-fill"),
        loadEl: row.querySelector(".disk-load-text"),
        readLbl: speedLabels[0],
        writeLbl: speedLabels[1],
        readEl: speedNodes[0],
        writeEl: speedNodes[1]
      };
      rowObj.nameEl.textContent = disk.name;
      rowObj.readLbl.textContent = L.diskRead;
      rowObj.writeLbl.textContent = L.diskWrite;
      diskRows.set(disk.name, rowObj);
    }

    const load = Math.max(0, Math.min(100, disk.loadPercent || 0));
    rowObj.barEl.style.width = `${load.toFixed(0)}%`;
    rowObj.loadEl.textContent = `${load.toFixed(0)}%`;
    rowObj.readEl.textContent = formatSpeed(disk.readBytesPerSec);
    rowObj.writeEl.textContent = formatSpeed(disk.writeBytesPerSec);
  }

  for (const [key, obj] of diskRows.entries()) {
    if (!seen.has(key)) {
      obj.row.remove();
      diskRows.delete(key);
    }
  }
}

function renderTelemetry(snap, advanceCharts = true) {
  if (!snap) return;
  lastSnapshot = snap;
  const L = tr();

  // CPU
  const cpu = snap.cpu || {};
  const cpuMax = currentConfig.cpuMaxFreqMhz || cpu.maxClockMhz || cpu.baseClockMhz || 4000;
  el.cpuName.textContent = cpu.name || L.cpuProcessor;
  el.cpuUsage.textContent = `${Math.round(cpu.usagePercent || 0)}%`;
  el.cpuFreq.textContent = `${((cpu.clockMhz || 0) / 1000).toFixed(2)} GHz`;
  el.cpuFreqCap.textContent = L.cpuCapLabel((cpuMax / 1000).toFixed(2));

  const cpuFreqStyle = getFrequencyStyle(cpu.clockMhz, cpuMax, palette);
  el.cpuFreq.style.color = cpuFreqStyle.color;
  el.cpuFreq.style.textShadow = cpuFreqStyle.glow !== "none" ? cpuFreqStyle.glow : "";

  const hasCpuTemp = cpu.tempC !== null && cpu.tempC !== undefined;
  if (hasCpuTemp) {
    const tStyle = getTemperatureColor(cpu.tempC, currentConfig.cpuTempWarnC, palette);
    el.cpuTemp.textContent = `${Math.round(cpu.tempC)} °C`;
    el.cpuTemp.style.color = tStyle.color;
    el.cardCpu.classList.toggle("temp-alert", tStyle.isAlert);
    el.cpuTempLegend.textContent = L.tempLabel;
  } else {
    el.cpuTemp.textContent = "-- °C";
    el.cpuTemp.style.color = palette.textMuted;
    el.cardCpu.classList.remove("temp-alert");
    el.cpuTempLegend.textContent = `${L.tempLabel} (${formatCpuSensorBadge(cpu.sensorStatus)})`;
  }
  el.cpuPower.textContent = cpu.powerWatts != null
    ? `${cpu.powerWatts.toFixed(0)} W`
    : formatCpuSensorBadge(cpu.sensorStatus);

  // GPU
  const gpu = snap.gpu || {};
  const gpuMax = currentConfig.gpuMaxFreqMhz || gpu.maxBoostClockMhz || 0;
  el.gpuName.textContent = gpu.name || L.gpuLabel;
  el.gpuUsage.textContent = `${Math.round(gpu.usagePercent || 0)}%`;
  el.gpuFreq.textContent = gpu.clockMhz > 0 ? `${Math.round(gpu.clockMhz)} MHz` : "-- MHz";
  el.gpuFreqCap.textContent = gpuMax > 0 ? L.gpuCapLabel(Math.round(gpuMax)) : L.gpuFallbackCap;

  const gpuFreqStyle = getFrequencyStyle(gpu.clockMhz, gpuMax, palette);
  el.gpuFreq.style.color = gpuFreqStyle.color;
  el.gpuFreq.style.textShadow = gpuFreqStyle.glow !== "none" ? gpuFreqStyle.glow : "";

  const gpuTempStyle = getTemperatureColor(gpu.tempC, currentConfig.gpuTempWarnC, palette);
  el.gpuTemp.textContent = gpu.tempC != null ? `${Math.round(gpu.tempC)} °C` : "-- °C";
  el.gpuTemp.style.color = gpuTempStyle.color;
  el.cardGpu.classList.toggle("temp-alert", gpuTempStyle.isAlert);
  el.gpuPower.textContent = gpu.powerWatts != null ? `${gpu.powerWatts.toFixed(0)} W` : "-- W";
  el.gpuFan.textContent = L.fanText(gpu.fanPercent != null ? `${gpu.fanPercent}%` : "--");

  const usedGb = (gpu.vramUsedMb || 0) / 1024;
  const totalGb = (gpu.vramTotalMb || 0) / 1024;
  const vramPct = totalGb > 0 ? Math.min(100, (usedGb / totalGb) * 100) : 0;
  el.gpuVramText.textContent = totalGb > 0
    ? `${usedGb.toFixed(1)} / ${totalGb.toFixed(1)} GB (${vramPct.toFixed(0)}%)`
    : L.unavailable;
  el.gpuVramBar.style.width = `${vramPct.toFixed(1)}%`;

  // 主屏游戏帧率 / 动态壁纸联动
  const fg = snap.foreground || {};
  const fps = snap.fps || {};
  const isFpsActive = fps.status === "active" && fps.isTracking;
  const isGameActive = Boolean(fg.isGameActive) || isFpsActive;
  wallpaperEngine.setGameActive(isGameActive);

  el.primaryHz.textContent = `${snap.primaryRefreshRateHz || 60} Hz`;
  el.gamePill.classList.toggle("active", isGameActive);

  if (advanceCharts && isFpsActive !== wasFpsActive) {
    fpsChart.clear();
    wasFpsActive = isFpsActive;
  }

  if (isFpsActive) {
    const label = fps.trackedProcessName || fg.windowTitle || fg.processName || L.fpsTitle;
    el.gamePillText.textContent = L.gameRunningPill(label, Math.round(fps.fps));
    el.fpsModeLabel.textContent = L.fpsModeTracking;
    el.fpsValue.textContent = `${Math.round(fps.fps)}`;
    el.fpsStatusSub.textContent = L.fpsLiveLabel;
    el.fpsSecondaryValue.textContent = `${Math.round(fps.onePercentLowFps || 0)}`;
    el.fpsSecondaryLabel.textContent = L.fpsLowLabel;
    el.fpsDetailText.textContent = L.fpsDetailActive(
      (fps.frameTimeMs || 0).toFixed(1),
      (fps.maxFrameTimeMs || 0).toFixed(1),
      label
    );
    el.fpsChartLegend.innerHTML = `<i class="dot dot-fps"></i>${L.fpsLegendActive}<i class="dot dot-temp"></i>${L.frameTimeLegend}`;
    if (advanceCharts) fpsChart.push(fps.fps || 0, fps.frameTimeMs || 0);
  } else {
    el.fpsSecondaryValue.textContent = formatUptime(snap.uptimeSeconds);
    el.fpsSecondaryLabel.textContent = L.uptimeLabel;
    el.fpsValue.textContent = L.fpsStandby;

    if (fps.status === "needs_elevation") {
      el.fpsModeLabel.textContent = L.fpsModeElevation;
      el.fpsStatusSub.textContent = L.fpsNoEtwSub;
      el.fpsDetailText.textContent = L.fpsDetailElevation;
    } else if (fps.status === "disabled") {
      el.fpsModeLabel.textContent = L.fpsModeDisabled;
      el.fpsStatusSub.textContent = L.fpsDisabledSub;
      el.fpsDetailText.textContent = L.fpsDetailDisabled;
    } else if (fps.status === "error") {
      el.fpsModeLabel.textContent = L.fpsModeError;
      el.fpsStatusSub.textContent = L.fpsErrorSub;
      el.fpsDetailText.textContent = L.fpsDetailError;
    } else {
      el.fpsModeLabel.textContent = L.fpsModeReady;
      el.fpsStatusSub.textContent = isGameActive ? (fg.windowTitle || fg.processName) : L.fpsDesktopRunning;
      el.fpsDetailText.textContent = L.fpsDetailReady;
    }

    el.gamePillText.textContent = isGameActive
      ? L.gameRunningPill(fg.windowTitle || fg.processName || L.fpsTitle, null)
      : L.desktopIdle;
    el.fpsChartLegend.innerHTML = `<i class="dot dot-fps"></i>${L.fpsLegendIdle}`;
    if (advanceCharts) fpsChart.push(0, null);
  }

  // 网络
  const net = snap.network || {};
  el.netUp.textContent = formatSpeed(net.uploadBytesPerSec);
  el.netDown.textContent = formatSpeed(net.downloadBytesPerSec);
  el.netAdapter.textContent = net.adapterName || L.netFallback;

  // 内存
  const mem = snap.memory || {};
  el.memPercent.textContent = `${Math.round(mem.usagePercent || 0)}%`;
  el.memText.textContent = `${(mem.usedGb || 0).toFixed(1)} / ${(mem.totalGb || 0).toFixed(1)} GB`;
  el.memBar.style.width = `${Math.min(100, mem.usagePercent || 0).toFixed(1)}%`;

  // 硬盘
  updateDisks(snap.disks);

  // CPU / GPU 折线图推进单点
  if (advanceCharts) {
    cpuChart.push(cpu.usagePercent || 0, hasCpuTemp ? cpu.tempC : null);
    gpuChart.push(gpu.usagePercent || 0, gpu.tempC != null ? gpu.tempC : null);

    if (telemetryAckSent < 5 && window.chrome?.webview) {
      telemetryAckSent++;
      window.chrome.webview.postMessage({
        type: "telemetryAck",
        count: telemetryAckSent,
        timestampMs: snap.timestampMs || Date.now()
      });
    }
  }
}

if (window.chrome?.webview) {
  window.chrome.webview.addEventListener("message", (event) => {
    const msg = event.data;
    if (!msg || typeof msg !== "object") return;
    if (msg.type === "config") {
      applyConfig(msg.data);
    } else if (msg.type === "telemetry") {
      renderTelemetry(msg.data, true);
    }
  });

  window.chrome.webview.postMessage({ type: "ready" });
}

el.btnWinSettings?.addEventListener("click", () => {
  window.chrome?.webview?.postMessage({ type: "windowAction", action: "settings" });
});

el.btnWinHide?.addEventListener("click", () => {
  window.chrome?.webview?.postMessage({ type: "windowAction", action: "hide" });
});

el.btnWinClose?.addEventListener("click", () => {
  window.chrome?.webview?.postMessage({ type: "windowAction", action: "close" });
});

applyStaticLabels();
updateClock();
