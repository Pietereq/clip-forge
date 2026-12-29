"use strict";
// Shared state, formatting, requests to the program and small helpers

const TRACK_COLORS = [
  { stroke: "#2dd4bf", bg: "rgba(45, 212, 191, 0.22)", label: "#2dd4bf" },  // Teal (Game / Audio 1)
  { stroke: "#38bdf8", bg: "rgba(56, 189, 248, 0.22)", label: "#38bdf8" },  // Sky Blue (Chat / Discord)
  { stroke: "#f59e0b", bg: "rgba(245, 158, 11, 0.22)", label: "#f59e0b" },  // Amber (Mic / Spotify)
  { stroke: "#a78bfa", bg: "rgba(167, 139, 250, 0.22)", label: "#a78bfa" }, // Violet
  { stroke: "#fb7185", bg: "rgba(251, 113, 133, 0.22)", label: "#fb7185" }, // Rose
];

const state = {
  status: null,
  view: "gallery", // "gallery" | "recorder" | "editor"
  themePreset: "obsidian",
  games: [],
  clips: [],
  folders: [],
  history: [],
  steamGames: [],
  navFilter: "all",
  sourceFilter: "ALL",
  searchQuery: "",
  sortBy: "newest",
  galleryViewMode: "grid", // "grid" | "sessions"
  gameProfiles: [],

  // Recorder visual picker state
  recPickerTab: "window", // "window" | "screen"
  recSources: null,
  selectedCaptureMode: "monitor", // "monitor" | "all_screens" | "window"
  selectedMonitorIdx: 0,
  selectedWindowTitle: "",
  selectedWindowHwnd: 0,
  recQuality: "very_high",
  recBufferSec: 60,
  bufferStorageMode: "auto",
  ramBufferLimitMb: 512,
  hotkey: "Alt+F10",
  secondaryHotkey: "Alt+F9",
  markerHotkey: "Alt+F8",
  activeHotkeyTarget: "primary",
  recordingHotkey: false,
  recState: { mode: "idle", elapsed_sec: 0, tracks: [] },
  voiceState: { enabled: false, listening: false, test_mode: false, language: "pl", model_installed: false, downloading: false },

  // Storage cleanup modal state
  storageStatus: null,
  cleanupSelectedIds: new Set(),

  // Gallery bulk select
  selectedClipIds: new Set(),
  lastRenderedClips: [],
  lastSelectedIdx: -1,

  // Context menu & rename state
  ctxClip: null,
  renameClipId: null,

  // Editor NLE state
  activeClip: null,
  trimStart: 0,
  trimEnd: 0,
  keepSegments: [],    // [] = single trimStart..trimEnd, or [{start, end}, ...] after Split
  selectedSegIdx: -1,
  timelineZoom: 1,
  masterVolume: 1.0,
  groupedAudioMixer: true,
  expandedAudioGroups: { game: false, chat: false, mic: false, media: false },
  trackHeightMode: "normal", // "compact" | "normal" | "tall"
  undoStack: [],
  redoStack: [],
  loopTrim: true,
  outputFormat: "mp4",
  videoCodec: "h264",
  exportSpeed: 1.0,
  targetMb: 10,
  isCustomMb: false,
  aspectRatio: "original",
  cropX: 0.5,
  trackMix: [],      // [{index, title, volume (0..2), muted, denoise, peaks: number[]}]
  muteSegments: [],  // [{id, start, end, track (null|int)}]
  blurRegions: [],   // [{id, x, y, w, h, mode}]
  textOverlay: { text: "", position: "bottom", size: "md" },
  jobs: [],
  encoders: [],
  lastResultPath: null,
};

const $ = (id) => document.getElementById(id);

/** Text from files, windows and folders must never be read as HTML. */
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

/** Lets a clickable element be used with the keyboard: Tab to reach it, Enter or Space to press it. */
function pressable(el, label) {
  el.tabIndex = 0;
  if (!el.hasAttribute("role")) el.setAttribute("role", "button");
  if (label) el.setAttribute("aria-label", label);
  el.addEventListener("keydown", (e) => {
    if (e.target !== el || (e.key !== "Enter" && e.key !== " ")) return;
    e.preventDefault();
    el.click();
  });
}

