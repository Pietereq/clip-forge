"use strict";
// Right-click menu of a clip

// ==================== RIGHT-CLICK CLIP CONTEXT MENU ====================
const ctxMenu = $("clipContextMenu");

let ctxReturnFocus = null;

function hideClipContextMenu() {
  ctxMenu.classList.add("hidden");
  state.ctxClip = null;
  if (ctxReturnFocus?.isConnected) ctxReturnFocus.focus({ preventScroll: true });
  ctxReturnFocus = null;
}

ctxMenu.addEventListener("keydown", (e) => {
  if (e.key === "Escape") { e.stopPropagation(); hideClipContextMenu(); return; }
  if (e.key !== "ArrowDown" && e.key !== "ArrowUp") return;
  e.preventDefault();
  const items = [...ctxMenu.querySelectorAll(".ctx-item")].filter((b) => b.offsetParent);
  const i = items.indexOf(document.activeElement);
  items[(i + (e.key === "ArrowDown" ? 1 : -1) + items.length) % items.length].focus();
});

function openClipContextMenu(clip, x, y, byKeyboard = false) {
  ctxReturnFocus = byKeyboard ? document.activeElement : null;
  state.ctxClip = clip;
  $("ctxFavLabel").textContent = clip.favorite ? "Usuń z Ulubionych" : "Dodaj do Ulubionych";

  const fWrap = $("ctxFolderWrap");
  const fList = $("ctxFolderList");
  fList.innerHTML = "";
  if (state.folders.length > 0) {
    fWrap.classList.remove("hidden");
    const noneBtn = document.createElement("button");
    noneBtn.type = "button";
    noneBtn.className = "ctx-item";
    noneBtn.textContent = clip.folder_id ? "Bez folderu" : "✓ Bez folderu";
    noneBtn.addEventListener("click", async () => {
      const cid = clip.id;
      hideClipContextMenu();
      await api(`/api/clips/${cid}/meta`, { method: "PATCH", body: JSON.stringify({ folder_id: null }) });
      await loadLibrary(true);
    });
    fList.appendChild(noneBtn);

    for (const f of state.folders) {
      const b = document.createElement("button");
      b.type = "button";
      b.className = "ctx-item";
      b.textContent = (clip.folder_id === f.id ? "✓ " : "") + f.name;
      b.addEventListener("click", async () => {
        const cid = clip.id;
        hideClipContextMenu();
        await api(`/api/clips/${cid}/meta`, { method: "PATCH", body: JSON.stringify({ folder_id: f.id }) });
        await loadLibrary(true);
        toast(`Przeniesiono do folderu „${f.name}”`, "success");
      });
      fList.appendChild(b);
    }
  } else {
    fWrap.classList.add("hidden");
  }

  ctxMenu.classList.remove("hidden");
  const rect = ctxMenu.getBoundingClientRect();
  const left = Math.min(x, window.innerWidth - rect.width - 10);
  const top = Math.min(y, window.innerHeight - rect.height - 10);
  ctxMenu.style.left = `${Math.max(8, left)}px`;
  ctxMenu.style.top = `${Math.max(8, top)}px`;
  if (byKeyboard) ctxMenu.querySelector(".ctx-item").focus();
}

document.addEventListener("click", (e) => {
  if (!ctxMenu.classList.contains("hidden") && !e.target.closest("#clipContextMenu")) {
    hideClipContextMenu();
  }
});
window.addEventListener("blur", hideClipContextMenu);

ctxMenu.addEventListener("click", async (e) => {
  const btn = e.target.closest("[data-act]");
  if (!btn || !state.ctxClip) return;
  const clip = state.ctxClip;
  const act = btn.dataset.act;
  hideClipContextMenu();

  try {
    if (act === "open") {
      openEditor(clip);
    } else if (act === "discord10") {
      toast(`Kompresowanie „${clip.title}” pod Discorda (10 MB)...`);
      const data = await runJob("/api/compress", {
        clip_id: clip.id,
        start: 0,
        end: clip.duration || 10,
        target_mb: 10,
        output_format: "mp4",
        aspect_ratio: "original",
        crop_x: 0.5,
        mute_audio: false,
        track_mix: (clip.audio_tracks || []).map((t) => ({ index: t.index, volume: 1.0, muted: false, denoise: false })),
        mute_segments: [],
        copy_to_clipboard: true,
      });
      addToHistory(data);
      toast(`Gotowe (${data.export.size_mb} MB w ${data.export.elapsed_sec}s) — wklej Ctrl+V na Discordzie!`, "success");
    } else if (act === "share_catbox") {
      await shareClipFile("catbox", { clip_id: clip.id, game_name: clip.game_name, title: clip.title });
    } else if (act === "share_webhook") {
      await shareClipFile("webhook", { clip_id: clip.id, game_name: clip.game_name, title: clip.title });
    } else if (act === "optimize") {
      toast(`Optymalizacja „${clip.title}” (AV1/HEVC + Opus, osobne ścieżki)...`);
      const r = await runJob("/api/clips/optimize", { clip_id: clip.id, delete_original: true });
      await loadLibrary(true);
      await loadCacheStats();
      toast(r.optimized > 0
        ? `Zaoszczędzono ${r.saved_mb} MB (${r.old_mb} MB → ${r.new_mb} MB, ${r.encoder})`
        : `Klip „${clip.title}” jest już zoptymalizowany`, "success");
    } else if (act === "copy_orig") {
      await api("/api/clipboard/copy", { method: "POST", body: JSON.stringify({ path: clip.path }) });
      toast("Skopiowano plik do schowka (Ctrl+V)", "success");
    } else if (act === "rename") {
      state.renameClipId = clip.id;
      $("renameClipInput").value = clip.title;
      openModal("renameClipModal");
      setTimeout(() => { $("renameClipInput").focus(); $("renameClipInput").select(); }, 40);
    } else if (act === "favorite") {
      await api(`/api/clips/${clip.id}/meta`, { method: "PATCH", body: JSON.stringify({ favorite: !clip.favorite }) });
      await loadLibrary(true);
    } else if (act === "reveal") {
      await api("/api/explorer/reveal", { method: "POST", body: JSON.stringify({ path: clip.path }) });
    } else if (act === "delete") {
      await api(`/api/clips/${clip.id}`, { method: "DELETE" });
      await loadLibrary(true);
      toast(`Przeniesiono do Kosza Windows: ${clip.title}`, "success");
    }
  } catch (err) {
    jobFailed("Nie udało się", err);
  }
});

async function confirmRenameClip() {
  if (!state.renameClipId) return;
  const val = $("renameClipInput").value.trim();
  if (!val) return;
  try {
    await api(`/api/clips/${state.renameClipId}/meta`, { method: "PATCH", body: JSON.stringify({ custom_title: val }) });
    closeModal("renameClipModal");
    state.renameClipId = null;
    await loadLibrary(true);
    toast("Zmieniono nazwę klipu", "success");
  } catch (e) {
    toast(e.message, "error");
  }
}
$("btnRenameClipConfirm").addEventListener("click", confirmRenameClip);
$("renameClipInput").addEventListener("keydown", (e) => { if (e.key === "Enter") confirmRenameClip(); });
