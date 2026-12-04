import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";
import { fileURLToPath } from "node:url";

const root = fileURLToPath(new URL("../src/MediaTaxi/wwwroot/", import.meta.url));
class Node {
  constructor(tag) { this.tag = tag; this.children = []; this.dataset = {}; this.listeners = {}; this.attributes = {}; this.hidden = false; this.text = ""; this.style = { setProperty: (key, value) => this.style[key] = value }; this.classList = { toggle() {} }; }
  get childNodes() { return this.children; }
  get isConnected() { return !!this.parent || this.tag === "body"; }
  get textContent() { return this.text + this.children.map(child => child.textContent).join(""); }
  set textContent(value) { this.replaceChildren(); this.text = String(value); }
  append(...nodes) { for (const node of nodes) { node.remove(); node.parent = this; this.children.push(node); } }
  remove() { if (this.parent) { this.parent.children.splice(this.parent.children.indexOf(this), 1); this.parent = undefined; } }
  replaceChildren(...nodes) { for (const node of [...this.children]) node.remove(); this.append(...nodes); }
  insertBefore(node, reference) { node.remove(); node.parent = this; this.children.splice(reference ? this.children.indexOf(reference) : this.children.length, 0, node); }
  setAttribute(key, value) { this.attributes[key] = value; }
  removeAttribute(key) { delete this.attributes[key]; }
  addEventListener(key, listener) { (this.listeners[key] ||= []).push(listener); }
  contains(node) { return this === node || this.children.some(child => child.contains(node)); }
  focus() { document.activeElement = this; }
  getBoundingClientRect() { return { top: 100, bottom: 142, left: 10, width: 128, height: 30 }; }
  async fire(key, event = {}) { for (const listener of this.listeners[key] || []) await listener({ preventDefault() {}, stopPropagation() {}, ...event }); }
}
const body = new Node("body"), document = new Node("document"), window = new Node("window");
const html = fs.readFileSync(root + "index.html", "utf8");
for (const page of [html, fs.readFileSync(root + "system.html", "utf8")]) {
  assert.match(page, /rel="icon" href="\/favicon\.ico\?v=1\.1\.1"/);
  assert.match(page, /<div class="brand" role="img" aria-label="Media Taxi"><img class="brand-mark" src="\/brand\/media-taxi-logo\.png\?v=1\.1\.1" width="2155" height="399" alt="" aria-hidden="true"><\/div>/);
  assert.match(page, /src="\/brand\.js\?v=1\.1\.1"/);
  assert.doesNotMatch(page, /<h1>Media Taxi Ingest<\/h1>/);
}
const brandCss = fs.readFileSync(root + "styles.css", "utf8");
assert.match(brandCss, /\.site-header\s*\{[^}]*padding:\s*0 12px 0 6px;/);
assert.match(brandCss, /\.brand-mark\s*\{[^}]*width:\s*auto;[^}]*height:\s*23px;[^}]*object-fit:\s*contain;/);
const nodes = new Map([...html.matchAll(/id="([^"]+)"/g)].map(match => [match[1], new Node("div")]));
for (const node of nodes.values()) body.append(node);
document.body = body; document.createElement = tag => new Node(tag); document.getElementById = id => { assert(nodes.has(id), id); return nodes.get(id); };
window.dispatchEvent = event => window.fire(event.type, event);
const timers = new Map(); let timerId = 0;
const stored = new Map(); let blockStorage = false;
const localStorage = { getItem(key) { if (blockStorage) throw new Error("Storage blocked"); return stored.get(key) ?? null; }, setItem(key, value) { if (blockStorage) throw new Error("Storage blocked"); stored.set(key, value); } };
const destinations = Array.from({ length: 4 }, (_, index) => ({ id: `server-${index}`, name: `TLV${index + 1}`, copyStatus: "Succeeded", inventoryConfirmed: true, availability: "OK" }));
let snapshot = { revision: 1, timeZone: "Asia/Jerusalem", jobs: Array.from({ length: 500 }, (_, index) => ({ id: String(index), clipName: `CLIP_${index}`, originalName: `CLIP_${index}.mxf`, arrivalUtc: "2026-11-28T10:00:00Z", stage: "Done", mode: "Native", hiresPhase: "Complete", processingComplete: true, mediaSummary: "MXF/ Intra 1920x1080 50fps / 2ch / Dur: 1:31", proxyStatus: "Ready", destinations })) };
const system = { servers: destinations.map(item => ({ ...item, ready: true })), processingReady: true, errors: [] };
let requests = 0;
const context = vm.createContext({ console, document, window, localStorage, innerWidth: 1920, innerHeight: 1080, Intl, Date, AbortController,
  CustomEvent: class { constructor(type, { detail }) { this.type = type; this.detail = detail; } },
  setInterval() {}, clearInterval() {}, setTimeout: callback => { timers.set(++timerId, callback); return timerId; }, clearTimeout: id => timers.delete(id),
  EventSource: class { addEventListener() {} close() {} },
  fetch: async url => ({ ok: true, json: async () => {
    if (url.startsWith("/api/jobs/")) return { destinationDiagnostics: { "server-0": "FULL ERROR\n" + "x".repeat(3000) } };
    if (url === "/api/jobs?view=all") { requests++; return snapshot; }
    if (url === "/api/system") return system;
    if (url === "/api/statistics/daily") return { timeZone: "Asia/Jerusalem", trackingStartedUtc: "2026-12-04T08:00:00Z", days: Array.from({ length: 7 }, (_, i) => ({ date: `2026-12-${String(10-i).padStart(2, "0")}`, coverage: "Full", native: 1, transcoded: 2, proxies: 3, copies: 4, errors: 5, total: 15 })) };
    return { imported: 500, nativeImported: 499, transcodedImported: 1, proxyCompletions: 490 };
  } })
});
const modules = new Map();
function moduleFor(name) {
  if (!modules.has(name)) modules.set(name, new vm.SourceTextModule(fs.readFileSync(root + name, "utf8") + (name === "app.js" ? "\nexport { render, schedule };" : name === "system.js" ? "\nexport { renderSystem };" : ""), { context, identifier: name }));
  return modules.get(name);
}
const app = moduleFor("app.js"); await app.link(name => moduleFor(name.slice(1))); await app.evaluate(); await new Promise(setImmediate);
async function flushTimers() { for (const [id, callback] of [...timers]) { timers.delete(id); await callback(); } await new Promise(setImmediate); }
await flushTimers();
const table = nodes.get("activity-body");
assert.equal(table.children.length, 500); assert.equal(table.children[0].children.length, 9);
const row = table.children[0], nativeBox = row.children[3].children[0];
assert.equal(nativeBox.attributes["aria-label"], "Native"); assert.equal(nativeBox.style["--progress"], "100%");
const indicators = modules.get("indicators.js").namespace;
assert.equal(indicators.processingState({ stage: "Probing" }).progress, 0);
assert.equal(indicators.processingState({ mode: "Transcoded", processingComplete: true }).label, "Transcoded");
assert.equal(indicators.processingState({ mode: "Transcoded", processingComplete: true }).tone, "yellow");
assert.equal(indicators.processingState({ mode: "Native", processingComplete: true, proxyStatus: "Failed", stage: "Done" }).tone, "green");
const skipReason = "Not run because input processing terminated: Unsupported input";
assert.deepEqual(JSON.parse(JSON.stringify(indicators.proxyState({ proxyStatus: "Skipped", downstreamSkipReason: skipReason }))),
  { label: "Skipped", tone: "neutral", progress: 0, detail: skipReason, failure: false, active: false });
assert.equal(indicators.destinationState({ destinations: [{ id: "skip", copyStatus: "Skipped", skipReason }] }, "skip").detail, skipReason);
assert.equal(indicators.destinationState({ destinations: [{ id: "pending", copyStatus: "NotAttempted" }] }, "pending").label, "Pending");
assert.equal(indicators.proxyState({ proxyStatus: "Ready", downstreamSkipReason: skipReason }).label, "Ready");
assert.equal(indicators.proxyState({ proxyStatus: "Failed", downstreamSkipReason: skipReason }).tone, "red");
for (const [availability, label] of [["Removed", "Removed"], ["Unknown", "Unknown"], ["Missing", "Missing"]])
  assert.equal(indicators.destinationState({ destinations: [{ ...destinations[0], availability }] }, "server-0").label, label);
const copying = indicators.destinationState({ destinations: [{ ...destinations[0], inventoryConfirmed: false }] }, "server-0");
assert.equal(copying.label, "Copying"); assert.equal(copying.tone, "yellow"); assert.equal(copying.progress, 100);
snapshot = { ...snapshot, jobs: snapshot.jobs.map((job, index) => index ? job : { ...job, destinations: job.destinations.map((dest, i) => i ? dest : { ...dest, copyStatus: "Failed", error: "Short error" }) }) };
window.dispatchEvent({ type: "taxi-connection", detail: false }); assert(nodes.get("footer-message").textContent.includes("disconnected"));
for (let i = 0; i < 20; i++) app.namespace.schedule();
assert.equal(timers.size, 1); await flushTimers();
app.namespace.render(snapshot);
assert.equal(table.children.length, 500); assert.equal(table.children[0], row); assert.equal(row.children[3].children[0], nativeBox);
const failing = table.children[0].children[5].children[0]; assert.equal(failing.attributes["aria-label"], "Failed");
assert(!table.textContent.includes("Short error")); await failing.fire("focus"); await new Promise(setImmediate);
assert(body.children.at(-1).textContent.includes("FULL ERROR")); await document.fire("keydown", { key: "Escape" }); assert(body.children.at(-1).hidden);
for (const id of ["active-tab", "older-tab", "search", "refresh-button", "next-page", "job-dialog", "connection"]) assert(!html.includes(`id="${id}"`));
const css = fs.readFileSync(root + "styles.css", "utf8"); assert(css.includes("height: 42px")); assert(css.includes("width: 128px; height: 30px"));
assert(requests >= 1);
console.log("Dashboard passed: 500 rows, four destinations, fixed indicators, independent outcomes, full hover diagnostics and footer connection errors.");

const systemHtml = fs.readFileSync(root + "system.html", "utf8");
for (const id of ["ready-badge", "diagnostic-details", "source-blockers", "cache-details", "media-ready", "media-details"]) assert(!systemHtml.includes(`id="${id}"`));
assert(!systemHtml.includes("System status is read-only"));
assert(systemHtml.indexOf('id="workers"') < systemHtml.indexOf('id="server-body"'));
for (const match of systemHtml.matchAll(/id="([^"]+)"/g)) if (!nodes.has(match[1])) { const node = new Node("div"); nodes.set(match[1], node); body.append(node); }
Object.assign(system, { version: "0.7.0", uptimeSeconds: 3660, servers: [], folders: [], workers: { native: 0, normalize: 0, proxy: 0, copy: 0 }, stages: {}, queueCount: 0, cleanupPending: [] });
const systemPage = moduleFor("system.js"); await systemPage.link(name => moduleFor(name.slice(1))); await systemPage.evaluate(); await new Promise(setImmediate);
assert(!systemHtml.includes('id="stages"')); assert(!systemHtml.includes('id="queue-count"'));
assert.equal(nodes.get("workers").children.length, 4);
assert.equal(nodes.get("daily-statistics").children[0].children[0].children.length, 8);
assert(nodes.get("server-body").textContent.includes("No Tria destinations"));
const health = { ...system, processingReady: false, servers: [{ name: "Studio", connected: false, ready: false, error: "OGP offline" }],
  folders: ["Work", "State", "Watch", "Finished", "Failed", "Proxy", "Destination:Studio"].map(id => ({ id, path: "example/" + id, readable: false, writable: false, error: "Folder offline" })),
  workers: { native: 2, normalize: 1, proxy: 0, copy: 3 }, workerLoad: { native: { active: 2, configured: 4, waiting: 5 }, normalize: { active: 1, configured: 4, waiting: 2 }, proxy: { active: 0, configured: 4, waiting: 8 }, copy: { active: 3, configured: 4, waiting: 10 } }, stages: { Transcoding: 1 }, queueCount: 2, errors: ["Folder unavailable"], cleanupPending: ["Locked temporary file"], cleanupDeferred: ["disabled: dormant receipt"], cleanupDeferredVisible: [] };
systemPage.namespace.renderSystem(health);
assert.equal(nodes.get("folder-body").children.length, 5);
assert(!nodes.get("folder-body").textContent.includes("example/Work")); assert(!nodes.get("folder-body").textContent.includes("example/State"));
assert(nodes.get("workers").textContent.includes("TranscodeWaiting: 2"));
const nativeMeter = nodes.get("workers").children[0].children[1];
assert.equal(nativeMeter.children.length, 4); assert(nativeMeter.className.includes("load-green"));
assert.equal(nativeMeter.children.filter(c => c.className.includes("occupied")).length, 2);
assert.equal(nodes.get("cleanup-deferred").textContent, "");
nativeMeter.focus(); systemPage.namespace.renderSystem(health); assert.equal(document.activeElement, nativeMeter);
const metrics = modules.get("systemMetrics.js").namespace;
for (const [active, configured, tone] of [[0,4,"neutral"],[1,4,"green"],[2,4,"green"],[3,4,"yellow"],[4,4,"red"],[1,1,"red"],[8,10,"yellow"],[9,10,"red"],[32,64,"green"],[51,64,"yellow"],[52,64,"red"]]) assert.equal(metrics.loadTone(active, configured), tone);
metrics.renderWorkerLoads(nodes.get("workers"), { ...health.workerLoad, native: { active: 64, configured: 64, waiting: 0 } });
assert.equal(nativeMeter.children.length, 64); assert(nativeMeter.className.includes("load-red"));
assert.equal(nativeMeter.attributes["aria-valuemax"], "64");
metrics.renderDailyStatistics(nodes.get("daily-statistics"), nodes.get("daily-coverage"), { timeZone: "UTC", trackingStartedUtc: "2026-12-04T08:00:00Z", days: [{ date: "2026-12-04", coverage: "Partial", native: 1, transcoded: 0, proxies: 1, copies: 2, errors: 0, total: 4 }, { date: "2026-12-03", coverage: "Unavailable", native: null, total: null }] });
assert(nodes.get("daily-statistics").children[0].textContent.includes("04/12/2026"));
assert.equal(nodes.get("daily-statistics").children[1].children[5].className, "daily-total");
assert.equal(nodes.get("daily-statistics").children[1].children[5].textContent, "Total4—");
assert(nodes.get("daily-coverage").textContent.includes("Statistics since"));
assert(nodes.get("server-body").textContent.includes("OGP offline")); assert(nodes.get("error-list").textContent.includes("Folder unavailable"));
assert(nodes.get("cleanup-list").textContent.includes("Locked temporary file"));
systemPage.namespace.renderSystem(system); assert.equal(nodes.get("folder-body").children.length, 0);
console.log("System dashboard passed: segmented load colors/capacities 1-64, Waiting counts, stable meter focus, seven date columns, bold totals, unavailable-day dashes, hidden disabled notices and repeated health/error updates.");

const filters = modules.get("activityFilters.js").namespace;
for (const raw of [null, "bad JSON", "{}", '["unexpected"]']) assert.equal(filters.parseSelection(raw).size, 3);
assert.equal(filters.parseSelection("[]").size, 0);
const toggle = nodes.get("activity-filter-toggle"), menu = nodes.get("activity-filter-menu"), control = nodes.get("activity-control");
menu.hidden = true;
await toggle.fire("click", { stopPropagation() {} }); assert.equal(menu.hidden, false); assert.equal(document.activeElement, nodes.get("filter-ok"));
await menu.fire("keydown", { key: "ArrowDown", preventDefault() {} }); assert.equal(document.activeElement, nodes.get("filter-errors"));
await document.fire("keydown", { key: "Escape", preventDefault() {} }); assert.equal(menu.hidden, true); assert.equal(document.activeElement, toggle);
await toggle.fire("click", { stopPropagation() {} });
await document.fire("click", { target: body }); assert.equal(menu.hidden, true);

const normal = { ...snapshot.jobs[1], id: "normal", activityCategory: "OK" };
const warning = { ...normal, id: "warning", mode: "Transcoded", activityCategory: "Warnings" };
const error = { ...normal, id: "error", stage: "Failed", hiresPhase: "Failed", error: "real failure", activityCategory: "Errors" };
const duplicate = { ...normal, id: "duplicate", isDuplicate: true, processingComplete: false, hiresPhase: "Pending", stage: "Duplicate", activityCategory: "Warnings", duplicateMatches: ["Done/example.mxf"], duplicatePath: "Duplicates/example (1).mxf", destinations: [] };
const existed = { ...normal, id: "existed", activityCategory: "Warnings", destinations: normal.destinations.map(item => ({ ...item, copyStatus: "Existing" })) };
const sample = { ...snapshot, jobs: [normal, warning, error, duplicate, existed] };
for (let mask = 0; mask < 8; mask++) {
  const selected = ["OK", "Errors", "Warnings"].filter((_name, i) => mask & 1 << i);
  filters.setSelection(selected); app.namespace.render(sample);
  assert.deepEqual(table.children.map(child => child.dataset.id), sample.jobs.filter(job => selected.includes(job.activityCategory)).map(job => job.id));
  assert.equal(control.dataset.filtered, String(mask !== 7));
  for (const [category, id] of [["OK", "filter-ok"], ["Errors", "filter-errors"], ["Warnings", "filter-warnings"]]) assert.equal(nodes.get(id).attributes["aria-checked"], String(selected.includes(category)));
  if (!mask) assert.equal(nodes.get("empty-state").textContent, "No categories selected");
}
filters.setSelection(["Warnings"]); app.namespace.render(sample);
const existingBox = table.children.find(row => row.dataset.id === "existed").children[5].children[0];
assert.equal(existingBox.attributes["aria-label"], "OK Existed"); assert(existingBox.className.includes("two-lines"));
assert.equal(indicators.destinationState({ destinations: [{ ...existed.destinations[0], inventoryConfirmed: false }] }, "server-0").label, "Unknown");
const duplicateRow = table.children.find(row => row.dataset.id === "duplicate");
assert.equal(duplicateRow.children[3].children[0].attributes["aria-label"], "Duplicate");
assert.equal(duplicateRow.children[4].children[0].attributes["aria-label"], "—");
assert.equal(duplicateRow.children[5].children[0].attributes["aria-label"], "—");
assert(indicators.processingState(duplicate).detail.includes("cut the existing file"));
app.namespace.render({ ...sample, jobs: [{ ...normal, activityCategory: "Errors" }] }); assert.equal(table.children.length, 0);
assert.equal(nodes.get("empty-state").textContent, "No matching activity");
await nodes.get("filter-ok").fire("click"); assert(filters.selection().includes("OK"));
blockStorage = true; filters.setSelection([]); assert.equal(filters.selection().length, 0);
await window.fire("storage", { key: "media-taxi.activity-categories.v1" }); assert.equal(filters.selection().length, 3);
blockStorage = false; filters.setSelection(["OK", "Errors", "Warnings"]);
assert(css.includes("activity-filter-pulse 3s"));
console.log("Activity filters passed: eight combinations, semantic categories, cache-only updates, persistence fallback, keyboard/outside dismissal, duplicate hints and fixed two-line Existing indicators.");
