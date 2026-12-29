import { getLang, SUPPORTED_LANGUAGES, t } from "./i18n.js";
import { COLOR_FIELDS, PRESET_THEMES, resolvePalette } from "./themeEngine.js";

const el = {
  language: document.getElementById("opt-language"),
  display: document.getElementById("opt-display"),
  interval: document.getElementById("opt-interval"),
  displayMode: document.getElementById("opt-display-mode"),
  windowLayer: document.getElementById("opt-window-layer"),
  gpuIndex: document.getElementById("opt-gpu-index"),
  showTaskbar: document.getElementById("opt-show-taskbar"),
  autoElevate: document.getElementById("opt-auto-elevate"),
  preventFocus: document.getElementById("opt-prevent-focus"),
  paused: document.getElementById("opt-paused"),
  autoStart: document.getElementById("opt-autostart"),
  wrapAutoStartElevated: document.getElementById("wrap-autostart-elevated"),
  autoStartElevated: document.getElementById("opt-autostart-elevated"),
  autoStartStatus: document.getElementById("autostart-status"),
  cpuMax: document.getElementById("opt-cpu-max"),
  gpuMax: document.getElementById("opt-gpu-max"),
  cpuWarn: document.getElementById("opt-cpu-warn"),
  gpuWarn: document.getElementById("opt-gpu-warn"),
  cpuSensorMode: document.getElementById("opt-cpu-sensor-mode"),
  enableEtwFps: document.getElementById("opt-enable-etw-fps"),
  engineStatus: document.getElementById("engine-status"),
  btnRestartElevated: document.getElementById("btn-restart-elevated"),
  themeGrid: document.getElementById("theme-grid"),
  colorPickerGrid: document.getElementById("color-picker-grid"),
  btnImportTheme: document.getElementById("btn-import-theme"),
  btnExportTheme: document.getElementById("btn-export-theme"),
  btnResetColors: document.getElementById("btn-reset-colors"),
  btnPickWallpaper: document.getElementById("btn-pick-wallpaper"),
  btnClearWallpaper: document.getElementById("btn-clear-wallpaper"),
  wallpaperStatus: document.getElementById("wallpaper-status"),
  blendSection: document.getElementById("wallpaper-blend-section"),
  cardOpacity: document.getElementById("opt-card-opacity"),
  borderOpacity: document.getElementById("opt-border-opacity"),
  dimOpacity: document.getElementById("opt-dim-opacity"),
  valCardOpacity: document.getElementById("val-card-opacity"),
  valBorderOpacity: document.getElementById("val-border-opacity"),
  valDimOpacity: document.getElementById("val-dim-opacity"),
  fitMode: document.getElementById("opt-fit-mode"),
  textShadow: document.getElementById("opt-text-shadow"),
  wrapPauseOnGame: document.getElementById("wrap-pause-on-game"),
  pauseOnGame: document.getElementById("opt-pause-on-game")
};

let state = null;
let lastRuntimeStatus = null;
let lastAutoStart = null;
let isElevated = false;
const colorInputs = new Map();
const colorLabels = new Map();

function tr() {
  return t(state?.language || "zh");
}

function post(payload) {
  window.chrome?.webview?.postMessage(payload);
}

function pushConfig() {
  if (!state) return;
  post({ type: "updateConfig", config: state });
}

function initLanguageOptions() {
  el.language.innerHTML = "";
  for (const lang of SUPPORTED_LANGUAGES) {
    const opt = document.createElement("option");
    opt.value = lang.code;
    opt.textContent = lang.label;
    el.language.appendChild(opt);
  }
}

function applyI18n() {
  const L = tr();
  document.documentElement.lang = getLang(state?.language || "zh");
  document.title = L.pageTitleSettings;

  for (const node of document.querySelectorAll("[data-i18n]")) {
    const key = node.dataset.i18n;
    if (typeof L[key] === "string") {
      node.textContent = L[key];
    }
  }

  el.cpuMax.placeholder = L.phAuto;
  el.gpuMax.placeholder = L.phNvmlAuto;

  for (const [key, span] of colorLabels.entries()) {
    span.textContent = L.colorLabels[key] || key;
  }

  renderThemeCards();
  renderRuntimeStatus(lastRuntimeStatus);
  renderAutoStart(lastAutoStart);
  syncWallpaperVisibility();
}

