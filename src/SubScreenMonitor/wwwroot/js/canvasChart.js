import { hexToRgba } from "./themeEngine.js";

const FPS_SCALE_STEPS = [60, 120, 165, 240, 360, 500, 1000];

/**
 * 极简原生 Canvas 2D 双层环形缓冲区折线图。
 * - 使用定长 Float32Array，零 GC 停顿；NaN 表示该点无辅助数据（跳过绘制）。
 * - 静态网格画在背景层，动态层仅在收到新数据时调度单次 rAF 重绘。
 */
export class RingChart {
  constructor(bgCanvas, fgCanvas, options = {}) {
    this.bgCanvas = bgCanvas;
    this.fgCanvas = fgCanvas;
    this.bgCtx = bgCanvas.getContext("2d");
    this.fgCtx = fgCanvas.getContext("2d");

    this.capacity = options.capacity || 60;
    this.min = options.min ?? 0;
    this.max = options.max ?? 100;
    this.secondaryMin = options.secondaryMin ?? this.min;
    this.secondaryMax = options.secondaryMax ?? this.max;
    this.autoScalePrimary = Boolean(options.autoScalePrimary);

    this.primaryColor = options.primaryColor || "#38bdf8";
    this.secondaryColor = options.secondaryColor || null;
    this.secondaryDashed = Boolean(options.secondaryDashed);
    this.gridColor = "rgba(148, 163, 184, 0.14)";
    this.fillAlpha = options.fillAlpha ?? 0.18;

    this.primaryBuf = new Float32Array(this.capacity);
    this.secondaryBuf = this.secondaryColor ? new Float32Array(this.capacity) : null;
    if (this.secondaryBuf) {
      this.secondaryBuf.fill(NaN);
    }
    this.head = 0;
    this.count = 0;

    this.width = 0;
    this.height = 0;
    this.dpr = 1;
    this.rafPending = false;

    this.resizeObserver = new ResizeObserver(() => this.resize());
    this.resizeObserver.observe(this.fgCanvas.parentElement);
    this.resize();
  }

  setCapacity(nextCapacity) {
    if (nextCapacity === this.capacity || nextCapacity < 10) return;
    this.capacity = nextCapacity;
    this.primaryBuf = new Float32Array(nextCapacity);
    this.secondaryBuf = this.secondaryColor ? new Float32Array(nextCapacity) : null;
    if (this.secondaryBuf) {
      this.secondaryBuf.fill(NaN);
    }
    this.head = 0;
    this.count = 0;
    this.scheduleDraw();
  }

  clear() {
    this.primaryBuf.fill(0);
    if (this.secondaryBuf) {
      this.secondaryBuf.fill(NaN);
    }
    this.head = 0;
    this.count = 0;
    this.scheduleDraw();
  }

  setColors(primaryColor, secondaryColor = null, gridColor = null) {
    this.primaryColor = primaryColor;
    if (secondaryColor && !this.secondaryBuf) {
      this.secondaryBuf = new Float32Array(this.capacity);
      this.secondaryBuf.fill(NaN);
    }
    this.secondaryColor = secondaryColor;
    if (gridColor) {
      this.gridColor = gridColor;
    }
    this.drawGrid();
    this.scheduleDraw();
  }

  push(primaryVal, secondaryVal = null) {
    this.primaryBuf[this.head] = Number.isFinite(primaryVal) ? primaryVal : 0;
    if (this.secondaryBuf) {
      this.secondaryBuf[this.head] =
        secondaryVal !== null && secondaryVal !== undefined && Number.isFinite(secondaryVal)
          ? secondaryVal
          : NaN;
    }
    this.head = (this.head + 1) % this.capacity;
    if (this.count < this.capacity) {
      this.count++;
    }
    this.scheduleDraw();
  }

  resize() {
    const parent = this.fgCanvas.parentElement;
    if (!parent) return;
    const rect = parent.getBoundingClientRect();
    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    const w = Math.max(10, Math.floor(rect.width));
    const h = Math.max(10, Math.floor(rect.height));

    if (w === this.width && h === this.height && dpr === this.dpr) return;
    this.width = w;
    this.height = h;
    this.dpr = dpr;

    for (const canvas of [this.bgCanvas, this.fgCanvas]) {
      canvas.width = Math.floor(w * dpr);
      canvas.height = Math.floor(h * dpr);
    }

    this.bgCtx.setTransform(dpr, 0, 0, dpr, 0, 0);
    this.fgCtx.setTransform(dpr, 0, 0, dpr, 0, 0);

    this.drawGrid();
    this.scheduleDraw();
  }

