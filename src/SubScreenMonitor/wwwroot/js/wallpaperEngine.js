/**
 * 多介质壁纸引擎：通过 WebView2 虚拟主机 wallpapers.local 零拷贝加载图片 / 循环视频 / SVG 动画。
 */
export class WallpaperEngine {
  constructor(imgEl, videoEl) {
    this.imgEl = imgEl;
    this.videoEl = videoEl;
    this.currentFileName = null;
    this.currentMediaType = "none";
    this.pauseOnGame = true;
    this.isGameActive = false;
  }

  applyConfig(cfg) {
    const mediaType = cfg?.mediaType || "none";
    const fileName = cfg?.fileName || null;
    const fitContain = cfg?.fitMode === "contain";
    this.pauseOnGame = cfg?.pauseOnGame ?? true;

    this.imgEl.classList.toggle("fit-contain", fitContain);
    this.videoEl.classList.toggle("fit-contain", fitContain);

    if (!fileName || mediaType === "none") {
      this.clear();
      return;
    }

    const changed = fileName !== this.currentFileName || mediaType !== this.currentMediaType;
    this.currentFileName = fileName;
    this.currentMediaType = mediaType;

    const url = `https://wallpapers.local/${encodeURIComponent(fileName)}`;

    if (mediaType === "video") {
      this.imgEl.classList.add("hidden");
      this.imgEl.removeAttribute("src");
      this.videoEl.classList.remove("hidden");

      if (changed) {
        this.videoEl.src = url;
        this.videoEl.load();
      }
      this.syncPlayback();
    } else {
      // image 或 svg 统一走隔离 <img>，安全且零脚本执行风险
      this.videoEl.pause();
      this.videoEl.classList.add("hidden");
      this.videoEl.removeAttribute("src");

      this.imgEl.classList.remove("hidden");
      if (changed) {
        this.imgEl.src = url;
      }
    }
  }

  setGameActive(isActive) {
    if (this.isGameActive === isActive) return;
    this.isGameActive = isActive;
    this.syncPlayback();
  }

  syncPlayback() {
    if (this.currentMediaType !== "video") return;
    const shouldPause = this.pauseOnGame && this.isGameActive;
    if (shouldPause) {
      this.videoEl.pause();
    } else {
      const p = this.videoEl.play();
      if (p && typeof p.catch === "function") {
        p.catch(() => {});
      }
    }
  }

  clear() {
    this.currentFileName = null;
    this.currentMediaType = "none";
    this.imgEl.classList.add("hidden");
    this.imgEl.removeAttribute("src");
    this.videoEl.pause();
    this.videoEl.classList.add("hidden");
    this.videoEl.removeAttribute("src");
  }
}