function renderThemeCards() {
  const L = tr();
  el.themeGrid.innerHTML = "";
  for (const [id, theme] of Object.entries(PRESET_THEMES)) {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = "theme-card" + (state?.themeId === id ? " active" : "");
    btn.innerHTML = `
      <div class="theme-swatches">
        <span class="swatch" style="background:${theme.bgBase};border:1px solid #334155"></span>
        <span class="swatch" style="background:${theme.cpuAccent}"></span>
        <span class="swatch" style="background:${theme.gpuAccent}"></span>
        <span class="swatch" style="background:${theme.freqTier3}"></span>
      </div>
      <span>${L.themeNames[id] || theme.name}</span>
    `;
    btn.addEventListener("click", () => {
      state.themeId = id;
      state.customColors = null;
      renderThemeCards();
      syncColorPickers();
      pushConfig();
    });
    el.themeGrid.appendChild(btn);
  }
}

function initColorPickers() {
  const L = tr();
  el.colorPickerGrid.innerHTML = "";
  for (const field of COLOR_FIELDS) {
    const wrap = document.createElement("label");
    wrap.className = "color-item";
    const span = document.createElement("span");
    span.textContent = L.colorLabels[field.key] || field.label;
    const input = document.createElement("input");
    input.type = "color";
    input.dataset.key = field.key;
    input.addEventListener("input", () => {
      if (!state) return;
      state.customColors = state.customColors || {};
      state.customColors[field.key] = input.value;
      pushConfig();
    });
    wrap.appendChild(span);
    wrap.appendChild(input);
    colorLabels.set(field.key, span);
    colorInputs.set(field.key, input);
    el.colorPickerGrid.appendChild(wrap);
  }
}

function syncColorPickers() {
  if (!state) return;
  const palette = resolvePalette(state.themeId, state.customColors);
  for (const [key, input] of colorInputs.entries()) {
    input.value = palette[key] || "#000000";
  }
}

function syncWallpaperVisibility() {
  const L = tr();
  const wp = state?.wallpaper || {};
  const hasWallpaper = Boolean(wp.fileName && wp.mediaType && wp.mediaType !== "none");
  const isDynamic = wp.mediaType === "video" || wp.mediaType === "svg";

  // 未添加壁纸时，整个“壁纸融合”参数组彻底隐藏
  el.blendSection.classList.toggle("hidden", !hasWallpaper);
  el.btnClearWallpaper.classList.toggle("hidden", !hasWallpaper);
  el.wrapPauseOnGame.classList.toggle("hidden", !isDynamic);

  if (hasWallpaper) {
    const typeLabel = wp.mediaType === "video" ? L.wpTypeVideo : wp.mediaType === "svg" ? L.wpTypeSvg : L.wpTypeImage;
    el.wallpaperStatus.textContent = L.wpCurrent(typeLabel, wp.displayName || wp.fileName);
  } else {
    el.wallpaperStatus.textContent = L.wpNone;
  }

  el.cardOpacity.value = String(wp.cardOpacity ?? 72);
  el.borderOpacity.value = String(wp.borderOpacity ?? 45);
  el.dimOpacity.value = String(wp.dimOpacity ?? 35);
  el.valCardOpacity.textContent = `${wp.cardOpacity ?? 72}%`;
  el.valBorderOpacity.textContent = `${wp.borderOpacity ?? 45}%`;
  el.valDimOpacity.textContent = `${wp.dimOpacity ?? 35}%`;
  el.fitMode.value = wp.fitMode || "cover";
  el.textShadow.checked = Boolean(wp.textShadow ?? true);
  el.pauseOnGame.checked = Boolean(wp.pauseOnGame ?? true);
}

function describeSensorStatus(status) {
  const L = tr();
  switch (status) {
    case "active": return L.statusSensorActive;
    case "disabled": return L.statusSensorDisabled;
    case "needs_elevation": return L.statusSensorElev;
    case "hwinfo_not_running": return L.statusSensorNoHwinfo;
    case "unavailable": return L.statusSensorUnavail;
    default: return status || "—";
  }
}

function describeFpsStatus(status) {
  const L = tr();
  switch (status) {
    case "ready":
    case "active":
    case "idle": return L.statusFpsReady;
    case "disabled": return L.statusFpsDisabled;
    case "needs_elevation": return L.statusFpsElev;
    case "error": return L.statusFpsErr;
    default: return status || "—";
  }
}

