import { byId } from "/common.js";

export const categories = Object.freeze(["OK", "Errors", "Warnings"]);
const storageKey = "media-taxi.activity-categories.v1";
export function parseSelection(value) {
  try {
    const parsed = JSON.parse(value);
    if (Array.isArray(parsed) && parsed.every(item => categories.includes(item))) return new Set(parsed);
  } catch { /* Missing, blocked or malformed browser storage shows all activity. */ }
  return new Set(categories);
}
function load() { try { return parseSelection(globalThis.localStorage?.getItem(storageKey)); } catch { return new Set(categories); } }
let selected = load(), updateMenu = () => {};
const listeners = new Set();
export const selection = () => [...selected];
export const filtersActive = () => selected.size !== categories.length;
export function activityCategory(job) {
  if (categories.includes(job.activityCategory)) return job.activityCategory;
  if (["Failed", "MoveFailed"].includes(job.stage) || job.stage === "Existing" && job.location === "Failed" || job.hiresPhase === "Failed" || job.waitCode === "SourceBlocked" || job.proxyStatus === "Failed" || job.destinations?.some(d => d.copyStatus === "Failed" || d.availability === "Missing" && (d.copyStatus === "Existing" || d.copyStatus === "Succeeded" && d.inventoryConfirmed || job.stage === "Existing"))) return "Errors";
  if (job.isDuplicate || job.mode === "Transcoded" || ["CleanupPending", "Existing"].includes(job.stage) || job.destinations?.some(d => d.copyStatus === "Existing" || ["Removed", "Unknown"].includes(d.availability) && ["Succeeded", "Existing"].includes(d.copyStatus))) return "Warnings";
  return "OK";
}
export const includesJob = job => selected.has(activityCategory(job));
export function subscribeFilters(listener) { listeners.add(listener); return () => listeners.delete(listener); }
export function setSelection(values) {
  selected = new Set(values.filter(value => categories.includes(value)));
  try { globalThis.localStorage?.setItem(storageKey, JSON.stringify([...selected])); } catch { /* In-memory filters still work. */ }
  updateMenu(); for (const listener of listeners) listener();
}

export function initializeActivityFilters() {
  const control = byId("activity-control"), toggle = byId("activity-filter-toggle"), menu = byId("activity-filter-menu");
  if (control.dataset.filtersReady) return;
  control.dataset.filtersReady = "true";
  menu.hidden = true;
  const buttons = categories.map((category, index) => ({ category, button: byId(["filter-ok", "filter-errors", "filter-warnings"][index]) }));
  function close(focus = false) { menu.hidden = true; toggle.setAttribute("aria-expanded", "false"); if (focus) toggle.focus(); }
  function open() { menu.hidden = false; toggle.setAttribute("aria-expanded", "true"); buttons[0].button.focus(); }
  updateMenu = () => {
    const active = filtersActive(); control.classList.toggle("filters-active", active); control.dataset.filtered = String(active);
    control.title = active ? `Activity filters active: ${selection().join(", ") || "none selected"}` : "Activity: showing all categories";
    for (const { category, button } of buttons) { const checked = selected.has(category); button.setAttribute("aria-checked", String(checked)); button.textContent = `${checked ? "✓" : "　"} ${category}`; }
  };
  updateMenu();
  toggle.addEventListener("click", event => { event.stopPropagation(); if (menu.hidden) open(); else close(); });
  toggle.addEventListener("keydown", event => { if (["ArrowDown", "ArrowUp"].includes(event.key)) { event.preventDefault(); open(); } });
  for (const { category, button } of buttons) button.addEventListener("click", () => {
    const next = new Set(selected); if (next.has(category)) next.delete(category); else next.add(category); setSelection([...next]);
  });
  menu.addEventListener("keydown", event => {
    const index = buttons.findIndex(item => item.button === document.activeElement);
    const next = event.key === "Home" ? 0 : event.key === "End" ? buttons.length - 1 : event.key === "ArrowDown" ? (index + 1) % buttons.length : event.key === "ArrowUp" ? (index + buttons.length - 1) % buttons.length : null;
    if (next !== null) { event.preventDefault(); buttons[next].button.focus(); }
  });
  document.addEventListener("keydown", event => { if (event.key === "Escape" && !menu.hidden) { event.preventDefault(); close(true); } });
  document.addEventListener("click", event => { if (!control.contains(event.target)) close(); });
  window.addEventListener("storage", event => { if (event.key === storageKey) { selected = load(); updateMenu(); for (const listener of listeners) listener(); } });
}
