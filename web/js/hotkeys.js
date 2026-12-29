"use strict";
// Recording a new hotkey

// ==================== INTERACTIVE HOTKEY / MOUSE BUTTON RECORDER ====================
function setHotkeyUI(spec, target = "primary") {
  if (target === "secondary") {
    state.secondaryHotkey = spec || "Alt+F9";
    if ($("cfgSecondaryHotkeyLabel")) $("cfgSecondaryHotkeyLabel").textContent = state.secondaryHotkey;
    return;
  }
  if (target === "marker") {
    state.markerHotkey = spec || "Alt+F8";
    if ($("cfgMarkerHotkeyLabel")) $("cfgMarkerHotkeyLabel").textContent = state.markerHotkey;
    return;
  }
  state.hotkey = spec || "Alt+F10";
  if ($("recHotkeyLabel")) $("recHotkeyLabel").textContent = state.hotkey;
  if ($("cfgHotkeyLabel")) $("cfgHotkeyLabel").textContent = state.hotkey;
  if (state.recState.mode === "idle" && $("recPillSub")) {
    $("recPillSub").textContent = `${state.hotkey} • Auto-Audio`;
  }
}

let activeHotkeyBtn = null;

function stopHotkeyCapture(restore = true) {
  state.recordingHotkey = false;
  window.removeEventListener("keydown", onCaptureKeyDown, true);
  window.removeEventListener("mousedown", onCaptureMouseDown, true);
  if (activeHotkeyBtn) {
    activeHotkeyBtn.classList.remove("recording");
    const sm = activeHotkeyBtn.querySelector("small");
    if (sm) sm.textContent = "Zmień";
    activeHotkeyBtn = null;
  }
  if (restore) {
    const cur = state.activeHotkeyTarget === "secondary" ? state.secondaryHotkey
      : state.activeHotkeyTarget === "marker" ? state.markerHotkey : state.hotkey;
    setHotkeyUI(cur, state.activeHotkeyTarget);
  }
}

async function commitHotkey(spec) {
  const tgt = state.activeHotkeyTarget || "primary";
  stopHotkeyCapture(false);
  setHotkeyUI(spec, tgt);
  const field = tgt === "secondary" ? "secondary_hotkey" : tgt === "marker" ? "marker_hotkey" : "hotkey";
  try {
    await api("/api/config", { method: "POST", body: JSON.stringify({ recorder: { [field]: spec } }) });
    toast(`Ustawiono skrót (${tgt === "secondary" ? "drugi klip" : tgt === "marker" ? "marker" : "klip"}): ${spec}`, "success");
  } catch (e) {
    toast(`Błąd zapisu skrótu: ${e.message}`, "error");
  }
}

function normalizeCapturedKey(e) {
  const code = e.code || "";
  const key = e.key || "";
  if (["Control", "Alt", "Shift", "Meta"].includes(key)) return null;
  if (/^F([1-9]|1[0-9]|2[0-4])$/.test(key)) return key;
  if (code.startsWith("Key") && code.length === 4) return code.slice(3);
  if (code.startsWith("Digit") && code.length === 6) return code.slice(5);
  if (code.startsWith("Numpad")) {
    const rest = code.slice(6);
    if (/^[0-9]$/.test(rest)) return `Numpad${rest}`;
    if (rest === "Multiply") return "Numpad*";
    if (rest === "Add") return "Numpad+";
    if (rest === "Subtract") return "Numpad-";
    if (rest === "Decimal") return "Numpad.";
    if (rest === "Divide") return "Numpad/";
  }
  const map = {
    Insert: "Insert", Delete: "Delete", Home: "Home", End: "End",
    PageUp: "PageUp", PageDown: "PageDown", Pause: "Pause",
    PrintScreen: "PrintScreen", ScrollLock: "ScrollLock", Space: "Space",
    Backquote: "`", Minus: "-", Equal: "=", BracketLeft: "[", BracketRight: "]",
    Backslash: "\\", Semicolon: ";", Quote: "'", Comma: ",", Period: ".", Slash: "/"
  };
  return map[code] || map[key] || (key.length === 1 ? key.toUpperCase() : null);
}

function formatModPrefix(e) {
  const mods = [];
  if (e.ctrlKey) mods.push("Ctrl");
  if (e.altKey) mods.push("Alt");
  if (e.shiftKey) mods.push("Shift");
  return mods;
}

function onCaptureKeyDown(e) {
  e.preventDefault();
  e.stopPropagation();
  if (e.key === "Escape") { stopHotkeyCapture(true); return; }
  const main = normalizeCapturedKey(e);
  if (!main) return;
  const parts = [...formatModPrefix(e), main];
  commitHotkey(parts.join("+"));
}

function onCaptureMouseDown(e) {
  // Allow Middle (1), Mouse4 (3), Mouse5 (4); ignore Left (0) / Right (2) so user can cancel cleanly
  if (![1, 3, 4].includes(e.button)) {
    if (!e.target.closest(".hotkey-btn")) stopHotkeyCapture(true);
    return;
  }
  e.preventDefault();
  e.stopPropagation();
  const btnName = e.button === 1 ? "Middle" : e.button === 3 ? "Mouse4" : "Mouse5";
  const parts = [...formatModPrefix(e), btnName];
  commitHotkey(parts.join("+"));
}

function startHotkeyCapture(btnEl, target = "primary") {
  if (state.recordingHotkey) { stopHotkeyCapture(true); return; }
  state.recordingHotkey = true;
  state.activeHotkeyTarget = target;
  activeHotkeyBtn = btnEl;
  btnEl.classList.add("recording");
  const span = btnEl.querySelector("span");
  const sm = btnEl.querySelector("small");
  if (span) span.textContent = "Wciśnij klawisz / Mouse4...";
  if (sm) sm.textContent = "Esc = anuluj";
  window.addEventListener("keydown", onCaptureKeyDown, true);
  window.addEventListener("mousedown", onCaptureMouseDown, true);
}

$("recHotkeyBtn")?.addEventListener("click", (e) => { e.stopPropagation(); startHotkeyCapture($("recHotkeyBtn"), "primary"); });
$("cfgHotkeyBtn")?.addEventListener("click", (e) => { e.stopPropagation(); startHotkeyCapture($("cfgHotkeyBtn"), "primary"); });
$("cfgSecondaryHotkeyBtn")?.addEventListener("click", (e) => { e.stopPropagation(); startHotkeyCapture($("cfgSecondaryHotkeyBtn"), "secondary"); });
$("cfgMarkerHotkeyBtn")?.addEventListener("click", (e) => { e.stopPropagation(); startHotkeyCapture($("cfgMarkerHotkeyBtn"), "marker"); });