function renderRuntimeStatus(rt) {
  const L = tr();
  if (!rt) {
    el.engineStatus.textContent = L.engineLoading;
    return;
  }
  lastRuntimeStatus = rt;
  isElevated = Boolean(rt.isElevated);
  const adminText = isElevated ? L.statusAdmin : L.statusUser;
  el.engineStatus.textContent = L.engineSummary(
    adminText,
    describeSensorStatus(rt.cpuSensorStatus),
    describeFpsStatus(rt.fpsStatus)
  );
  el.btnRestartElevated.classList.toggle("hidden", isElevated);
}

function renderAutoStart(autoStart, feedbackMessage = null) {
  const L = tr();
  if (autoStart) lastAutoStart = autoStart;
  const enabled = Boolean(lastAutoStart?.enabled);
  const elevated = Boolean(lastAutoStart?.runElevated);
  el.autoStart.checked = enabled;
  el.wrapAutoStartElevated.classList.toggle("hidden", !enabled);
  el.autoStartElevated.checked = elevated;

  if (feedbackMessage) {
    el.autoStartStatus.textContent = feedbackMessage;
    return;
  }

  if (!enabled) {
    el.autoStartStatus.textContent = L.autoStartOff;
    return;
  }

  el.autoStartStatus.textContent = L.autoStartOn(elevated, !lastAutoStart.pathMatchesCurrent);
}

function renderInit(config, displays, gpus, autoStart, runtimeStatus) {
  state = config;
  el.language.value = getLang(state.language);

  el.display.innerHTML = "";
  for (const d of displays || []) {
    const opt = document.createElement("option");
    opt.value = d.id;
    opt.textContent = d.displayLabel || d.friendlyName || d.deviceName;
    el.display.appendChild(opt);
  }
  if (state.targetDisplayId) {
    el.display.value = state.targetDisplayId;
  }

  const L = tr();
  el.gpuIndex.innerHTML = `<option value="" data-i18n="optGpuAuto">${L.optGpuAuto}</option>`;
  for (const g of gpus || []) {
    const opt = document.createElement("option");
    opt.value = String(g.index);
    opt.textContent = g.displayLabel || g.name;
    el.gpuIndex.appendChild(opt);
  }
  el.gpuIndex.value = state.selectedGpuIndex !== null && state.selectedGpuIndex !== undefined
    ? String(state.selectedGpuIndex)
    : "";

  el.interval.value = String(state.refreshIntervalMs || 1000);
  el.displayMode.value = state.displayMode || "maximized";
  el.windowLayer.value = state.windowLayer || (state.alwaysOnTop ? "topmost" : "normal");
  el.showTaskbar.checked = Boolean(state.showInTaskbar ?? false);
  el.autoElevate.checked = Boolean(state.autoElevateOnStart ?? true);
  el.preventFocus.checked = Boolean(state.preventFocus ?? false);
  el.paused.checked = Boolean(state.paused);
  el.cpuMax.value = state.cpuMaxFreqMhz ?? "";
  el.gpuMax.value = state.gpuMaxFreqMhz ?? "";
  el.cpuWarn.value = String(state.cpuTempWarnC ?? 85);
  el.gpuWarn.value = String(state.gpuTempWarnC ?? 78);
  el.cpuSensorMode.value = state.cpuSensorMode || "none";
  el.enableEtwFps.checked = Boolean(state.enableEtwFps ?? true);

  lastRuntimeStatus = runtimeStatus;
  lastAutoStart = autoStart;
  applyI18n();
  syncColorPickers();
}

