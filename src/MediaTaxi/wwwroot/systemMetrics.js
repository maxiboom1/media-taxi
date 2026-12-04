import { element, formatDate } from "/common.js";

const meters = new WeakMap();
const workerNames = { native: "Native", normalize: "Transcode", proxy: "Proxy", copy: "Copy" };
export function loadTone(active, configured) {
  if (!active || configured < 1) return "neutral";
  return active / configured <= .5 ? "green" : active / configured <= .8 ? "yellow" : "red";
}
export function renderWorkerLoads(container, loads) {
  let entries = meters.get(container);
  if (!entries) {
    entries = new Map(); meters.set(container, entries);
    for (const [key, label] of Object.entries(workerNames)) {
      const group = element("div", null, "worker-load");
      const bar = element("div", null, "worker-meter"); bar.tabIndex = 0; bar.setAttribute("role", "meter");
      const waiting = element("div", "Waiting: —", "worker-waiting");
      group.append(element("div", label, "worker-caption"), bar, waiting); container.append(group);
      entries.set(key, { bar, waiting });
    }
  }
  for (const [key, { bar, waiting }] of entries) {
    const value = loads?.[key]; const configured = Number(value?.configured);
    if (!Number.isInteger(configured) || configured < 1 || configured > 64) {
      bar.title = `${workerNames[key]}: load unavailable`; waiting.textContent = "Waiting: —"; continue;
    }
    const active = Math.max(0, Math.min(configured, Math.floor(value.active)));
    const queued = Math.max(0, Math.floor(value.waiting));
    if (bar.children.length !== configured) bar.replaceChildren(...Array.from({ length: configured }, () => element("span", null, "worker-segment")));
    bar.style.setProperty("--worker-count", configured); bar.className = `worker-meter load-${loadTone(active, configured)}`;
    for (let index = 0; index < configured; index++) bar.children[index].className = "worker-segment" + (index < active ? " occupied" : "");
    const label = `${workerNames[key]}: ${active} of ${configured} active; Waiting: ${queued}`;
    bar.title = label; bar.setAttribute("aria-label", label); bar.setAttribute("aria-valuemin", "0");
    bar.setAttribute("aria-valuemax", String(configured)); bar.setAttribute("aria-valuenow", String(active));
    waiting.textContent = `Waiting: ${queued}`;
  }
}
export function renderDailyStatistics(table, coverage, statistics) {
  const headings = element("tr"); headings.append(element("th", "Operation"));
  for (const [index, day] of statistics.days.entries()) {
    const [year, month, date] = day.date.split("-"); const heading = element("th", `${date}/${month}/${year}`, index === 0 ? "today" : "");
    heading.setAttribute("scope", "col"); heading.title = `${index === 0 ? "Today · " : ""}${day.coverage === "Partial" ? "Partial tracking day" : day.coverage === "Unavailable" ? "Before tracking began" : statistics.timeZone}`;
    headings.append(heading);
  }
  const head = element("thead"); head.append(headings); const body = element("tbody");
  for (const [key, label] of [["native", "Native"], ["transcoded", "Transcoded"], ["proxies", "Proxies"], ["copies", "Copies"], ["errors", "Errors"], ["total", "Total"]]) {
    const row = element("tr", null, key === "total" ? "daily-total" : ""); const name = element("th", label); name.setAttribute("scope", "row"); row.append(name);
    for (const [index, day] of statistics.days.entries()) row.append(element("td", day[key] ?? "—", index === 0 ? "today" : ""));
    body.append(row);
  }
  table.replaceChildren(head, body);
  coverage.textContent = `Statistics since ${formatDate(statistics.trackingStartedUtc, statistics.timeZone)} · ${statistics.timeZone}`;
  coverage.title = coverage.textContent + ". Total sums operations. Copies count each destination transfer. First tracking day is partial.";
}
