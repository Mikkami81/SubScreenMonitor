# SubScreenMonitor

> Ultra-lightweight WebView2 secondary screen hardware performance monitor for Windows 11.

**[简体中文](#zh) · [English](#en) · [日本語](#ja) · [한국어](#ko) · [Français](#fr) · [Deutsch](#de)**

---

<a id="zh"></a>
## 简体中文

专为 Windows 11 双屏/多屏玩家设计的极简、超轻量副屏硬件性能监视器。基于系统自带 **WebView2** 与原生 **.NET 8** 宿主打造，零 Electron 臃肿内核、零注入，开箱即用。

### 核心特性
- **极简轻量**：C# (.NET 8) + WinForms/Win32 宿主 + 系统 WebView2 + 原生 ES Modules + `<canvas>` 2D，无需 Node.js / Vite，单文件独立运行。
- **准确且反作弊友好**：
  - **CPU**：Win32 `GetSystemTimes` 统计全核真实占用率；温度、功耗与真实核心时钟支持三模式热切换：**纯净电竞模式（零驱动，默认）**、**内置安全驱动（LibreHardwareMonitorLib 0.9.6 · PawnIO）**、**HWiNFO64 共享内存桥接**。
  - **GPU**：直连 `nvml.dll`（NVIDIA 占用、频率、最高 Boost、温度、显存、功耗、风扇），支持多卡选择，非 N 卡自动降级 PDH。
  - **主屏游戏帧率**：基于 **Windows ETW**（`DXGI` Event 42 / `D3D9` Event 1）无注入监听，实时计算 FPS、`1% Low` 与帧时间波动，零 DLL 注入、零 Hook。
  - **抗桌宠/挂机窗多信号判定**：仅针对主屏前台焦点窗口，排除透明抠图窗（`WS_EX_LAYERED`）、浮窗挂件（`WS_EX_TOOLWINDOW`）与小窗（面积 < 60%），叠加黑名单与 3D 渲染铁证（独占全屏 / ETW FPS ≥ 15 / PDH `engtype_3D`）。
- **丝滑低开销可视化**：60 秒滚动双线折线图（`Float32Array` 环形缓冲区 + 事件驱动单帧重绘），频率 4 档动态变色，禁用高开销毛玻璃滤镜。
- **6 语言界面**：内置 **简体中文 / English / 日本語 / 한국어 / Français / Deutsch** 实时切换（仪表盘、设置页、托盘菜单同步更新）。
- **主题与多介质壁纸**：5 套预设配色 + 14 项自定义取色 + **JSON 配色导入/导出**；支持 PNG/JPG/WebP 图片、MP4/WebM 循环视频与 SVG 动画，未添加壁纸时融合选项自动隐藏，支持主屏游戏时暂停动态壁纸。
- **副屏友好体验**：PerMonitorV2 跨 DPI 贴合，默认**无边框最大化（保留副屏任务栏）**并可切换**全屏覆盖**；支持**常驻副屏底层（贴底显示）**、默认隐藏任务栏/`Alt+Tab` 条目（可按需开启）、防误触锁定、右上角低侵入**设置/隐藏/关闭**按钮、启动自动请求管理员权限（拒绝则自动停用 ETW 继续运行），以及任务计划程序开机免 UAC 静默自启。

### 下载与运行
前往 [Releases](https://github.com/Mikkami81/SubScreenMonitor/releases) 下载：
- **轻量推荐版（优先推荐：`.exe` 约 14.6 MB / `.zip` 约 5.65 MB）**：`SubScreenMonitor-v1.0.3-win-x64-lite.exe` / `-lite.zip`
  - 需要系统已安装微软官方 **[.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)**（若尚未安装，建议前往微软官网安装一次，之后体积最轻、更新最快）。
- **独立免环境版（`.exe` 约 72 MB / `.zip` 约 66.5 MB）**：`SubScreenMonitor-v1.0.3-win-x64-standalone.exe` / `-standalone.zip`
  - 已内置完整 .NET 8 运行时，无需安装任何额外环境，下载即用。

启动时默认自动请求管理员权限以启用 **ETW 游戏帧率** 与 **PawnIO CPU 传感器**；若拒绝提权，软件将以普通权限正常启动并自动关闭 ETW。

---

<a id="en"></a>
## English

An ultra-lightweight, minimalist secondary-screen hardware performance monitor for Windows 11 gamers and creators. Built on **.NET 8** and the built-in **WebView2** runtime—no bloated Electron bundle, zero game injection.

### Key Features
- **Ultra-Lightweight**: C# (.NET 8) + thin WinForms/Win32 host + WebView2 + vanilla ES Modules + `<canvas>` 2D. Ships as a true standalone single-file `.exe` with embedded frontend assets.
- **Accurate & Anti-Cheat Friendly**:
  - **CPU**: True multi-core load via Win32 `GetSystemTimes`; hot-switchable temperature, power, and hardware clock providers: **Clean Esports Mode (zero driver, default)**, **LibreHardwareMonitorLib 0.9.6 (PawnIO)**, and **HWiNFO64 Shared Memory**.
  - **GPU**: Direct `nvml.dll` telemetry (load, clock, boost cap, temp, VRAM, power, fan) with multi-GPU selection and automatic PDH fallback.
  - **Zero-Injection Game FPS**: Windows **ETW** (`DXGI` Event 42 / `D3D9` Event 1) tracks live FPS, `1% Low`, and frametime with zero DLL injection or rendering hooks.
  - **Smart Game Detection (Anti-Pet / Mini-Window)**: Targets only the foreground window on the primary display, filtering out `WS_EX_LAYERED` desktop pets, `WS_EX_TOOLWINDOW` overlays, small idle windows (< 60% area), and non-game apps before requiring 3D rendering proof.
- **Low-Overhead Visuals**: 60s rolling dual-line charts (`Float32Array` ring buffer + event-driven single-frame redraw), 4-tier dynamic clock coloring, and zero `backdrop-filter: blur()`.
- **6 Built-in Languages**: Live switching between **简体中文 / English / 日本語 / 한국어 / Français / Deutsch** across the dashboard, settings window, and tray menu.
- **Themes & Wallpapers**: 5 preset palettes, 14 custom color pickers, **JSON theme import/export**, and PNG/JPG/WebP, looping MP4/WebM, and SVG wallpapers with conditional blending controls and pause-on-game.
- **Secondary Display Ergonomics**: PerMonitorV2 cross-DPI alignment, default **borderless maximized (keeps taskbar)** + optional **fullscreen**, **pin-to-bottom** Z-order layer, hidden from taskbar/`Alt+Tab` by default (toggleable), optional focus lock, subtle top-right **settings/hide/close** buttons, auto-elevation on launch (gracefully skips ETW if declined), and silent Task Scheduler auto-start.

### Download & Usage
Grab the latest build from [Releases](https://github.com/Mikkami81/SubScreenMonitor/releases):
- **Lite Build (Recommended: ~14.6 MB `.exe` / ~5.65 MB `.zip`)**: `SubScreenMonitor-v1.0.3-win-x64-lite.exe` / `-lite.zip`
  - Requires the official **[.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)** from Microsoft. Recommended for the smallest footprint.
- **Standalone Build (~72 MB `.exe` / ~66.5 MB `.zip`)**: `SubScreenMonitor-v1.0.3-win-x64-standalone.exe` / `-standalone.zip`
  - Self-contained with the .NET 8 runtime bundled—no extra runtime installation needed.

Auto-requests Administrator privileges on launch for ETW FPS and PawnIO CPU sensors; if declined, runs normally as a standard user with ETW disabled.

---

<a id="ja"></a>
## 日本語

Windows 11 のデュアル／マルチモニター環境向けに設計された、超軽量・ミニマルなサブモニター用ハードウェア監視ツールです。**.NET 8** とシステム標準 **WebView2** を採用し、Electron のような肥大化したランタイムやゲームへの注入は一切行いません。

### 主な機能
- **超軽量アーキテクチャ**：C# (.NET 8) + 軽量 WinForms/Win32 ホスト + WebView2 + ネイティブ ES Modules + `<canvas>` 2D。フロントエンド資産を埋め込んだ完全単一ファイル `.exe` で動作します。
- **高精度・アンチチート配慮**：
  - **CPU**：Win32 `GetSystemTimes` による全コア実使用率。温度・消費電力・実クロックは **ドライバなし（既定）** / **LibreHardwareMonitorLib 0.9.6 (PawnIO)** / **HWiNFO64 共有メモリ** の3モードを即時切替可能。
  - **GPU**：`nvml.dll` 直結で全指標（使用率・クロック・ブースト上限・温度・VRAM・電力・ファン）を取得し、マルチGPU選択とPDH自動フォールバックに対応。
  - **非注入ゲーム FPS**：Windows **ETW**（`DXGI` Event 42 / `D3D9` Event 1）で FPS・`1% Low`・フレーム時間を計測。DLL注入・Hookゼロ。
  - **デスクトップマスコット誤検知対策**：メイン画面のアクティブウィンドウのみを対象とし、`WS_EX_LAYERED`・`WS_EX_TOOLWINDOW`・面積60%未満の小窓や非ゲームアプリを除外した上で3D描画を判定します。
- **6言語対応**：**简体中文 / English / 日本語 / 한국어 / Français / Deutsch** を設定画面からリアルタイム切替可能（トレイメニュー連動）。
- **テーマ・壁紙エンジン**：5種類のプリセット、14項目のカスタム配色、**JSON 配色インポート/エクスポート**、静止画 / ループ動画 (MP4/WebM) / SVG アニメ壁紙（ゲーム中の自動一時停止対応）。
- **快適なサブモニター体験**：PerMonitorV2 高DPI対応、タスクバーを残す**ボーダーレス最大化**（全画面切替可）、**最背面固定表示**、タスクバー／`Alt+Tab` 既定非表示（設定で切替可）、フォーカスロック、右上の控えめな**設定／非表示／終了**ボタン、起動時の自動昇格要求（拒否時はETW無効で起動）、UAC確認なしの自動起動。

### ダウンロード
[Releases](https://github.com/Mikkami81/SubScreenMonitor/releases) からダウンロードできます：
- **軽量版（推奨・`.exe` 約 14.6 MB / `.zip` 約 5.6 MB）**：`-lite.exe` / `-lite.zip`（Microsoft 公式の **[.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)** が必要です。軽量なためこちらの利用をおすすめします）
- **スタンドアロン版（`.exe` 約 72 MB / `.zip` 約 66.5 MB）**：`-standalone.exe` / `-standalone.zip`（ランタイム同梱・追加インストール不要）

ETW FPS や PawnIO センサーを使う場合はトレイメニューから「管理者として再起動」を実行してください。

---

<a id="ko"></a>
## 한국어

Windows 11 듀얼/멀티 모니터 사용자를 위한 초경량·미니멀 보조 모니터 하드웨어 성능 모니터입니다. **.NET 8** 과 기본 내장 **WebView2** 기반으로 제작되어 Electron 같은 무거운 런타임이나 게임 인젝션 없이 쾌적하게 동작합니다.

### 주요 기능
- **초경량 설계**: C# (.NET 8) + 경량 WinForms/Win32 호스트 + WebView2 + 순수 ES Modules + `<canvas>` 2D. 프론트엔드 리소스를 내장한 진정한 단일 파일 `.exe` 로 실행됩니다.
- **정확성 및 안티치트 친화**:
  - **CPU**: Win32 `GetSystemTimes` 로 전체 코어 실제 사용률 측정. 온도·전력·실제 클럭은 **무드라이버(기본)** / **LibreHardwareMonitorLib 0.9.6 (PawnIO)** / **HWiNFO64 공유 메모리** 3모드 즉시 전환.
  - **GPU**: `nvml.dll` 직접 연동(사용률, 클럭, 부스트 한도, 온도, VRAM, 전력, 팬), 다중 GPU 선택 및 PDH 자동 대체.
  - **비주입 게임 FPS**: Windows **ETW** (`DXGI` Event 42 / `D3D9` Event 1) 로 FPS, `1% Low`, 프레임타임 측정(DLL 인젝션·Hook 없음).
  - **데스크톱 펫/소형 창 오탐 방지**: 주 모니터 전면 활성 창만 대상으로 하며 `WS_EX_LAYERED`, `WS_EX_TOOLWINDOW`, 화면 면적 60% 미만 소형 창 및 일반 앱을 제외한 뒤 3D 렌더링 여부를 확인합니다.
- **6개 언어 지원**: 설정에서 **简体中文 / English / 日本語 / 한국어 / Français / Deutsch** 실시간 전환(트레이 메뉴 연동).
- **테마 및 배경화면**: 5종 프리셋, 14개 세부 색상 커스터마이징, **JSON 테마 내보내기/가져오기**, 이미지/MP4·WebM 반복 영상/SVG 애니메이션 배경(게임 시 자동 일시정지 지원).
- **보조 모니터 최적화**: PerMonitorV2 고DPI 정렬, 작업 표시줄을 유지하는 **테두리 없는 최대화**(전체 화면 전환 가능), **맨 아래 고정 표시**, 작업 표시줄/`Alt+Tab` 기본 숨김(설정 가능), 포커스 잠금, 우상단 저침습 **설정/숨기기/종료** 버튼, 시작 시 자동 권한 요청(거부 시 ETW 비활성 실행), 작업 스케줄러 기반 무 UAC 자동 실행.

### 다운로드
[Releases](https://github.com/Mikkami81/SubScreenMonitor/releases) 에서 다운로드할 수 있습니다:
- **경량 버전 (권장, `.exe` 약 14.6 MB / `.zip` 약 5.6 MB)**: `-lite.exe` / `-lite.zip` (Microsoft 공식 **[.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)** 필요, 가장 가벼워 우선 권장)
- **독립 실행 버전 (`.exe` 약 72 MB / `.zip` 약 66.5 MB)**: `-standalone.exe` / `-standalone.zip` (.NET 런타임 내장, 별도 설치 불필요)

ETW FPS 및 PawnIO CPU 센서는 트레이 메뉴에서 「관리자 권한으로 재시작」으로 활성화합니다.

---

<a id="fr"></a>
## Français

Moniteur de performances matérielles minimaliste et ultra-léger conçu pour les écrans secondaires sous Windows 11. Basé sur **.NET 8** et **WebView2** intégré : aucun Electron lourd, aucune injection dans les jeux.

### Fonctionnalités clés
- **Ultra-léger** : C# (.NET 8) + hôte WinForms/Win32 + WebView2 + ES Modules natifs + `<canvas>` 2D. Distribué en exécutable autonome unique `.exe` avec ressources web intégrées.
- **Fiable et compatible anti-triche** :
  - **CPU** : Charge réelle via Win32 `GetSystemTimes` ; température, puissance et fréquence réelle configurables entre **Mode sans pilote (défaut)**, **LibreHardwareMonitorLib 0.9.6 (PawnIO)** et **mémoire partagée HWiNFO64**.
  - **GPU** : Lecture directe `nvml.dll` (charge, horloge, boost, température, VRAM, puissance, ventilateur) avec sélection multi-GPU et secours PDH.
  - **FPS sans injection** : Écoute **ETW** Windows (`DXGI` 42 / `D3D9` 1) pour FPS, `1% Low` et frametime, sans injection DLL ni hook.
  - **Détection de jeu intelligente** : Ignore les mascottes de bureau (`WS_EX_LAYERED`), widgets (`WS_EX_TOOLWINDOW`), petites fenêtres (< 60 % de l'écran) et applications bureautiques avant de vérifier le rendu 3D actif.
- **6 langues** : Bascule en temps réel entre **简体中文 / English / 日本語 / 한국어 / Français / Deutsch**.
- **Thèmes et fonds d'écran** : 5 thèmes intégrés, 14 couleurs personnalisables, **import/export JSON**, images PNG/JPG/WebP, vidéos MP4/WebM et animations SVG avec pause automatique en jeu.
- **Ergonomie multi-écrans** : PerMonitorV2 DPI, mode **sans bordure maximisé (barre des tâches visible)** ou **plein écran**, **épinglage à l'arrière-plan**, masqué de la barre des tâches/`Alt+Tab` par défaut, verrouillage du focus, boutons discrets **paramètres/masquer/fermer**, élévation auto au lancement (ETW désactivé si refus) et démarrage automatique sans UAC.

### Téléchargement
Disponible dans [Releases](https://github.com/Mikkami81/SubScreenMonitor/releases) :
- **Version légère (Recommandée, ~14,6 Mo `.exe` / ~5,6 Mo `.zip`)** : `-lite.exe` / `-lite.zip` (nécessite le **[.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)** officiel de Microsoft).
- **Version autonome (~72 Mo `.exe` / ~66,5 Mo `.zip`)** : `-standalone.exe` / `-standalone.zip` (runtime .NET inclus, aucune installation supplémentaire).

---

<a id="de"></a>
## Deutsch

Ein ultraleichter, minimalistischer Hardware-Monitor für Zweitbildschirme unter Windows 11. Entwickelt mit **.NET 8** und dem integrierten **WebView2** – kein schwerfälliges Electron, keinerlei Spiel-Injektion.

### Hauptfunktionen
- **Ultraleicht**: C# (.NET 8) + schlanker WinForms/Win32-Host + WebView2 + natives ES Modules + `<canvas>` 2D. Läuft als echte eigenständige Einzeldatei-`.exe` mit eingebetteten Web-Ressourcen.
- **Präzise & Anti-Cheat-freundlich**:
  - **CPU**: Echte Gesamtauslastung per Win32 `GetSystemTimes`; Temperatur, Leistungsaufnahme und Hardware-Takt umschaltbar zwischen **treiberlosem Modus (Standard)**, **LibreHardwareMonitorLib 0.9.6 (PawnIO)** und **HWiNFO64 Shared Memory**.
  - **GPU**: Direkte `nvml.dll`-Abfrage (Last, Takt, Boost, Temperatur, VRAM, Leistung, Lüfter) inkl. Multi-GPU-Auswahl und PDH-Fallback.
  - **Spiel-FPS ohne Injektion**: Windows **ETW** (`DXGI` Event 42 / `D3D9` Event 1) für Live-FPS, `1% Low` und Frametimes – komplett ohne DLL-Injektion oder Hooks.
  - **Intelligente Spielerkennung**: Filtert Desktop-Pets (`WS_EX_LAYERED`), Overlays (`WS_EX_TOOLWINDOW`), kleine Fenster (< 60 % Fläche) sowie Nicht-Spiele heraus und prüft anschließend aktive 3D-Auslastung.
- **6 Sprachen**: Sofortiger Wechsel zwischen **简体中文 / English / 日本語 / 한국어 / Français / Deutsch** in Dashboard, Einstellungen und Tray-Menü.
- **Designs & Hintergrundbilder**: 5 Vorlagen, 14 anpassbare Farben, **JSON-Import/-Export**, Bilder (PNG/JPG/WebP), Schleifenvideos (MP4/WebM) und SVG-Animationen mit automatischer Pause beim Spielen.
- **Zweitbildschirm-Komfort**: PerMonitorV2-DPI, standardmäßig **rahmenlos maximiert (Taskleiste sichtbar)** plus optionalem **Vollbild**, **ganz hinten anheften**, standardmäßig in Taskleiste/`Alt+Tab` ausgeblendet, Fokus-Sperre, dezente **Einstellungen-/Ausblenden-/Schließen-Schaltflächen**, automatische Rechteanfrage beim Start (ohne ETW bei Ablehnung) und Autostart ohne UAC-Dialog.

### Download
In den [Releases](https://github.com/Mikkami81/SubScreenMonitor/releases) verfügbar:
- **Lite-Version (Empfohlen, ca. 14,6 MB `.exe` / 5,6 MB `.zip`)**: `-lite.exe` / `-lite.zip` (benötigt die offizielle **[.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)** von Microsoft).
- **Standalone-Version (ca. 72 MB `.exe` / 66,5 MB `.zip`)**: `-standalone.exe` / `-standalone.zip` (inkl. .NET-Laufzeit, keine zusätzliche Installation nötig).

---

## Build from Source

```powershell
# Build Release
dotnet build SubScreenMonitor.sln -c Release

# Self-test (no GUI)
.\src\SubScreenMonitor\bin\Release\net8.0-windows\SubScreenMonitor.exe --smoke-test

# End-to-end GUI refresh test
.\src\SubScreenMonitor\bin\Release\net8.0-windows\SubScreenMonitor.exe --gui-smoke-test

# Package release artifacts (single-file .exe + .zip)
.\scripts\publish.ps1 -Mode release
```

## License

[MIT License](LICENSE)
