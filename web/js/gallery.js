"use strict";
// Clip grid, sessions and bulk selection

// ==================== GALLERY ====================
function renderGallery() {
  const hero = $("gameHero");
  let selGame = state.navFilter.startsWith("game:")
    ? state.games.find((g) => g.id === state.navFilter.slice(5))
    : null;

  if (selGame) {
    hero.classList.remove("hidden");
    $("gameHeroTitle").textContent = selGame.name;
    $("gameHeroStats").textContent = `${selGame.clip_count} klipów • ${fmtBytes(selGame.total_size)}`;
    $("gameHeroEyebrow").textContent = selGame.steam_appid ? "BIBLIOTEKA STEAM" : "GRUPA KLIPÓW";
    const bg = $("gameHeroBg");
    if (selGame.has_hero) bg.style.backgroundImage = `url('/api/covers/${selGame.id}/hero')`;
    else if (selGame.has_header) bg.style.backgroundImage = `url('/api/covers/${selGame.id}/header')`;
    else bg.style.backgroundImage = "none";

    const cov = $("gameHeroCover");
    if (selGame.has_portrait || selGame.has_header) {
      cov.innerHTML = `<img src="/api/covers/${selGame.id}/portrait" alt="" />`;
    } else {
      cov.style.background = gameColor(selGame.name);
      cov.textContent = gameInitials(selGame.name);
    }
  } else {
    hero.classList.add("hidden");
  }

  let list = state.clips.slice();
  if (state.navFilter === "favorites") list = list.filter((c) => c.favorite);
  else if (state.navFilter.startsWith("folder:")) list = list.filter((c) => c.folder_id === state.navFilter.slice(7));
  else if (state.navFilter.startsWith("game:")) list = list.filter((c) => c.game_id === state.navFilter.slice(5));

  if (state.sourceFilter !== "ALL") list = list.filter((c) => c.source === state.sourceFilter);
  if (state.searchQuery.trim()) {
    const q = state.searchQuery.trim().toLowerCase();
    list = list.filter((c) =>
      c.title.toLowerCase().includes(q) ||
      (c.description || "").toLowerCase().includes(q) ||
      c.game_name.toLowerCase().includes(q)
    );
  }

  if (state.sortBy === "oldest") list.sort((a, b) => a.mtime - b.mtime);
  else if (state.sortBy === "largest") list.sort((a, b) => b.size - a.size);
  else if (state.sortBy === "longest") list.sort((a, b) => b.duration - a.duration);
  else list.sort((a, b) => b.mtime - a.mtime);

  // Update clean Pro Gallery Header
  const gHead = $("galleryHead");
  if (gHead) {
    gHead.classList.toggle("hidden", Boolean(selGame));
    let heading = "Wszystkie klipy";
    if (state.navFilter === "favorites") heading = "Ulubione";
    else if (state.navFilter.startsWith("folder:")) {
      const f = state.folders.find((x) => x.id === state.navFilter.slice(7));
      if (f) heading = f.name;
    }
    $("galleryTitle").textContent = heading;
    const totalSz = list.reduce((acc, x) => acc + (x.size || 0), 0);
    $("gallerySub").textContent = `${list.length} klipów • ${fmtBytes(totalSz)}`;
  }

  // Rebuilding the grid must not throw keyboard users back to the start of the page
  const focusedId = document.activeElement?.closest?.(".clip-card")?.dataset.clipId;
  const grid = $("clipsGrid");
  const sessEl = $("sessionsList");
  grid.innerHTML = "";
  if (sessEl) sessEl.innerHTML = "";
  state.lastRenderedClips = list;
  updateBulkBar();
  if (!list.length) {
    grid.classList.add("hidden");
    sessEl?.classList.add("hidden");
    $("emptyState").classList.remove("hidden");
    return;
  }
  $("emptyState").classList.add("hidden");

  if (state.galleryViewMode === "sessions" && sessEl) {
    grid.classList.add("hidden");
    sessEl.classList.remove("hidden");
    renderGallerySessions(list, sessEl);
    refocusCard(focusedId);
    return;
  }

  grid.classList.remove("hidden");
  sessEl?.classList.add("hidden");
  for (let idx = 0; idx < list.length; idx++) {
    grid.appendChild(createClipCard(list[idx], idx, list));
  }
  refocusCard(focusedId);
}

