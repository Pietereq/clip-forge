"use strict";
// Export queue: jobs run one after another in the program, this file shows and cancels them

const jobWaiters = new Map(); // job id -> { resolve, reject }
const JOB_NAMES = { export: "Eksport", audio: "Eksport dźwięku", optimize: "Zmniejszanie", trim: "Przycinanie", merge: "Sklejanie" };

/** Sends a job to the queue and resolves with its result once it is done. */
async function runJob(url, body) {
  const { job_id: id } = await api(url, { method: "POST", body: JSON.stringify(body) });
  if (state.jobs.filter(isActiveJob).length > 1) toast("Dodano do kolejki");
  const done = new Promise((resolve, reject) => jobWaiters.set(id, { resolve, reject }));
  // A very short job may have finished before the answer with its id arrived
  setJobs((await api("/api/jobs")).jobs);
  return done;
}

const isActiveJob = (j) => j.state === "queued" || j.state === "running";

function settleJob(job) {
  const w = jobWaiters.get(job.id);
  if (!w || isActiveJob(job)) return;
  jobWaiters.delete(job.id);
  if (job.state === "done") w.resolve(job.result);
  else w.reject(Object.assign(new Error(job.error || "Anulowano"), { cancelled: job.state === "cancelled" }));
}

function jobFailed(what, e) {
  if (e.cancelled) toast("Anulowano");
  else toast(`${what}: ${e.message}`, "error");
}

function setJobs(jobs) {
  state.jobs = jobs || [];
  state.jobs.forEach(settleJob);
  renderJobs();
  showClipJob();
}

function updateJobProgress(msg) {
  const job = state.jobs.find((j) => j.id === msg.job_id);
  if (!job) return;
  job.percent = msg.percent;
  job.stage = msg.stage;
  for (const row of document.querySelectorAll(`[data-job="${msg.job_id}"]`)) fillJobRow(row, job);
  showClipJob();
}

function cancelJob(id) {
  api(`/api/jobs/${id}/cancel`, { method: "POST" }).catch((e) => toast(e.message, "error"));
}

function fillJobRow(row, job) {
  row.querySelector(".job-stage").textContent = job.stage;
  row.querySelector(".job-pct").textContent = job.state === "running" ? `${Math.round(job.percent)}%` : "";
  row.querySelector(".progress-fill").style.width = `${job.percent}%`;
}

function jobRow(job) {
  const row = document.createElement("div");
  row.className = "job-row";
  row.dataset.job = job.id;
  row.innerHTML = `
    <div class="job-head"><strong class="job-kind"></strong><span class="job-title" data-user></span><span class="job-pct mono-val"></span></div>
    <div class="progress-rail"><div class="progress-fill"></div></div>
    <div class="job-foot"><span class="job-stage"></span><button class="btn-secondary btn-xs" type="button">Anuluj</button></div>
  `;
  row.querySelector(".job-kind").textContent = JOB_NAMES[job.kind] || job.kind;
  row.querySelector(".job-title").textContent = job.title;
  row.querySelector("button").addEventListener("click", () => cancelJob(job.id));
  fillJobRow(row, job);
  return row;
}

function renderJobs() {
  const active = state.jobs.filter(isActiveJob);
  for (const id of ["jobsDockList", "jobsModalList"]) $(id).replaceChildren(...active.map(jobRow));
  $("jobsDock").classList.toggle("hidden", active.length === 0);
  $("jobsModalSection").classList.toggle("hidden", active.length === 0);
  $("btnEditorJobs").classList.toggle("hidden", active.length === 0);
  $("btnEditorJobs").textContent = `Kolejka: ${active.length}`;
}

/** Progress of the open clip, shown next to the export options. */
function showClipJob() {
  const job = state.activeClip && state.jobs.find((j) => isActiveJob(j) && j.clip_id === state.activeClip.id);
  $("progressBox").classList.toggle("hidden", !job);
  if (!job) return;
  $("progressBox").dataset.jobId = job.id;
  $("progressStage").textContent = job.stage;
  $("progressPct").textContent = job.state === "running" ? `${Math.round(job.percent)}%` : "";
  $("progressBar").style.width = `${job.percent}%`;
}

$("btnCancelExport").addEventListener("click", () => cancelJob($("progressBox").dataset.jobId));
$("btnEditorJobs").addEventListener("click", () => openModal("historyModal"));
