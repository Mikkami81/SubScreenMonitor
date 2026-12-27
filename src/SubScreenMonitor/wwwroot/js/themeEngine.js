export const PRESET_THEMES = {
  obsidian: {
    name: "深空极黑",
    bgBase: "#040507",
    cardBg: "#0d1017",
    cardBorder: "#1c2230",
    textMain: "#f1f5f9",
    textMuted: "#64748b",
    cpuAccent: "#38bdf8",
    gpuAccent: "#34d399",
    fpsAccent: "#e2e8f0",
    freqTier1: "#94a3b8",
    freqTier2: "#2dd4bf",
    freqTier3: "#f59e0b",
    freqTier4: "#fb7185",
    tempWarm: "#fbbf24",
    tempHot: "#ef4444"
  },
  cyber: {
    name: "赛博霓虹",
    bgBase: "#07040d",
    cardBg: "#130d21",
    cardBorder: "#2d1f47",
    textMain: "#f5f3ff",
    textMuted: "#8b7aa8",
    cpuAccent: "#22d3ee",
    gpuAccent: "#f472b6",
    fpsAccent: "#a78bfa",
    freqTier1: "#94a3b8",
    freqTier2: "#22d3ee",
    freqTier3: "#facc15",
    freqTier4: "#fb7185",
    tempWarm: "#fbbf24",
    tempHot: "#ff4d6d"
  },
  amber: {
    name: "航电琥珀",
    bgBase: "#0a0806",
    cardBg: "#14110c",
    cardBorder: "#2f2618",
    textMain: "#fef3c7",
    textMuted: "#928061",
    cpuAccent: "#f59e0b",
    gpuAccent: "#fb923c",
    fpsAccent: "#fde68a",
    freqTier1: "#a8a29e",
    freqTier2: "#d97706",
    freqTier3: "#f59e0b",
    freqTier4: "#ef4444",
    tempWarm: "#fbbf24",
    tempHot: "#ef4444"
  },
  aurora: {
    name: "极光青黛",
    bgBase: "#04090d",
    cardBg: "#0a151d",
    cardBorder: "#17303d",
    textMain: "#ecfeff",
    textMuted: "#67919e",
    cpuAccent: "#2dd4bf",
    gpuAccent: "#4ade80",
    fpsAccent: "#7dd3fc",
    freqTier1: "#94a3b8",
    freqTier2: "#2dd4bf",
    freqTier3: "#facc15",
    freqTier4: "#fb7185",
    tempWarm: "#fbbf24",
    tempHot: "#f87171"
  },
  daylight: {
    name: "亮彩壁纸伴侣",
    bgBase: "#e2e8f0",
    cardBg: "#f8fafc",
    cardBorder: "#cbd5e1",
    textMain: "#0f172a",
    textMuted: "#475569",
    cpuAccent: "#0284c7",
    gpuAccent: "#059669",
    fpsAccent: "#1e293b",
    freqTier1: "#475569",
    freqTier2: "#0d9488",
    freqTier3: "#d97706",
    freqTier4: "#e11d48",
    tempWarm: "#d97706",
    tempHot: "#dc2626"
  }
};

export const COLOR_FIELDS = [
  { key: "bgBase", label: "背景底色" },
  { key: "cardBg", label: "卡片底色" },
  { key: "cardBorder", label: "卡片边框" },
  { key: "textMain", label: "主文字色" },
  { key: "textMuted", label: "次文字色" },
  { key: "cpuAccent", label: "CPU 主色" },
  { key: "gpuAccent", label: "GPU 主色" },
  { key: "fpsAccent", label: "状态主色" },
  { key: "freqTier1", label: "低频冷色" },
  { key: "freqTier2", label: "中频青绿" },
  { key: "freqTier3", label: "高频琥珀" },
  { key: "freqTier4", label: "满频高亮" },
  { key: "tempWarm", label: "温热预警" },
  { key: "tempHot", label: "高温报警" }
];

export function resolvePalette(themeId, customColors) {
  const base = PRESET_THEMES[themeId] || PRESET_THEMES.obsidian;
  const merged = { ...base };
  if (customColors && typeof customColors === "object") {
    for (const field of COLOR_FIELDS) {
      const value = customColors[field.key];
      if (typeof value === "string" && /^#[0-9a-fA-F]{6}$/.test(value)) {
        merged[field.key] = value;
      }
    }
  }
  return merged;
}

