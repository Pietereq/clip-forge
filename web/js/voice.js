"use strict";
// Voice trigger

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
