"use strict";
// Status, library data and the sidebar

// ==================== LOAD STATUS & LIBRARY ====================
async function loadStatus() {
  try {
    const s = await api("/api/status");
    state.status = s;
    applyTheme(s.theme_preset || "resolve", s.accent_color);
    applyUiPrefs(s.ui_density || "standard", s.ui_corners || "sharp", s.ui_scale || 100, s.ui_surface || "flat", Boolean(s.sidebar_compact));
    updateAccentSwatchUI(s.accent_mode || "theme", s.accent_fallback);
    if ($("cfgAppVersion")) $("cfgAppVersion").textContent = `v${s.app_version || "?"}`;
    if ($("cfgUpdateRepo")) $("cfgUpdateRepo").textContent = `github.com/${s.github_repo || "Pietereq/clip-forge"}`;
    if (s.update_info) renderUpdateInfo(s.update_info);
    if (s.sync_windhawk_accent && s.windhawk_color) $("accentSubLabel").textContent = "Dynamic Island Sync";
    $("steamStatusPill").textContent = String(s.steam_games_indexed || 0);
    $("cfgSyncWindhawk").checked = Boolean(s.sync_windhawk_accent);
    $("cfgToastNotif").checked = Boolean(s.toast_notifications);
    $("cfgClipSound").checked = s.clip_sound_enabled !== false;
    $("cfgStartWindows").checked = Boolean(s.start_with_windows);
    $("cfgStartMinimized").checked = s.start_minimized_replay !== false;
    useLanguage(s.ui_language);
    showEncoders();
    loadEncoders();
    $("cfgLanguage").value = s.ui_language || "pl";
    $("cfgCloseToTray").checked = s.close_to_tray !== false;
    $("cfgOnlineLookup").checked = s.online_game_lookup !== false;
    if (s.jobs) setJobs(s.jobs);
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
    pressable(row, f.name);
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
