"use strict";
// Window-wide handlers and start

document.querySelectorAll("[data-close-modal]").forEach((b) => b.addEventListener("click", () => closeModal(b.dataset.closeModal)));
document.querySelectorAll(".modal-backdrop").forEach((bg) => bg.addEventListener("click", (e) => { if (e.target === bg) closeModal(bg.id); }));

window.addEventListener("resize", () => { if (state.view === "editor") redrawAllWaveforms(); });

// Keyboard shortcuts (Pro NLE: Space/J/K/L, I/O, S=Split, Delete=Cut seg, ,/.=1 frame, Ctrl+Z/Y=Undo/Redo)
document.addEventListener("keydown", (e) => {
  if (state.recordingHotkey) return;
  if (e.key === "Escape") {
    const open = [...document.querySelectorAll(".modal-backdrop:not(.hidden)")].pop();
    if (open) { closeModal(open.id); return; }
  }
  if (document.querySelector(".modal-backdrop:not(.hidden)")) return;
  // Space and Enter belong to the focused button, not to the player
  if (e.target.closest("button, summary") && (e.key === " " || e.key === "Enter")) return;
  if (["INPUT", "TEXTAREA", "SELECT"].includes(e.target.tagName)) return;
  if (state.view !== "editor" || !state.activeClip) return;
  const frameStep = 1 / Math.max(state.activeClip?.fps || 60, 24);
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "z") { e.preventDefault(); e.shiftKey ? redoEdit() : undoEdit(); }
  else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "y") { e.preventDefault(); redoEdit(); }
  else if (e.code === "Space" || e.key.toLowerCase() === "k") { e.preventDefault(); togglePlay(); }
  else if (e.key.toLowerCase() === "j") { e.preventDefault(); video.currentTime = Math.max(0, (video.currentTime || 0) - 2); updateTimelineUI(); }
  else if (e.key.toLowerCase() === "l") { e.preventDefault(); video.currentTime = Math.min(getClipDuration(), (video.currentTime || 0) + 2); updateTimelineUI(); }
  else if (e.key.toLowerCase() === "i") { e.preventDefault(); pushUndo(); state.trimStart = Math.min(video.currentTime, state.trimEnd - 0.5); state.keepSegments = []; updateTimelineUI(); schedulePlan(); }
  else if (e.key.toLowerCase() === "o") { e.preventDefault(); pushUndo(); state.trimEnd = Math.max(video.currentTime, state.trimStart + 0.5); state.keepSegments = []; updateTimelineUI(); schedulePlan(); }
  else if (e.key.toLowerCase() === "s" && !e.ctrlKey) { e.preventDefault(); splitAtPlayhead(); }
  else if (e.key === "Delete" && state.selectedSegIdx >= 0) { e.preventDefault(); deleteKeepSegment(state.selectedSegIdx); }
  else if (e.key.toLowerCase() === "m") { e.preventDefault(); pushUndo(); addMuteSegment(); }
  else if (e.key === ",") { e.preventDefault(); video.pause(); video.currentTime = Math.max(0, (video.currentTime || 0) - frameStep); updateTimelineUI(); }
  else if (e.key === ".") { e.preventDefault(); video.pause(); video.currentTime = Math.min(getClipDuration(), (video.currentTime || 0) + frameStep); updateTimelineUI(); }
  else if (e.key === "ArrowLeft") { e.preventDefault(); video.pause(); video.currentTime = Math.max(0, (video.currentTime || 0) - (e.shiftKey ? 1.0 : frameStep)); updateTimelineUI(); }
  else if (e.key === "ArrowRight") { e.preventDefault(); video.pause(); video.currentTime = Math.min(getClipDuration(), (video.currentTime || 0) + (e.shiftKey ? 1.0 : frameStep)); updateTimelineUI(); }
  else if (e.key === "Escape") { setView("gallery"); }
  else if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) { e.preventDefault(); runExport(false); }
});

// Boot
connectBridge();
Promise.all([loadStatus(), loadLibrary()]).finally(() => window.chrome.webview.postMessage({ type: "ready" }));
