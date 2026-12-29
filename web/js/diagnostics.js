"use strict";
// Settings: the game list and diagnostics

const GAME_SOURCES = { steam: "Steam", epic: "Epic", riot: "Riot", windows: "lista gier Windows", engine: "silnik gry", fullscreen: "pełny ekran", manual: "dodane ręcznie" };

async function loadGames() {
  try {
    const data = await api("/api/games");
    renderKnownGames(data.games || []);
    const sel = $("gameAddSelect");
    sel.innerHTML = `<option value="">Wybierz uruchomiony program...</option>`;
    for (const r of data.running || []) {
      const opt = document.createElement("option");
      opt.value = r.process;
      opt.dataset.title = r.title;
      opt.dataset.user = "";
      opt.textContent = `${r.process} — ${r.title.slice(0, 60)}`;
      sel.appendChild(opt);
    }
  } catch (e) { toast(e.message, "error"); }
}

async function changeGame(change) {
  try {
    await api("/api/games", { method: "POST", body: JSON.stringify(change) });
    await loadGames();
  } catch (e) { toast(e.message, "error"); }
}

function renderKnownGames(games) {
  const list = $("knownGamesList");
  list.innerHTML = games.length ? "" : `<div class="tiny-label">Lista jest pusta. Gry pojawią się tu po pierwszym uruchomieniu.</div>`;
  for (const g of games) {
    const row = document.createElement("div");
    row.className = `gp-item ${g.ignored ? "game-ignored" : ""}`;
    row.innerHTML = `
      <div class="gp-item-info"><input type="text" class="game-name-input" maxlength="80" aria-label="Nazwa gry" /><span></span></div>
      <div class="history-actions">
        <button class="btn-secondary btn-xs" data-ignore type="button">${g.ignored ? "To jest gra" : "To nie jest gra"}</button>
        <button class="btn-secondary btn-xs" data-remove type="button">Usuń z listy</button>
      </div>
    `;
    const name = row.querySelector("input");
    name.value = g.name;
    name.addEventListener("change", () => { if (name.value.trim()) changeGame({ process: g.process, name: name.value.trim() }); });
    row.querySelector("span").textContent = `${g.process}.exe • ${g.ignored ? "pomijane" : GAME_SOURCES[g.source] || g.source}`;
    row.querySelector("[data-ignore]").addEventListener("click", () => changeGame({ process: g.process, ignored: !g.ignored }));
    row.querySelector("[data-remove]").addEventListener("click", () => changeGame({ process: g.process, remove: true }));
    list.appendChild(row);
  }
}

$("btnAddGame").addEventListener("click", () => {
  const opt = $("gameAddSelect").selectedOptions[0];
  if (!opt?.value) { toast("Wybierz program z listy", "error"); return; }
  const title = opt.dataset.title || "";
  changeGame({ process: opt.value, name: title.length <= 60 ? title : opt.value, ignored: false });
});

function diagLine(label, value, warn = false) {
  const row = document.createElement("div");
  row.className = `plan-line ${warn ? "diag-warn" : ""}`;
  row.append(document.createElement("span"), document.createElement("strong"));
  row.firstChild.textContent = label;
  row.lastChild.textContent = value;
  return row;
}

let diagTimer = null;

async function loadDiagnostics() {
  clearTimeout(diagTimer);
  if ($("settingsModal").classList.contains("hidden")) return;
  try {
    const d = await api("/api/diagnostics");
    const r = d.recorder;
    const lines = [];
    if (r.active) {
      const s = r.stats;
      lines.push(
        diagLine("Nagrywanie", r.mode === "replay" ? "Bufor Replay" : "Nagrywanie pliku"),
        diagLine("Koder", r.encoder),
        diagLine("Obraz", r.capture_method, r.capture_method.startsWith("GDI")),
        diagLine("Klatki na sekundę", s.fps.toFixed(1)),
        diagLine("Zgubione klatki", `${s.dropped} (${s.dropped_percent}%)`, s.dropped_percent > 1),
        diagLine("Powtórzone klatki", String(s.duplicated)),
        diagLine("Prędkość kodowania", `${s.speed.toFixed(2)}×`, s.speed > 0 && s.speed < 0.97),
        diagLine("Ścieżki dźwięku", r.audio_tracks.map((t) => t.name + (t.error ? ` (${t.error})` : "")).join(", ") || "—", r.audio_tracks.some((t) => t.error)),
        diagLine("Wznowienia po awarii", String(r.restarts), r.restarts > 0),
      );
    } else lines.push(diagLine("Nagrywanie", "wyłączone"));
    for (const e of d.encoders) lines.push(diagLine(e.label, e.available ? e.codecs.map((c) => ({ h264: "H.264", hevc: "HEVC", av1: "AV1" }[c])).join(", ") : "niedostępny"));
    lines.push(diagLine("Koder eksportu", d.export_encoder), diagLine("Pamięć programu", `${d.memory_mb} MB`), diagLine("Wersja", `${d.app_version} • Windows ${d.windows}`));
    $("diagSummary").replaceChildren(...lines);

    $("diagProblems").replaceChildren(...d.problems.map((p) => {
      const row = document.createElement("div");
      row.className = `diag-problem ${p.level}`;
      const when = document.createElement("span");
      when.className = "mono-val";
      when.textContent = fmtDateShort(p.ts);
      const text = document.createElement("span");
      text.dataset.user = "";
      text.textContent = p.message;
      row.append(when, text);
      return row;
    }));
    $("diagNoProblems").classList.toggle("hidden", d.problems.length > 0);
    $("btnDiagClear").classList.toggle("hidden", d.problems.length === 0);
  } catch (e) { console.error(e); }
  diagTimer = setTimeout(loadDiagnostics, 2000);
}

$("btnDiagClear").addEventListener("click", async () => { await api("/api/diagnostics/clear", { method: "POST" }); loadDiagnostics(); });
$("btnDiagLog").addEventListener("click", () => api("/api/diagnostics/open-log", { method: "POST" }).catch((e) => toast(e.message, "error")));
