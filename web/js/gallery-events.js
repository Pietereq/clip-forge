"use strict";
// Buttons of the sidebar, gallery and recorder

// ==================== EVENT WIRING ====================
$("navAllClips").addEventListener("click", () => { state.navFilter = "all"; setView("gallery"); renderGallery(); });
$("navFavorites").addEventListener("click", () => { state.navFilter = "favorites"; setView("gallery"); renderGallery(); });
$("navRecorder").addEventListener("click", () => setView("recorder"));
$("btnEmptyGoRecorder").addEventListener("click", () => setView("recorder"));

// Settings triggers (sidebar + gallery topbar + editor topbar — works in fullscreen!)
["btnOpenSettings", "btnTopSettings", "btnEditorSettings", "btnEmptyOpenSettings"].forEach((id) => {
  $(id)?.addEventListener("click", (e) => {
    e.stopPropagation();
    loadStatus();
    openModal("settingsModal");
  });
});

$("btnOpenHistory").addEventListener("click", () => openModal("historyModal"));
$("btnRescan").addEventListener("click", async () => {
  toast("Odświeżanie biblioteki...");
  await api("/api/rescan", { method: "POST" });
  await loadLibrary(true);
  toast(`Zindeksowano ${state.clips.length} klipów`, "success");
});

$("searchInput").addEventListener("input", (e) => { state.searchQuery = e.target.value; renderGallery(); });
$("sourceFilterPills").addEventListener("click", (e) => {
  const b = e.target.closest(".seg-sm");
  if (!b) return;
  state.sourceFilter = b.dataset.source;
  document.querySelectorAll("#sourceFilterPills .seg-sm").forEach((x) => x.classList.toggle("active", x === b));
  renderGallery();
});
$("sortSelect").addEventListener("change", (e) => { state.sortBy = e.target.value; renderGallery(); });
$("galleryViewModeBtns")?.addEventListener("click", (e) => {
  const b = e.target.closest(".seg-sm");
  if (!b) return;
  state.galleryViewMode = b.dataset.view || "grid";
  document.querySelectorAll("#galleryViewModeBtns .seg-sm").forEach((x) => x.classList.toggle("active", x === b));
  renderGallery();
});

// Custom folders
$("btnNewUserFolder").addEventListener("click", () => { $("newFolderName").value = ""; openModal("newFolderModal"); setTimeout(() => $("newFolderName").focus(), 40); });
$("btnCreateFolderConfirm").addEventListener("click", async () => {
  const name = $("newFolderName").value.trim();
  if (!name) return;
  await api("/api/user-folders", { method: "POST", body: JSON.stringify({ name }) });
  closeModal("newFolderModal");
  await loadLibrary(true);
  toast(`Utworzono folder „${name}”`, "success");
});

// Recorder events
$("recPickerTabs").addEventListener("click", (e) => {
  const b = e.target.closest(".picker-tab");
  if (!b) return;
  state.recPickerTab = b.dataset.tab;
  updatePickerTabsUI();
  renderSourcePreviews();
});
$("btnRefreshRecSources").addEventListener("click", loadRecorderSources);
$("recQualityPills").addEventListener("click", (e) => { const b = e.target.closest(".seg-q"); if (b) setRecQuality(b.dataset.q); });
$("recBufferSlider").addEventListener("input", (e) => setRecBufferSec(e.target.value));
$("recBufferChips").addEventListener("click", (e) => { const c = e.target.closest(".chip"); if (c) setRecBufferSec(c.dataset.sec); });
$("recAutoApps").addEventListener("change", renderAudioAppsList);

