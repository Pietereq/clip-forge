"use strict";
// Events sent by the program

function handleMessage(msg) {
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
  } else if (msg.type === "jobs") {
    setJobs(msg.jobs);
  } else if (msg.type === "job_progress") {
    updateJobProgress(msg);
  } else if (msg.type === "job_done" && msg.job) {
    settleJob(msg.job);
  } else if (msg.type === "save_failed") {
    toast(`Nie zapisano klipu: ${msg.error}`, "error");
  } else if (msg.type === "resync") {
    // The window was asleep in the tray and missed events
    loadStatus();
    loadLibrary(true);
  }
}

function connectBridge() {
  window.chrome.webview.addEventListener("message", (ev) => {
    try { handleMessage(ev.data); }
    catch (e) { console.error("message", ev.data?.type, e); }
  });
}

async function openClipById(clipId) {
  let clip = state.clips.find((c) => c.id === clipId);
  if (!clip) {
    await loadLibrary(true);
    clip = state.clips.find((c) => c.id === clipId);
  }
  if (clip) openEditor(clip);
}
