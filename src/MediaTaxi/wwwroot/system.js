import { byId, element, badge, formatDate, formatBytes, formatUptime, connectEvents } from "/common.js";
import { startShell, setShellSystem } from "/shell.js";
import { initializeActivityFilters } from "/activityFilters.js";


function cell(text, className) { return element("td", text, className); }

function renderList(id, messages, emptyText) {
  byId(id).replaceChildren(...(messages.length ? messages : [emptyText]).map((message) => element("li", message)));
  byId(id).classList.toggle("muted", messages.length === 0);
}

function renderSystem(system) {
  byId("system-meta").textContent = `Version ${system.version} · Uptime ${formatUptime(system.uptimeSeconds)}`;
  setShellSystem(system);
  byId("updated").textContent = `Updated ${formatDate(new Date().toISOString())}`;

  byId("server-body").replaceChildren(...system.servers.map((server) => {
    const row = element("tr");
    const connection = cell(); connection.append(badge(server.connected ? "Connected" : "Disconnected", server.connected ? "success" : "warning"));
    const inventory = cell(); inventory.append(badge(server.ready ? "Fresh / ready" : "Unknown / stale", server.ready ? "success" : "warning"));
    row.append(cell(server.name), connection, inventory, cell(formatDate(server.lastInventoryUtc)), cell(server.error || "—", server.error ? "failure-text" : "muted"));
    return row;
  }));
  if (!system.servers.length) { const row = element("tr"); const text = cell("No Tria destinations configured.", "muted"); text.colSpan = 5; row.append(text); byId("server-body").append(row); }

  byId("folder-body").replaceChildren(...system.folders.filter(folder => !["work", "state"].includes(folder.id.toLowerCase())).map((folder) => {
    const row = element("tr");
    const read = cell(); read.append(badge(folder.readable ? "OK" : "Unavailable", folder.readable ? "success" : "failure"));
    const write = cell(); write.append(badge(folder.writable ? "OK" : folder.writeCheckedUtc ? "Unavailable" : "Unknown", folder.writable ? "success" : "warning"));
    write.title = folder.writeCheckedUtc ? `Checked ${formatDate(folder.writeCheckedUtc)}` : "Write check pending";
    row.append(cell(folder.id), cell(folder.path, "path-cell"), read, write, cell(formatBytes(folder.freeBytes)), cell(folder.error || "—", folder.error ? "failure-text" : "muted"));
    return row;
  }));

  byId("queue-count").textContent = `${system.queueCount} queued`;
  byId("workers").replaceChildren(...Object.entries(system.workers).map(([name, count]) => {
    const labels = { native: "Native", normalize: "Transcode", proxy: "Proxy", copy: "Copy" };
    const item = element("div", null, "worker-count"); item.append(element("span", labels[name] || name), element("strong", count)); return item;
  }));
  const stageLabels = { Waiting: "Waiting for copy", Queued: "Pending", Probing: "Probing", Wrapping: "Native rewrap", Transcoding: "Transcoding", Delivering: "Delivering", Archiving: "Archiving", Proxy: "Generating proxy", MoveFailed: "Move failed", CleanupPending: "Cleanup pending" };
  const stages = Object.entries(system.stages || {});
  byId("stages").replaceChildren(...(stages.length ? stages.map(([name, count]) => {
    const item = element("div", null, "worker-count"); item.append(element("span", stageLabels[name] || name), element("strong", count)); return item;
  }) : [element("span", "No active jobs.", "muted")]));
  renderList("cleanup-list", system.cleanupPending, "No cleanup pending.");
  byId("cleanup-deferred").textContent = (system.cleanupDeferred || []).join(" · ");
  renderList("error-list", system.errors, "No current system errors.");
}

startShell(system => { renderSystem(system); });
connectEvents(() => {});
initializeActivityFilters();