$("btnStartReplay").addEventListener("click", async () => {
  try {
    const r = await api("/api/recorder/start", { method: "POST", body: JSON.stringify({ mode: "replay", settings: collectRecorderSettings() }) });
    updateRecorderUI(r.state);
    toast("Bufor Replay uruchomiony", "success");
  } catch (e) { toast(e.message, "error"); }
});
$("btnStartDirect").addEventListener("click", async () => {
  try {
    const r = await api("/api/recorder/start", { method: "POST", body: JSON.stringify({ mode: "recording", settings: collectRecorderSettings() }) });
    updateRecorderUI(r.state);
    toast("Nagrywanie rozpoczęte", "success");
  } catch (e) { toast(e.message, "error"); }
});
async function saveReplayNow() {
  try {
    const r = await api("/api/recorder/save-replay", { method: "POST", body: JSON.stringify({}) });
    toast(`Zapisano klip: ${r.filename}`, "success");
  } catch (e) { toast(e.message, "error"); }
}
$("btnSaveReplayNow").addEventListener("click", saveReplayNow);
$("btnPillSaveReplay").addEventListener("click", saveReplayNow);
$("btnStopRecorder").addEventListener("click", async () => {
  const r = await api("/api/recorder/stop", { method: "POST" });
  updateRecorderUI(r.state);
  toast("Nagrywanie zatrzymane");
});
$("btnAddLiveMarker")?.addEventListener("click", async () => {
  try {
    const r = await api("/api/recorder/marker", { method: "POST" });
    if (r.ok) toast(`Dodano marker #${r.markers_count} na osi czasu`, "success");
  } catch (e) { toast(e.message, "error"); }
});

// Bulk gallery actions
$("btnBulkClear")?.addEventListener("click", () => {
  state.selectedClipIds.clear();
  state.lastSelectedIdx = -1;
  renderGallery();
});
$("btnBulkDelete")?.addEventListener("click", async () => {
  const ids = Array.from(state.selectedClipIds);
  if (!ids.length) return;
  try {
    const r = await api("/api/clips/bulk-delete", { method: "POST", body: JSON.stringify({ clip_ids: ids }) });
    state.selectedClipIds.clear();
    await loadLibrary(true);
    toast(`Przeniesiono ${r.deleted} klipów do Kosza Windows`, "success");
  } catch (e) { toast(e.message, "error"); }
});
$("bulkFolderSelect")?.addEventListener("change", async (e) => {
  const val = e.target.value;
  if (!val) return;
  const ids = Array.from(state.selectedClipIds);
  if (!ids.length) return;
  try {
    await api("/api/clips/bulk-meta", { method: "POST", body: JSON.stringify({ clip_ids: ids, folder_id: val === "__none__" ? null : val }) });
    state.selectedClipIds.clear();
    await loadLibrary(true);
    toast(`Zaktualizowano folder dla ${ids.length} klipów`, "success");
  } catch (err) { toast(err.message, "error"); }
});
$("btnBulkOptimize")?.addEventListener("click", async () => {
  const ids = Array.from(state.selectedClipIds);
  if (!ids.length) return;
  toast(`Optymalizacja ${ids.length} klipów do AV1/HEVC + Opus (zachowanie osobnych ścieżek)...`);
  $("btnBulkOptimize").disabled = true;
  try {
    const r = await runJob("/api/clips/optimize", { clip_ids: ids, delete_original: true });
    state.selectedClipIds.clear();
    await loadLibrary(true);
    await loadCacheStats();
    toast(r.optimized > 0
      ? `Zoptymalizowano ${r.optimized} klipów (${r.old_mb} MB → ${r.new_mb} MB, oszczędzono ${r.saved_mb} MB!)`
      : "Wybrane klipy są już dobrze skompresowane", "success");
    if (r.failed) toast(`Nie udało się zmniejszyć klipów: ${r.failed}`, "error");
  } catch (e) { jobFailed("Błąd optymalizacji", e); }
  finally { $("btnBulkOptimize").disabled = false; }
});
$("btnBulkMerge")?.addEventListener("click", async () => {
  const ids = Array.from(state.selectedClipIds);
  if (ids.length < 2) return;
  toast(`Sklejanie kompilacji z ${ids.length} klipów...`);
  $("btnBulkMerge").disabled = true;
  try {
    const r = await runJob("/api/clips/merge", { clip_ids: ids });
    state.selectedClipIds.clear();
    await loadLibrary(true);
    toast(`Utworzono kompilację: ${r.filename} (${r.size_mb} MB w ${r.elapsed_sec}s)`, "success");
  } catch (e) { jobFailed("Błąd sklejania", e); }
  finally { $("btnBulkMerge").disabled = false; }
});
