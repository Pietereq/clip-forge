"use strict";
// Recording screen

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
      pressable(card, w.title);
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
      pressable(card, m.name);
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
      pressable(allCard);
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
      lbl.innerHTML = `<input type="checkbox" data-pid="${a.pid}" data-proc="${esc(a.process)}" data-name="${esc(a.name)}" ${checked} /><span></span>`;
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
  const isModern = vc === "av1" || vc === "hevc" || (vc === "auto" && Boolean(bestHardware()?.codecs.some((c) => c !== "h264")));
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

  const hk = state.hotkey || "Alt+F10";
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
