"use strict";
// Editor: crop, blur, text and muted fragments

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
      .concat(state.trackMix.map((t) => `<option value="${t.index}">${esc(t.title)}</option>`))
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