// ==================== THEME, CONTRAST & WINDHAWK SYNC ====================
function hexToRgbParts(hex) {
  const c = (hex || "").replace("#", "");
  if (c.length !== 6) return [228, 228, 231];
  const r = parseInt(c.slice(0, 2), 16);
  const g = parseInt(c.slice(2, 4), 16);
  const b = parseInt(c.slice(4, 6), 16);
  if ([r, g, b].some(Number.isNaN)) return [228, 228, 231];
  return [r, g, b];
}

function contrastOnHex(hex) {
  const [r, g, b] = hexToRgbParts(hex);
  const lum = (0.299 * r + 0.587 * g + 0.114 * b) / 255;
  return lum > 0.62 ? "#09090b" : "#ffffff";
}

function applyTheme(preset, accentHex) {
  if (preset) {
    // Map legacy theme ids gracefully
    const legacyMap = { obsidian: "resolve", steel: "resolve", carbon: "oled", midnight: "linear", graphite: "ableton" };
    const mapped = legacyMap[preset] || preset;
    state.themePreset = mapped;
    document.documentElement.setAttribute("data-theme", mapped);
    document.querySelectorAll("#themePresetGrid .theme-card").forEach((c) => {
      c.classList.toggle("active", c.dataset.themeId === mapped);
    });
  }
  if (accentHex) {
    const [r, g, b] = hexToRgbParts(accentHex);
    document.documentElement.style.setProperty("--accent", accentHex);
    document.documentElement.style.setProperty("--accent-rgb", `${r}, ${g}, ${b}`);
    document.documentElement.style.setProperty("--on-accent", contrastOnHex(accentHex));
    const sw = $("cfgAccentSwatch");
    const hx = $("cfgAccentHex");
    if (sw) sw.style.background = accentHex;
    if (hx) hx.textContent = accentHex.toUpperCase();
  }
}

function applyUiPrefs(density, corners, scale, surface, compactSidebar) {
  if (density) {
    document.documentElement.setAttribute("data-density", density);
    document.querySelectorAll("#cfgDensityBtns .seg-opt").forEach((b) => b.classList.toggle("active", b.dataset.v === density));
  }
  if (corners) {
    document.documentElement.setAttribute("data-corners", corners);
    document.querySelectorAll("#cfgCornersBtns .seg-opt").forEach((b) => b.classList.toggle("active", b.dataset.v === corners));
  }
  if (surface) {
    document.documentElement.setAttribute("data-surface", surface);
    document.querySelectorAll("#cfgSurfaceBtns .seg-opt").forEach((b) => b.classList.toggle("active", b.dataset.v === surface));
  }
  if (scale) {
    document.documentElement.style.zoom = `${scale}%`;
    document.querySelectorAll("#cfgScaleBtns .seg-opt").forEach((b) => b.classList.toggle("active", Number(b.dataset.v) === Number(scale)));
  }
  if (typeof compactSidebar === "boolean") {
    document.documentElement.setAttribute("data-sidebar", compactSidebar ? "compact" : "normal");
    if ($("cfgCompactSidebar")) $("cfgCompactSidebar").checked = compactSidebar;
  }
}

function updateAccentSwatchUI(accentMode, customHex) {
  document.querySelectorAll("#accentSwatches [data-accent]").forEach((el) => {
    const val = el.dataset.accent;
    const active = (accentMode !== "custom" && val === "theme") ||
      (accentMode === "custom" && val.toLowerCase() === (customHex || "").toLowerCase());
    el.classList.toggle("active", active);
  });
  if ($("cfgCustomAccent") && customHex && customHex.startsWith("#")) {
    $("cfgCustomAccent").value = customHex;
  }
}