el.language.addEventListener("change", () => {
  if (!state) return;
  state.language = el.language.value;
  applyI18n();
  pushConfig();
});
el.display.addEventListener("change", () => {
  state.targetDisplayId = el.display.value;
  pushConfig();
});
el.interval.addEventListener("change", () => {
  state.refreshIntervalMs = parseInt(el.interval.value, 10) || 1000;
  pushConfig();
});
el.displayMode.addEventListener("change", () => {
  state.displayMode = el.displayMode.value;
  pushConfig();
});
el.windowLayer.addEventListener("change", () => {
  state.windowLayer = el.windowLayer.value;
  state.alwaysOnTop = state.windowLayer === "topmost";
  pushConfig();
});
el.showTaskbar.addEventListener("change", () => {
  state.showInTaskbar = el.showTaskbar.checked;
  pushConfig();
});
el.autoElevate.addEventListener("change", () => {
  state.autoElevateOnStart = el.autoElevate.checked;
  pushConfig();
});
el.preventFocus.addEventListener("change", () => {
  state.preventFocus = el.preventFocus.checked;
  pushConfig();
});
el.gpuIndex.addEventListener("change", () => {
  state.selectedGpuIndex = el.gpuIndex.value === "" ? null : parseInt(el.gpuIndex.value, 10);
  pushConfig();
});
el.autoStart.addEventListener("change", () => {
  const enabled = el.autoStart.checked;
  const runElevated = enabled ? isElevated : false;
  post({ type: "setAutoStart", enabled, runElevated });
});
el.autoStartElevated.addEventListener("change", () => {
  post({ type: "setAutoStart", enabled: true, runElevated: el.autoStartElevated.checked });
});
el.paused.addEventListener("change", () => {
  state.paused = el.paused.checked;
  pushConfig();
});
el.cpuMax.addEventListener("change", () => {
  const v = parseFloat(el.cpuMax.value);
  state.cpuMaxFreqMhz = Number.isFinite(v) && v > 0 ? v : null;
  pushConfig();
});
el.gpuMax.addEventListener("change", () => {
  const v = parseFloat(el.gpuMax.value);
  state.gpuMaxFreqMhz = Number.isFinite(v) && v > 0 ? v : null;
  pushConfig();
});
el.cpuWarn.addEventListener("change", () => {
  state.cpuTempWarnC = parseInt(el.cpuWarn.value, 10) || 85;
  pushConfig();
});
el.gpuWarn.addEventListener("change", () => {
  state.gpuTempWarnC = parseInt(el.gpuWarn.value, 10) || 78;
  pushConfig();
});
el.cpuSensorMode.addEventListener("change", () => {
  state.cpuSensorMode = el.cpuSensorMode.value;
  pushConfig();
});
el.enableEtwFps.addEventListener("change", () => {
  state.enableEtwFps = el.enableEtwFps.checked;
  pushConfig();
});
el.btnRestartElevated.addEventListener("click", () => post({ type: "restartElevated" }));

el.btnImportTheme.addEventListener("click", () => post({ type: "importTheme" }));
el.btnExportTheme.addEventListener("click", () => post({ type: "exportTheme" }));
el.btnResetColors.addEventListener("click", () => {
  state.customColors = null;
  syncColorPickers();
  pushConfig();
});

el.btnPickWallpaper.addEventListener("click", () => post({ type: "pickWallpaper" }));
el.btnClearWallpaper.addEventListener("click", () => post({ type: "clearWallpaper" }));

el.cardOpacity.addEventListener("input", () => {
  const v = parseInt(el.cardOpacity.value, 10);
  state.wallpaper.cardOpacity = v;
  el.valCardOpacity.textContent = `${v}%`;
  pushConfig();
});
el.borderOpacity.addEventListener("input", () => {
  const v = parseInt(el.borderOpacity.value, 10);
  state.wallpaper.borderOpacity = v;
  el.valBorderOpacity.textContent = `${v}%`;
  pushConfig();
});
el.dimOpacity.addEventListener("input", () => {
  const v = parseInt(el.dimOpacity.value, 10);
  state.wallpaper.dimOpacity = v;
  el.valDimOpacity.textContent = `${v}%`;
  pushConfig();
});
el.fitMode.addEventListener("change", () => {
  state.wallpaper.fitMode = el.fitMode.value;
  pushConfig();
});
el.textShadow.addEventListener("change", () => {
  state.wallpaper.textShadow = el.textShadow.checked;
  pushConfig();
});
el.pauseOnGame.addEventListener("change", () => {
  state.wallpaper.pauseOnGame = el.pauseOnGame.checked;
  pushConfig();
});

initLanguageOptions();
initColorPickers();

if (window.chrome?.webview) {
  window.chrome.webview.addEventListener("message", (event) => {
    const msg = event.data;
    if (msg?.type === "init") {
      renderInit(msg.config, msg.displays, msg.gpus, msg.autoStart, msg.runtimeStatus);
    } else if (msg?.type === "runtimeStatus") {
      renderRuntimeStatus(msg.runtimeStatus);
    } else if (msg?.type === "autoStartResult") {
      renderAutoStart(msg.autoStart, msg.message);
    }
  });
  post({ type: "ready" });
}