function refocusCard(clipId) {
  if (clipId) document.querySelector(`.clip-card[data-clip-id="${CSS.escape(clipId)}"]`)?.focus({ preventScroll: true });
}

function createClipCard(clip, idx, list) {
  const isSel = state.selectedClipIds.has(clip.id);
  const card = document.createElement("article");
  card.className = `clip-card ${isSel ? "bulk-selected" : ""}`;
  card.dataset.clipId = clip.id;
  card.setAttribute("role", "group");
  pressable(card, `${clip.title}, ${clip.game_name}`);
  const tc = (clip.audio_tracks || []).length;
  const spec = `${clip.height}p${Math.round(clip.fps || 60)}${tc > 1 ? ` • ${tc} ś.` : ""}`;

  card.innerHTML = `
    <div class="clip-thumb-wrap">
      <img src="/api/clips/${clip.id}/thumb" alt="" loading="lazy" />
      <button class="clip-select-chk" type="button" title="Zaznacz (Ctrl/Shift+Click)">${isSel ? "✓" : ""}</button>
      <span class="clip-badge-src">${esc(clip.source)}</span>
      <button class="clip-star-btn ${clip.favorite ? "active" : ""}" type="button" title="Ulubione">
        <svg class="ic" viewBox="0 0 24 24" fill="${clip.favorite ? "currentColor" : "none"}" stroke="currentColor" stroke-width="1.8"><path d="M12 2.5l2.9 6 6.6.9-4.8 4.6 1.2 6.5L12 17.4 6.1 20.5l1.2-6.5L2.5 9.4l6.6-.9L12 2.5z"/></svg>
      </button>
      <span class="clip-badge-meta">${spec}</span>
      <span class="clip-badge-dur">${fmtMinSec(clip.duration)}</span>
    </div>
    <div class="clip-body">
      <div class="clip-title"></div>
      ${clip.description ? `<div class="clip-desc"></div>` : ""}
      <div class="clip-foot">
        <span class="clip-game"></span>
        <span class="clip-date">${fmtDateShort(clip.mtime)} • ${fmtBytes(clip.size)}</span>
      </div>
    </div>
  `;
  card.querySelector(".clip-title").textContent = clip.title;
  if (clip.description) card.querySelector(".clip-desc").textContent = clip.description;
  card.querySelector(".clip-game").textContent = clip.game_name;

  // Hover Video Scrubbing (YouTube / Steam style silent preview)
  const thumbWrap = card.querySelector(".clip-thumb-wrap");
  let hoverTimer = null;
  let scrubVid = null;
  let scrubBar = null;
  let scrubFill = null;

  thumbWrap.addEventListener("mouseenter", () => {
    hoverTimer = setTimeout(() => {
      if (scrubVid) return;
      scrubVid = document.createElement("video");
      scrubVid.className = "hover-scrub-video";
      scrubVid.muted = true;
      scrubVid.playsInline = true;
      scrubVid.preload = "metadata";
      scrubVid.src = `/api/clips/${clip.id}/stream`;
      scrubBar = document.createElement("div");
      scrubBar.className = "hover-scrub-bar";
      scrubFill = document.createElement("div");
      scrubFill.className = "hover-scrub-fill";
      scrubBar.appendChild(scrubFill);
      thumbWrap.appendChild(scrubVid);
      thumbWrap.appendChild(scrubBar);
      scrubVid.play().catch(() => {});
    }, 220);
  });

  thumbWrap.addEventListener("mousemove", (e) => {
    if (!scrubVid || !Number.isFinite(scrubVid.duration) || scrubVid.duration <= 0) return;
    const r = thumbWrap.getBoundingClientRect();
    const pct = Math.min(1, Math.max(0, (e.clientX - r.left) / r.width));
    scrubVid.pause();
    scrubVid.currentTime = pct * scrubVid.duration;
    if (scrubFill) scrubFill.style.width = `${(pct * 100).toFixed(1)}%`;
  });

  thumbWrap.addEventListener("mouseleave", () => {
    clearTimeout(hoverTimer);
    if (scrubVid) {
      try { scrubVid.pause(); scrubVid.removeAttribute("src"); scrubVid.load(); scrubVid.remove(); } catch {}
      scrubVid = null;
    }
    if (scrubBar) { scrubBar.remove(); scrubBar = null; scrubFill = null; }
  });

  const toggleSelect = (shiftKey) => {
    if (shiftKey && state.lastSelectedIdx >= 0) {
      const lo = Math.min(state.lastSelectedIdx, idx);
      const hi = Math.max(state.lastSelectedIdx, idx);
      for (let k = lo; k <= hi; k++) state.selectedClipIds.add(list[k].id);
    } else {
      if (state.selectedClipIds.has(clip.id)) state.selectedClipIds.delete(clip.id);
      else state.selectedClipIds.add(clip.id);
    }
    state.lastSelectedIdx = idx;
    renderGallery();
  };

  card.querySelector(".clip-select-chk").addEventListener("click", (e) => {
    e.stopPropagation();
    toggleSelect(e.shiftKey);
  });
  card.querySelector(".clip-star-btn").addEventListener("click", async (e) => {
    e.stopPropagation();
    await api(`/api/clips/${clip.id}/meta`, { method: "PATCH", body: JSON.stringify({ favorite: !clip.favorite }) });
    await loadLibrary(true);
  });
  card.addEventListener("click", (e) => {
    if (e.ctrlKey || e.metaKey || e.shiftKey || state.selectedClipIds.size > 0) {
      toggleSelect(e.shiftKey);
      return;
    }
    openEditor(clip);
  });
  card.addEventListener("keydown", (e) => {
    if (e.target !== card) return;
    if (e.key === "ContextMenu" || (e.shiftKey && e.key === "F10")) {
      e.preventDefault();
      const r = card.getBoundingClientRect();
      openClipContextMenu(clip, r.left + 24, r.top + 24, true);
    } else if (e.key.startsWith("Arrow")) {
      moveCardFocus(card, e.key);
      e.preventDefault();
    }
  });
  card.addEventListener("contextmenu", (e) => {
    e.preventDefault();
    e.stopPropagation();
    openClipContextMenu(clip, e.clientX, e.clientY);
  });
  return card;
}

