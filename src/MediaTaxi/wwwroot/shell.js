import { byId, getJson, element } from "/common.js";
import { attachTooltip } from "/tooltip.js";

const errors = new Map();
let system, notification = "Connecting to Media Taxi…";
export function showRequestError(key, error) { if (error) errors.set(key, error.message || String(error)); else errors.delete(key); renderMessage(); }
export function connectionChanged(connected) { showRequestError("events", connected ? null : new Error("Dashboard updates disconnected; showing the last received snapshot.")); }
export function setShellSystem(value) { system = value; renderMessage(); }
function renderMessage() {
  const messages = [...errors.values()];
  if (system) {
    if (!system.processingReady) messages.push(`Processing paused: ${system.pauseReason || "required checks have not passed"}`);
    messages.push(...system.errors);
    for (const server of system.servers.filter(item => !item.ready)) messages.push(`${server.name}: ${server.error || "OGP inventory unavailable"}`);
    if (system.cleanupPending?.length) messages.push(`Cleanup pending: ${system.cleanupPending.join("; ")}`);
    if (system.logging?.error) messages.push(`Logging: ${system.logging.error}`);
    if (system.logging?.droppedMessages) messages.push(`Dropped log messages: ${system.logging.droppedMessages}`);
    messages.push(...(system.sourceBlockers || []));
  }
  const unique = [...new Set(messages)]; notification = unique.join("\n") || "Ready";
  const tone = errors.size || system && !system.processingReady ? "failure-text" : unique.length ? "warning-text" : "muted";
  const node = byId("footer-message"); node.textContent = unique.length > 1 ? `${unique[0]} (+${unique.length - 1})` : notification; node.className = tone;
}
export function startShell(onSystem = setShellSystem, { onDaily } = {}) {
  attachTooltip(byId("footer-message"), () => ({ text: notification }));
  let running = false, queued = false, disposed = false, timer, controller, lastStarted = -Infinity;
  function request() {
    if (disposed) return;
    if (running) { queued = true; return; }
    if (timer !== undefined) return;
    timer = setTimeout(() => { timer = undefined; void refresh(); }, Math.max(0, 1000 - (Date.now() - lastStarted)));
  }
  async function refresh() {
    if (disposed || running) return;
    running = true; lastStarted = Date.now();
    controller = new AbortController(); const deadline = setTimeout(() => controller.abort(), 10000);
    const options = { signal: controller.signal };
    const requests = [getJson("/api/system", options), getJson("/api/statistics", options)];
    if (onDaily) requests.push(getJson("/api/statistics/daily", options));
    try {
      const results = await Promise.allSettled(requests);
      if (!disposed) {
        if (results[0].status === "fulfilled") { system = results[0].value; onSystem(system); showRequestError("system", null); }
        else showRequestError("system", results[0].reason);
        if (results[1].status === "fulfilled") {
          const statistics = results[1].value;
          byId("footer-statistics").replaceChildren(element("span", "24h", "muted"), ...[["Imported", statistics.imported], ["Native", statistics.nativeImported], ["Transcoded", statistics.transcodedImported], ["Proxies", statistics.proxyCompletions]].map(([name, count]) => element("span", `${name} ${count ?? 0}`)));
          showRequestError("statistics", null);
          window.dispatchEvent(new CustomEvent("taxi-system", { detail: { system, statistics } }));
        } else showRequestError("statistics", results[1].reason);
        if (onDaily) {
          if (results[2].status === "fulfilled") { onDaily(results[2].value); showRequestError("daily-statistics", null); }
          else showRequestError("daily-statistics", results[2].reason);
        }
      }
    } catch (error) { if (!disposed) showRequestError("system", error); }
    finally {
      clearTimeout(deadline); controller = undefined;
      running = false;
      if (queued) { queued = false; request(); }
    }
  }
  void refresh(); const interval = setInterval(request, 10000);
  window.addEventListener("pagehide", () => { disposed = true; controller?.abort(); clearTimeout(timer); clearInterval(interval); }, { once: true });
  return request;
}

window.addEventListener("taxi-connection", event => connectionChanged(event.detail));