export function hexToRgb(hex) {
  const clean = (hex || "#0d1017").replace("#", "");
  if (clean.length !== 6) return { r: 13, g: 16, b: 23 };
  return {
    r: parseInt(clean.slice(0, 2), 16),
    g: parseInt(clean.slice(2, 4), 16),
    b: parseInt(clean.slice(4, 6), 16)
  };
}

export function hexToRgba(hex, alpha) {
  const { r, g, b } = hexToRgb(hex);
  const clamped = Math.max(0, Math.min(1, alpha));
  return `rgba(${r}, ${g}, ${b}, ${clamped.toFixed(3)})`;
}

function lerpColor(hexA, hexB, t) {
  const a = hexToRgb(hexA);
  const b = hexToRgb(hexB);
  const k = Math.max(0, Math.min(1, t));
  const r = Math.round(a.r + (b.r - a.r) * k);
  const g = Math.round(a.g + (b.g - a.g) * k);
  const bl = Math.round(a.b + (b.b - a.b) * k);
  return `rgb(${r}, ${g}, ${bl})`;
}

export function applyPaletteToRoot(palette, wallpaperCfg) {
  const root = document.documentElement.style;
  const hasWallpaper = Boolean(wallpaperCfg && wallpaperCfg.fileName && wallpaperCfg.mediaType !== "none");

  const cardAlpha = hasWallpaper ? wallpaperCfg.cardOpacity / 100 : 1;
  const borderAlpha = hasWallpaper ? wallpaperCfg.borderOpacity / 100 : 1;
  const dimAlpha = hasWallpaper ? wallpaperCfg.dimOpacity / 100 : 0;

  root.setProperty("--bg-base", palette.bgBase);
  root.setProperty("--card-bg", palette.cardBg);
  root.setProperty("--card-border", palette.cardBorder);
  root.setProperty("--card-bg-rgba", hexToRgba(palette.cardBg, cardAlpha));
  root.setProperty("--card-border-rgba", hexToRgba(palette.cardBorder, borderAlpha));
  root.setProperty("--text-main", palette.textMain);
  root.setProperty("--text-muted", palette.textMuted);
  root.setProperty("--cpu-accent", palette.cpuAccent);
  root.setProperty("--gpu-accent", palette.gpuAccent);
  root.setProperty("--fps-accent", palette.fpsAccent);
  root.setProperty("--freq-tier-1", palette.freqTier1);
  root.setProperty("--freq-tier-2", palette.freqTier2);
  root.setProperty("--freq-tier-3", palette.freqTier3);
  root.setProperty("--freq-tier-4", palette.freqTier4);
  root.setProperty("--temp-warm", palette.tempWarm);
  root.setProperty("--temp-hot", palette.tempHot);
  root.setProperty("--wallpaper-dim", String(dimAlpha));
  root.setProperty(
    "--metric-shadow",
    hasWallpaper && wallpaperCfg.textShadow ? "0 1px 6px rgba(0, 0, 0, 0.72)" : "none"
  );
}

/**
 * 根据“当前频率 / 最高基准频率”计算 4 档动态变色结果。
 */
export function getFrequencyStyle(currentMhz, maxMhz, palette) {
  if (!maxMhz || maxMhz <= 0 || !currentMhz || currentMhz <= 0) {
    return { color: palette.freqTier1, glow: "none" };
  }

  const ratio = Math.max(0, Math.min(1.05, currentMhz / maxMhz));
  if (ratio < 0.45) {
    return { color: palette.freqTier1, glow: "none" };
  }
  if (ratio < 0.75) {
    const t = (ratio - 0.45) / 0.30;
    return { color: lerpColor(palette.freqTier1, palette.freqTier2, t), glow: "none" };
  }
  if (ratio < 0.92) {
    const t = (ratio - 0.75) / 0.17;
    return { color: lerpColor(palette.freqTier2, palette.freqTier3, t), glow: "none" };
  }
  return {
    color: palette.freqTier4,
    glow: `0 0 14px ${hexToRgba(palette.freqTier4, 0.42)}`
  };
}

export function getTemperatureColor(tempC, warnThresholdC, palette) {
  if (tempC === null || tempC === undefined || Number.isNaN(tempC)) {
    return { color: palette.textMuted, isAlert: false };
  }
  if (tempC >= warnThresholdC) {
    return { color: palette.tempHot, isAlert: true };
  }
  if (tempC >= 60) {
    return { color: palette.tempWarm, isAlert: false };
  }
  return { color: palette.textMain, isAlert: false };
}
