import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";

let clock = 0, id = 0, automatic = false, failDaily = false, renders = 0, dailyRenders = 0, dailyValue;
const timers = new Map(), listeners = new Map(), pending = [], calls = [];
const nodes = new Map(["footer-message", "footer-statistics"].map(key => [key, { textContent: "", replaceChildren(...children) { this.children = children; } }]));
const system = { processingReady: true, servers: [], errors: [], cleanupPending: [], sourceBlockers: [] };
function response(url) {
  if (url === "/api/system") return system;
  if (url === "/api/statistics/daily") { if (failDaily) throw new Error("Daily HTTP 503"); return { day: clock >= 10000 ? "next day" : "today" }; }
  return { imported: 5, nativeImported: 4, transcodedImported: 1, proxyCompletions: 3 };
}
function getJson(url, { signal } = {}) {
  calls.push({ url, at: clock });
  return automatic ? Promise.resolve().then(() => response(url)) : new Promise((resolve, reject) => {
    pending.push(() => resolve(response(url))); signal?.addEventListener("abort", () => reject(new Error("Request deadline exceeded")), { once: true });
  });
}
const context = vm.createContext({ console, AbortController, Date: class extends Date { static now() { return clock; } },
  window: { addEventListener(name, fn) { const list = listeners.get(name) || []; list.push(fn); listeners.set(name, list); }, dispatchEvent() {} },
  CustomEvent: class {},
  setTimeout(fn, delay) { timers.set(++id, { fn, at: clock + delay }); return id; }, clearTimeout(key) { timers.delete(key); },
  setInterval(fn, delay) { timers.set(++id, { fn, at: clock + delay, repeat: delay }); return id; }, clearInterval(key) { timers.delete(key); }
});
const common = new vm.SyntheticModule(["byId", "getJson", "element"], function () {
  this.setExport("byId", key => nodes.get(key)); this.setExport("getJson", getJson);
  this.setExport("element", (_tag, text) => ({ textContent: text }));
}, { context });
const tooltip = new vm.SyntheticModule(["attachTooltip"], function () { this.setExport("attachTooltip", () => {}); }, { context });
const shell = new vm.SourceTextModule(fs.readFileSync(new URL("../src/MediaTaxi/wwwroot/shell.js", import.meta.url), "utf8"), { context });
await shell.link(name => name === "/common.js" ? common : tooltip); await shell.evaluate();
const request = shell.namespace.startShell(() => { renders++; }, { onDaily: value => { dailyRenders++; dailyValue = value; } });
const flush = async () => { for (let i = 0; i < 12; i++) await Promise.resolve(); };
async function tick(ms) {
  const end = clock + ms;
  while (true) {
    const next = [...timers].filter(([, timer]) => timer.at <= end).sort((a, b) => a[1].at - b[1].at)[0];
    if (!next) break;
    const [key, timer] = next; clock = timer.at; timers.delete(key);
    if (timer.repeat) timers.set(key, { ...timer, at: clock + timer.repeat }); timer.fn(); await flush();
  }
  clock = end; await flush();
}
assert.equal(calls.length, 3);
for (let i = 0; i < 100; i++) request();
await tick(5000); assert.equal(calls.length, 3, "One snapshot must remain in flight");
while (pending.length) pending.pop()(); automatic = true; await flush(); await tick(0);
assert.equal(calls.length, 6, "A burst coalesces into one follow-up");
assert.equal(renders, 2); assert.equal(dailyRenders, 2);
request(); await tick(999); assert.equal(calls.length, 6); await tick(1); assert.equal(calls.length, 9);
const previous = dailyValue; failDaily = true; request(); await tick(1000);
assert.equal(dailyValue, previous); assert(nodes.get("footer-message").textContent.includes("503")); assert.equal(renders, 4);
failDaily = false; request(); await tick(1000); assert.equal(nodes.get("footer-message").textContent, "Ready");
await tick(2000); assert.equal(dailyValue.day, "next day", "Periodic refresh advances an idle date window");
automatic = false; request(); await tick(1000); const beforeTimeout = calls.length;
await tick(10000); assert(nodes.get("footer-message").textContent.includes("deadline"));
assert(calls.length <= beforeTimeout + 3, "A hung snapshot must not create overlapping request storms");
for (const listener of listeners.get("pagehide") || []) listener();
const count = calls.length; request(); await tick(20000); assert.equal(calls.length, count);
console.log("System refresh passed: one snapshot in flight, 1s throttle, burst coalescing, independent daily failures, stale-value retention, recovery, idle date rollover, bounded hung requests and disposal.");
