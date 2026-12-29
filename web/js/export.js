"use strict";
// Export plan, export and sharing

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
    $("planEncoder").textContent = encoderLabel(p.encoder);
  } catch {}
}

async function runExport(forceUnlimited = false) {
  const clip = state.activeClip;
  if (!clip) return;
  video.pause();
  $("resultBox").classList.add("hidden");
  try {
    const data = await runJob("/api/compress", getExportPayload(forceUnlimited));
    const exp = data.export;
    addToHistory(data);
    toast(data.copied_to_clipboard ? `Skopiowano (${exp.size_mb} MB) — wklej Ctrl+V na Discordzie` : `Zapisano ${exp.filename}`, "success");
    if (state.activeClip?.id !== clip.id) return; // another clip is open by now
    showResult(exp.output_path,
      data.copied_to_clipboard ? `Gotowe w ${exp.elapsed_sec} s — skopiowano (Ctrl+V)` : `Zapisano w ${exp.elapsed_sec} s`,
      `${exp.size_mb} MB • ${exp.resolution} • ${(exp.format || "mp4").toUpperCase()}`);
  } catch (e) {
    jobFailed("Błąd eksportu", e);
  }
}

function addToHistory(data) {
  state.history = data.history || state.history;
  renderHistory();
  $("historyCount").textContent = String(state.history.length);
}

function showResult(path, title, stats) {
  state.lastResultPath = path;
  $("resultBox").classList.remove("hidden");
  $("shareUrlRow")?.classList.add("hidden");
  $("resultTitle").textContent = title;
  $("resultStats").textContent = stats;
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

// ==================== ENCODERS ====================
function encoderLabel(name) {
  const m = /^(h264|hevc|av1)_(nvenc|amf|qsv)$/.exec(name || "");
  if (m) return `${{ h264: "H.264", hevc: "HEVC", av1: "AV1" }[m[1]]} • ${{ nvenc: "NVIDIA", amf: "AMD", qsv: "Intel" }[m[2]]}`;
  return { libx264: "H.264 • procesor", libx265: "HEVC • procesor", "libvpx-vp9": "VP9 • procesor", gif_palette: "GIF" }[name] || name || "";
}

/** The hardware encoder that will be used, or null when the processor does the work. */
function bestHardware() {
  const pref = state.status?.encoder_preference;
  if (pref === "cpu") return null;
  const ok = state.encoders.filter((h) => h.available);
  return ok.find((h) => h.family === pref) || ok[0] || null;
}

async function loadEncoders() {
  if (state.encoders.length) return;
  try {
    state.encoders = (await api("/api/encoders")).encoders;
    showEncoders();
    updateBufferEstimateUI();
  } catch (e) { console.error(e); }
}

function showEncoders() {
  const sel = $("cfgEncoder");
  for (const h of state.encoders) {
    const opt = sel.querySelector(`option[value="${h.family}"]`);
    opt.disabled = !h.available;
    opt.textContent = tr(h.available ? h.label : `${h.label} (niedostępny na tym komputerze)`);
  }
  sel.value = state.status?.encoder_preference || "auto";
  if (!state.status?.sync_windhawk_accent) $("accentSubLabel").textContent = state.encoders.length ? bestHardware()?.label || "Procesor" : "";
}