function renderUpdateInfo(upd) {
  if (!upd) return;
  const banner = $("sidebarUpdateBanner");
  const statusEl = $("cfgUpdateStatus");
  const installBtn = $("btnInstallUpdate");
  if (upd.update_available) {
    banner?.classList.remove("hidden");
    if ($("sidebarUpdateTitle")) $("sidebarUpdateTitle").textContent = `Dostępna wersja v${upd.latest_version}`;
    if (statusEl) statusEl.textContent = `Dostępna aktualizacja v${upd.latest_version} (obecna: v${upd.current_version})`;
    installBtn?.classList.remove("hidden");
  } else {
    banner?.classList.add("hidden");
    installBtn?.classList.add("hidden");
    if (statusEl) {
      statusEl.textContent = upd.error
        ? `Status: ${upd.error}`
        : `Masz najnowszą wersję (v${upd.current_version})`;
    }
  }
}

// ==================== FORMATTERS ====================
function fmtTime(sec) {
  if (!Number.isFinite(sec) || sec < 0) sec = 0;
  const m = Math.floor(sec / 60);
  const s = Math.floor(sec % 60);
  const t = Math.floor((sec - Math.floor(sec)) * 10);
  return `${m}:${String(s).padStart(2, "0")}.${t}`;
}

function fmtMinSec(sec) {
  if (!Number.isFinite(sec) || sec < 0) sec = 0;
  const m = Math.floor(sec / 60);
  const s = Math.floor(sec % 60);
  return `${String(m).padStart(2, "0")}:${String(s).padStart(2, "0")}`;
}

function fmtDateShort(ts) {
  if (!ts) return "";
  const d = new Date(ts * 1000);
  return `${String(d.getDate()).padStart(2, "0")}.${String(d.getMonth() + 1).padStart(2, "0")} ${String(d.getHours()).padStart(2, "0")}:${String(d.getMinutes()).padStart(2, "0")}`;
}

function fmtDateLong(ts) {
  if (!ts) return "—";
  const d = new Date(ts * 1000);
  return d.toLocaleString(uiLocale(), { day: "2-digit", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit" });
}

function fmtBytes(b) {
  if (!b) return "0 MB";
  const mb = b / (1024 * 1024);
  return mb >= 1024 ? `${(mb / 1024).toFixed(2)} GB` : `${mb.toFixed(mb >= 100 ? 0 : 2)} MB`;
}

function fmtBuffer(sec) {
  if (sec < 60) return `${sec} s`;
  const m = sec / 60;
  return Number.isInteger(m) ? `${m} min (${sec} s)` : `${m.toFixed(1)} min`;
}

function gameColor(name) {
  let h = 0;
  for (let i = 0; i < name.length; i++) h = name.charCodeAt(i) + ((h << 5) - h);
  return `hsl(${Math.abs(h) % 360}, 36%, 24%)`;
}

function gameInitials(name) {
  const w = name.trim().split(/\s+/).filter(Boolean);
  return (w.length >= 2 ? w[0][0] + w[1][0] : name.slice(0, 2)).toUpperCase();
}

function toast(msg, type = "info") {
  const el = document.createElement("div");
  el.className = `toast ${type}`;
  el.textContent = tr(msg);
  el.setAttribute("role", type === "error" ? "alert" : "status");
  $("toastContainer").appendChild(el);
  setTimeout(() => {
    el.style.opacity = "0";
    el.style.transition = "opacity 0.2s";
    setTimeout(() => el.remove(), 220);
  }, type === "error" ? 6500 : 3200);
}

async function api(url, opts = {}) {
  const res = await fetch(url, {
    headers: { "Content-Type": "application/json", ...(opts.headers || {}) },
    ...opts,
  });
  if (!res.ok) {
    let detail = `HTTP ${res.status}`;
    try { const j = await res.json(); detail = j.detail || detail; } catch {}
    throw new Error(detail);
  }
  return res.json();
}

// ==================== VIEW SWITCHING ====================
function setView(view) {
  if (state.view === "editor" && view !== "editor") {
    teardownLiveAudio();
    video.pause();
    video.removeAttribute("src");
    video.load();
    state.activeClip = null;
  }
  state.view = view;
  $("appShell").classList.toggle("editor-fullscreen", view === "editor");
  $("galleryView").classList.toggle("hidden", view !== "gallery");
  $("recorderView").classList.toggle("hidden", view !== "recorder");
  $("editorView").classList.toggle("hidden", view !== "editor");
  $("navRecorder").classList.toggle("active", view === "recorder");
  if (view === "recorder") loadRecorderSources();
  renderSidebar();
}
