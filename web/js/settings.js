"use strict";
// Settings window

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
let modalOpener = null;
function openModal(id) {
  modalOpener = document.activeElement;
  $(id).classList.remove("hidden");
  if (id === "settingsModal") { loadGames(); loadDiagnostics(); }
}
function closeModal(id) {
  $(id).classList.add("hidden");
  if (modalOpener?.isConnected) modalOpener.focus({ preventScroll: true });
  modalOpener = null;
}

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
        <span>${esc(item.game_name)} • ${item.size_mb} MB • ${item.duration}s • ${item.resolution}</span>
      </div>
      <div class="history-actions">
        <button class="btn-primary btn-xs" data-copy type="button">Kopiuj (Ctrl+V)</button>
        <button class="btn-secondary btn-xs" data-reveal type="button">Folder</button>
      </div>
    `;
    row.querySelector("strong").textContent = item.filename;
    row.querySelector("[data-copy]").addEventListener("click", async () => {
      try {
        await api("/api/clipboard/copy", { method: "POST", body: JSON.stringify({ path: item.output_path }) });
        toast("Skopiowano do schowka (Ctrl+V)", "success");
      } catch (e) { toast(e.message, "error"); }
    });
    row.querySelector("[data-reveal]").addEventListener("click", () => {
      api("/api/explorer/reveal", { method: "POST", body: JSON.stringify({ path: item.output_path }) }).catch((e) => toast(e.message, "error"));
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
$("cfgEncoder").addEventListener("change", (e) => updateConfig({ encoder_preference: e.target.value }));
$("cfgCloseToTray").addEventListener("change", (e) => updateConfig({ close_to_tray: e.target.checked }));
$("cfgOnlineLookup").addEventListener("change", (e) => updateConfig({ online_game_lookup: e.target.checked }));
$("cfgLanguage").addEventListener("change", async (e) => {
  await updateConfig({ ui_language: e.target.value });
  useLanguage(e.target.value);
});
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
