(() => {
  "use strict";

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
    compressing: false,
    lastResultPath: null,
  };

  const $ = (id) => document.getElementById(id);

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
    return d.toLocaleString("pl-PL", { day: "2-digit", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit" });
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
    el.textContent = msg;
    $("toastContainer").appendChild(el);
    setTimeout(() => {
      el.style.opacity = "0";
      el.style.transition = "opacity 0.2s";
      setTimeout(() => el.remove(), 220);
    }, 3200);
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

  // ==================== WEBSOCKET ====================
  function connectWS() {
    const proto = location.protocol === "https:" ? "wss" : "ws";
    const ws = new WebSocket(`${proto}://${location.host}/ws`);
    ws.onmessage = (ev) => {
      try {
        const msg = JSON.parse(ev.data);
        if (msg.type === "accent_updated") {
          applyTheme(msg.theme || null, msg.color || null);
        } else if (msg.type === "library_updated") {
          loadLibrary(true);
        } else if (msg.type === "new_clip") {
          loadLibrary(true);
        } else if (msg.type === "open_clip" && msg.clip_id) {
          openClipById(msg.clip_id);
        } else if (msg.type === "recorder_state" && msg.state) {
          updateRecorderUI(msg.state);
        } else if (msg.type === "voice_state" && msg.state) {
          updateVoiceUI(msg.state);
        } else if (msg.type === "voice_model_progress") {
          $("voiceDownloadProgressBox")?.classList.remove("hidden");
          if ($("voiceDownloadStage")) $("voiceDownloadStage").textContent = msg.stage || "Pobieranie modelu...";
          if ($("voiceDownloadPct")) $("voiceDownloadPct").textContent = `${Math.round(msg.percent || 0)}%`;
          if ($("voiceDownloadBar")) $("voiceDownloadBar").style.width = `${Math.min(100, Math.max(0, msg.percent || 0))}%`;
        } else if (msg.type === "voice_heard") {
          const txt = msg.text || "";
          if ($("voiceLiveHeardText")) $("voiceLiveHeardText").textContent = txt ? `Usłyszano: „${txt}”` : "Nasłuchuję mikrofonu — powiedz swoją frazę...";
          if ($("recVoiceHeardLine")) {
            $("recVoiceHeardLine").classList.remove("hidden");
            $("recVoiceHeardLine").textContent = txt ? `Usłyszano: „${txt}”` : "Nasłuchuję — powiedz swoją frazę...";
          }
        } else if (msg.type === "voice_triggered") {
          const box = $("voiceLiveHeardBox");
          if (box) {
            box.classList.add("triggered");
            setTimeout(() => box.classList.remove("triggered"), 1400);
          }
          if ($("voiceLiveHeardText")) $("voiceLiveHeardText").textContent = `WYKRYTO FRAZĘ „${msg.phrase}” (${msg.heard})!`;
          if ($("recVoiceHeardLine")) $("recVoiceHeardLine").textContent = `WYKRYTO FRAZĘ „${msg.phrase}”!`;
          if (msg.test_mode) {
            toast(`Test głosu OK! Wykryto frazę: „${msg.phrase}”`, "success");
          } else if (msg.saved) {
            toast(`Klip zapisany głosem („${msg.phrase}”): ${msg.filename || ""}`, "success");
          } else if (msg.error) {
            toast(`Głosowe klipowanie błąd: ${msg.error}`, "error");
          }
        } else if (msg.type === "storage_quota_status" && msg.status) {
          applyStorageQuotaUI(msg.status);
        } else if (msg.type === "update_available" && msg.update) {
          renderUpdateInfo(msg.update);
          toast(`Dostępna aktualizacja Clip Forge v${msg.update.latest_version}`, "success");
        } else if (msg.type === "update_progress") {
          $("updateProgressBox")?.classList.remove("hidden");
          if ($("updateProgressPct")) $("updateProgressPct").textContent = `${Math.round(msg.percent || 0)}%`;
          if ($("updateProgressBar")) $("updateProgressBar").style.width = `${Math.min(100, msg.percent || 0)}%`;
        } else if (msg.type === "compress_progress") {
          if (state.activeClip && msg.clip_id === state.activeClip.id) {
            $("progressBox").classList.remove("hidden");
            $("progressStage").textContent = msg.stage || "Kodowanie...";
            $("progressPct").textContent = `${Math.round(msg.percent || 0)}%`;
            $("progressBar").style.width = `${Math.min(100, Math.max(0, msg.percent || 0))}%`;
          }
        }
      } catch {}
    };
    ws.onclose = () => setTimeout(connectWS, 2500);
  }

  async function openClipById(clipId) {
    let clip = state.clips.find((c) => c.id === clipId);
    if (!clip) {
      await loadLibrary(true);
      clip = state.clips.find((c) => c.id === clipId);
    }
    if (clip) openEditor(clip);
  }

  // ==================== LOAD STATUS & LIBRARY ====================
  async function loadStatus() {
    try {
      const s = await api("/api/status");
      state.status = s;
      applyTheme(s.theme_preset || "resolve", s.accent_color);
      applyUiPrefs(s.ui_density || "standard", s.ui_corners || "sharp", s.ui_scale || 100, s.ui_surface || "flat", Boolean(s.sidebar_compact));
      updateAccentSwatchUI(s.accent_mode || "theme", s.accent_fallback);
      if ($("cfgAppVersion")) $("cfgAppVersion").textContent = `v${s.app_version || "2.1.0"}`;
      if ($("cfgUpdateRepo")) $("cfgUpdateRepo").textContent = `github.com/${s.github_repo || "Pietereq/clip-forge"}`;
      if (s.update_info) renderUpdateInfo(s.update_info);
      $("accentSubLabel").textContent = s.sync_windhawk_accent && s.windhawk_color ? "Dynamic Island Sync" : (s.nvenc_available ? "RTX NVENC" : "FFmpeg Studio");
      $("steamStatusPill").textContent = String(s.steam_games_indexed || 0);
      $("cfgSyncWindhawk").checked = Boolean(s.sync_windhawk_accent);
      $("cfgToastNotif").checked = Boolean(s.toast_notifications);
      $("cfgClipSound").checked = s.clip_sound_enabled !== false;
      $("cfgStartWindows").checked = Boolean(s.start_with_windows);
      $("cfgStartMinimized").checked = s.start_minimized_replay !== false;
      $("cfgPreferNvenc").checked = Boolean(s.prefer_nvenc);
      $("cfgExportDir").textContent = s.export_dir || "";

      const rc = s.recorder_config || {};
      state.bufferStorageMode = rc.buffer_storage_mode || (rc.ram_buffer === false ? "disk" : "auto");
      state.ramBufferLimitMb = rc.ram_buffer_limit_mb || 512;
      state.groupedAudioMixer = s.grouped_audio_mixer !== false;

      if ($("cfgPauseDrmPrivacy")) $("cfgPauseDrmPrivacy").checked = rc.pause_on_drm_privacy !== false;
      if ($("cfgDrmCustom")) $("cfgDrmCustom").value = rc.drm_custom_keywords || "";
      if ($("cfgDrmExcluded")) $("cfgDrmExcluded").value = rc.drm_excluded_keywords || "";
      if ($("cfgBufferStorageMode")) $("cfgBufferStorageMode").value = state.bufferStorageMode;
      if ($("recBufferStorageMode")) $("recBufferStorageMode").value = state.bufferStorageMode;
      if ($("cfgRamLimitMb")) $("cfgRamLimitMb").value = String(state.ramBufferLimitMb);
      if ($("cfgDiskBufferDir")) $("cfgDiskBufferDir").textContent = rc.disk_buffer_dir || "Domyślny";
      if ($("cfgGroupedAudioMixer")) $("cfgGroupedAudioMixer").checked = state.groupedAudioMixer;
      if ($("btnToggleGroupedMixer")) $("btnToggleGroupedMixer").classList.toggle("active", state.groupedAudioMixer);
      if ($("cfgAudioCodec")) $("cfgAudioCodec").value = rc.audio_codec || "opus";
      if ($("cfgStripSilentTracks")) $("cfgStripSilentTracks").checked = rc.strip_silent_tracks !== false;
      if ($("cfgAutoDetectGame")) $("cfgAutoDetectGame").checked = rc.auto_detect_game_name !== false;
      if ($("cfgAutoRecordGames")) $("cfgAutoRecordGames").checked = Boolean(rc.auto_record_games_only);
      if ($("cfgDynamicAudio")) $("cfgDynamicAudio").checked = rc.dynamic_audio_refresh !== false;
      if ($("cfgMicLiveDenoise")) $("cfgMicLiveDenoise").checked = Boolean(rc.mic_live_denoise);
      if ($("recMicLiveDenoise")) $("recMicLiveDenoise").checked = Boolean(rc.mic_live_denoise);
      if ($("cfgHdrTonemap")) $("cfgHdrTonemap").checked = Boolean(rc.hdr_tonemap);
      if ($("cfgInGameIndicator")) $("cfgInGameIndicator").checked = Boolean(rc.in_game_indicator);
      if ($("cfgVoiceClipEnabled")) $("cfgVoiceClipEnabled").checked = Boolean(rc.voice_clip_enabled);
      if ($("recVoiceClipEnabled")) $("recVoiceClipEnabled").checked = Boolean(rc.voice_clip_enabled);
      if ($("cfgVoiceLang")) $("cfgVoiceLang").value = rc.voice_language || "pl";
      if ($("cfgVoicePhrases")) $("cfgVoicePhrases").value = rc.voice_phrases || "klipuj, zapisz klip, zapisz to, nagraj to, clip that";
      if ($("recVoicePhrases")) $("recVoicePhrases").value = rc.voice_phrases || "klipuj, zapisz klip, zapisz to, nagraj to, clip that";
      if ($("cfgVoiceSensitivity")) $("cfgVoiceSensitivity").value = rc.voice_sensitivity || "normal";
      if ($("cfgVoiceCooldown")) $("cfgVoiceCooldown").value = String(rc.voice_cooldown_seconds || 8);
      if (s.voice_state) updateVoiceUI(s.voice_state);
      if ($("cfgStorageQuota")) $("cfgStorageQuota").value = String(s.storage_quota_gb || 0);
      if ($("cfgStorageQuotaMode")) $("cfgStorageQuotaMode").value = s.storage_quota_mode || "ask";
      if ($("cfgSecondarySec")) $("cfgSecondarySec").value = String(rc.secondary_buffer_seconds || 30);
      if ($("cfgDiscordWebhook")) $("cfgDiscordWebhook").value = s.discord_webhook_url || "";
      if ($("cfgCatboxHash")) $("cfgCatboxHash").value = s.catbox_userhash || "";
      state.gameProfiles = Array.isArray(s.game_profiles) ? s.game_profiles : [];
      renderGameProfiles();

      setHotkeyUI(rc.hotkey || "Alt+F10", "primary");
      setHotkeyUI(rc.secondary_hotkey || "Alt+F9", "secondary");
      setHotkeyUI(rc.marker_hotkey || "Alt+F8", "marker");
      updateBufferEstimateUI();
      renderWatchedFolders();
      if (s.recorder_state) updateRecorderUI(s.recorder_state);
      checkStorageQuota();
      loadCacheStats();
    } catch (e) { console.error(e); }
  }

  async function loadLibrary(silent = false) {
    try {
      const data = await api("/api/library");
      state.games = data.games || [];
      state.clips = data.clips || [];
      state.folders = data.folders || [];
      state.history = data.history || [];
      state.steamGames = data.steam_games || [];

      if (state.activeClip) {
        const u = state.clips.find((c) => c.id === state.activeClip.id);
        if (u) {
          state.activeClip = u;
          updateEditorFolderDropdown();
        }
      }
      renderSidebar();
      renderGallery();
      renderHistory();
      populateSteamDatalist();
    } catch (e) {
      if (!silent) toast(`Błąd ładowania: ${e.message}`, "error");
    }
  }

  function populateSteamDatalist() {
    const dl = $("steamGamesDatalist");
    dl.innerHTML = "";
    const seen = new Set();
    for (const g of [...state.games, ...state.steamGames]) {
      if (!seen.has(g.name)) {
        seen.add(g.name);
        const opt = document.createElement("option");
        opt.value = g.name;
        dl.appendChild(opt);
      }
    }
  }

  // ==================== SIDEBAR ====================
  function renderSidebar() {
    $("allClipsCount").textContent = String(state.clips.length);
    $("favClipsCount").textContent = String(state.clips.filter((c) => c.favorite).length);
    $("historyCount").textContent = String(state.history.length);

    $("navAllClips").classList.toggle("active", state.view === "gallery" && state.navFilter === "all");
    $("navFavorites").classList.toggle("active", state.view === "gallery" && state.navFilter === "favorites");

    const uf = $("userFoldersList");
    uf.innerHTML = "";
    for (const f of state.folders) {
      const row = document.createElement("div");
      row.className = `ufolder-row ${state.view === "gallery" && state.navFilter === `folder:${f.id}` ? "active" : ""}`;
      row.innerHTML = `
        <svg class="ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8"><path d="M22 19a2 2 0 01-2 2H4a2 2 0 01-2-2V5a2 2 0 012-2h5l2 3h9a2 2 0 012 2z"/></svg>
        <span class="ufolder-name"></span>
        <span class="count-tag">${f.clip_count || 0}</span>
        <button class="ufolder-del" type="button" title="Usuń folder">✕</button>
      `;
      row.querySelector(".ufolder-name").textContent = f.name;
      row.addEventListener("click", (e) => {
        if (e.target.closest(".ufolder-del")) return;
        state.navFilter = `folder:${f.id}`;
        setView("gallery");
        renderGallery();
      });
      row.querySelector(".ufolder-del").addEventListener("click", async (e) => {
        e.stopPropagation();
        await api(`/api/user-folders/${f.id}`, { method: "DELETE" });
        if (state.navFilter === `folder:${f.id}`) state.navFilter = "all";
        await loadLibrary(true);
      });
      uf.appendChild(row);
    }

    const gl = $("gamesList");
    gl.innerHTML = "";
    for (const g of state.games) {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = `game-row ${state.view === "gallery" && state.navFilter === `game:${g.id}` ? "active" : ""}`;
      const hasCover = g.has_portrait || g.has_header;
      btn.innerHTML = `
        <div class="game-thumb" style="${hasCover ? "" : `background:${gameColor(g.name)}`}">
          ${hasCover ? `<img src="/api/covers/${g.id}/portrait" alt="" loading="lazy" />` : gameInitials(g.name)}
        </div>
        <div class="game-row-info">
          <div class="game-row-name"></div>
          <div class="game-row-sub">${g.clip_count} • ${fmtBytes(g.total_size)}</div>
        </div>
      `;
      btn.querySelector(".game-row-name").textContent = g.name;
      btn.addEventListener("click", () => {
        state.navFilter = `game:${g.id}`;
        setView("gallery");
        renderGallery();
      });
      gl.appendChild(btn);
    }
  }

  // ==================== GALLERY ====================
  function renderGallery() {
    const hero = $("gameHero");
    let selGame = state.navFilter.startsWith("game:")
      ? state.games.find((g) => g.id === state.navFilter.slice(5))
      : null;

    if (selGame) {
      hero.classList.remove("hidden");
      $("gameHeroTitle").textContent = selGame.name;
      $("gameHeroStats").textContent = `${selGame.clip_count} klipów • ${fmtBytes(selGame.total_size)}`;
      $("gameHeroEyebrow").textContent = selGame.steam_appid ? "BIBLIOTEKA STEAM" : "GRUPA KLIPÓW";
      const bg = $("gameHeroBg");
      if (selGame.has_hero) bg.style.backgroundImage = `url('/api/covers/${selGame.id}/hero')`;
      else if (selGame.has_header) bg.style.backgroundImage = `url('/api/covers/${selGame.id}/header')`;
      else bg.style.backgroundImage = "none";

      const cov = $("gameHeroCover");
      if (selGame.has_portrait || selGame.has_header) {
        cov.innerHTML = `<img src="/api/covers/${selGame.id}/portrait" alt="" />`;
      } else {
        cov.style.background = gameColor(selGame.name);
        cov.textContent = gameInitials(selGame.name);
      }
    } else {
      hero.classList.add("hidden");
    }

    let list = state.clips.slice();
    if (state.navFilter === "favorites") list = list.filter((c) => c.favorite);
    else if (state.navFilter.startsWith("folder:")) list = list.filter((c) => c.folder_id === state.navFilter.slice(7));
    else if (state.navFilter.startsWith("game:")) list = list.filter((c) => c.game_id === state.navFilter.slice(5));

    if (state.sourceFilter !== "ALL") list = list.filter((c) => c.source === state.sourceFilter);
    if (state.searchQuery.trim()) {
      const q = state.searchQuery.trim().toLowerCase();
      list = list.filter((c) =>
        c.title.toLowerCase().includes(q) ||
        (c.description || "").toLowerCase().includes(q) ||
        c.game_name.toLowerCase().includes(q)
      );
    }

    if (state.sortBy === "oldest") list.sort((a, b) => a.mtime - b.mtime);
    else if (state.sortBy === "largest") list.sort((a, b) => b.size - a.size);
    else if (state.sortBy === "longest") list.sort((a, b) => b.duration - a.duration);
    else list.sort((a, b) => b.mtime - a.mtime);

    // Update clean Pro Gallery Header
    const gHead = $("galleryHead");
    if (gHead) {
      gHead.classList.toggle("hidden", Boolean(selGame));
      let heading = "Wszystkie klipy";
      if (state.navFilter === "favorites") heading = "Ulubione";
      else if (state.navFilter.startsWith("folder:")) {
        const f = state.folders.find((x) => x.id === state.navFilter.slice(7));
        if (f) heading = f.name;
      }
      $("galleryTitle").textContent = heading;
      const totalSz = list.reduce((acc, x) => acc + (x.size || 0), 0);
      $("gallerySub").textContent = `${list.length} klipów • ${fmtBytes(totalSz)}`;
    }

    const grid = $("clipsGrid");
    const sessEl = $("sessionsList");
    grid.innerHTML = "";
    if (sessEl) sessEl.innerHTML = "";
    state.lastRenderedClips = list;
    updateBulkBar();
    if (!list.length) {
      grid.classList.add("hidden");
      sessEl?.classList.add("hidden");
      $("emptyState").classList.remove("hidden");
      return;
    }
    $("emptyState").classList.add("hidden");

    if (state.galleryViewMode === "sessions" && sessEl) {
      grid.classList.add("hidden");
      sessEl.classList.remove("hidden");
      renderGallerySessions(list, sessEl);
      return;
    }

    grid.classList.remove("hidden");
    sessEl?.classList.add("hidden");
    for (let idx = 0; idx < list.length; idx++) {
      grid.appendChild(createClipCard(list[idx], idx, list));
    }
  }

  function createClipCard(clip, idx, list) {
    const isSel = state.selectedClipIds.has(clip.id);
    const card = document.createElement("article");
    card.className = `clip-card ${isSel ? "bulk-selected" : ""}`;
    const tc = (clip.audio_tracks || []).length;
    const spec = `${clip.height}p${Math.round(clip.fps || 60)}${tc > 1 ? ` • ${tc} ś.` : ""}`;

    card.innerHTML = `
      <div class="clip-thumb-wrap">
        <img src="/api/clips/${clip.id}/thumb" alt="" loading="lazy" />
        <button class="clip-select-chk" type="button" title="Zaznacz (Ctrl/Shift+Click)">${isSel ? "✓" : ""}</button>
        <span class="clip-badge-src">${clip.source}</span>
        <button class="clip-star-btn ${clip.favorite ? "active" : ""}" type="button" title="Ulubione">
          <svg class="ic" viewBox="0 0 24 24" fill="${clip.favorite ? "currentColor" : "none"}" stroke="currentColor" stroke-width="1.8"><path d="M12 2.5l2.9 6 6.6.9-4.8 4.6 1.2 6.5L12 17.4 6.1 20.5l1.2-6.5L2.5 9.4l6.6-.9L12 2.5z"/></svg>
        </button>
        <span class="clip-badge-meta">${spec}</span>
        <span class="clip-badge-dur">${fmtMinSec(clip.duration)}</span>
      </div>
      <div class="clip-body">
        <div class="clip-title"></div>
        ${clip.description ? `<div class="clip-desc"></div>` : ""}
        <div class="clip-foot">
          <span class="clip-game"></span>
          <span class="clip-date">${fmtDateShort(clip.mtime)} • ${fmtBytes(clip.size)}</span>
        </div>
      </div>
    `;
    card.querySelector(".clip-title").textContent = clip.title;
    if (clip.description) card.querySelector(".clip-desc").textContent = clip.description;
    card.querySelector(".clip-game").textContent = clip.game_name;

    // Hover Video Scrubbing (YouTube / Steam style silent preview)
    const thumbWrap = card.querySelector(".clip-thumb-wrap");
    let hoverTimer = null;
    let scrubVid = null;
    let scrubBar = null;
    let scrubFill = null;

    thumbWrap.addEventListener("mouseenter", () => {
      hoverTimer = setTimeout(() => {
        if (scrubVid) return;
        scrubVid = document.createElement("video");
        scrubVid.className = "hover-scrub-video";
        scrubVid.muted = true;
        scrubVid.playsInline = true;
        scrubVid.preload = "metadata";
        scrubVid.src = `/api/clips/${clip.id}/stream`;
        scrubBar = document.createElement("div");
        scrubBar.className = "hover-scrub-bar";
        scrubFill = document.createElement("div");
        scrubFill.className = "hover-scrub-fill";
        scrubBar.appendChild(scrubFill);
        thumbWrap.appendChild(scrubVid);
        thumbWrap.appendChild(scrubBar);
        scrubVid.play().catch(() => {});
      }, 220);
    });

    thumbWrap.addEventListener("mousemove", (e) => {
      if (!scrubVid || !Number.isFinite(scrubVid.duration) || scrubVid.duration <= 0) return;
      const r = thumbWrap.getBoundingClientRect();
      const pct = Math.min(1, Math.max(0, (e.clientX - r.left) / r.width));
      scrubVid.pause();
      scrubVid.currentTime = pct * scrubVid.duration;
      if (scrubFill) scrubFill.style.width = `${(pct * 100).toFixed(1)}%`;
    });

    thumbWrap.addEventListener("mouseleave", () => {
      clearTimeout(hoverTimer);
      if (scrubVid) {
        try { scrubVid.pause(); scrubVid.removeAttribute("src"); scrubVid.load(); scrubVid.remove(); } catch {}
        scrubVid = null;
      }
      if (scrubBar) { scrubBar.remove(); scrubBar = null; scrubFill = null; }
    });

    const toggleSelect = (shiftKey) => {
      if (shiftKey && state.lastSelectedIdx >= 0) {
        const lo = Math.min(state.lastSelectedIdx, idx);
        const hi = Math.max(state.lastSelectedIdx, idx);
        for (let k = lo; k <= hi; k++) state.selectedClipIds.add(list[k].id);
      } else {
        if (state.selectedClipIds.has(clip.id)) state.selectedClipIds.delete(clip.id);
        else state.selectedClipIds.add(clip.id);
      }
      state.lastSelectedIdx = idx;
      renderGallery();
    };

    card.querySelector(".clip-select-chk").addEventListener("click", (e) => {
      e.stopPropagation();
      toggleSelect(e.shiftKey);
    });
    card.querySelector(".clip-star-btn").addEventListener("click", async (e) => {
      e.stopPropagation();
      await api(`/api/clips/${clip.id}/meta`, { method: "PATCH", body: JSON.stringify({ favorite: !clip.favorite }) });
      await loadLibrary(true);
    });
    card.addEventListener("click", (e) => {
      if (e.ctrlKey || e.metaKey || e.shiftKey || state.selectedClipIds.size > 0) {
        toggleSelect(e.shiftKey);
        return;
      }
      openEditor(clip);
    });
    card.addEventListener("contextmenu", (e) => {
      e.preventDefault();
      e.stopPropagation();
      openClipContextMenu(clip, e.clientX, e.clientY);
    });
    return card;
  }

  function renderGallerySessions(list, container) {
    // Cluster clips recorded within 90 minutes of each other into chronological gaming sessions
    const sorted = list.slice().sort((a, b) => (b.mtime || 0) - (a.mtime || 0));
    const sessions = [];
    for (const c of sorted) {
      const last = sessions[sessions.length - 1];
      if (last && Math.abs((last.minTs || 0) - (c.mtime || 0)) <= 5400) {
        last.clips.push(c);
        last.minTs = Math.min(last.minTs, c.mtime || 0);
        last.maxTs = Math.max(last.maxTs, c.mtime || 0);
        last.totalBytes += c.size || 0;
        last.games.add(c.game_name);
      } else {
        sessions.push({
          clips: [c],
          minTs: c.mtime || 0,
          maxTs: c.mtime || 0,
          totalBytes: c.size || 0,
          games: new Set([c.game_name]),
        });
      }
    }

    for (const sess of sessions) {
      const wrap = document.createElement("div");
      wrap.className = "session-group";
      const dStart = new Date((sess.minTs || 0) * 1000);
      const dEnd = new Date((sess.maxTs || 0) * 1000);
      const dateStr = dEnd.toLocaleDateString("pl-PL", { weekday: "short", day: "2-digit", month: "short", year: "numeric" });
      const timeRange = sess.clips.length > 1
        ? `${String(dStart.getHours()).padStart(2, "0")}:${String(dStart.getMinutes()).padStart(2, "0")} – ${String(dEnd.getHours()).padStart(2, "0")}:${String(dEnd.getMinutes()).padStart(2, "0")}`
        : `${String(dEnd.getHours()).padStart(2, "0")}:${String(dEnd.getMinutes()).padStart(2, "0")}`;
      const gamesTxt = Array.from(sess.games).slice(0, 3).join(", ");

      wrap.innerHTML = `
        <div class="session-header">
          <div class="session-title-wrap">
            <strong></strong>
            <span>${dateStr} • ${timeRange} • ${sess.clips.length} ${sess.clips.length === 1 ? "klip" : "klipów"} • ${fmtBytes(sess.totalBytes)}</span>
          </div>
          <div class="session-header-actions">
            ${sess.clips.length >= 2 ? `<button class="btn-secondary btn-xs btn-merge-session" type="button">Sklej sesję w kompilację (${sess.clips.length})</button>` : ""}
          </div>
        </div>
        <div class="session-clips-grid"></div>
      `;
      wrap.querySelector(".session-title-wrap strong").textContent = `Sesja: ${gamesTxt}`;

      const mergeBtn = wrap.querySelector(".btn-merge-session");
      if (mergeBtn) {
        mergeBtn.addEventListener("click", async () => {
          // Chronological order (oldest -> newest) for compilation!
          const chronoIds = sess.clips.slice().sort((a, b) => (a.mtime || 0) - (b.mtime || 0)).map((x) => x.id);
          mergeBtn.disabled = true;
          toast(`Sklejanie sesji (${chronoIds.length} klipów) w jedną kompilację MP4...`);
          try {
            const r = await api("/api/clips/merge", { method: "POST", body: JSON.stringify({ clip_ids: chronoIds }) });
            await loadLibrary(true);
            toast(`Gotowa kompilacja sesji: ${r.filename} (${r.size_mb} MB w ${r.elapsed_sec}s)`, "success");
          } catch (e) {
            toast(`Błąd sklejania sesji: ${e.message}`, "error");
          } finally {
            mergeBtn.disabled = false;
          }
        });
      }

      const cGrid = wrap.querySelector(".session-clips-grid");
      sess.clips.forEach((clip) => {
        const idx = list.indexOf(clip);
        cGrid.appendChild(createClipCard(clip, idx >= 0 ? idx : 0, list));
      });
      container.appendChild(wrap);
    }
  }

  function updateBulkBar() {
    const bar = $("bulkActionBar");
    if (!bar) return;
    const count = state.selectedClipIds.size;
    bar.classList.toggle("hidden", count === 0);
    if ($("bulkCountLabel")) $("bulkCountLabel").textContent = `Zaznaczono: ${count}`;
    if ($("btnBulkMerge")) $("btnBulkMerge").disabled = count < 2;
    const sel = $("bulkFolderSelect");
    if (sel) {
      sel.innerHTML = `<option value="">Przenieś do folderu...</option><option value="__none__">Bez folderu</option>`;
      for (const f of state.folders) {
        const opt = document.createElement("option");
        opt.value = f.id;
        opt.textContent = f.name;
        sel.appendChild(opt);
      }
    }
  }

  // ==================== 2. RECORDER (DISCORD VISUAL SOURCE PICKER) ====================
  let recTimerHandle = null;

  async function loadRecorderSources() {
    $("sourcePreviewGrid").innerHTML = `<div class="tiny-label" style="padding:18px;">Przechwytywanie podglądów okien i ekranów...</div>`;
    try {
      const data = await api("/api/recorder/sources?previews=1");
      state.recSources = data;
      const cfg = data.config || {};

      state.selectedCaptureMode = cfg.capture_mode || "monitor";
      state.selectedMonitorIdx = cfg.monitor_index || 0;
      state.selectedWindowTitle = cfg.window_title || "";
      state.recPickerTab = state.selectedCaptureMode === "window" ? "window" : "screen";
      updatePickerTabsUI();
      renderSourcePreviews();

      // Settings
      if (cfg.resolution) $("recResolution").value = cfg.resolution;
      if (cfg.fps) $("recFps").value = String(cfg.fps);
      if ($("recVideoCodec")) $("recVideoCodec").value = cfg.video_codec || "auto";
      state.bufferStorageMode = cfg.buffer_storage_mode || (cfg.ram_buffer === false ? "disk" : "auto");
      state.ramBufferLimitMb = cfg.ram_buffer_limit_mb || 512;
      if ($("recBufferStorageMode")) $("recBufferStorageMode").value = state.bufferStorageMode;
      setHotkeyUI(cfg.hotkey || state.hotkey || "Alt+F10", "primary");
      setRecQuality(cfg.quality || "high");
      setRecBufferSec(cfg.buffer_seconds || 60);
      updateBufferEstimateUI();

      $("recAutoApps").checked = cfg.auto_capture_all_apps !== false;
      $("recCaptureMic").checked = cfg.capture_mic !== false;
      if ($("recMicLiveDenoise")) $("recMicLiveDenoise").checked = Boolean(cfg.mic_live_denoise);
      if ($("recVoiceClipEnabled")) $("recVoiceClipEnabled").checked = Boolean(cfg.voice_clip_enabled);
      if ($("recVoicePhrases")) $("recVoicePhrases").value = cfg.voice_phrases || "klipuj, zapisz klip, zapisz to, nagraj to, clip that";

      // Mics
      const micSel = $("recMicSelect");
      micSel.innerHTML = `<option value="default">Domyślny mikrofon</option>`;
      for (const m of data.microphones || []) {
        const opt = document.createElement("option");
        opt.value = m.id;
        opt.textContent = m.name + (m.is_default ? " (Domyślny)" : "");
        micSel.appendChild(opt);
      }
      if (cfg.mic_device_id) micSel.value = cfg.mic_device_id;

      renderAudioAppsList();
      if (data.state) updateRecorderUI(data.state);
    } catch (e) {
      toast(`Błąd źródeł nagrywania: ${e.message}`, "error");
    }
  }

  function updatePickerTabsUI() {
    document.querySelectorAll("#recPickerTabs .picker-tab").forEach((b) => {
      b.classList.toggle("active", b.dataset.tab === state.recPickerTab);
    });
  }

  function renderSourcePreviews() {
    const grid = $("sourcePreviewGrid");
    grid.innerHTML = "";
    if (!state.recSources) return;

    if (state.recPickerTab === "window") {
      const wins = state.recSources.windows || [];
      if (!wins.length) {
        grid.innerHTML = `<div class="tiny-label" style="padding:18px;">Nie wykryto otwartych okien aplikacji. Kliknij „Odśwież podglądy” lub wybierz zakładkę „Cały ekran”.</div>`;
        return;
      }
      for (const w of wins) {
        const sel = state.selectedCaptureMode === "window" && state.selectedWindowTitle === w.title;
        const card = document.createElement("div");
        card.className = `source-card ${sel ? "selected" : ""}`;
        card.innerHTML = `
          <div class="source-thumb">
            ${w.preview ? `<img src="${w.preview}" alt="" />` : `<span class="tiny-label">Brak podglądu</span>`}
            <span class="source-res-tag">${w.width}×${w.height}</span>
          </div>
          <div class="source-label">
            ${w.icon ? `<img class="source-app-icon" src="${w.icon}" alt="" />` : ""}
            <span class="source-title"></span>
          </div>
        `;
        card.querySelector(".source-title").textContent = w.title;
        card.addEventListener("click", () => {
          state.selectedCaptureMode = "window";
          state.selectedWindowTitle = w.title;
          state.selectedWindowHwnd = w.hwnd;
          renderSourcePreviews();
        });
        grid.appendChild(card);
      }
    } else {
      const mons = state.recSources.monitors || [];
      for (const m of mons) {
        const sel = state.selectedCaptureMode === "monitor" && state.selectedMonitorIdx === m.index;
        const card = document.createElement("div");
        card.className = `source-card ${sel ? "selected" : ""}`;
        card.innerHTML = `
          <div class="source-thumb">
            ${m.preview ? `<img src="${m.preview}" alt="" />` : `<span class="tiny-label">Ekran</span>`}
            <span class="source-res-tag">${m.width}×${m.height}</span>
          </div>
          <div class="source-label">
            <svg class="ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8"><rect x="2" y="3" width="20" height="14" rx="2"/><line x1="8" y1="21" x2="16" y2="21"/><line x1="12" y1="17" x2="12" y2="21"/></svg>
            <span class="source-title"></span>
          </div>
        `;
        card.querySelector(".source-title").textContent = m.name;
        card.addEventListener("click", () => {
          state.selectedCaptureMode = "monitor";
          state.selectedMonitorIdx = m.index;
          renderSourcePreviews();
        });
        grid.appendChild(card);
      }

      if (mons.length > 1) {
        const selAll = state.selectedCaptureMode === "all_screens";
        const allCard = document.createElement("div");
        allCard.className = `source-card ${selAll ? "selected" : ""}`;
        allCard.innerHTML = `
          <div class="source-thumb">
            <span class="tiny-label">Wszystkie podłączone ekrany (${mons.length})</span>
          </div>
          <div class="source-label">
            <svg class="ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8"><rect x="2" y="4" width="9" height="12" rx="1.5"/><rect x="13" y="4" width="9" height="12" rx="1.5"/></svg>
            <span class="source-title">Wszystkie ekrany jednocześnie</span>
          </div>
        `;
        allCard.addEventListener("click", () => {
          state.selectedCaptureMode = "all_screens";
          renderSourcePreviews();
        });
        grid.appendChild(allCard);
      }
    }
  }

  function renderAudioAppsList() {
    const auto = $("recAutoApps").checked;
    const apps = state.recSources?.audio_apps || [];
    const list = $("recAudioAppsList");
    list.innerHTML = "";
    $("recAppsModeLabel").textContent = auto
      ? "Aplikacje przechwytywane automatycznie jako osobne ścieżki"
      : "Wybierz aplikacje ręcznie";
    $("recAppsCount").textContent = `${apps.length}`;

    const saved = new Set((state.recSources?.config?.audio_apps || []).map((x) => x.toLowerCase()));
    if (!apps.length) {
      list.innerHTML = `<span class="tiny-label">Brak aktywnych aplikacji audio (zostanie użyty dźwięk systemu).</span>`;
      return;
    }

    for (const a of apps) {
      if (auto) {
        const pill = document.createElement("span");
        pill.className = "app-audio-pill auto-on";
        pill.textContent = a.name;
        list.appendChild(pill);
      } else {
        const lbl = document.createElement("label");
        lbl.className = "app-audio-pill";
        const checked = saved.has(a.process.toLowerCase()) ? "checked" : "";
        lbl.innerHTML = `<input type="checkbox" data-pid="${a.pid}" data-proc="${a.process}" data-name="${a.name}" ${checked} /><span></span>`;
        lbl.querySelector("span").textContent = a.name;
        list.appendChild(lbl);
      }
    }
  }

  const QUALITY_KBPS_H264 = { low: 4000, medium: 7000, high: 10000, very_high: 16000, ultra: 28000 };
  const QUALITY_KBPS_MODERN = { low: 2800, medium: 4500, high: 6500, very_high: 10000, ultra: 18000 };

  function updateBufferEstimateUI() {
    const badge = $("recBufferEstBadge");
    if (!badge) return;
    const vc = $("recVideoCodec")?.value || "auto";
    const isModern = vc === "av1" || vc === "hevc" || (vc === "auto" && (state.status?.av1_nvenc_available || state.status?.hevc_nvenc_available));
    const tbl = isModern ? QUALITY_KBPS_MODERN : QUALITY_KBPS_H264;
    const kbps = (tbl[state.recQuality] || tbl.high) + 160;
    const mb = Math.round((kbps * (state.recBufferSec || 60)) / 8192);
    const mode = $("recBufferStorageMode")?.value || state.bufferStorageMode || "auto";
    const lim = state.ramBufferLimitMb || 512;
    const useRam = mode === "ram" || (mode === "auto" && mb <= lim);
    const szTxt = mb >= 1024 ? `~${(mb / 1024).toFixed(1)} GB` : `~${mb} MB`;
    const whereTxt = useRam ? "RAM" : (mode === "auto" ? "Dysk (Auto)" : "Dysk");
    badge.textContent = `${szTxt} • ${whereTxt}`;
    badge.classList.toggle("warn", useRam && mb > 950);
    badge.title = useRam && mb > 950
      ? "Wysokie zużycie pamięci RAM — przy 16 GB RAM zalecany jest tryb Auto lub Dysk"
      : `Szacowany rozmiar klipu/bufora: ${szTxt} (${whereTxt}, ${isModern ? "AV1/HEVC + Opus" : "H.264"})`;
  }

  function setRecQuality(q) {
    state.recQuality = q;
    document.querySelectorAll("#recQualityPills .seg-q").forEach((b) => b.classList.toggle("active", b.dataset.q === q));
    updateBufferEstimateUI();
  }

  function setRecBufferSec(sec) {
    state.recBufferSec = Number(sec);
    $("recBufferSlider").value = String(sec);
    $("recBufferLabel").textContent = fmtBuffer(state.recBufferSec);
    document.querySelectorAll("#recBufferChips .chip").forEach((c) => c.classList.toggle("active", Number(c.dataset.sec) === state.recBufferSec));
    updateBufferEstimateUI();
  }

  function collectRecorderSettings() {
    const manualApps = [];
    if (!$("recAutoApps").checked) {
      document.querySelectorAll("#recAudioAppsList input[type=checkbox]:checked").forEach((cb) => {
        manualApps.push({ pid: parseInt(cb.dataset.pid, 10), process: cb.dataset.proc, name: cb.dataset.name });
      });
    }
    const bMode = $("recBufferStorageMode")?.value || state.bufferStorageMode || "auto";
    return {
      capture_mode: state.selectedCaptureMode,
      monitor_index: state.selectedMonitorIdx,
      window_title: state.selectedWindowTitle,
      window_hwnd: state.selectedWindowHwnd,
      resolution: $("recResolution").value,
      fps: parseInt($("recFps").value, 10),
      video_codec: $("recVideoCodec")?.value || "auto",
      audio_codec: $("cfgAudioCodec")?.value || "opus",
      strip_silent_tracks: $("cfgStripSilentTracks") ? $("cfgStripSilentTracks").checked : true,
      buffer_storage_mode: bMode,
      ram_buffer: bMode !== "disk",
      quality: state.recQuality,
      buffer_seconds: state.recBufferSec,
      hotkey: state.hotkey || "Alt+F10",
      auto_capture_all_apps: $("recAutoApps").checked,
      capture_system_audio: false,
      capture_mic: $("recCaptureMic").checked,
      mic_live_denoise: Boolean($("recMicLiveDenoise")?.checked),
      voice_clip_enabled: Boolean($("recVoiceClipEnabled")?.checked),
      voice_phrases: ($("recVoicePhrases")?.value || "").trim(),
      mic_device_id: $("recMicSelect").value || "default",
      audio_apps: manualApps.map((a) => a.process),
      selected_audio_apps: manualApps,
    };
  }

  function updateRecorderUI(st) {
    state.recState = st;
    const isPausedDrm = Boolean(st.paused_drm);
    const isLive = st.mode !== "idle" || isPausedDrm;
    const isReplay = st.mode === "replay";

    $("recorderPill").classList.toggle("live", isLive);
    $("navRecBadge").classList.toggle("hidden", !isLive);
    $("navRecBadge").textContent = isPausedDrm ? "DRM" : "LIVE";
    $("btnPillSaveReplay").classList.toggle("hidden", !isReplay);
    $("recIdleControls").classList.toggle("hidden", isLive);
    $("recLivePanel").classList.toggle("hidden", !isLive);
    $("btnSaveReplayNow").classList.toggle("hidden", !isReplay);

    const hk = st.settings?.hotkey || state.hotkey || "Alt+F10";
    const profPill = $("recActiveProfilePill");
    if (profPill) {
      const hasProf = Boolean(isLive && st.active_profile);
      profPill.classList.toggle("hidden", !hasProf);
      if (hasProf) profPill.textContent = `Profil: ${st.active_profile}`;
    }
    if (!isLive) {
      $("recPillTitle").textContent = "Rejestrator gotowy";
      $("recPillSub").textContent = `${hk} • Auto-Audio`;
      clearInterval(recTimerHandle);
      recTimerHandle = null;
    } else if (isPausedDrm) {
      $("recPillTitle").textContent = "Pauza prywatności";
      $("recPillSub").textContent = st.pause_reason || "Okno DRM / prywatne";
      $("recLiveStatusText").textContent = st.pause_reason || "Pauza DRM / prywatność (wznowi się automatycznie)";
      $("recLiveTracks").textContent = "Ochrona prywatności aktywna — przełącz okno, aby wznowić";
      clearInterval(recTimerHandle);
      recTimerHandle = null;
    } else {
      const ramInfo = st.ram_buffer ? ` • RAM ${st.ram_mb || 0} MB` : "";
      const gameInfo = st.detected_game ? ` • ${st.detected_game}` : "";
      const mkInfo = st.markers_count ? ` • ${st.markers_count} mark.` : "";
      $("recPillTitle").textContent = isReplay ? "Bufor Replay" : "Nagrywanie";
      $("recLiveStatusText").textContent = (isReplay ? `Bufor Replay • ${hk}` : "Nagrywanie pliku") + ramInfo + gameInfo + mkInfo;
      $("recLiveTracks").textContent = (st.tracks || []).length ? `Ścieżki: ${st.tracks.join(", ")}` : "";

      const startTs = Date.now() - (st.elapsed_sec || 0) * 1000;
      clearInterval(recTimerHandle);
      const tick = () => {
        const s = Math.max(0, Math.floor((Date.now() - startTs) / 1000));
        const txt = fmtMinSec(s);
        $("recLiveTimer").textContent = txt;
        $("recPillSub").textContent = isReplay ? `${txt}${st.detected_game ? ` • ${st.detected_game}` : ` • ${hk}`}` : `REC ${txt}`;
      };
      tick();
      recTimerHandle = setInterval(tick, 1000);
    }
  }

  // ==================== 3. STEELSERIES GG NLE EDITOR + LIVE MULTI-TRACK AUDIO ====================
  const video = $("videoPlayer");
  let planDebounce = null;
  let audioCtx = null;
  let masterGainNode = null;
  let liveTrackPlayers = [];

  function teardownLiveAudio() {
    for (const p of liveTrackPlayers) {
      try { p.el.pause(); p.el.removeAttribute("src"); p.el.load(); } catch {}
    }
    liveTrackPlayers = [];
    masterGainNode = null;
    if (audioCtx) { try { audioCtx.close(); } catch {} audioCtx = null; }
    video.muted = false;
  }

  function setupLiveAudioMixer(clip) {
    teardownLiveAudio();
    const tracks = clip.audio_tracks || [];
    if (!tracks.length) {
      video.volume = state.masterVolume;
      return;
    }
    try {
      const AC = window.AudioContext || window.webkitAudioContext;
      audioCtx = new AC();
      masterGainNode = audioCtx.createGain();
      masterGainNode.gain.value = state.masterVolume;
      masterGainNode.connect(audioCtx.destination);
      video.muted = true;
      for (const t of tracks) {
        const aEl = document.createElement("audio");
        aEl.crossOrigin = "anonymous";
        aEl.preload = "auto";
        aEl.src = `/api/clips/${clip.id}/audio/${t.index}`;
        const src = audioCtx.createMediaElementSource(aEl);

        // Live Web Audio Denoise chain: Highpass (85Hz) + Voice Compressor + Gain
        const hp = audioCtx.createBiquadFilter();
        hp.type = "highpass";
        hp.frequency.value = 10; // bypassed until denoise enabled
        const comp = audioCtx.createDynamicsCompressor();
        comp.threshold.value = 0; // bypassed until denoise enabled
        comp.ratio.value = 1;
        const gain = audioCtx.createGain();
        gain.gain.value = 1.0;

        src.connect(hp);
        hp.connect(comp);
        comp.connect(gain);
        gain.connect(masterGainNode);
        liveTrackPlayers.push({ index: t.index, el: aEl, gainNode: gain, hpNode: hp, compNode: comp });
      }
      applyLiveAudioGains();
    } catch {
      teardownLiveAudio();
    }
  }

  function applyLiveAudioGains() {
    if (masterGainNode && audioCtx) {
      masterGainNode.gain.setTargetAtTime(state.masterVolume, audioCtx.currentTime, 0.015);
    } else {
      video.volume = state.masterVolume;
    }
    if (!liveTrackPlayers.length || !audioCtx) return;
    const curT = video.currentTime || 0;
    for (const p of liveTrackPlayers) {
      const cfg = state.trackMix.find((x) => x.index === p.index) || { volume: 1.0, muted: false, hidden: false, denoise: false };
      let vol = (cfg.muted || cfg.hidden) ? 0.0 : cfg.volume;
      if (vol > 0) {
        let segFactor = 1.0;
        for (const seg of state.muteSegments) {
          if (curT >= seg.start && curT <= seg.end && (seg.track === null || seg.track === p.index)) {
            const sv = typeof seg.volume === "number" ? seg.volume : 0.0;
            segFactor = Math.min(segFactor, sv);
          }
        }
        vol *= segFactor;
      }
      // Live Denoise preview DSP toggle
      if (p.hpNode && p.compNode) {
        if (cfg.denoise) {
          p.hpNode.frequency.setTargetAtTime(95, audioCtx.currentTime, 0.02);
          p.compNode.threshold.setTargetAtTime(-24, audioCtx.currentTime, 0.02);
          p.compNode.ratio.setTargetAtTime(4.0, audioCtx.currentTime, 0.02);
        } else {
          p.hpNode.frequency.setTargetAtTime(10, audioCtx.currentTime, 0.02);
          p.compNode.threshold.setTargetAtTime(0, audioCtx.currentTime, 0.02);
          p.compNode.ratio.setTargetAtTime(1, audioCtx.currentTime, 0.02);
        }
      }
      p.gainNode.gain.setTargetAtTime(vol, audioCtx.currentTime, 0.015);
    }
  }

  function syncAudioPlayers(force = false) {
    if (!liveTrackPlayers.length) return;
    const vt = video.currentTime || 0;
    for (const p of liveTrackPlayers) {
      if (force || Math.abs((p.el.currentTime || 0) - vt) > 0.14) {
        try { p.el.currentTime = vt; } catch {}
      }
    }
  }

  function openEditor(clip) {
    state.activeClip = clip;
    state.trimStart = 0;
    state.trimEnd = Math.max(clip.duration || 1, 0.5);
    state.keepSegments = [];
    state.selectedSegIdx = -1;
    state.timelineZoom = 1;
    state.undoStack = [];
    state.redoStack = [];
    state.muteSegments = [];
    state.outputFormat = "mp4";
    state.videoCodec = state.status?.default_export_codec || "h264";
    state.exportSpeed = 1.0;
    state.targetMb = 10;
    state.isCustomMb = false;
    state.aspectRatio = "original";
    state.cropX = 0.5;
    state.blurRegions = [];
    state.textOverlay = { text: "", position: "bottom", size: "md" };
    state.lastResultPath = null;

    state.trackMix = (clip.audio_tracks || []).map((t) => ({
      index: t.index,
      title: t.title,
      group: classifyTrackGroup(t.title),
      volume: 1.0,
      muted: false,
      denoise: false,
      collapsed: false,
      hidden: false,
      peaks: null,
    }));
    state.expandedAudioGroups = { game: false, chat: false, mic: false, media: false };

    setView("editor");
    setTimelineZoom(1);
    $("progressBox").classList.add("hidden");
    $("resultBox").classList.add("hidden");
    $("shareUrlRow")?.classList.add("hidden");
    if ($("optOverlayText")) $("optOverlayText").value = "";
    if ($("optOverlayPos")) $("optOverlayPos").value = "bottom";
    if ($("optOverlaySize")) $("optOverlaySize").value = "md";
    renderBlurBoxes();
    updateTextOverlayPreview();

    // Top metadata bar (Screenshot 2)
    $("metaCreated").textContent = fmtDateLong(clip.mtime);
    $("metaQuality").textContent = `${clip.height}p, ${Math.round(clip.fps || 60)} FPS`;
    $("metaSize").textContent = fmtBytes(clip.size);
    $("btnRevealOriginal").textContent = clip.path;
    $("btnRevealOriginal").title = clip.path;

    // Right inspector fields
    $("metaTitleInput").value = clip.title;
    $("metaDescInput").value = clip.description || "";
    $("metaGameInput").value = clip.game_name;
    $("btnEditorStar").classList.toggle("active", Boolean(clip.favorite));
    updateEditorFolderDropdown();

    $("optFormat").value = "mp4";
    if ($("optCodec")) $("optCodec").value = state.videoCodec;
    if ($("optSpeed")) $("optSpeed").value = "1";
    $("optTargetPreset").value = "10";
    $("customMbRow").classList.add("hidden");
    $("optResolution").value = "auto";
    $("optFps").value = "auto";
    $("optCropX").value = "50";
    $("cropXLabel").textContent = "50%";
    $("cropSliderGroup").classList.add("hidden");
    document.querySelectorAll("#aspectCards .aspect-card").forEach((c) => c.classList.toggle("active", c.dataset.aspect === "original"));

    video.src = `/api/clips/${clip.id}/stream`;
    video.playbackRate = 1.0;
    video.load();
    setupLiveAudioMixer(clip);

    renderAudioLanes();
    renderMuteSegments();
    updateCropOverlay();
    renderRuler();
    updateTimelineUI();
    requestCompressionPlan();

    // Fetch real waveform peaks asynchronously for each audio track
    for (const tr of state.trackMix) {
      fetchTrackPeaks(clip.id, tr);
    }
  }

  // ==================== UNDO / REDO & SPLIT SEGMENTS & TIMELINE ZOOM ====================
  function snapshotEditState() {
    return JSON.stringify({
      trimStart: state.trimStart,
      trimEnd: state.trimEnd,
      keepSegments: state.keepSegments,
      muteSegments: state.muteSegments,
      tracks: state.trackMix.map((t) => ({ index: t.index, volume: t.volume, muted: t.muted, denoise: t.denoise })),
    });
  }

  function pushUndo() {
    if (!state.activeClip) return;
    state.undoStack.push(snapshotEditState());
    if (state.undoStack.length > 40) state.undoStack.shift();
    state.redoStack = [];
  }

  function applyEditSnapshot(raw) {
    const s = JSON.parse(raw);
    state.trimStart = s.trimStart;
    state.trimEnd = s.trimEnd;
    state.keepSegments = s.keepSegments || [];
    state.selectedSegIdx = -1;
    state.muteSegments = s.muteSegments || [];
    for (const st of s.tracks || []) {
      const tr = state.trackMix.find((x) => x.index === st.index);
      if (tr) { tr.volume = st.volume; tr.muted = st.muted; tr.denoise = st.denoise; }
    }
    renderAudioLanes();
    renderMuteSegments();
    applyLiveAudioGains();
    updateTimelineUI();
    schedulePlan();
  }

  function undoEdit() {
    if (!state.undoStack.length) return;
    state.redoStack.push(snapshotEditState());
    applyEditSnapshot(state.undoStack.pop());
    toast("Cofnięto zmianę");
  }

  function redoEdit() {
    if (!state.redoStack.length) return;
    state.undoStack.push(snapshotEditState());
    applyEditSnapshot(state.redoStack.pop());
    toast("Ponowiono zmianę");
  }

  function setTimelineZoom(z) {
    state.timelineZoom = Math.min(10, Math.max(1, Math.round(z * 2) / 2));
    const wrap = $("nleTracksWrap");
    if (wrap) {
      wrap.classList.toggle("is-zoomed", state.timelineZoom > 1);
      wrap.style.setProperty("--tl-width", `${Math.round(state.timelineZoom * 100)}%`);
    }
    if ($("timelineZoomLabel")) $("timelineZoomLabel").textContent = `${state.timelineZoom}×`;
    renderRuler();
    requestAnimationFrame(() => updateTimelineUI());
  }

  function splitAtPlayhead() {
    if (!state.activeClip) return;
    const t = Number((video.currentTime || 0).toFixed(2));
    const segs = state.keepSegments.length > 0
      ? state.keepSegments.map((s) => ({ ...s }))
      : [{ start: state.trimStart, end: state.trimEnd }];

    const idx = segs.findIndex((s) => t > s.start + 0.35 && t < s.end - 0.35);
    if (idx < 0) {
      toast("Ustaw kursor wewnątrz zaznaczonego segmentu, aby podzielić (S)");
      return;
    }
    pushUndo();
    const target = segs[idx];
    segs.splice(idx, 1, { start: target.start, end: t }, { start: t, end: target.end });
    state.keepSegments = segs;
    state.selectedSegIdx = idx + 1;
    updateTimelineUI();
    schedulePlan();
    toast("Podzielono klip — kliknij ✕ lub Delete na dowolnym fragmencie, aby go wyciąć", "success");
  }

  function deleteKeepSegment(idx) {
    if (state.keepSegments.length <= 1) {
      toast("Musi pozostać co najmniej jeden fragment klipu");
      return;
    }
    pushUndo();
    state.keepSegments.splice(idx, 1);
    state.selectedSegIdx = -1;
    if (state.keepSegments.length === 1) {
      state.trimStart = state.keepSegments[0].start;
      state.trimEnd = state.keepSegments[0].end;
      state.keepSegments = [];
    } else {
      state.trimStart = state.keepSegments[0].start;
      state.trimEnd = state.keepSegments[state.keepSegments.length - 1].end;
    }
    updateTimelineUI();
    schedulePlan();
    toast("Wycięto wybrany fragment ze środka");
  }

  function renderKeepSegments() {
    const layer = $("keepSegmentsLayer");
    const bracket = $("trimBracket");
    if (!layer || !bracket) return;
    layer.innerHTML = "";
    const total = Math.max(getClipDuration(), 0.5);

    if (state.keepSegments.length <= 1) {
      bracket.classList.remove("hidden");
      return;
    }

    bracket.classList.add("hidden");
    state.keepSegments.forEach((seg, idx) => {
      const el = document.createElement("div");
      el.className = `keep-seg-block ${state.selectedSegIdx === idx ? "selected" : ""}`;
      el.style.left = `${(seg.start / total) * 100}%`;
      el.style.width = `${Math.max(0.6, ((seg.end - seg.start) / total) * 100)}%`;
      el.title = `Segment ${idx + 1}: ${fmtTime(seg.start)} – ${fmtTime(seg.end)} (przeciągnij krawędzie aby przyciąć, ✕ lub Delete aby wyciąć)`;
      el.innerHTML = `<div class="seg-grip seg-grip-l" title="Przesuń początek segmentu"></div><button class="keep-seg-del" type="button" title="Wytnij ten fragment">✕</button><div class="seg-grip seg-grip-r" title="Przesuń koniec segmentu"></div>`;

      const startSegDrag = (side, e) => {
        e.stopPropagation();
        pushUndo();
        const lane = $("videoLane");
        const onMove = (ev) => {
          const t = timeAtX(lane, ev.clientX);
          const minT = idx > 0 ? state.keepSegments[idx - 1].end + 0.05 : 0;
          const maxT = idx < state.keepSegments.length - 1 ? state.keepSegments[idx + 1].start - 0.05 : total;
          if (side === "l") {
            seg.start = Number(Math.min(Math.max(minT, t), seg.end - 0.25).toFixed(2));
            video.currentTime = seg.start;
          } else {
            seg.end = Number(Math.max(Math.min(maxT, t), seg.start + 0.25).toFixed(2));
            video.currentTime = Math.max(seg.start, seg.end - 0.12);
          }
          state.trimStart = state.keepSegments[0].start;
          state.trimEnd = state.keepSegments[state.keepSegments.length - 1].end;
          updateTimelineUI();
          schedulePlan();
        };
        const onUp = () => {
          window.removeEventListener("pointermove", onMove);
          window.removeEventListener("pointerup", onUp);
        };
        window.addEventListener("pointermove", onMove);
        window.addEventListener("pointerup", onUp);
      };

      el.querySelector(".seg-grip-l").addEventListener("pointerdown", (e) => startSegDrag("l", e));
      el.querySelector(".seg-grip-r").addEventListener("pointerdown", (e) => startSegDrag("r", e));

      el.addEventListener("pointerdown", (e) => {
        e.stopPropagation();
        if (e.target.closest(".seg-grip")) return;
        if (e.target.closest(".keep-seg-del")) { deleteKeepSegment(idx); return; }
        state.selectedSegIdx = idx;
        renderKeepSegments();
      });
      layer.appendChild(el);
    });
  }

  async function fetchTrackPeaks(clipId, tr) {
    try {
      const res = await api(`/api/clips/${clipId}/peaks/${tr.index}`);
      if (state.activeClip?.id !== clipId) return;
      tr.peaks = res.peaks || [];
      drawTrackWaveform(tr);
    } catch {}
  }

  function updateEditorFolderDropdown() {
    const sel = $("editorFolderSelect");
    sel.innerHTML = `<option value="">Brak</option>`;
    for (const f of state.folders) {
      const opt = document.createElement("option");
      opt.value = f.id;
      opt.textContent = f.name;
      sel.appendChild(opt);
    }
    if (state.activeClip) sel.value = state.activeClip.folder_id || "";
  }

  function getClipDuration() {
    if (Number.isFinite(video.duration) && video.duration > 0) return video.duration;
    return state.activeClip?.duration || 1;
  }

  function renderRuler() {
    const ruler = $("nleRuler");
    ruler.innerHTML = "";
    const total = Math.max(getClipDuration(), 1);
    const effTotal = total / Math.max(1, state.timelineZoom);
    const step = effTotal <= 10 ? 1 : effTotal <= 25 ? 2 : effTotal <= 60 ? 5 : effTotal <= 180 ? 15 : 30;
    for (let t = 0; t <= total; t += step) {
      const tick = document.createElement("span");
      tick.className = "ruler-tick";
      tick.style.left = `${(t / total) * 100}%`;
      tick.textContent = fmtMinSec(t);
      ruler.appendChild(tick);
    }
    // Render saved highlight markers on the ruler
    for (const mt of state.activeClip?.markers || []) {
      if (mt < 0 || mt > total) continue;
      const pin = document.createElement("div");
      pin.className = "marker-pin";
      pin.style.left = `${(mt / total) * 100}%`;
      pin.title = `Marker: ${fmtTime(mt)} (kliknij aby przejść)`;
      pin.addEventListener("pointerdown", (e) => {
        e.stopPropagation();
        video.currentTime = mt;
        updateTimelineUI();
      });
      ruler.appendChild(pin);
    }
  }

  const AUDIO_GROUPS = [
    { id: "game", label: "Game", color: TRACK_COLORS[0] },
    { id: "chat", label: "Chat", color: TRACK_COLORS[1] },
    { id: "mic", label: "Mic", color: TRACK_COLORS[2] },
    { id: "media", label: "Media / Inne", color: TRACK_COLORS[3] },
  ];

  function classifyTrackGroup(title) {
    const low = (title || "").toLowerCase();
    if (/(mikrofon|\bmic\b|microphone|headset mic)/.test(low)) return "mic";
    if (/(discord|czat|chat|teamspeak|teams|skype|slack|mumble|ventrilo)/.test(low)) return "chat";
    if (/(spotify|chrome|firefox|edge|zen|opera|brave|vivaldi|vlc|music|media|youtube|system \(inne\)|itunes)/.test(low)) return "media";
    return "game";
  }

  function updateHiddenTracksBtn() {
    const btn = $("btnRestoreHiddenTracks");
    if (!btn) return;
    const hiddenCount = state.trackMix.filter((t) => t.hidden).length;
    btn.classList.toggle("hidden", hiddenCount === 0);
    btn.textContent = `Przywróć (${hiddenCount})`;
  }

  function buildSingleTrackRow(tr, col, isSubtrack = false) {
    const pct = Math.round(tr.volume * 100);
    const row = document.createElement("div");
    row.className = `nle-row nle-audio-row ${isSubtrack ? "nle-subtrack-row" : ""} ${tr.collapsed ? "collapsed" : ""}`;
    row.innerHTML = `
      <div class="nle-track-head">
        <div class="audio-head-top">
          <span class="audio-head-name" style="color:${col.label}"></span>
          <div class="track-head-actions">
            <span class="audio-head-pct">${tr.muted ? "MUTE" : `${pct}%`}</span>
            <button class="track-mini-btn btn-collapse-tr" type="button" title="${tr.collapsed ? "Rozwiń wysokość ścieżki" : "Zmniejsz ścieżkę"}">${tr.collapsed ? "▸" : "▾"}</button>
            <button class="track-mini-btn danger btn-hide-tr" type="button" title="Usuń / ukryj ścieżkę z edytora i eksportu">✕</button>
          </div>
        </div>
        <div class="audio-head-controls">
          <button class="track-mute-btn ${tr.muted ? "muted" : ""}" type="button" title="Wycisz ścieżkę">
            <svg class="ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8">
              ${tr.muted
                ? `<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><line x1="23" y1="9" x2="17" y2="15"/><line x1="17" y1="9" x2="23" y2="15"/>`
                : `<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 010 7.07"/><path d="M19.07 4.93a10 10 0 010 14.14"/>`}
            </svg>
          </button>
          <input type="range" class="track-vol-slider" style="accent-color:${col.label}" min="0" max="200" step="5" value="${pct}" />
          <button class="track-denoise-btn ${tr.denoise ? "active" : ""}" type="button" title="Odszumianie i wyrównanie głosu (podgląd na żywo + FFmpeg)">Denoise</button>
        </div>
      </div>
      <div class="nle-lane nle-audio-lane" data-track-lane="${tr.index}">
        <canvas class="waveform-canvas" id="waveCanvas_${tr.index}"></canvas>
      </div>
    `;

    row.querySelector(".audio-head-name").textContent = tr.title;
    const pctEl = row.querySelector(".audio-head-pct");
    const slider = row.querySelector("input");
    const muteBtn = row.querySelector(".track-mute-btn");
    const denoiseBtn = row.querySelector(".track-denoise-btn");

    row.querySelector(".btn-collapse-tr").addEventListener("click", (e) => {
      e.stopPropagation();
      tr.collapsed = !tr.collapsed;
      renderAudioLanes();
    });
    row.querySelector(".btn-hide-tr").addEventListener("click", (e) => {
      e.stopPropagation();
      pushUndo();
      tr.hidden = true;
      tr.muted = true;
      renderAudioLanes();
      applyLiveAudioGains();
      toast(`Ukryto ścieżkę „${tr.title}” (kliknij „Przywróć”, aby cofnąć)`);
    });

    denoiseBtn.addEventListener("click", () => {
      pushUndo();
      tr.denoise = !tr.denoise;
      denoiseBtn.classList.toggle("active", tr.denoise);
      applyLiveAudioGains();
      toast(tr.denoise
        ? `Włączono odszumianie (podgląd na żywo + eksport): ${tr.title}`
        : `Wyłączono odszumianie na: ${tr.title}`);
    });

    slider.addEventListener("input", () => {
      const v = parseInt(slider.value, 10);
      tr.volume = v / 100;
      tr.muted = v === 0;
      pctEl.textContent = tr.muted ? "MUTE" : `${v}%`;
      muteBtn.classList.toggle("muted", tr.muted);
      applyLiveAudioGains();
      drawTrackWaveform(tr);
    });

    muteBtn.addEventListener("click", () => {
      pushUndo();
      tr.muted = !tr.muted;
      if (!tr.muted && tr.volume === 0) tr.volume = 1.0;
      renderAudioLanes();
      applyLiveAudioGains();
    });

    const lane = row.querySelector(".nle-audio-lane");
    lane.addEventListener("pointerdown", (e) => {
      const rect = lane.getBoundingClientRect();
      const ratio = Math.min(1, Math.max(0, (e.clientX - rect.left) / rect.width));
      video.currentTime = ratio * getClipDuration();
      updateTimelineUI();
    });
    return row;
  }

  function renderAudioLanes() {
    const container = $("audioLanesContainer");
    container.innerHTML = "";
    updateHiddenTracksBtn();

    const visibleTracks = state.trackMix.filter((t) => !t.hidden);
    const wrap = $("nleTracksWrap");
    if (wrap) wrap.dataset.trackSize = state.trackHeightMode || "normal";

    if (state.groupedAudioMixer && visibleTracks.length >= 2) {
      for (const grp of AUDIO_GROUPS) {
        const members = visibleTracks.filter((t) => (t.group || classifyTrackGroup(t.title)) === grp.id);
        if (!members.length) continue;

        const allMuted = members.every((m) => m.muted);
        const avgVol = members.reduce((a, m) => a + m.volume, 0) / members.length;
        const pct = Math.round(avgVol * 100);
        const anyDenoise = members.some((m) => m.denoise);
        const expanded = Boolean(state.expandedAudioGroups[grp.id]);

        const gRow = document.createElement("div");
        gRow.className = "nle-row nle-audio-row nle-group-row";
        gRow.innerHTML = `
          <div class="nle-track-head">
            <div class="audio-head-top">
              <span class="audio-head-name" style="color:${grp.color.label}">${grp.label}</span>
              <div class="track-head-actions">
                <button class="group-expand-btn" type="button" title="Rozwiń aplikacje w tej grupie (${members.map((m) => m.title).join(", ")})">${expanded ? "▾" : "▸"} ${members.length} ${members.length === 1 ? "apka" : "apek"}</button>
                <span class="audio-head-pct">${allMuted ? "MUTE" : `${pct}%`}</span>
              </div>
            </div>
            <div class="audio-head-controls">
              <button class="track-mute-btn ${allMuted ? "muted" : ""}" type="button" title="Wycisz całą grupę ${grp.label}">
                <svg class="ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8">
                  ${allMuted
                    ? `<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><line x1="23" y1="9" x2="17" y2="15"/><line x1="17" y1="9" x2="23" y2="15"/>`
                    : `<polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 010 7.07"/><path d="M19.07 4.93a10 10 0 010 14.14"/>`}
                </svg>
              </button>
              <input type="range" class="track-vol-slider" style="accent-color:${grp.color.label}" min="0" max="200" step="5" value="${pct}" />
              <button class="track-denoise-btn ${anyDenoise ? "active" : ""}" type="button" title="Odszumianie dla całej grupy ${grp.label}">Denoise</button>
            </div>
          </div>
          <div class="nle-lane nle-audio-lane">
            <canvas class="waveform-canvas" id="waveGroupCanvas_${grp.id}"></canvas>
          </div>
        `;

        gRow.querySelector(".group-expand-btn").addEventListener("click", (e) => {
          e.stopPropagation();
          state.expandedAudioGroups[grp.id] = !expanded;
          renderAudioLanes();
        });
        const gSlider = gRow.querySelector("input");
        const gPct = gRow.querySelector(".audio-head-pct");
        const gMute = gRow.querySelector(".track-mute-btn");
        gSlider.addEventListener("input", () => {
          const v = parseInt(gSlider.value, 10);
          for (const m of members) { m.volume = v / 100; m.muted = v === 0; }
          gPct.textContent = v === 0 ? "MUTE" : `${v}%`;
          gMute.classList.toggle("muted", v === 0);
          applyLiveAudioGains();
          redrawAllWaveforms();
        });
        gMute.addEventListener("click", () => {
          pushUndo();
          const nextMute = !allMuted;
          for (const m of members) {
            m.muted = nextMute;
            if (!nextMute && m.volume === 0) m.volume = 1.0;
          }
          renderAudioLanes();
          applyLiveAudioGains();
        });
        gRow.querySelector(".track-denoise-btn").addEventListener("click", () => {
          pushUndo();
          const nextD = !anyDenoise;
          for (const m of members) m.denoise = nextD;
          renderAudioLanes();
          applyLiveAudioGains();
        });
        gRow.querySelector(".nle-audio-lane").addEventListener("pointerdown", (e) => {
          const rect = e.currentTarget.getBoundingClientRect();
          video.currentTime = Math.min(1, Math.max(0, (e.clientX - rect.left) / rect.width)) * getClipDuration();
          updateTimelineUI();
        });

        container.appendChild(gRow);

        if (expanded) {
          for (const tr of members) {
            const subRow = buildSingleTrackRow(tr, grp.color, true);
            container.appendChild(subRow);
          }
        }
      }
      requestAnimationFrame(() => redrawAllWaveforms());
      return;
    }

    for (let i = 0; i < visibleTracks.length; i++) {
      const tr = visibleTracks[i];
      const col = TRACK_COLORS[tr.index % TRACK_COLORS.length];
      container.appendChild(buildSingleTrackRow(tr, col, false));
    }
    requestAnimationFrame(() => redrawAllWaveforms());
  }

  function drawWaveformOnCanvas(canvas, peaks, col, volume, muted, trackFilterIdx) {
    if (!canvas) return;
    const rect = canvas.getBoundingClientRect();
    if (rect.width < 10 || rect.height < 10) return;

    const dpr = window.devicePixelRatio || 1;
    canvas.width = Math.round(rect.width * dpr);
    canvas.height = Math.round(rect.height * dpr);
    const ctx = canvas.getContext("2d");
    ctx.scale(dpr, dpr);

    const w = rect.width;
    const h = rect.height;
    const total = Math.max(getClipDuration(), 0.5);
    const startX = (state.trimStart / total) * w;
    const endX = (state.trimEnd / total) * w;

    ctx.clearRect(0, 0, w, h);

    ctx.fillStyle = muted ? "rgba(255,255,255,0.03)" : col.bg;
    ctx.fillRect(startX, 2, Math.max(2, endX - startX), h - 4);

    ctx.strokeStyle = "rgba(255,255,255,0.07)";
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.moveTo(0, h / 2);
    ctx.lineTo(w, h / 2);
    ctx.stroke();

    if (peaks && peaks.length > 0) {
      const barW = w / peaks.length;
      const gainVis = muted ? 0.15 : Math.min(1.35, Math.max(0.25, volume));
      for (let i = 0; i < peaks.length; i++) {
        const x = i * barW;
        const inSel = x >= startX && x <= endX;
        const amp = Math.min(1, peaks[i] * gainVis);
        const bh = Math.max(2, amp * (h - 8));
        ctx.fillStyle = muted
          ? "rgba(148, 163, 184, 0.2)"
          : inSel ? col.stroke : "rgba(148, 163, 184, 0.35)";
        ctx.fillRect(x, (h - bh) / 2, Math.max(1.2, barW - 0.8), bh);
      }
    }

    // Segment Mute (0% red) & Ducking (>0% amber with % label!)
    for (const seg of state.muteSegments) {
      if (trackFilterIdx !== null && seg.track !== null && seg.track !== trackFilterIdx) continue;
      const sx = (seg.start / total) * w;
      const ex = (seg.end / total) * w;
      if (ex <= sx) continue;
      const sv = typeof seg.volume === "number" ? seg.volume : 0;
      const isFullMute = sv <= 0.005;
      ctx.fillStyle = isFullMute ? "rgba(239, 68, 68, 0.34)" : "rgba(245, 158, 11, 0.28)";
      ctx.fillRect(sx, 0, ex - sx, h);
      ctx.strokeStyle = isFullMute ? "rgba(239, 68, 68, 0.85)" : "rgba(245, 158, 11, 0.9)";
      ctx.strokeRect(sx + 0.5, 0.5, ex - sx - 1, h - 1);
      if (ex - sx >= 28) {
        ctx.fillStyle = "#fff";
        ctx.font = "600 9px Consolas, monospace";
        ctx.fillText(isFullMute ? "MUTE" : `${Math.round(sv * 100)}%`, sx + 4, 11);
      }
    }
  }

  function drawTrackWaveform(tr) {
    const col = TRACK_COLORS[tr.index % TRACK_COLORS.length];
    drawWaveformOnCanvas($(`waveCanvas_${tr.index}`), tr.peaks, col, tr.volume, tr.muted, tr.index);
  }

  function redrawAllWaveforms() {
    for (const tr of state.trackMix) {
      if (!tr.hidden) drawTrackWaveform(tr);
    }
    if (state.groupedAudioMixer) {
      for (const grp of AUDIO_GROUPS) {
        const gCanvas = $(`waveGroupCanvas_${grp.id}`);
        if (!gCanvas) continue;
        const members = state.trackMix.filter((t) => !t.hidden && (t.group || classifyTrackGroup(t.title)) === grp.id);
        if (!members.length) continue;
        const allMuted = members.every((m) => m.muted);
        const avgVol = members.reduce((a, m) => a + m.volume, 0) / members.length;
        // Combine max peak envelope across group members
        const withPeaks = members.filter((m) => m.peaks && m.peaks.length);
        let merged = null;
        if (withPeaks.length) {
          const len = withPeaks[0].peaks.length;
          merged = new Array(len).fill(0);
          for (const m of withPeaks) {
            if (m.muted) continue;
            for (let k = 0; k < len; k++) merged[k] = Math.max(merged[k], m.peaks[k] || 0);
          }
        }
        drawWaveformOnCanvas(gCanvas, merged, grp.color, avgVol, allMuted, null);
      }
    }
  }

  function updateTimelineUI() {
    if (!state.activeClip) return;
    const total = Math.max(getClipDuration(), 0.5);
    const sPct = Math.min(100, Math.max(0, (state.trimStart / total) * 100));
    const ePct = Math.min(100, Math.max(0, (state.trimEnd / total) * 100));
    const cPct = Math.min(100, Math.max(0, ((video.currentTime || 0) / total) * 100));

    $("trimBracket").style.left = `${sPct}%`;
    $("trimBracket").style.width = `${Math.max(0.5, ePct - sPct)}%`;
    $("nlePlayhead").style.left = `${cPct}%`;

    $("nleTimecode").textContent = `${fmtMinSec(video.currentTime || 0)} / ${fmtMinSec(total)}`;
    const activeDur = state.keepSegments.length > 1
      ? state.keepSegments.reduce((acc, s) => acc + Math.max(0.2, s.end - s.start), 0)
      : Math.max(state.trimEnd - state.trimStart, 0.5);
    $("nleTrimLen").textContent = `${(activeDur / Math.max(0.25, state.exportSpeed)).toFixed(1)} s${state.keepSegments.length > 1 ? ` (${state.keepSegments.length} cz.)` : ""}`;
    $("videoTrackRange").textContent = `${fmtTime(state.trimStart)} – ${fmtTime(state.trimEnd)}`;
    renderKeepSegments();
    redrawAllWaveforms();
  }

  // Timeline drag handling
  let dragMode = null;
  const videoLane = $("videoLane");
  function timeAtX(laneEl, clientX) {
    const r = laneEl.getBoundingClientRect();
    return Math.min(1, Math.max(0, (clientX - r.left) / r.width)) * getClipDuration();
  }

  $("handleLeft").addEventListener("pointerdown", (e) => { e.stopPropagation(); dragMode = "left"; videoLane.setPointerCapture(e.pointerId); });
  $("handleRight").addEventListener("pointerdown", (e) => { e.stopPropagation(); dragMode = "right"; videoLane.setPointerCapture(e.pointerId); });
  videoLane.addEventListener("pointerdown", (e) => {
    if (e.target.closest(".trim-grip")) return;
    dragMode = "playhead";
    videoLane.setPointerCapture(e.pointerId);
    video.currentTime = timeAtX(videoLane, e.clientX);
    updateTimelineUI();
  });
  videoLane.addEventListener("pointermove", (e) => {
    if (!dragMode || !state.activeClip) return;
    const t = timeAtX(videoLane, e.clientX);
    if (dragMode === "left") {
      state.trimStart = Math.min(Math.max(0, t), state.trimEnd - 0.5);
      video.currentTime = state.trimStart;
      updateTimelineUI();
      schedulePlan();
    } else if (dragMode === "right") {
      state.trimEnd = Math.max(Math.min(getClipDuration(), t), state.trimStart + 0.5);
      video.currentTime = Math.max(state.trimStart, state.trimEnd - 0.15);
      updateTimelineUI();
      schedulePlan();
    } else if (dragMode === "playhead") {
      video.currentTime = t;
      updateTimelineUI();
    }
  });
  videoLane.addEventListener("pointerup", () => { dragMode = null; });

  $("nleRuler").addEventListener("pointerdown", (e) => {
    video.currentTime = timeAtX($("nleRuler"), e.clientX);
    updateTimelineUI();
  });

  // Playback events
  function updatePlayIcons() {
    const playing = !video.paused && !video.ended;
    $("iconPlay").classList.toggle("hidden", playing);
    $("iconPause").classList.toggle("hidden", !playing);
    $("videoStage").classList.toggle("paused", !playing);
  }

  function togglePlay() {
    if (!state.activeClip) return;
    if (audioCtx && audioCtx.state === "suspended") audioCtx.resume();
    if (video.paused) {
      if (video.currentTime < state.trimStart || video.currentTime >= state.trimEnd - 0.05)
        video.currentTime = state.trimStart;
      video.play().catch(() => {});
    } else {
      video.pause();
    }
  }

  video.addEventListener("play", () => {
    updatePlayIcons();
    if (audioCtx && audioCtx.state === "suspended") audioCtx.resume();
    syncAudioPlayers(true);
    for (const p of liveTrackPlayers) p.el.play().catch(() => {});
  });
  video.addEventListener("pause", () => {
    updatePlayIcons();
    for (const p of liveTrackPlayers) p.el.pause();
  });
  video.addEventListener("seeked", () => { syncAudioPlayers(true); applyLiveAudioGains(); });
  video.addEventListener("loadedmetadata", () => {
    if (!state.activeClip) return;
    const d = getClipDuration();
    if (state.trimEnd > d || state.trimEnd <= 0.5) state.trimEnd = d;
    renderRuler();
    updateCropOverlay();
    updateTimelineUI();
    requestCompressionPlan();
  });
  video.addEventListener("timeupdate", () => {
    if (!state.activeClip) return;
    const ct = video.currentTime || 0;
    // If multi-segment cuts exist, skip deleted middle gaps automatically during playback!
    if (state.keepSegments.length > 1 && !video.paused) {
      const inAny = state.keepSegments.some((s) => ct >= s.start - 0.04 && ct <= s.end);
      if (!inAny) {
        const nextSeg = state.keepSegments.find((s) => s.start > ct);
        if (nextSeg) {
          video.currentTime = nextSeg.start;
          syncAudioPlayers(true);
        } else if (state.loopTrim) {
          video.currentTime = state.keepSegments[0].start;
          syncAudioPlayers(true);
        } else {
          video.pause();
        }
      }
    } else if (ct >= state.trimEnd) {
      if (state.loopTrim) { video.currentTime = state.trimStart; syncAudioPlayers(true); }
      else { video.pause(); video.currentTime = state.trimEnd; }
    }
    syncAudioPlayers(false);
    applyLiveAudioGains();
    updateTimelineUI();
  });

  // Crop overlay & 9:16 Blur Background preview
  const ASPECT_MAP = { "9:16": 9 / 16, "1:1": 1, "4:5": 4 / 5 };
  function updateCropOverlay() {
    const ov = $("cropOverlay");
    const wrapper = $("videoWrapper");
    const blurBadge = $("blur916Badge");
    const isBlur916 = state.aspectRatio === "9:16-blur";

    wrapper?.classList.toggle("mode-916-blur", isBlur916);
    blurBadge?.classList.toggle("hidden", !isBlur916);

    const r = ASPECT_MAP[state.aspectRatio];
    if (!r || !state.activeClip || isBlur916) { ov.classList.add("hidden"); return; }
    ov.classList.remove("hidden");
    const srcR = (state.activeClip.width || 1920) / (state.activeClip.height || 1080);
    const boxW = Math.min(100, (r / srcR) * 100);
    const free = Math.max(0, 100 - boxW);
    const l = free * state.cropX;
    $("cropShadeLeft").style.width = `${l}%`;
    $("cropBox").style.width = `${boxW}%`;
    $("cropShadeRight").style.width = `${free - l}%`;
    $("cropBadge").textContent = state.aspectRatio;
  }

  // ==================== REGION BLUR / PIXELATE & TEXT OVERLAY ====================
  function addBlurBox() {
    if (!state.activeClip) return;
    const mode = $("optBlurMode")?.value || "blur";
    const offset = (state.blurRegions.length % 4) * 0.04;
    state.blurRegions.push({
      id: Math.random().toString(36).slice(2, 8),
      x: Math.min(0.65, 0.04 + offset),
      y: Math.min(0.68, 0.66 - offset),
      w: 0.28,
      h: 0.22,
      mode,
    });
    renderBlurBoxes();
    toast("Dodano strefę zamazania — przeciągnij ją na wideo", "success");
  }

  function renderBlurBoxes() {
    const layer = $("blurBoxesLayer");
    if (!layer) return;
    layer.innerHTML = "";
    const count = state.blurRegions.length;
    if ($("blurRegionsCount")) $("blurRegionsCount").textContent = `${count} ${count === 1 ? "strefa" : "stref"}`;
    $("btnClearBlurBoxes")?.classList.toggle("hidden", count === 0);
    $("blurHintLabel")?.classList.toggle("hidden", count === 0);

    for (const reg of state.blurRegions) {
      const box = document.createElement("div");
      box.className = `blur-box-overlay ${reg.mode === "pixelate" ? "mode-pixelate" : ""}`;
      box.style.left = `${(reg.x * 100).toFixed(2)}%`;
      box.style.top = `${(reg.y * 100).toFixed(2)}%`;
      box.style.width = `${(reg.w * 100).toFixed(2)}%`;
      box.style.height = `${(reg.h * 100).toFixed(2)}%`;
      box.innerHTML = `
        <span class="blur-box-tag">${reg.mode === "pixelate" ? "Mozaika" : "Blur"}</span>
        <button class="blur-box-del" type="button" title="Usuń strefę">✕</button>
        <div class="blur-box-resize" title="Zmień rozmiar"></div>
      `;

      box.querySelector(".blur-box-del").addEventListener("pointerdown", (e) => e.stopPropagation());
      box.querySelector(".blur-box-del").addEventListener("click", (e) => {
        e.stopPropagation();
        state.blurRegions = state.blurRegions.filter((x) => x.id !== reg.id);
        renderBlurBoxes();
      });

      const startBoxDrag = (isResize, e) => {
        e.stopPropagation();
        e.preventDefault();
        const lRect = layer.getBoundingClientRect();
        if (lRect.width < 20 || lRect.height < 20) return;
        const sx = e.clientX, sy = e.clientY;
        const x0 = reg.x, y0 = reg.y, w0 = reg.w, h0 = reg.h;

        const onMove = (ev) => {
          const dx = (ev.clientX - sx) / lRect.width;
          const dy = (ev.clientY - sy) / lRect.height;
          if (isResize) {
            reg.w = Math.min(1 - reg.x, Math.max(0.05, w0 + dx));
            reg.h = Math.min(1 - reg.y, Math.max(0.05, h0 + dy));
          } else {
            reg.x = Math.min(1 - reg.w, Math.max(0, x0 + dx));
            reg.y = Math.min(1 - reg.h, Math.max(0, y0 + dy));
          }
          box.style.left = `${(reg.x * 100).toFixed(2)}%`;
          box.style.top = `${(reg.y * 100).toFixed(2)}%`;
          box.style.width = `${(reg.w * 100).toFixed(2)}%`;
          box.style.height = `${(reg.h * 100).toFixed(2)}%`;
        };
        const onUp = () => {
          window.removeEventListener("pointermove", onMove);
          window.removeEventListener("pointerup", onUp);
        };
        window.addEventListener("pointermove", onMove);
        window.addEventListener("pointerup", onUp);
      };

      box.querySelector(".blur-box-resize").addEventListener("pointerdown", (e) => startBoxDrag(true, e));
      box.addEventListener("pointerdown", (e) => {
        if (e.target.closest(".blur-box-resize") || e.target.closest(".blur-box-del")) return;
        startBoxDrag(false, e);
      });
      box.addEventListener("click", (e) => e.stopPropagation());
      layer.appendChild(box);
    }
  }

  function updateTextOverlayPreview() {
    const el = $("textOverlayPreview");
    if (!el) return;
    const txt = (state.textOverlay.text || "").trim();
    el.classList.toggle("hidden", !txt);
    el.textContent = txt;
    el.className = `text-overlay-preview ${txt ? "" : "hidden"} pos-${state.textOverlay.position || "bottom"} sz-${state.textOverlay.size || "md"}`;
  }

  let cropDrag = false, cropStartX = 0, cropVal0 = 0.5;
  $("cropBox").addEventListener("pointerdown", (e) => {
    e.stopPropagation();
    cropDrag = true; cropStartX = e.clientX; cropVal0 = state.cropX;
    $("cropBox").setPointerCapture(e.pointerId);
  });
  $("cropBox").addEventListener("pointermove", (e) => {
    if (!cropDrag) return;
    const wRect = $("videoWrapper").getBoundingClientRect();
    const bRect = $("cropBox").getBoundingClientRect();
    const movable = Math.max(1, wRect.width - bRect.width);
    state.cropX = Math.min(1, Math.max(0, cropVal0 + (e.clientX - cropStartX) / movable));
    const pct = Math.round(state.cropX * 100);
    $("optCropX").value = String(pct);
    $("cropXLabel").textContent = `${pct}%`;
    updateCropOverlay();
  });
  $("cropBox").addEventListener("pointerup", () => { cropDrag = false; });

  // Segment Mutes & Partial Ducking (0% Mute OR 15%/25%/40%/60%/75% Attenuation)
  function addMuteSegment() {
    if (!state.activeClip) return;
    const total = getClipDuration();
    const cur = video.currentTime || state.trimStart;
    const s = Math.max(state.trimStart, Math.min(cur, total - 0.5));
    const e = Math.min(state.trimEnd, s + 3.0);
    state.muteSegments.push({
      id: Math.random().toString(36).slice(2, 8),
      start: Number(s.toFixed(1)),
      end: Number(Math.max(e, s + 0.5).toFixed(1)),
      track: null,
      volume: 0.25, // default gentle ducking 25%; user can set 0% for full mute
    });
    renderMuteSegments();
    updateTimelineUI();
    applyLiveAudioGains();
  }

  function renderMuteSegments() {
    const bar = $("muteSegmentsBar");
    const list = $("muteSegmentsList");
    list.innerHTML = "";
    bar.classList.toggle("hidden", state.muteSegments.length === 0);
    for (const seg of state.muteSegments) {
      if (typeof seg.volume !== "number") seg.volume = 0.0;
      const pill = document.createElement("div");
      pill.className = "mute-pill";
      const opts = [`<option value="all">Wszystkie</option>`]
        .concat(state.trackMix.map((t) => `<option value="${t.index}">${t.title}</option>`))
        .join("");
      const duckOpts = [
        [0, "0% (Wycisz)"],
        [0.15, "15% (Mocno cicho)"],
        [0.25, "25% (Przycisz)"],
        [0.4, "40% (Tło)"],
        [0.6, "60% (Lekko ciszej)"],
        [0.75, "75%"],
      ].map(([v, lbl]) => `<option value="${v}">${lbl}</option>`).join("");

      pill.innerHTML = `
        <input type="number" step="0.1" value="${seg.start}" data-f="start" />
        <span>–</span>
        <input type="number" step="0.1" value="${seg.end}" data-f="end" />
        <select class="track-sel">${opts}</select>
        <select class="duck-select" title="Poziom głośności w tym fragmencie">${duckOpts}</select>
        <button type="button" title="Usuń fragment">✕</button>
      `;
      const sel = pill.querySelector(".track-sel");
      const duckSel = pill.querySelector(".duck-select");
      sel.value = seg.track === null ? "all" : String(seg.track);
      duckSel.value = String(seg.volume);

      pill.querySelector('[data-f="start"]').addEventListener("change", (e) => {
        seg.start = Math.max(0, parseFloat(e.target.value) || 0);
        if (seg.end <= seg.start) seg.end = Number((seg.start + 0.5).toFixed(1));
        updateTimelineUI(); applyLiveAudioGains();
      });
      pill.querySelector('[data-f="end"]').addEventListener("change", (e) => {
        seg.end = Math.max(seg.start + 0.2, parseFloat(e.target.value) || seg.start + 1);
        updateTimelineUI(); applyLiveAudioGains();
      });
      sel.addEventListener("change", () => {
        seg.track = sel.value === "all" ? null : parseInt(sel.value, 10);
        updateTimelineUI(); applyLiveAudioGains();
      });
      duckSel.addEventListener("change", () => {
        seg.volume = parseFloat(duckSel.value);
        updateTimelineUI(); applyLiveAudioGains();
      });
      pill.querySelector("button").addEventListener("click", () => {
        pushUndo();
        state.muteSegments = state.muteSegments.filter((x) => x.id !== seg.id);
        renderMuteSegments(); updateTimelineUI(); applyLiveAudioGains();
      });
      list.appendChild(pill);
    }
  }

  // Compression Plan & Export
  function getTargetMb(forceUnlimited = false) {
    if (forceUnlimited) return 0;
    if (state.isCustomMb) {
      const v = parseFloat($("customMbInput").value);
      return Number.isFinite(v) ? Math.min(Math.max(v, 2), 500) : 10;
    }
    return state.targetMb;
  }

  function getExportPayload(forceUnlimited = false) {
    const rVal = $("optResolution").value;
    const fVal = $("optFps").value;
    return {
      clip_id: state.activeClip.id,
      start: Number(state.trimStart.toFixed(3)),
      end: Number(state.trimEnd.toFixed(3)),
      keep_segments: state.keepSegments.length > 1 ? state.keepSegments : null,
      target_mb: getTargetMb(forceUnlimited),
      output_format: state.outputFormat,
      video_codec: $("optCodec")?.value || state.videoCodec || "h264",
      speed: parseFloat($("optSpeed")?.value || "1") || 1.0,
      audio_fade_sec: $("optAudioFade")?.checked ? 0.25 : 0.0,
      keep_separate_tracks: Boolean($("optSeparateTracks")?.checked),
      aspect_ratio: state.aspectRatio,
      crop_x: Number(state.cropX.toFixed(3)),
      mute_audio: false,
      track_mix: state.trackMix.map((t) => ({ index: t.index, title: t.title, volume: t.volume, muted: Boolean(t.muted || t.hidden), denoise: Boolean(t.denoise) })),
      mute_segments: state.muteSegments.map((s) => ({ start: s.start, end: s.end, track: s.track, volume: typeof s.volume === "number" ? s.volume : 0.0 })),
      blur_regions: state.blurRegions.length > 0 ? state.blurRegions.map((b) => ({
        x: Number(b.x.toFixed(4)),
        y: Number(b.y.toFixed(4)),
        w: Number(b.w.toFixed(4)),
        h: Number(b.h.toFixed(4)),
        mode: b.mode || "blur",
      })) : null,
      text_overlay: (state.textOverlay.text || "").trim() ? {
        text: state.textOverlay.text.trim(),
        position: state.textOverlay.position || "bottom",
        size: state.textOverlay.size || "md",
      } : null,
      max_height: rVal === "auto" ? null : parseInt(rVal, 10),
      max_fps: fVal === "auto" ? null : parseInt(fVal, 10),
      copy_to_clipboard: $("optCopyClipboard").checked,
    };
  }

  function schedulePlan() { clearTimeout(planDebounce); planDebounce = setTimeout(requestCompressionPlan, 80); }

  async function requestCompressionPlan() {
    if (!state.activeClip) return;
    const opts = getExportPayload(false);
    const fmt = opts.output_format.toUpperCase();
    $("btnDiscordLabel").textContent = opts.output_format === "gif"
      ? "Eksportuj GIF"
      : opts.target_mb > 0 ? `Pod Discorda (${opts.target_mb} MB)` : `Eksportuj ${fmt}`;

    try {
      const p = await api("/api/plan", { method: "POST", body: JSON.stringify(opts) });
      $("planRes").textContent = `${p.out_width}×${p.out_height} @ ${p.out_fps}fps`;
      $("planBitrate").textContent = p.output_format === "gif" ? "GIF 256" : `${p.video_kbps}k / ${p.audio_kbps}k`;
      $("planEncoder").textContent = p.encoder === "h264_nvenc" ? "GPU NVENC" : p.encoder;
    } catch {}
  }

  async function runExport(forceUnlimited = false) {
    if (!state.activeClip || state.compressing) return;
    state.compressing = true;
    video.pause();
    $("btnCompressDiscord").disabled = true;
    $("resultBox").classList.add("hidden");
    $("progressBox").classList.remove("hidden");
    $("progressStage").textContent = "Uruchamianie FFmpeg...";
    $("progressPct").textContent = "5%";
    $("progressBar").style.width = "5%";

    try {
      const data = await api("/api/compress", { method: "POST", body: JSON.stringify(getExportPayload(forceUnlimited)) });
      $("progressBar").style.width = "100%";
      $("progressPct").textContent = "100%";
      const exp = data.export;
      state.lastResultPath = exp.output_path;
      state.history = data.history || state.history;
      renderHistory();
      $("historyCount").textContent = String(state.history.length);

      $("resultBox").classList.remove("hidden");
      $("shareUrlRow")?.classList.add("hidden");
      $("resultTitle").textContent = data.copied_to_clipboard
        ? `Gotowe w ${exp.elapsed_sec} s — skopiowano (Ctrl+V)`
        : `Zapisano w ${exp.elapsed_sec} s`;
      $("resultStats").textContent = `${exp.size_mb} MB • ${exp.resolution} • ${(exp.format || "mp4").toUpperCase()}`;
      toast(data.copied_to_clipboard ? `Skopiowano (${exp.size_mb} MB) — wklej Ctrl+V na Discordzie` : `Zapisano ${exp.filename}`, "success");
    } catch (e) {
      toast(`Błąd eksportu: ${e.message}`, "error");
      $("progressBox").classList.add("hidden");
    } finally {
      state.compressing = false;
      $("btnCompressDiscord").disabled = false;
    }
  }

  async function shareClipFile(target, opts = {}) {
    try {
      toast(target === "webhook" ? "Wysyłanie na Discord Webhook..." : "Wysyłanie na Catbox.moe (do 200 MB)...");
      const r = await api("/api/share/upload", {
        method: "POST",
        body: JSON.stringify({ target, ...opts }),
      });
      if (target === "catbox" && r.url) {
        if ($("shareUrlRow") && $("shareUrlInput") && state.view === "editor") {
          $("shareUrlInput").value = r.url;
          $("shareUrlRow").classList.remove("hidden");
        }
        toast(`Link Catbox skopiowany do schowka: ${r.url}`, "success");
      } else if (target === "webhook") {
        toast(r.used_catbox
          ? "Wysłano na Discord Webhook (plik >10 MB udostępniony automatycznie przez link Catbox)!"
          : "Wysłano klip bezpośrednio na Discord Webhook!", "success");
      }
      return r;
    } catch (e) {
      toast(e.message, "error");
      return null;
    }
  }

  function updateVoiceUI(vst) {
    if (!vst) return;
    state.voiceState = vst;
    const isPl = (vst.language || "pl") === "pl";
    const langLabel = isPl ? "Polski (50 MB)" : "English (39 MB)";

    let badgeTxt = "Wyłączone";
    let badgeCls = "";
    if (vst.downloading) {
      badgeTxt = `Pobieranie ${Math.round(vst.download_percent || 0)}%`;
      badgeCls = "warn";
    } else if (vst.test_mode && vst.listening) {
      badgeTxt = "Test mikrofonu LIVE";
      badgeCls = "active";
    } else if (vst.listening) {
      badgeTxt = "Nasłuchuje LIVE";
      badgeCls = "active";
    } else if (vst.enabled && !vst.model_installed) {
      badgeTxt = "Wymaga modelu";
      badgeCls = "warn";
    } else if (vst.enabled) {
      badgeTxt = "Gotowe (z Replay)";
      badgeCls = "active";
    }

    for (const id of ["recVoiceStatusBadge", "cfgVoiceStatusBadge"]) {
      const b = $(id);
      if (!b) continue;
      b.textContent = badgeTxt;
      b.className = `voice-status-badge ${badgeCls}`;
    }

    if ($("cfgVoiceModelTitle")) $("cfgVoiceModelTitle").textContent = `Model głosowy offline: ${langLabel}`;
    if ($("cfgVoiceModelStatus")) {
      if (vst.error) $("cfgVoiceModelStatus").textContent = vst.error;
      else if (vst.downloading) $("cfgVoiceModelStatus").textContent = vst.download_stage || "Pobieranie...";
      else if (vst.model_installed) $("cfgVoiceModelStatus").textContent = "Zainstalowany lokalnie (100% offline, 0% CPU w ciszy)";
      else $("cfgVoiceModelStatus").textContent = "Nie pobrano jeszcze — jednorazowe pobranie, działa 100% offline";
    }
    if ($("btnVoiceDownloadModel")) {
      $("btnVoiceDownloadModel").classList.toggle("hidden", Boolean(vst.model_installed && !vst.downloading));
      $("btnVoiceDownloadModel").disabled = Boolean(vst.downloading);
      $("btnVoiceDownloadModel").textContent = vst.downloading ? "Pobieranie..." : `Pobierz model (${isPl ? "50 MB" : "39 MB"})`;
    }
    $("voiceDownloadProgressBox")?.classList.toggle("hidden", !vst.downloading);

    const testing = Boolean(vst.test_mode);
    if ($("btnVoiceTestMic")) $("btnVoiceTestMic").textContent = testing ? "Zatrzymaj test" : "Testuj mikrofon";
    if ($("btnRecVoiceTest")) $("btnRecVoiceTest").textContent = testing ? "Stop test" : "Testuj głos";
    $("voiceLiveHeardBox")?.classList.toggle("hidden", !testing);
    $("recVoiceHeardLine")?.classList.toggle("hidden", !testing);
  }

  async function ensureVoiceModelThen(lang, onReady) {
    const targetLang = lang || $("cfgVoiceLang")?.value || state.voiceState?.language || "pl";
    const installedMap = state.voiceState?.models_installed || {};
    const already = targetLang === "en" ? Boolean(installedMap.en) : Boolean(installedMap.pl);
    if (already) {
      if (onReady) await onReady();
      return true;
    }
    toast(`Pobieranie modelu głosowego offline (${targetLang === "en" ? "English 39 MB" : "Polski 50 MB"})...`);
    $("voiceDownloadProgressBox")?.classList.remove("hidden");
    try {
      const r = await api("/api/voice/download-model", { method: "POST", body: JSON.stringify({ language: targetLang }) });
      if (r.state) updateVoiceUI(r.state);
      toast("Model głosowy gotowy offline!", "success");
      if (onReady) await onReady();
      return true;
    } catch (e) {
      toast(`Błąd pobierania modelu: ${e.message}`, "error");
      return false;
    }
  }

  async function toggleVoiceClipEnabled(checked) {
    if ($("cfgVoiceClipEnabled")) $("cfgVoiceClipEnabled").checked = checked;
    if ($("recVoiceClipEnabled")) $("recVoiceClipEnabled").checked = checked;
    await updateConfig({ recorder: { voice_clip_enabled: checked } });
    if (checked) {
      const lang = $("cfgVoiceLang")?.value || state.voiceState?.language || "pl";
      await ensureVoiceModelThen(lang, async () => {
        const st = await api("/api/voice/status");
        updateVoiceUI(st);
      });
    }
  }

  async function toggleVoiceTestMode() {
    const next = !state.voiceState?.test_mode;
    if (next) {
      const lang = $("cfgVoiceLang")?.value || state.voiceState?.language || "pl";
      const ok = await ensureVoiceModelThen(lang);
      if (!ok) return;
    }
    try {
      const r = await api("/api/voice/test", { method: "POST", body: JSON.stringify({ enabled: next }) });
      if (r.state) updateVoiceUI(r.state);
      if (next) toast("Test głosu aktywny — powiedz swoją frazę (np. „klipuj”) do mikrofonu!", "info");
    } catch (e) {
      toast(e.message, "error");
    }
  }

  function renderGameProfiles() {
    const list = $("gameProfilesList");
    if (!list) return;
    list.innerHTML = "";
    if (!state.gameProfiles.length) {
      list.innerHTML = `<div class="tiny-label">Brak profili per-gra — aktywne są ustawienia globalne nagrywania.</div>`;
      return;
    }
    state.gameProfiles.forEach((p, idx) => {
      const row = document.createElement("div");
      row.className = "gp-item";
      const qLabels = { low: "Oszczędne", medium: "Zbalans.", high: "Wysokie", very_high: "B. wysokie", ultra: "Ultra" };
      row.innerHTML = `
        <div class="gp-item-info">
          <strong></strong>
          <span>${p.resolution || "1080p"} • ${p.fps || 60} FPS • ${qLabels[p.quality] || p.quality} • bufor ${fmtBuffer(p.buffer_seconds || 60)}${p.mute_media ? " • bez Spotify/muzyki" : ""}</span>
        </div>
        <button class="btn-danger btn-xs" type="button">Usuń</button>
      `;
      row.querySelector("strong").textContent = p.game_name;
      row.querySelector("button").addEventListener("click", async () => {
        state.gameProfiles.splice(idx, 1);
        renderGameProfiles();
        await updateConfig({ game_profiles: state.gameProfiles });
        toast(`Usunięto profil dla „${p.game_name}”`);
      });
      list.appendChild(row);
    });
  }

  // ==================== SETTINGS & HISTORY ====================
  function openModal(id) { $(id).classList.remove("hidden"); }
  function closeModal(id) { $(id).classList.add("hidden"); }

  function renderWatchedFolders() {
    const list = $("watchedFoldersList");
    list.innerHTML = "";
    for (const folder of state.status?.watch_folders || []) {
      const row = document.createElement("div");
      row.className = "folder-item";
      row.innerHTML = `<code></code><button class="btn-danger btn-xs" type="button">Usuń</button>`;
      row.querySelector("code").textContent = folder;
      row.querySelector("button").addEventListener("click", async () => {
        await api("/api/folders/remove", { method: "POST", body: JSON.stringify({ path: folder }) });
        await loadStatus();
        await loadLibrary(true);
      });
      list.appendChild(row);
    }
  }

  function renderHistory() {
    const list = $("historyList");
    list.innerHTML = "";
    if (!state.history.length) {
      list.innerHTML = `<div class="tiny-label">Brak wyeksportowanych klipów.</div>`;
      return;
    }
    for (const item of state.history) {
      const row = document.createElement("div");
      row.className = "history-item";
      row.innerHTML = `
        <div class="history-info">
          <strong></strong>
          <span>${item.game_name} • ${item.size_mb} MB • ${item.duration}s • ${item.resolution}</span>
        </div>
        <div class="history-actions">
          <button class="btn-primary btn-xs" data-copy type="button">Kopiuj (Ctrl+V)</button>
          <button class="btn-secondary btn-xs" data-reveal type="button">Folder</button>
        </div>
      `;
      row.querySelector("strong").textContent = item.filename;
      row.querySelector("[data-copy]").addEventListener("click", async () => {
        await api("/api/clipboard/copy", { method: "POST", body: JSON.stringify({ path: item.output_path }) });
        toast("Skopiowano do schowka (Ctrl+V)", "success");
      });
      row.querySelector("[data-reveal]").addEventListener("click", () => {
        api("/api/explorer/reveal", { method: "POST", body: JSON.stringify({ path: item.output_path }) }).catch(() => {});
      });
      list.appendChild(row);
    }
  }

  async function saveClipMetadata() {
    if (!state.activeClip) return;
    const title = $("metaTitleInput").value.trim();
    const desc = $("metaDescInput").value.trim();
    const game = $("metaGameInput").value.trim();
    await api(`/api/clips/${state.activeClip.id}/meta`, {
      method: "PATCH",
      body: JSON.stringify({
        custom_title: title,
        description: desc,
        game_override: game !== state.activeClip.game_name ? game : undefined,
      }),
    });
    await loadLibrary(true);
    toast("Zapisano szczegóły klipu", "success");
  }

  // ==================== EVENT WIRING ====================
  $("navAllClips").addEventListener("click", () => { state.navFilter = "all"; setView("gallery"); renderGallery(); });
  $("navFavorites").addEventListener("click", () => { state.navFilter = "favorites"; setView("gallery"); renderGallery(); });
  $("navRecorder").addEventListener("click", () => setView("recorder"));
  $("btnEmptyGoRecorder").addEventListener("click", () => setView("recorder"));

  // Settings triggers (sidebar + gallery topbar + editor topbar — works in fullscreen!)
  ["btnOpenSettings", "btnTopSettings", "btnEditorSettings", "btnEmptyOpenSettings"].forEach((id) => {
    $(id)?.addEventListener("click", (e) => {
      e.stopPropagation();
      loadStatus();
      openModal("settingsModal");
    });
  });

  $("btnOpenHistory").addEventListener("click", () => openModal("historyModal"));
  $("btnRescan").addEventListener("click", async () => {
    toast("Odświeżanie biblioteki...");
    await api("/api/rescan", { method: "POST" });
    await loadLibrary(true);
    toast(`Zindeksowano ${state.clips.length} klipów`, "success");
  });

  $("searchInput").addEventListener("input", (e) => { state.searchQuery = e.target.value; renderGallery(); });
  $("sourceFilterPills").addEventListener("click", (e) => {
    const b = e.target.closest(".seg-sm");
    if (!b) return;
    state.sourceFilter = b.dataset.source;
    document.querySelectorAll("#sourceFilterPills .seg-sm").forEach((x) => x.classList.toggle("active", x === b));
    renderGallery();
  });
  $("sortSelect").addEventListener("change", (e) => { state.sortBy = e.target.value; renderGallery(); });
  $("galleryViewModeBtns")?.addEventListener("click", (e) => {
    const b = e.target.closest(".seg-sm");
    if (!b) return;
    state.galleryViewMode = b.dataset.view || "grid";
    document.querySelectorAll("#galleryViewModeBtns .seg-sm").forEach((x) => x.classList.toggle("active", x === b));
    renderGallery();
  });

  // Custom folders
  $("btnNewUserFolder").addEventListener("click", () => { $("newFolderName").value = ""; openModal("newFolderModal"); setTimeout(() => $("newFolderName").focus(), 40); });
  $("btnCreateFolderConfirm").addEventListener("click", async () => {
    const name = $("newFolderName").value.trim();
    if (!name) return;
    await api("/api/user-folders", { method: "POST", body: JSON.stringify({ name }) });
    closeModal("newFolderModal");
    await loadLibrary(true);
    toast(`Utworzono folder „${name}”`, "success");
  });

  // Recorder events
  $("recPickerTabs").addEventListener("click", (e) => {
    const b = e.target.closest(".picker-tab");
    if (!b) return;
    state.recPickerTab = b.dataset.tab;
    updatePickerTabsUI();
    renderSourcePreviews();
  });
  $("btnRefreshRecSources").addEventListener("click", loadRecorderSources);
  $("recQualityPills").addEventListener("click", (e) => { const b = e.target.closest(".seg-q"); if (b) setRecQuality(b.dataset.q); });
  $("recBufferSlider").addEventListener("input", (e) => setRecBufferSec(e.target.value));
  $("recBufferChips").addEventListener("click", (e) => { const c = e.target.closest(".chip"); if (c) setRecBufferSec(c.dataset.sec); });
  $("recAutoApps").addEventListener("change", renderAudioAppsList);

  $("btnStartReplay").addEventListener("click", async () => {
    try {
      const r = await api("/api/recorder/start", { method: "POST", body: JSON.stringify({ mode: "replay", settings: collectRecorderSettings() }) });
      updateRecorderUI(r.state);
      toast("Bufor Replay uruchomiony", "success");
    } catch (e) { toast(e.message, "error"); }
  });
  $("btnStartDirect").addEventListener("click", async () => {
    try {
      const r = await api("/api/recorder/start", { method: "POST", body: JSON.stringify({ mode: "recording", settings: collectRecorderSettings() }) });
      updateRecorderUI(r.state);
      toast("Nagrywanie rozpoczęte", "success");
    } catch (e) { toast(e.message, "error"); }
  });
  async function saveReplayNow() {
    try {
      const r = await api("/api/recorder/save-replay", { method: "POST", body: JSON.stringify({}) });
      toast(`Zapisano klip: ${r.filename}`, "success");
    } catch (e) { toast(e.message, "error"); }
  }
  $("btnSaveReplayNow").addEventListener("click", saveReplayNow);
  $("btnPillSaveReplay").addEventListener("click", saveReplayNow);
  $("btnStopRecorder").addEventListener("click", async () => {
    const r = await api("/api/recorder/stop", { method: "POST" });
    updateRecorderUI(r.state);
    toast("Nagrywanie zatrzymane");
  });
  $("btnAddLiveMarker")?.addEventListener("click", async () => {
    try {
      const r = await api("/api/recorder/marker", { method: "POST" });
      if (r.ok) toast(`Dodano marker #${r.markers_count} na osi czasu`, "success");
    } catch (e) { toast(e.message, "error"); }
  });

  // Bulk gallery actions
  $("btnBulkClear")?.addEventListener("click", () => {
    state.selectedClipIds.clear();
    state.lastSelectedIdx = -1;
    renderGallery();
  });
  $("btnBulkDelete")?.addEventListener("click", async () => {
    const ids = Array.from(state.selectedClipIds);
    if (!ids.length) return;
    try {
      const r = await api("/api/clips/bulk-delete", { method: "POST", body: JSON.stringify({ clip_ids: ids }) });
      state.selectedClipIds.clear();
      await loadLibrary(true);
      toast(`Przeniesiono ${r.deleted} klipów do Kosza Windows`, "success");
    } catch (e) { toast(e.message, "error"); }
  });
  $("bulkFolderSelect")?.addEventListener("change", async (e) => {
    const val = e.target.value;
    if (!val) return;
    const ids = Array.from(state.selectedClipIds);
    if (!ids.length) return;
    try {
      await api("/api/clips/bulk-meta", { method: "POST", body: JSON.stringify({ clip_ids: ids, folder_id: val === "__none__" ? null : val }) });
      state.selectedClipIds.clear();
      await loadLibrary(true);
      toast(`Zaktualizowano folder dla ${ids.length} klipów`, "success");
    } catch (err) { toast(err.message, "error"); }
  });
  $("btnBulkOptimize")?.addEventListener("click", async () => {
    const ids = Array.from(state.selectedClipIds);
    if (!ids.length) return;
    toast(`Optymalizacja ${ids.length} klipów do AV1/HEVC + Opus (zachowanie osobnych ścieżek)...`);
    $("btnBulkOptimize").disabled = true;
    try {
      const r = await api("/api/clips/optimize", { method: "POST", body: JSON.stringify({ clip_ids: ids, delete_original: true }) });
      state.selectedClipIds.clear();
      await loadLibrary(true);
      await loadCacheStats();
      toast(r.optimized > 0
        ? `Zoptymalizowano ${r.optimized} klipów (${r.old_mb} MB → ${r.new_mb} MB, oszczędzono ${r.saved_mb} MB!)`
        : "Wybrane klipy są już dobrze skompresowane", "success");
    } catch (e) { toast(`Błąd optymalizacji: ${e.message}`, "error"); }
    finally { $("btnBulkOptimize").disabled = false; }
  });
  $("btnBulkMerge")?.addEventListener("click", async () => {
    const ids = Array.from(state.selectedClipIds);
    if (ids.length < 2) return;
    toast(`Sklejanie kompilacji z ${ids.length} klipów (NVENC)...`);
    $("btnBulkMerge").disabled = true;
    try {
      const r = await api("/api/clips/merge", { method: "POST", body: JSON.stringify({ clip_ids: ids }) });
      state.selectedClipIds.clear();
      await loadLibrary(true);
      toast(`Utworzono kompilację: ${r.filename} (${r.size_mb} MB w ${r.elapsed_sec}s)`, "success");
    } catch (e) { toast(`Błąd sklejania: ${e.message}`, "error"); }
    finally { $("btnBulkMerge").disabled = false; }
  });

  // Editor events
  $("btnBackToGallery").addEventListener("click", () => setView("gallery"));
  $("btnCloseEditorX").addEventListener("click", () => setView("gallery"));
  $("btnRevealOriginal").addEventListener("click", () => {
    if (state.activeClip) api("/api/explorer/reveal", { method: "POST", body: JSON.stringify({ path: state.activeClip.path }) }).catch(() => {});
  });
  $("btnPlayPause").addEventListener("click", togglePlay);
  $("videoStage").addEventListener("click", (e) => {
    if (!e.target.closest(".crop-box") && !e.target.closest(".blur-box-overlay")) togglePlay();
  });
  $("btnUndoEdit")?.addEventListener("click", undoEdit);
  $("btnRedoEdit")?.addEventListener("click", redoEdit);
  $("btnFrameBack")?.addEventListener("click", () => {
    const step = 1 / Math.max(state.activeClip?.fps || 60, 24);
    video.pause();
    video.currentTime = Math.max(0, (video.currentTime || 0) - step);
    updateTimelineUI();
  });
  $("btnFrameFwd")?.addEventListener("click", () => {
    const step = 1 / Math.max(state.activeClip?.fps || 60, 24);
    video.pause();
    video.currentTime = Math.min(getClipDuration(), (video.currentTime || 0) + step);
    updateTimelineUI();
  });
  $("btnStepBack").addEventListener("click", () => { video.currentTime = Math.max(0, video.currentTime - 1); updateTimelineUI(); });
  $("btnStepFwd").addEventListener("click", () => { video.currentTime = Math.min(getClipDuration(), video.currentTime + 1); updateTimelineUI(); });
  $("btnSetIn").addEventListener("click", () => { pushUndo(); state.trimStart = Math.min(video.currentTime, state.trimEnd - 0.5); state.keepSegments = []; updateTimelineUI(); schedulePlan(); });
  $("btnSetOut").addEventListener("click", () => { pushUndo(); state.trimEnd = Math.max(video.currentTime, state.trimStart + 0.5); state.keepSegments = []; updateTimelineUI(); schedulePlan(); });
  $("btnSplitSegment")?.addEventListener("click", splitAtPlayhead);
  $("btnLoopTrim").addEventListener("click", () => { state.loopTrim = !state.loopTrim; $("btnLoopTrim").classList.toggle("active", state.loopTrim); });
  $("btnAddMuteSegment").addEventListener("click", () => { pushUndo(); addMuteSegment(); });
  $("btnZoomIn")?.addEventListener("click", () => setTimelineZoom(state.timelineZoom * 1.5));
  $("btnZoomOut")?.addEventListener("click", () => setTimelineZoom(state.timelineZoom / 1.5));
  $("nleTracksWrap")?.addEventListener("wheel", (e) => {
    if (e.ctrlKey) {
      e.preventDefault();
      setTimelineZoom(e.deltaY < 0 ? state.timelineZoom * 1.35 : state.timelineZoom / 1.35);
    }
  }, { passive: false });
  $("masterVolSlider")?.addEventListener("input", (e) => {
    state.masterVolume = parseInt(e.target.value, 10) / 100;
    applyLiveAudioGains();
  });
  $("btnCaptureFrame")?.addEventListener("click", async () => {
    if (!state.activeClip) return;
    try {
      const r = await api(`/api/clips/${state.activeClip.id}/frame`, {
        method: "POST",
        body: JSON.stringify({ time: video.currentTime || 0, aspect_ratio: state.aspectRatio, crop_x: state.cropX }),
      });
      toast(r.copied ? "Zrzut klatki PNG skopiowany do schowka (Ctrl+V)" : "Zapisano klatkę PNG", "success");
    } catch (e) { toast(`Błąd zrzutu klatki: ${e.message}`, "error"); }
  });
  $("btnLosslessTrim")?.addEventListener("click", async () => {
    if (!state.activeClip) return;
    const delOrig = Boolean($("optLosslessDelOrig")?.checked);
    $("btnLosslessTrim").disabled = true;
    try {
      const r = await api("/api/clips/lossless-trim", {
        method: "POST",
        body: JSON.stringify({
          clip_id: state.activeClip.id,
          start: state.trimStart,
          end: state.trimEnd,
          keep_segments: state.keepSegments.length > 1 ? state.keepSegments : null,
          delete_original: delOrig,
        }),
      });
      await loadLibrary(true);
      toast(`Bezstratnie przycięto w ${r.elapsed_sec}s (${r.size_mb} MB)${delOrig ? " — oryginał przeniesiony do Kosza" : ""}`, "success");
      if (delOrig) setView("gallery");
    } catch (e) { toast(e.message, "error"); }
    finally { $("btnLosslessTrim").disabled = false; }
  });

  // Hover-Resizable NLE Timeline Splitter
  (() => {
    const splitter = $("nleResizeSplitter");
    const bottom = $("nleBottom");
    if (!splitter || !bottom) return;
    let dragging = false, startY = 0, startH = 0;

    splitter.addEventListener("pointerdown", (e) => {
      e.preventDefault();
      dragging = true;
      startY = e.clientY;
      startH = bottom.getBoundingClientRect().height;
      splitter.classList.add("dragging");
      splitter.setPointerCapture(e.pointerId);
    });
    splitter.addEventListener("pointermove", (e) => {
      if (!dragging) return;
      const dy = startY - e.clientY;
      const maxH = Math.round(window.innerHeight * 0.72);
      const nextH = Math.min(maxH, Math.max(150, startH + dy));
      bottom.style.height = `${nextH}px`;
      bottom.style.maxHeight = `${nextH}px`;
      redrawAllWaveforms();
    });
    splitter.addEventListener("pointerup", () => {
      dragging = false;
      splitter.classList.remove("dragging");
      redrawAllWaveforms();
    });
    splitter.addEventListener("dblclick", () => {
      bottom.style.height = "";
      bottom.style.maxHeight = "";
      requestAnimationFrame(() => redrawAllWaveforms());
    });
  })();

  // Grouped Mixer, Track Height & Restore Hidden Tracks buttons
  $("btnToggleGroupedMixer")?.addEventListener("click", () => {
    state.groupedAudioMixer = !state.groupedAudioMixer;
    $("btnToggleGroupedMixer").classList.toggle("active", state.groupedAudioMixer);
    if ($("cfgGroupedAudioMixer")) $("cfgGroupedAudioMixer").checked = state.groupedAudioMixer;
    updateConfig({ grouped_audio_mixer: state.groupedAudioMixer });
    renderAudioLanes();
    toast(state.groupedAudioMixer ? "Widok uproszczony: Game / Chat / Mic (kliknij ▸ aby rozwinąć apki)" : "Widok szczegółowy: wszystkie ścieżki osobno");
  });

  $("btnCycleTrackHeight")?.addEventListener("click", () => {
    const order = ["compact", "normal", "tall"];
    const next = order[(order.indexOf(state.trackHeightMode) + 1) % order.length];
    state.trackHeightMode = next;
    renderAudioLanes();
    toast(`Wysokość ścieżek: ${next === "compact" ? "Kompaktowe" : next === "tall" ? "Duże" : "Standardowe"}`);
  });

  $("btnRestoreHiddenTracks")?.addEventListener("click", () => {
    pushUndo();
    for (const tr of state.trackMix) {
      if (tr.hidden) { tr.hidden = false; tr.muted = false; }
    }
    renderAudioLanes();
    applyLiveAudioGains();
    toast("Przywrócono ukryte ścieżki audio", "success");
  });

  // ==================== INTERACTIVE STORAGE QUOTA CLEANUP PROPOSAL ====================
  async function checkStorageQuota() {
    try {
      const st = await api("/api/storage/status");
      applyStorageQuotaUI(st);
    } catch {}
  }

  function applyStorageQuotaUI(st) {
    state.storageStatus = st;
    const banner = $("sidebarQuotaBanner");
    const sum = $("cfgStorageSummary");
    const usedGb = (st.total_bytes / (1024 * 1024 * 1024)).toFixed(2);
    if (sum) {
      sum.textContent = st.quota_gb > 0
        ? `Zajęte przez nagrania: ${usedGb} GB / ${st.quota_gb} GB${st.exceeded ? " (przekroczono limit!)" : ""}`
        : `Zajęte przez nagrania: ${usedGb} GB (brak limitu)`;
    }
    if (banner) {
      const show = Boolean(st.exceeded && (st.suggestions || []).length > 0 && (state.status?.storage_quota_mode || "ask") === "ask");
      banner.classList.toggle("hidden", !show);
      if (show && $("sidebarQuotaTitle")) {
        $("sidebarQuotaTitle").textContent = `Limit dysku: ${usedGb} / ${st.quota_gb} GB`;
      }
    }
  }

  function openStorageCleanupModal() {
    const st = state.storageStatus;
    if (!st || !(st.suggestions || []).length) {
      toast("Brak klipów przekraczających limit miejsca na dysku.", "success");
      return;
    }
    state.cleanupSelectedIds = new Set(st.suggestions.map((c) => c.id));
    renderCleanupModalList();
    openModal("storageCleanupModal");
  }

  function renderCleanupModalList() {
    const st = state.storageStatus;
    if (!st) return;
    const listEl = $("cleanupSuggestionsList");
    listEl.innerHTML = "";

    const usedGb = st.total_bytes / (1024 * 1024 * 1024);
    let selBytes = 0;
    for (const c of st.suggestions || []) {
      if (state.cleanupSelectedIds.has(c.id)) selBytes += c.size || 0;
    }
    const afterGb = Math.max(0, (st.total_bytes - selBytes) / (1024 * 1024 * 1024));
    $("cleanupUsageHeading").textContent = `Zajętość nagrań: ${usedGb.toFixed(2)} GB / ${st.quota_gb} GB`;
    $("cleanupProjectedLabel").textContent = `Po czyszczeniu: ${afterGb.toFixed(2)} GB`;
    const confirmBtn = $("btnConfirmStorageCleanup");
    confirmBtn.disabled = state.cleanupSelectedIds.size === 0;
    confirmBtn.textContent = state.cleanupSelectedIds.size > 0
      ? `Przenieś zaznaczone (${state.cleanupSelectedIds.size}) do Kosza — zwolnisz ${fmtBytes(selBytes)}`
      : "Nie zaznaczono żadnych klipów";

    for (const c of st.suggestions || []) {
      const checked = state.cleanupSelectedIds.has(c.id);
      const row = document.createElement("div");
      row.className = "cleanup-item";
      row.innerHTML = `
        <input type="checkbox" ${checked ? "checked" : ""} />
        <img class="cleanup-thumb" src="/api/clips/${c.id}/thumb" alt="" />
        <div class="cleanup-meta">
          <strong></strong>
          <span>${c.game_name} • ${fmtDateShort(c.mtime)} • ${fmtMinSec(c.duration)} • ${fmtBytes(c.size)}</span>
        </div>
        <div class="cleanup-item-actions">
          <button class="btn-secondary btn-xs btn-keep-fav" type="button" title="Dodaj do Ulubionych — ten klip nigdy nie zostanie zaproponowany do usunięcia">⭐ Zachowaj</button>
          <button class="btn-secondary btn-xs btn-open-cl" type="button">Podgląd</button>
        </div>
      `;
      row.querySelector("strong").textContent = c.title;
      row.querySelector("input").addEventListener("change", (e) => {
        if (e.target.checked) state.cleanupSelectedIds.add(c.id);
        else state.cleanupSelectedIds.delete(c.id);
        renderCleanupModalList();
      });
      row.querySelector(".btn-keep-fav").addEventListener("click", async () => {
        await api(`/api/clips/${c.id}/meta`, { method: "PATCH", body: JSON.stringify({ favorite: true }) });
        state.cleanupSelectedIds.delete(c.id);
        st.suggestions = st.suggestions.filter((x) => x.id !== c.id);
        renderCleanupModalList();
        await loadLibrary(true);
        toast(`Dodano do Ulubionych — klip „${c.title}” jest bezpieczny`, "success");
      });
      row.querySelector(".btn-open-cl").addEventListener("click", () => {
        closeModal("storageCleanupModal");
        openClipById(c.id);
      });
      listEl.appendChild(row);
    }
  }

  // Cache & Disk Breakdown
  async function loadCacheStats() {
    try {
      const st = await api("/api/cache/stats");
      const el = $("cfgCacheBreakdown");
      const btn = $("btnClearSafeCache");
      if (el) {
        el.textContent = `Nagrania: ${fmtBytes(st.recordings_bytes)} • Eksporty: ${fmtBytes(st.exports_bytes)} • Cache ścieżek: ${fmtBytes(st.cache_tracks_bytes)} • Bufor/tmp: ${fmtBytes(st.cache_buffer_bytes + st.cache_frames_bytes)}`;
      }
      if (btn) {
        btn.textContent = st.cache_clearable_bytes > 1024 * 1024
          ? `Wyczyść cache (${fmtBytes(st.cache_clearable_bytes)})`
          : "Wyczyść cache";
      }
    } catch {}
  }

  $("btnClearSafeCache")?.addEventListener("click", async () => {
    $("btnClearSafeCache").disabled = true;
    try {
      const r = await api("/api/cache/clear", { method: "POST" });
      await loadCacheStats();
      toast(`Wyczyszczono pliki tymczasowe — zwolniono ${r.freed_mb} MB (nagrania nietknięte)`, "success");
    } catch (e) { toast(e.message, "error"); }
    finally { $("btnClearSafeCache").disabled = false; }
  });

  $("recVideoCodec")?.addEventListener("change", updateBufferEstimateUI);
  $("cfgAudioCodec")?.addEventListener("change", (e) => updateConfig({ recorder: { audio_codec: e.target.value } }));
  $("cfgStripSilentTracks")?.addEventListener("change", (e) => updateConfig({ recorder: { strip_silent_tracks: e.target.checked } }));

  $("btnOpenStorageCleanup")?.addEventListener("click", openStorageCleanupModal);
  $("btnCheckStorageNow")?.addEventListener("click", async () => {
    await checkStorageQuota();
    openStorageCleanupModal();
  });
  $("btnConfirmStorageCleanup")?.addEventListener("click", async () => {
    const ids = Array.from(state.cleanupSelectedIds);
    if (!ids.length) return;
    try {
      const r = await api("/api/clips/bulk-delete", { method: "POST", body: JSON.stringify({ clip_ids: ids }) });
      closeModal("storageCleanupModal");
      await loadLibrary(true);
      await checkStorageQuota();
      toast(`Przeniesiono ${r.deleted} klipów do Kosza Windows`, "success");
    } catch (e) { toast(e.message, "error"); }
  });

  document.querySelectorAll(".chip-xs").forEach((b) => {
    b.addEventListener("click", () => {
      if (!state.activeClip) return;
      const last = parseInt(b.dataset.last, 10);
      const total = getClipDuration();
      state.trimStart = last === 0 ? 0 : Math.max(0, total - last);
      state.trimEnd = total;
      video.currentTime = state.trimStart;
      updateTimelineUI();
      requestCompressionPlan();
    });
  });

  $("aspectCards").addEventListener("click", (e) => {
    const c = e.target.closest(".aspect-card");
    if (!c) return;
    state.aspectRatio = c.dataset.aspect;
    document.querySelectorAll("#aspectCards .aspect-card").forEach((x) => x.classList.toggle("active", x === c));
    $("cropSliderGroup").classList.toggle("hidden", state.aspectRatio === "original" || state.aspectRatio === "9:16-blur");
    updateCropOverlay();
    requestCompressionPlan();
  });

  // Blur / Pixelate & Text Overlay events
  $("btnAddBlurBox")?.addEventListener("click", addBlurBox);
  $("btnClearBlurBoxes")?.addEventListener("click", () => {
    state.blurRegions = [];
    renderBlurBoxes();
  });
  $("optBlurMode")?.addEventListener("change", (e) => {
    if (state.blurRegions.length > 0) {
      for (const r of state.blurRegions) r.mode = e.target.value;
      renderBlurBoxes();
    }
  });
  $("optOverlayText")?.addEventListener("input", (e) => {
    state.textOverlay.text = e.target.value;
    updateTextOverlayPreview();
  });
  $("optOverlayPos")?.addEventListener("change", (e) => {
    state.textOverlay.position = e.target.value;
    updateTextOverlayPreview();
  });
  $("optOverlaySize")?.addEventListener("change", (e) => {
    state.textOverlay.size = e.target.value;
    updateTextOverlayPreview();
  });

  // Audio / Discord Soundboard Export
  $("btnExportSoundboard")?.addEventListener("click", async () => {
    if (!state.activeClip) return;
    const rawFmt = $("optAudioExportFormat")?.value || "soundboard_mp3";
    const soundboardPreset = rawFmt.startsWith("soundboard_");
    const fmt = soundboardPreset ? rawFmt.replace("soundboard_", "") : rawFmt;
    const btn = $("btnExportSoundboard");
    btn.disabled = true;
    try {
      const r = await api("/api/clips/export-audio", {
        method: "POST",
        body: JSON.stringify({
          clip_id: state.activeClip.id,
          start: Number(state.trimStart.toFixed(3)),
          end: Number(state.trimEnd.toFixed(3)),
          format: fmt,
          soundboard_preset: soundboardPreset,
          speed: parseFloat($("optSpeed")?.value || "1") || 1.0,
          audio_fade_sec: $("optAudioFade")?.checked ? 0.15 : 0.0,
          track_mix: state.trackMix.map((t) => ({ index: t.index, title: t.title, volume: t.volume, muted: Boolean(t.muted || t.hidden), denoise: Boolean(t.denoise) })),
          mute_segments: state.muteSegments.map((s) => ({ start: s.start, end: s.end, track: s.track, volume: typeof s.volume === "number" ? s.volume : 0.0 })),
          copy_to_clipboard: true,
        }),
      });
      state.lastResultPath = r.output_path;
      $("resultBox").classList.remove("hidden");
      $("shareUrlRow")?.classList.add("hidden");
      $("resultTitle").textContent = soundboardPreset
        ? `Soundboard gotowy w ${r.elapsed_sec}s (${r.size_kb} KB ≤ 512 KB)`
        : `Audio wyeksportowane w ${r.elapsed_sec}s (${r.size_kb} KB)`;
      $("resultStats").textContent = `${r.filename} • ${r.duration}s • ${fmt.toUpperCase()}`;
      toast(r.copied_to_clipboard ? `Gotowe (${r.size_kb} KB) — plik audio skopiowany do schowka!` : `Zapisano ${r.filename}`, "success");
    } catch (e) {
      toast(`Błąd eksportu audio: ${e.message}`, "error");
    } finally {
      btn.disabled = false;
    }
  });

  // 1-Click Share Result (Catbox / Discord Webhook)
  $("btnShareCatbox")?.addEventListener("click", async () => {
    if (!state.lastResultPath) return;
    $("btnShareCatbox").disabled = true;
    try {
      await shareClipFile("catbox", {
        path: state.lastResultPath,
        game_name: state.activeClip?.game_name || "Clip Forge",
        title: state.activeClip?.title || "",
      });
    } finally { $("btnShareCatbox").disabled = false; }
  });
  $("btnShareWebhook")?.addEventListener("click", async () => {
    if (!state.lastResultPath) return;
    $("btnShareWebhook").disabled = true;
    try {
      await shareClipFile("webhook", {
        path: state.lastResultPath,
        game_name: state.activeClip?.game_name || "Clip Forge",
        title: state.activeClip?.title || "",
      });
    } finally { $("btnShareWebhook").disabled = false; }
  });
  $("btnCopyShareUrl")?.addEventListener("click", async () => {
    const val = $("shareUrlInput")?.value;
    if (!val) return;
    try {
      await navigator.clipboard.writeText(val);
      toast("Skopiowano link do schowka!", "success");
    } catch {
      $("shareUrlInput").select();
      document.execCommand("copy");
      toast("Skopiowano link do schowka!", "success");
    }
  });
  $("optCropX").addEventListener("input", (e) => {
    state.cropX = parseInt(e.target.value, 10) / 100;
    $("cropXLabel").textContent = `${e.target.value}%`;
    updateCropOverlay();
  });

  $("metaTitleInput").addEventListener("change", saveClipMetadata);
  $("metaDescInput").addEventListener("change", saveClipMetadata);
  $("metaGameInput").addEventListener("change", saveClipMetadata);
  $("btnEditorStar").addEventListener("click", async () => {
    if (!state.activeClip) return;
    const fav = !state.activeClip.favorite;
    state.activeClip.favorite = fav;
    $("btnEditorStar").classList.toggle("active", fav);
    await api(`/api/clips/${state.activeClip.id}/meta`, { method: "PATCH", body: JSON.stringify({ favorite: fav }) });
    await loadLibrary(true);
  });
  $("editorFolderSelect").addEventListener("change", async (e) => {
    if (!state.activeClip) return;
    await api(`/api/clips/${state.activeClip.id}/meta`, { method: "PATCH", body: JSON.stringify({ folder_id: e.target.value || null }) });
    await loadLibrary(true);
  });

  $("optFormat").addEventListener("change", (e) => {
    state.outputFormat = e.target.value;
    $("targetLimitGroup").classList.toggle("hidden", state.outputFormat === "gif");
    requestCompressionPlan();
  });
  $("optCodec")?.addEventListener("change", (e) => {
    state.videoCodec = e.target.value;
    requestCompressionPlan();
  });
  $("optSpeed")?.addEventListener("change", (e) => {
    state.exportSpeed = parseFloat(e.target.value) || 1.0;
    video.playbackRate = state.exportSpeed;
    for (const p of liveTrackPlayers) p.el.playbackRate = state.exportSpeed;
    updateTimelineUI();
    requestCompressionPlan();
  });
  $("optTargetPreset").addEventListener("change", (e) => {
    if (e.target.value === "custom") {
      state.isCustomMb = true;
      $("customMbRow").classList.remove("hidden");
    } else {
      state.isCustomMb = false;
      state.targetMb = parseFloat(e.target.value);
      $("customMbRow").classList.add("hidden");
    }
    requestCompressionPlan();
  });
  $("customMbInput").addEventListener("input", schedulePlan);
  $("optResolution").addEventListener("change", requestCompressionPlan);
  $("optFps").addEventListener("change", requestCompressionPlan);

  $("btnCompressDiscord").addEventListener("click", () => runExport(false));
  $("btnExportMaxQuality").addEventListener("click", () => runExport(true));
  $("btnRecopyResult").addEventListener("click", async () => {
    if (state.lastResultPath) {
      await api("/api/clipboard/copy", { method: "POST", body: JSON.stringify({ path: state.lastResultPath }) });
      toast("Skopiowano do schowka (Ctrl+V)", "success");
    }
  });
  $("btnRevealResult").addEventListener("click", () => {
    if (state.lastResultPath) api("/api/explorer/reveal", { method: "POST", body: JSON.stringify({ path: state.lastResultPath }) }).catch(() => {});
  });

  // Settings Modal controls
  async function updateConfig(patch) {
    const res = await api("/api/config", { method: "POST", body: JSON.stringify(patch) });
    applyTheme(res.config?.theme_preset || state.themePreset, res.accent_color);
    await loadStatus();
    if (state.activeClip) requestCompressionPlan();
  }

  $("themePresetGrid").addEventListener("click", (e) => {
    const c = e.target.closest(".theme-card");
    if (c) updateConfig({ theme_preset: c.dataset.themeId });
  });
  $("accentSwatches")?.addEventListener("click", (e) => {
    const b = e.target.closest("[data-accent]");
    if (!b) return;
    const val = b.dataset.accent;
    if (val === "theme") {
      updateAccentSwatchUI("theme", null);
      updateConfig({ accent_mode: "theme", sync_windhawk_accent: false });
    } else {
      updateAccentSwatchUI("custom", val);
      updateConfig({ accent_mode: "custom", accent_fallback: val, sync_windhawk_accent: false });
    }
  });
  $("cfgCustomAccent")?.addEventListener("input", (e) => {
    const hex = e.target.value;
    applyTheme(null, hex);
    updateAccentSwatchUI("custom", hex);
  });
  $("cfgCustomAccent")?.addEventListener("change", (e) => {
    updateConfig({ accent_mode: "custom", accent_fallback: e.target.value, sync_windhawk_accent: false });
  });
  $("cfgSurfaceBtns")?.addEventListener("click", (e) => {
    const b = e.target.closest(".seg-opt");
    if (b) { applyUiPrefs(null, null, null, b.dataset.v, null); updateConfig({ ui_surface: b.dataset.v }); }
  });
  $("cfgDensityBtns")?.addEventListener("click", (e) => {
    const b = e.target.closest(".seg-opt");
    if (b) { applyUiPrefs(b.dataset.v, null, null, null, null); updateConfig({ ui_density: b.dataset.v }); }
  });
  $("cfgCornersBtns")?.addEventListener("click", (e) => {
    const b = e.target.closest(".seg-opt");
    if (b) { applyUiPrefs(null, b.dataset.v, null, null, null); updateConfig({ ui_corners: b.dataset.v }); }
  });
  $("cfgScaleBtns")?.addEventListener("click", (e) => {
    const b = e.target.closest(".seg-opt");
    if (b) { const sc = parseInt(b.dataset.v, 10); applyUiPrefs(null, null, sc, null, null); updateConfig({ ui_scale: sc }); }
  });
  $("cfgCompactSidebar")?.addEventListener("change", (e) => {
    applyUiPrefs(null, null, null, null, e.target.checked);
    updateConfig({ sidebar_compact: e.target.checked });
  });

  $("btnCheckUpdates")?.addEventListener("click", async () => {
    const btn = $("btnCheckUpdates");
    btn.disabled = true;
    btn.textContent = "Sprawdzanie...";
    try {
      const upd = await api("/api/update/check");
      renderUpdateInfo(upd);
      toast(upd.update_available ? `Dostępna aktualizacja v${upd.latest_version}` : `Masz najnowszą wersję (v${upd.current_version})`, "success");
    } catch (e) {
      toast(`Błąd sprawdzania aktualizacji: ${e.message}`, "error");
    } finally {
      btn.disabled = false;
      btn.textContent = "Sprawdź teraz";
    }
  });

  async function triggerUpdateInstall() {
    openModal("settingsModal");
    $("updateProgressBox")?.classList.remove("hidden");
    try {
      await api("/api/update/install", { method: "POST" });
      toast("Uruchamianie instalatora aktualizacji...", "success");
    } catch (e) {
      toast(`Błąd pobierania aktualizacji: ${e.message}`, "error");
      $("updateProgressBox")?.classList.add("hidden");
    }
  }
  $("btnInstallUpdate")?.addEventListener("click", triggerUpdateInstall);
  $("btnSidebarInstallUpdate")?.addEventListener("click", triggerUpdateInstall);
  $("cfgSyncWindhawk").addEventListener("change", (e) => updateConfig({ sync_windhawk_accent: e.target.checked }));
  $("cfgToastNotif").addEventListener("change", (e) => updateConfig({ toast_notifications: e.target.checked }));
  $("cfgClipSound").addEventListener("change", (e) => updateConfig({ clip_sound_enabled: e.target.checked }));
  $("cfgStartWindows").addEventListener("change", (e) => updateConfig({ start_with_windows: e.target.checked }));
  $("cfgStartMinimized").addEventListener("change", (e) => updateConfig({ start_minimized_replay: e.target.checked }));
  $("cfgPreferNvenc").addEventListener("change", (e) => updateConfig({ prefer_nvenc: e.target.checked }));
  $("cfgPauseDrmPrivacy")?.addEventListener("change", (e) => updateConfig({ recorder: { pause_on_drm_privacy: e.target.checked } }));
  $("cfgDrmCustom")?.addEventListener("change", (e) => updateConfig({ recorder: { drm_custom_keywords: e.target.value } }));
  $("cfgDrmExcluded")?.addEventListener("change", (e) => updateConfig({ recorder: { drm_excluded_keywords: e.target.value } }));
  $("cfgBufferStorageMode")?.addEventListener("change", (e) => {
    state.bufferStorageMode = e.target.value;
    if ($("recBufferStorageMode")) $("recBufferStorageMode").value = e.target.value;
    updateBufferEstimateUI();
    updateConfig({ recorder: { buffer_storage_mode: e.target.value, ram_buffer: e.target.value !== "disk" } });
  });
  $("recBufferStorageMode")?.addEventListener("change", (e) => {
    state.bufferStorageMode = e.target.value;
    if ($("cfgBufferStorageMode")) $("cfgBufferStorageMode").value = e.target.value;
    updateBufferEstimateUI();
    updateConfig({ recorder: { buffer_storage_mode: e.target.value, ram_buffer: e.target.value !== "disk" } });
  });
  $("cfgRamLimitMb")?.addEventListener("change", (e) => {
    state.ramBufferLimitMb = parseInt(e.target.value, 10) || 512;
    updateBufferEstimateUI();
    updateConfig({ recorder: { ram_buffer_limit_mb: state.ramBufferLimitMb } });
  });
  $("btnPickBufferDir")?.addEventListener("click", async () => {
    try {
      const r = await api("/api/recorder/pick-buffer-dir", { method: "POST" });
      if (r.ok) {
        if ($("cfgDiskBufferDir")) $("cfgDiskBufferDir").textContent = r.path;
        toast(`Ustawiono folder bufora dyskowego: ${r.path}`, "success");
      }
    } catch (e) { toast(e.message, "error"); }
  });
  $("cfgGroupedAudioMixer")?.addEventListener("change", (e) => {
    state.groupedAudioMixer = e.target.checked;
    if ($("btnToggleGroupedMixer")) $("btnToggleGroupedMixer").classList.toggle("active", state.groupedAudioMixer);
    updateConfig({ grouped_audio_mixer: e.target.checked });
    if (state.view === "editor") renderAudioLanes();
  });
  $("cfgAutoDetectGame")?.addEventListener("change", (e) => updateConfig({ recorder: { auto_detect_game_name: e.target.checked } }));
  $("cfgAutoRecordGames")?.addEventListener("change", (e) => updateConfig({ recorder: { auto_record_games_only: e.target.checked } }));
  $("cfgDynamicAudio")?.addEventListener("change", (e) => updateConfig({ recorder: { dynamic_audio_refresh: e.target.checked } }));
  $("cfgMicLiveDenoise")?.addEventListener("change", (e) => {
    if ($("recMicLiveDenoise")) $("recMicLiveDenoise").checked = e.target.checked;
    updateConfig({ recorder: { mic_live_denoise: e.target.checked } });
  });
  $("recMicLiveDenoise")?.addEventListener("change", (e) => {
    if ($("cfgMicLiveDenoise")) $("cfgMicLiveDenoise").checked = e.target.checked;
    updateConfig({ recorder: { mic_live_denoise: e.target.checked } });
  });
  $("cfgDiscordWebhook")?.addEventListener("change", (e) => {
    updateConfig({ discord_webhook_url: e.target.value.trim() });
    toast("Zapisano adres Discord Webhooka", "success");
  });
  $("cfgCatboxHash")?.addEventListener("change", (e) => {
    updateConfig({ catbox_userhash: e.target.value.trim() });
    toast("Zapisano Catbox Userhash", "success");
  });
  $("btnAddGameProfile")?.addEventListener("click", async () => {
    const gName = ($("gpGameInput")?.value || "").trim();
    if (!gName) { toast("Wpisz lub wybierz nazwę gry", "error"); return; }
    const prof = {
      game_name: gName,
      resolution: $("gpResSelect")?.value || "1080p",
      fps: parseInt($("gpFpsSelect")?.value || "60", 10),
      quality: $("gpQualSelect")?.value || "high",
      buffer_seconds: parseInt($("gpBufSelect")?.value || "60", 10),
      mute_media: Boolean($("gpMuteMedia")?.checked),
    };
    const existingIdx = state.gameProfiles.findIndex((x) => x.game_name.toLowerCase() === gName.toLowerCase());
    if (existingIdx >= 0) state.gameProfiles[existingIdx] = prof;
    else state.gameProfiles.push(prof);
    $("gpGameInput").value = "";
    renderGameProfiles();
    await updateConfig({ game_profiles: state.gameProfiles });
    toast(`Zapisano profil nagrywania dla „${gName}”`, "success");
  });
  $("cfgHdrTonemap")?.addEventListener("change", (e) => updateConfig({ recorder: { hdr_tonemap: e.target.checked } }));
  $("cfgInGameIndicator")?.addEventListener("change", (e) => updateConfig({ recorder: { in_game_indicator: e.target.checked } }));
  $("cfgVoiceClipEnabled")?.addEventListener("change", (e) => toggleVoiceClipEnabled(e.target.checked));
  $("recVoiceClipEnabled")?.addEventListener("change", (e) => toggleVoiceClipEnabled(e.target.checked));
  $("cfgVoicePhrases")?.addEventListener("change", (e) => {
    const val = e.target.value.trim();
    if ($("recVoicePhrases")) $("recVoicePhrases").value = val;
    updateConfig({ recorder: { voice_phrases: val } });
    toast("Zapisano frazy głosowe", "success");
  });
  $("recVoicePhrases")?.addEventListener("change", (e) => {
    const val = e.target.value.trim();
    if ($("cfgVoicePhrases")) $("cfgVoicePhrases").value = val;
    updateConfig({ recorder: { voice_phrases: val } });
    toast("Zapisano frazy głosowe", "success");
  });
  $("cfgVoiceLang")?.addEventListener("change", async (e) => {
    const lang = e.target.value;
    await updateConfig({ recorder: { voice_language: lang } });
    if ($("cfgVoiceClipEnabled")?.checked) await ensureVoiceModelThen(lang);
  });
  $("cfgVoiceSensitivity")?.addEventListener("change", (e) => updateConfig({ recorder: { voice_sensitivity: e.target.value } }));
  $("cfgVoiceCooldown")?.addEventListener("change", (e) => updateConfig({ recorder: { voice_cooldown_seconds: parseInt(e.target.value, 10) || 8 } }));
  $("btnVoiceDownloadModel")?.addEventListener("click", () => ensureVoiceModelThen($("cfgVoiceLang")?.value || "pl"));
  $("btnVoiceTestMic")?.addEventListener("click", toggleVoiceTestMode);
  $("btnRecVoiceTest")?.addEventListener("click", toggleVoiceTestMode);
  $("cfgStorageQuota")?.addEventListener("change", async (e) => {
    await updateConfig({ storage_quota_gb: parseInt(e.target.value, 10) || 0 });
    await checkStorageQuota();
  });
  $("cfgStorageQuotaMode")?.addEventListener("change", async (e) => {
    await updateConfig({ storage_quota_mode: e.target.value });
    await checkStorageQuota();
  });
  $("cfgSecondarySec")?.addEventListener("change", (e) => updateConfig({ recorder: { secondary_buffer_seconds: parseInt(e.target.value, 10) || 30 } }));
  $("btnTestToast").addEventListener("click", () => api("/api/toast/test", { method: "POST" }).catch(() => {}));
  $("btnTestSound").addEventListener("click", () => api("/api/sound/test", { method: "POST" }).catch(() => {}));

  // ==================== INTERACTIVE HOTKEY / MOUSE BUTTON RECORDER ====================
  function setHotkeyUI(spec, target = "primary") {
    if (target === "secondary") {
      state.secondaryHotkey = spec || "Alt+F9";
      if ($("cfgSecondaryHotkeyLabel")) $("cfgSecondaryHotkeyLabel").textContent = state.secondaryHotkey;
      return;
    }
    if (target === "marker") {
      state.markerHotkey = spec || "Alt+F8";
      if ($("cfgMarkerHotkeyLabel")) $("cfgMarkerHotkeyLabel").textContent = state.markerHotkey;
      return;
    }
    state.hotkey = spec || "Alt+F10";
    if ($("recHotkeyLabel")) $("recHotkeyLabel").textContent = state.hotkey;
    if ($("cfgHotkeyLabel")) $("cfgHotkeyLabel").textContent = state.hotkey;
    if (state.recState.mode === "idle" && $("recPillSub")) {
      $("recPillSub").textContent = `${state.hotkey} • Auto-Audio`;
    }
  }

  let activeHotkeyBtn = null;

  function stopHotkeyCapture(restore = true) {
    state.recordingHotkey = false;
    window.removeEventListener("keydown", onCaptureKeyDown, true);
    window.removeEventListener("mousedown", onCaptureMouseDown, true);
    if (activeHotkeyBtn) {
      activeHotkeyBtn.classList.remove("recording");
      const sm = activeHotkeyBtn.querySelector("small");
      if (sm) sm.textContent = "Zmień";
      activeHotkeyBtn = null;
    }
    if (restore) {
      const cur = state.activeHotkeyTarget === "secondary" ? state.secondaryHotkey
        : state.activeHotkeyTarget === "marker" ? state.markerHotkey : state.hotkey;
      setHotkeyUI(cur, state.activeHotkeyTarget);
    }
  }

  async function commitHotkey(spec) {
    const tgt = state.activeHotkeyTarget || "primary";
    stopHotkeyCapture(false);
    setHotkeyUI(spec, tgt);
    const field = tgt === "secondary" ? "secondary_hotkey" : tgt === "marker" ? "marker_hotkey" : "hotkey";
    try {
      await api("/api/config", { method: "POST", body: JSON.stringify({ recorder: { [field]: spec } }) });
      toast(`Ustawiono skrót (${tgt === "secondary" ? "drugi klip" : tgt === "marker" ? "marker" : "klip"}): ${spec}`, "success");
    } catch (e) {
      toast(`Błąd zapisu skrótu: ${e.message}`, "error");
    }
  }

  function normalizeCapturedKey(e) {
    const code = e.code || "";
    const key = e.key || "";
    if (["Control", "Alt", "Shift", "Meta"].includes(key)) return null;
    if (/^F([1-9]|1[0-9]|2[0-4])$/.test(key)) return key;
    if (code.startsWith("Key") && code.length === 4) return code.slice(3);
    if (code.startsWith("Digit") && code.length === 6) return code.slice(5);
    if (code.startsWith("Numpad")) {
      const rest = code.slice(6);
      if (/^[0-9]$/.test(rest)) return `Numpad${rest}`;
      if (rest === "Multiply") return "Numpad*";
      if (rest === "Add") return "Numpad+";
      if (rest === "Subtract") return "Numpad-";
      if (rest === "Decimal") return "Numpad.";
      if (rest === "Divide") return "Numpad/";
    }
    const map = {
      Insert: "Insert", Delete: "Delete", Home: "Home", End: "End",
      PageUp: "PageUp", PageDown: "PageDown", Pause: "Pause",
      PrintScreen: "PrintScreen", ScrollLock: "ScrollLock", Space: "Space",
      Backquote: "`", Minus: "-", Equal: "=", BracketLeft: "[", BracketRight: "]",
      Backslash: "\\", Semicolon: ";", Quote: "'", Comma: ",", Period: ".", Slash: "/"
    };
    return map[code] || map[key] || (key.length === 1 ? key.toUpperCase() : null);
  }

  function formatModPrefix(e) {
    const mods = [];
    if (e.ctrlKey) mods.push("Ctrl");
    if (e.altKey) mods.push("Alt");
    if (e.shiftKey) mods.push("Shift");
    return mods;
  }

  function onCaptureKeyDown(e) {
    e.preventDefault();
    e.stopPropagation();
    if (e.key === "Escape") { stopHotkeyCapture(true); return; }
    const main = normalizeCapturedKey(e);
    if (!main) return;
    const parts = [...formatModPrefix(e), main];
    commitHotkey(parts.join("+"));
  }

  function onCaptureMouseDown(e) {
    // Allow Middle (1), Mouse4 (3), Mouse5 (4); ignore Left (0) / Right (2) so user can cancel cleanly
    if (![1, 3, 4].includes(e.button)) {
      if (!e.target.closest(".hotkey-btn")) stopHotkeyCapture(true);
      return;
    }
    e.preventDefault();
    e.stopPropagation();
    const btnName = e.button === 1 ? "Middle" : e.button === 3 ? "Mouse4" : "Mouse5";
    const parts = [...formatModPrefix(e), btnName];
    commitHotkey(parts.join("+"));
  }

  function startHotkeyCapture(btnEl, target = "primary") {
    if (state.recordingHotkey) { stopHotkeyCapture(true); return; }
    state.recordingHotkey = true;
    state.activeHotkeyTarget = target;
    activeHotkeyBtn = btnEl;
    btnEl.classList.add("recording");
    const span = btnEl.querySelector("span");
    const sm = btnEl.querySelector("small");
    if (span) span.textContent = "Wciśnij klawisz / Mouse4...";
    if (sm) sm.textContent = "Esc = anuluj";
    window.addEventListener("keydown", onCaptureKeyDown, true);
    window.addEventListener("mousedown", onCaptureMouseDown, true);
  }

  $("recHotkeyBtn")?.addEventListener("click", (e) => { e.stopPropagation(); startHotkeyCapture($("recHotkeyBtn"), "primary"); });
  $("cfgHotkeyBtn")?.addEventListener("click", (e) => { e.stopPropagation(); startHotkeyCapture($("cfgHotkeyBtn"), "primary"); });
  $("cfgSecondaryHotkeyBtn")?.addEventListener("click", (e) => { e.stopPropagation(); startHotkeyCapture($("cfgSecondaryHotkeyBtn"), "secondary"); });
  $("cfgMarkerHotkeyBtn")?.addEventListener("click", (e) => { e.stopPropagation(); startHotkeyCapture($("cfgMarkerHotkeyBtn"), "marker"); });

  // ==================== RIGHT-CLICK CLIP CONTEXT MENU ====================
  const ctxMenu = $("clipContextMenu");

  function hideClipContextMenu() {
    ctxMenu.classList.add("hidden");
    state.ctxClip = null;
  }

  function openClipContextMenu(clip, x, y) {
    state.ctxClip = clip;
    $("ctxFavLabel").textContent = clip.favorite ? "Usuń z Ulubionych" : "Dodaj do Ulubionych";

    const fWrap = $("ctxFolderWrap");
    const fList = $("ctxFolderList");
    fList.innerHTML = "";
    if (state.folders.length > 0) {
      fWrap.classList.remove("hidden");
      const noneBtn = document.createElement("button");
      noneBtn.type = "button";
      noneBtn.className = "ctx-item";
      noneBtn.textContent = clip.folder_id ? "Bez folderu" : "✓ Bez folderu";
      noneBtn.addEventListener("click", async () => {
        const cid = clip.id;
        hideClipContextMenu();
        await api(`/api/clips/${cid}/meta`, { method: "PATCH", body: JSON.stringify({ folder_id: null }) });
        await loadLibrary(true);
      });
      fList.appendChild(noneBtn);

      for (const f of state.folders) {
        const b = document.createElement("button");
        b.type = "button";
        b.className = "ctx-item";
        b.textContent = (clip.folder_id === f.id ? "✓ " : "") + f.name;
        b.addEventListener("click", async () => {
          const cid = clip.id;
          hideClipContextMenu();
          await api(`/api/clips/${cid}/meta`, { method: "PATCH", body: JSON.stringify({ folder_id: f.id }) });
          await loadLibrary(true);
          toast(`Przeniesiono do folderu „${f.name}”`, "success");
        });
        fList.appendChild(b);
      }
    } else {
      fWrap.classList.add("hidden");
    }

    ctxMenu.classList.remove("hidden");
    const rect = ctxMenu.getBoundingClientRect();
    const left = Math.min(x, window.innerWidth - rect.width - 10);
    const top = Math.min(y, window.innerHeight - rect.height - 10);
    ctxMenu.style.left = `${Math.max(8, left)}px`;
    ctxMenu.style.top = `${Math.max(8, top)}px`;
  }

  document.addEventListener("click", (e) => {
    if (!ctxMenu.classList.contains("hidden") && !e.target.closest("#clipContextMenu")) {
      hideClipContextMenu();
    }
  });
  window.addEventListener("blur", hideClipContextMenu);

  ctxMenu.addEventListener("click", async (e) => {
    const btn = e.target.closest("[data-act]");
    if (!btn || !state.ctxClip) return;
    const clip = state.ctxClip;
    const act = btn.dataset.act;
    hideClipContextMenu();

    try {
      if (act === "open") {
        openEditor(clip);
      } else if (act === "discord10") {
        toast(`Kompresowanie „${clip.title}” pod Discorda (10 MB)...`);
        const data = await api("/api/compress", {
          method: "POST",
          body: JSON.stringify({
            clip_id: clip.id,
            start: 0,
            end: clip.duration || 10,
            target_mb: 10,
            output_format: "mp4",
            aspect_ratio: "original",
            crop_x: 0.5,
            mute_audio: false,
            track_mix: (clip.audio_tracks || []).map((t) => ({ index: t.index, volume: 1.0, muted: false, denoise: false })),
            mute_segments: [],
            copy_to_clipboard: true,
          }),
        });
        state.history = data.history || state.history;
        renderHistory();
        $("historyCount").textContent = String(state.history.length);
        toast(`Gotowe (${data.export.size_mb} MB w ${data.export.elapsed_sec}s) — wklej Ctrl+V na Discordzie!`, "success");
      } else if (act === "share_catbox") {
        await shareClipFile("catbox", { clip_id: clip.id, game_name: clip.game_name, title: clip.title });
      } else if (act === "share_webhook") {
        await shareClipFile("webhook", { clip_id: clip.id, game_name: clip.game_name, title: clip.title });
      } else if (act === "optimize") {
        toast(`Optymalizacja „${clip.title}” (AV1/HEVC + Opus, osobne ścieżki)...`);
        const r = await api("/api/clips/optimize", { method: "POST", body: JSON.stringify({ clip_id: clip.id, delete_original: true }) });
        await loadLibrary(true);
        await loadCacheStats();
        toast(r.optimized > 0
          ? `Zaoszczędzono ${r.saved_mb} MB (${r.old_mb} MB → ${r.new_mb} MB, ${r.encoder})`
          : `Klip „${clip.title}” jest już zoptymalizowany`, "success");
      } else if (act === "copy_orig") {
        await api("/api/clipboard/copy", { method: "POST", body: JSON.stringify({ path: clip.path }) });
        toast("Skopiowano plik do schowka (Ctrl+V)", "success");
      } else if (act === "rename") {
        state.renameClipId = clip.id;
        $("renameClipInput").value = clip.title;
        openModal("renameClipModal");
        setTimeout(() => { $("renameClipInput").focus(); $("renameClipInput").select(); }, 40);
      } else if (act === "favorite") {
        await api(`/api/clips/${clip.id}/meta`, { method: "PATCH", body: JSON.stringify({ favorite: !clip.favorite }) });
        await loadLibrary(true);
      } else if (act === "reveal") {
        await api("/api/explorer/reveal", { method: "POST", body: JSON.stringify({ path: clip.path }) });
      } else if (act === "delete") {
        await api(`/api/clips/${clip.id}`, { method: "DELETE" });
        await loadLibrary(true);
        toast(`Przeniesiono do Kosza Windows: ${clip.title}`, "success");
      }
    } catch (err) {
      toast(err.message, "error");
    }
  });

  async function confirmRenameClip() {
    if (!state.renameClipId) return;
    const val = $("renameClipInput").value.trim();
    if (!val) return;
    try {
      await api(`/api/clips/${state.renameClipId}/meta`, { method: "PATCH", body: JSON.stringify({ custom_title: val }) });
      closeModal("renameClipModal");
      state.renameClipId = null;
      await loadLibrary(true);
      toast("Zmieniono nazwę klipu", "success");
    } catch (e) {
      toast(e.message, "error");
    }
  }
  $("btnRenameClipConfirm").addEventListener("click", confirmRenameClip);
  $("renameClipInput").addEventListener("keydown", (e) => { if (e.key === "Enter") confirmRenameClip(); });
  $("btnPickFolder").addEventListener("click", async () => {
    const r = await api("/api/folders/pick", { method: "POST" });
    if (r.ok) { await loadStatus(); await loadLibrary(true); toast(`Dodano folder: ${r.path}`, "success"); }
  });
  $("btnAutoDetectFolders")?.addEventListener("click", async () => {
    const btn = $("btnAutoDetectFolders");
    btn.disabled = true;
    try {
      const r = await api("/api/folders/auto-detect", { method: "POST" });
      await loadStatus();
      await loadLibrary(true);
      if ((r.added || []).length > 0) {
        toast(`Wykryto i dodano: ${r.added.join(", ")}`, "success");
      } else if ((r.detected || []).length > 0) {
        toast("Wszystkie wykryte foldery Medal / SteelSeries są już obserwowane.", "info");
      } else {
        toast("Nie znaleziono domyślnych folderów Medal.tv / SteelSeries na dyskach — możesz dodać własny folder ręcznie.", "info");
      }
    } catch (e) { toast(e.message, "error"); }
    finally { btn.disabled = false; }
  });

  document.querySelectorAll("[data-close-modal]").forEach((b) => b.addEventListener("click", () => closeModal(b.dataset.closeModal)));
  document.querySelectorAll(".modal-backdrop").forEach((bg) => bg.addEventListener("click", (e) => { if (e.target === bg) bg.classList.add("hidden"); }));

  window.addEventListener("resize", () => { if (state.view === "editor") redrawAllWaveforms(); });

  // Keyboard shortcuts (Pro NLE: Space/J/K/L, I/O, S=Split, Delete=Cut seg, ,/.=1 frame, Ctrl+Z/Y=Undo/Redo)
  document.addEventListener("keydown", (e) => {
    if (state.recordingHotkey) return;
    if (["INPUT", "TEXTAREA", "SELECT"].includes(e.target.tagName)) return;
    if (state.view !== "editor" || !state.activeClip) return;
    const frameStep = 1 / Math.max(state.activeClip?.fps || 60, 24);
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "z") { e.preventDefault(); e.shiftKey ? redoEdit() : undoEdit(); }
    else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "y") { e.preventDefault(); redoEdit(); }
    else if (e.code === "Space" || e.key.toLowerCase() === "k") { e.preventDefault(); togglePlay(); }
    else if (e.key.toLowerCase() === "j") { e.preventDefault(); video.currentTime = Math.max(0, (video.currentTime || 0) - 2); updateTimelineUI(); }
    else if (e.key.toLowerCase() === "l") { e.preventDefault(); video.currentTime = Math.min(getClipDuration(), (video.currentTime || 0) + 2); updateTimelineUI(); }
    else if (e.key.toLowerCase() === "i") { e.preventDefault(); pushUndo(); state.trimStart = Math.min(video.currentTime, state.trimEnd - 0.5); state.keepSegments = []; updateTimelineUI(); schedulePlan(); }
    else if (e.key.toLowerCase() === "o") { e.preventDefault(); pushUndo(); state.trimEnd = Math.max(video.currentTime, state.trimStart + 0.5); state.keepSegments = []; updateTimelineUI(); schedulePlan(); }
    else if (e.key.toLowerCase() === "s" && !e.ctrlKey) { e.preventDefault(); splitAtPlayhead(); }
    else if (e.key === "Delete" && state.selectedSegIdx >= 0) { e.preventDefault(); deleteKeepSegment(state.selectedSegIdx); }
    else if (e.key.toLowerCase() === "m") { e.preventDefault(); pushUndo(); addMuteSegment(); }
    else if (e.key === ",") { e.preventDefault(); video.pause(); video.currentTime = Math.max(0, (video.currentTime || 0) - frameStep); updateTimelineUI(); }
    else if (e.key === ".") { e.preventDefault(); video.pause(); video.currentTime = Math.min(getClipDuration(), (video.currentTime || 0) + frameStep); updateTimelineUI(); }
    else if (e.key === "ArrowLeft") { e.preventDefault(); video.pause(); video.currentTime = Math.max(0, (video.currentTime || 0) - (e.shiftKey ? 1.0 : frameStep)); updateTimelineUI(); }
    else if (e.key === "ArrowRight") { e.preventDefault(); video.pause(); video.currentTime = Math.min(getClipDuration(), (video.currentTime || 0) + (e.shiftKey ? 1.0 : frameStep)); updateTimelineUI(); }
    else if (e.key === "Escape") { setView("gallery"); }
    else if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) { e.preventDefault(); runExport(false); }
  });

  // Boot
  connectWS();
  loadStatus();
  loadLibrary();
})();