  drawGrid() {
    const ctx = this.bgCtx;
    const w = this.width;
    const h = this.height;
    ctx.clearRect(0, 0, w, h);

    ctx.strokeStyle = this.gridColor;
    ctx.lineWidth = 1;
    ctx.setLineDash([4, 5]);

    for (let i = 1; i <= 3; i++) {
      const y = Math.round((h * i) / 4) + 0.5;
      ctx.beginPath();
      ctx.moveTo(0, y);
      ctx.lineTo(w, y);
      ctx.stroke();
    }
    ctx.setLineDash([]);
  }

  scheduleDraw() {
    if (this.rafPending) return;
    this.rafPending = true;
    requestAnimationFrame(() => {
      this.rafPending = false;
      this.drawForeground();
    });
  }

  computePrimaryMax() {
    if (!this.autoScalePrimary) return this.max;
    let peak = 30;
    for (let i = 0; i < this.count; i++) {
      const idx = (this.head - this.count + i + this.capacity) % this.capacity;
      if (this.primaryBuf[idx] > peak) peak = this.primaryBuf[idx];
    }
    for (const step of FPS_SCALE_STEPS) {
      if (peak <= step * 0.92) return step;
    }
    return Math.ceil(peak / 100) * 100;
  }

  drawForeground() {
    const ctx = this.fgCtx;
    const w = this.width;
    const h = this.height;
    ctx.clearRect(0, 0, w, h);

    if (this.count < 2) return;

    const padY = 6;
    const usableH = Math.max(4, h - padY * 2);
    const stepX = w / (this.capacity - 1);
    const startXOffset = (this.capacity - this.count) * stepX;

    const primaryMax = this.computePrimaryMax();

    const drawSeries = (buffer, color, minVal, maxVal, fill, dashed) => {
      const range = Math.max(1, maxVal - minVal);
      ctx.beginPath();
      let started = false;
      let firstX = startXOffset;
      let lastX = startXOffset;
      let validPoints = 0;

      for (let i = 0; i < this.count; i++) {
        const idx = (this.head - this.count + i + this.capacity) % this.capacity;
        const raw = buffer[idx];
        if (!Number.isFinite(raw)) {
          started = false;
          continue;
        }
        const val = Math.max(minVal, Math.min(maxVal, raw));
        const x = startXOffset + i * stepX;
        const y = padY + usableH * (1 - (val - minVal) / range);

        if (!started) {
          ctx.moveTo(x, y);
          if (validPoints === 0) firstX = x;
          started = true;
        } else {
          ctx.lineTo(x, y);
        }
        lastX = x;
        validPoints++;
      }

      if (validPoints < 2) return;

      ctx.strokeStyle = color;
      ctx.lineWidth = dashed ? 1.5 : 2;
      ctx.lineJoin = "round";
      ctx.lineCap = "round";
      ctx.setLineDash(dashed ? [4, 4] : []);
      ctx.stroke();
      ctx.setLineDash([]);

      if (fill) {
        ctx.lineTo(lastX, h);
        ctx.lineTo(firstX, h);
        ctx.closePath();

        const grad = ctx.createLinearGradient(0, padY, 0, h);
        grad.addColorStop(0, hexToRgba(color, this.fillAlpha));
        grad.addColorStop(1, hexToRgba(color, 0.01));
        ctx.fillStyle = grad;
        ctx.fill();
      }
    };

    // 主线带填充，辅助虚线叠加在上方（无数据时自动跳过）
    drawSeries(this.primaryBuf, this.primaryColor, this.min, primaryMax, true, false);
    if (this.secondaryBuf && this.secondaryColor) {
      drawSeries(
        this.secondaryBuf,
        this.secondaryColor,
        this.secondaryMin,
        this.secondaryMax,
        false,
        this.secondaryDashed
      );
    }
  }
}
