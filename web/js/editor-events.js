"use strict";
// Buttons of the editor

// Editor events
$("btnBackToGallery").addEventListener("click", () => setView("gallery"));
$("btnCloseEditorX").addEventListener("click", () => setView("gallery"));
$("btnRevealOriginal").addEventListener("click", () => {
  if (state.activeClip) api("/api/explorer/reveal", { method: "POST", body: JSON.stringify({ path: state.activeClip.path }) }).catch((e) => toast(e.message, "error"));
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
    const clipId = state.activeClip.id;
    const r = await runJob("/api/clips/lossless-trim", {
      clip_id: clipId,
      start: state.trimStart,
      end: state.trimEnd,
      keep_segments: state.keepSegments.length > 1 ? state.keepSegments : null,
      delete_original: delOrig,
    });
    await loadLibrary(true);
    toast(`Bezstratnie przycięto w ${r.elapsed_sec}s (${r.size_mb} MB)${r.deleted_original ? " — oryginał przeniesiony do Kosza" : ""}`, "success");
    if (r.deleted_original && state.activeClip?.id === clipId) setView("gallery");
  } catch (e) { jobFailed("Błąd przycinania", e); }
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
    const clip = state.activeClip;
    const r = await runJob("/api/clips/export-audio", {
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
    });
    toast(r.copied_to_clipboard ? `Gotowe (${r.size_kb} KB) — plik audio skopiowany do schowka!` : `Zapisano ${r.filename}`, "success");
    if (soundboardPreset && r.size_kb > 512) toast(`Plik ma ${r.size_kb} KB, a Discord przyjmuje do 512 KB. Skróć fragment.`, "error");
    if (state.activeClip?.id !== clip.id) return;
    showResult(r.output_path,
      soundboardPreset ? `Soundboard gotowy w ${r.elapsed_sec}s (${r.size_kb} KB)` : `Audio wyeksportowane w ${r.elapsed_sec}s (${r.size_kb} KB)`,
      `${r.filename} • ${r.duration}s • ${fmt.toUpperCase()}`);
  } catch (e) {
    jobFailed("Błąd eksportu dźwięku", e);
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
  if (state.lastResultPath) api("/api/explorer/reveal", { method: "POST", body: JSON.stringify({ path: state.lastResultPath }) }).catch((e) => toast(e.message, "error"));
});
