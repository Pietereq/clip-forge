"use strict";
// Disk limit and cache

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
        <span>${esc(c.game_name)} • ${fmtDateShort(c.mtime)} • ${fmtMinSec(c.duration)} • ${fmtBytes(c.size)}</span>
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
