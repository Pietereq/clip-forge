"use strict";
// Editor: playback, timeline and audio lanes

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
  if (audioCtx) { try { audioCtx.close().catch(() => {}); } catch {} audioCtx = null; }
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
  showClipJob();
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
              <button class="group-expand-btn" type="button" title="Rozwiń aplikacje w tej grupie (${esc(members.map((m) => m.title).join(", "))})">${expanded ? "▾" : "▸"} ${members.length} ${members.length === 1 ? "apka" : "apek"}</button>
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