/** Arrow keys walk through the clips; up and down pick the nearest card in the next row. */
function moveCardFocus(card, key) {
  const cards = [...document.querySelectorAll(".gallery-view .clip-card")];
  const i = cards.indexOf(card);
  if (key === "ArrowLeft" || key === "ArrowRight") {
    cards[i + (key === "ArrowRight" ? 1 : -1)]?.focus();
    return;
  }
  const r = card.getBoundingClientRect();
  const down = key === "ArrowDown";
  const others = cards.map((c) => ({ c, b: c.getBoundingClientRect() })).filter(({ b }) => (down ? b.top > r.top + 8 : b.top < r.top - 8));
  others.sort((x, y) => Math.abs(x.b.top - r.top) - Math.abs(y.b.top - r.top) || Math.abs(x.b.left - r.left) - Math.abs(y.b.left - r.left));
  others[0]?.c.focus();
}

function renderGallerySessions(list, container) {
  // Cluster clips recorded within 90 minutes of each other into chronological gaming sessions
  const sorted = list.slice().sort((a, b) => (b.mtime || 0) - (a.mtime || 0));
  const sessions = [];
  for (const c of sorted) {
    const last = sessions[sessions.length - 1];
    if (last && Math.abs((last.minTs || 0) - (c.mtime || 0)) <= 5400) {
      last.clips.push(c);
      last.minTs = Math.min(last.minTs, c.mtime || 0);
      last.maxTs = Math.max(last.maxTs, c.mtime || 0);
      last.totalBytes += c.size || 0;
      last.games.add(c.game_name);
    } else {
      sessions.push({
        clips: [c],
        minTs: c.mtime || 0,
        maxTs: c.mtime || 0,
        totalBytes: c.size || 0,
        games: new Set([c.game_name]),
      });
    }
  }

  for (const sess of sessions) {
    const wrap = document.createElement("div");
    wrap.className = "session-group";
    const dStart = new Date((sess.minTs || 0) * 1000);
    const dEnd = new Date((sess.maxTs || 0) * 1000);
    const dateStr = dEnd.toLocaleDateString(uiLocale(), { weekday: "short", day: "2-digit", month: "short", year: "numeric" });
    const timeRange = sess.clips.length > 1
      ? `${String(dStart.getHours()).padStart(2, "0")}:${String(dStart.getMinutes()).padStart(2, "0")} – ${String(dEnd.getHours()).padStart(2, "0")}:${String(dEnd.getMinutes()).padStart(2, "0")}`
      : `${String(dEnd.getHours()).padStart(2, "0")}:${String(dEnd.getMinutes()).padStart(2, "0")}`;
    const gamesTxt = Array.from(sess.games).slice(0, 3).join(", ");

    wrap.innerHTML = `
      <div class="session-header">
        <div class="session-title-wrap">
          <strong></strong>
          <span>${dateStr} • ${timeRange} • ${sess.clips.length} ${sess.clips.length === 1 ? "klip" : "klipów"} • ${fmtBytes(sess.totalBytes)}</span>
        </div>
        <div class="session-header-actions">
          ${sess.clips.length >= 2 ? `<button class="btn-secondary btn-xs btn-merge-session" type="button">Sklej sesję w kompilację (${sess.clips.length})</button>` : ""}
        </div>
      </div>
      <div class="session-clips-grid"></div>
    `;
    wrap.querySelector(".session-title-wrap strong").textContent = `Sesja: ${gamesTxt}`;

    const mergeBtn = wrap.querySelector(".btn-merge-session");
    if (mergeBtn) {
      mergeBtn.addEventListener("click", async () => {
        // Chronological order (oldest -> newest) for compilation!
        const chronoIds = sess.clips.slice().sort((a, b) => (a.mtime || 0) - (b.mtime || 0)).map((x) => x.id);
        mergeBtn.disabled = true;
        toast(`Sklejanie sesji (${chronoIds.length} klipów) w jedną kompilację MP4...`);
        try {
          const r = await runJob("/api/clips/merge", { clip_ids: chronoIds });
          await loadLibrary(true);
          toast(`Gotowa kompilacja sesji: ${r.filename} (${r.size_mb} MB w ${r.elapsed_sec}s)`, "success");
        } catch (e) {
          jobFailed("Błąd sklejania sesji", e);
        } finally {
          mergeBtn.disabled = false;
        }
      });
    }

    const cGrid = wrap.querySelector(".session-clips-grid");
    sess.clips.forEach((clip) => {
      const idx = list.indexOf(clip);
      cGrid.appendChild(createClipCard(clip, idx >= 0 ? idx : 0, list));
    });
    container.appendChild(wrap);
  }
}

function updateBulkBar() {
  const bar = $("bulkActionBar");
  if (!bar) return;
  const count = state.selectedClipIds.size;
  bar.classList.toggle("hidden", count === 0);
  if ($("bulkCountLabel")) $("bulkCountLabel").textContent = `Zaznaczono: ${count}`;
  if ($("btnBulkMerge")) $("btnBulkMerge").disabled = count < 2;
  const sel = $("bulkFolderSelect");
  if (sel) {
    sel.innerHTML = `<option value="">Przenieś do folderu...</option><option value="__none__">Bez folderu</option>`;
    for (const f of state.folders) {
      const opt = document.createElement("option");
      opt.value = f.id;
      opt.textContent = f.name;
      sel.appendChild(opt);
    }
  }
}
