// Approved dashboard defaults; runtime settings are read-only presentation data.
export const brandMotion = Object.freeze({
  duration: 4, interval: 20, tailLength: 48, startIntensity: 1, endIntensity: 25,
  height: 23, tailFadeSeconds: .5, initialDelayMs: 700
});
const outline = "M1231,14 L2052,14 L2081,20 L2103,32 L2121,49 L2132,67 L2139,89 L2140,310 L2136,326 L2129,342 L2110,365 L2084,380 L2057,386 L93,385 L69,378 L43,361 L27,340 L17,314 L16,90 L21,72 L37,46 L59,28 L85,18 Z";

export function startBrandAnimation(host, settings = brandMotion) {
  const doc = host.ownerDocument;
  const svg = doc.createElementNS("http://www.w3.org/2000/svg", "svg");
  svg.setAttribute("class", "brand-motion"); svg.setAttribute("viewBox", "0 0 2155 399"); svg.setAttribute("aria-hidden", "true");
  function add(tag, attributes, parent = svg) {
    const node = doc.createElementNS(svg.namespaceURI, tag);
    for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, String(value));
    parent.append(node); return node;
  }
  const defs = add("defs", {});
  const soft = add("filter", { id: "taxi-brand-soft-glow", x: "-200%", y: "-200%", width: "500%", height: "500%" }, defs);
  const bloomBlur = add("feGaussianBlur", { stdDeviation: 25 }, soft);
  const inner = add("filter", { id: "taxi-brand-inner-glow", x: "-200%", y: "-200%", width: "500%", height: "500%" }, defs);
  add("feGaussianBlur", { stdDeviation: 12 }, inner);
  const path = add("path", { d: outline, fill: "none", stroke: "none" });
  const trail = add("g", { class: "brand-trail", fill: "none", "stroke-linecap": "round", "stroke-linejoin": "round" });
  const dot = add("g", { class: "brand-dot" });
  const halo = add("circle", { r: 68, fill: "#ff916b", opacity: .7, filter: "url(#taxi-brand-soft-glow)" }, dot);
  add("circle", { r: 30, fill: "#fff0cf", opacity: .85, filter: "url(#taxi-brand-inner-glow)" }, dot);
  const sparkle = add("path", { d: "M0,-82 Q6,-8 74,0 Q8,6 0,82 Q-6,8 -74,0 Q-8,-6 0,-82 Z", fill: "#fff7e7", opacity: .95 }, dot);
  add("circle", { r: 19.5, fill: "#ffffff" }, dot);
  const segments = Array.from({ length: 32 }, (_, i) => {
    const fraction = i / 31;
    const color = [255 + (242 - 255) * fraction, 237 + (105 - 237) * fraction, 221 + (86 - 221) * fraction];
    return add("polyline", { stroke: `rgb(${color.map(Math.round).join(",")})`, "stroke-width": 28 * Math.pow(1 - fraction, .75) + 1 }, trail);
  });
  host.append(svg);
  const length = path.getTotalLength();
  let frame = 0, timer = 0, started = 0, disposed = false;
  // This operator-approved, occasional branding effect also runs on broadcast
  // hosts whose Windows visual effects are disabled. Never change OS settings.
  const eligible = () => !disposed && !doc.hidden;
  function hide() { dot.style.opacity = "0"; trail.style.opacity = "0"; }
  function suspend() { cancelAnimationFrame(frame); clearTimeout(timer); frame = timer = 0; hide(); }
  function intensity(progress) {
    const value = settings.startIntensity + (settings.endIntensity - settings.startIntensity) * progress;
    const bloom = Math.sqrt(Math.max(1, value / 1.5));
    halo.setAttribute("r", String(68 * bloom)); bloomBlur.setAttribute("stdDeviation", String(25 * bloom));
    halo.style.opacity = String(Math.min(1, value * (.7 + .08 * Math.sin(progress * Math.PI * 2))));
  }
  function drawTail(distance, opacity) {
    const tailLength = settings.tailLength * 399 / settings.height;
    if (tailLength === 0) { trail.style.opacity = "0"; return; }
    segments.forEach((line, i) => {
      const fraction = i / segments.length;
      const near = distance - fraction * tailLength, far = distance - (i + 1) / segments.length * tailLength;
      if (near < 0) { line.style.opacity = "0"; return; }
      const points = Array.from({ length: 4 }, (_, step) => {
        const point = path.getPointAtLength(Math.max(0, near + (far - near) * step / 3));
        return `${point.x},${point.y}`;
      });
      line.setAttribute("points", points.join(" "));
      line.style.opacity = String(opacity * .8 * Math.pow(1 - fraction, 1.7));
    });
    trail.style.opacity = "1";
  }
  function tick(now) {
    if (!eligible()) { suspend(); return; }
    const elapsed = (now - started) / 1000, progress = Math.min(1, elapsed / settings.duration);
    const point = path.getPointAtLength(progress * length);
    dot.setAttribute("transform", `translate(${point.x},${point.y})`);
    dot.style.opacity = String(Math.min(1, progress * 18, (1 - progress) * 18));
    const shimmer = .94 + .06 * Math.sin(progress * Math.PI * 2);
    sparkle.setAttribute("transform", `rotate(${12 + 12 * progress}) scale(${shimmer})`);
    intensity(progress);
    const tailFade = elapsed <= settings.duration ? Math.min(1, elapsed / .12)
      : Math.pow(Math.max(0, 1 - (elapsed - settings.duration) / settings.tailFadeSeconds), 1.4);
    drawTail(progress * length, tailFade);
    if (elapsed < settings.duration + settings.tailFadeSeconds) frame = requestAnimationFrame(tick);
    else {
      frame = 0; hide();
      timer = setTimeout(play, (settings.interval - settings.duration - settings.tailFadeSeconds) * 1000);
    }
  }
  function play() { if (eligible()) { started = performance.now(); frame = requestAnimationFrame(tick); } }
  function resume() { suspend(); if (eligible()) timer = setTimeout(play, settings.initialDelayMs); }
  function pageShown(event) { if (event.persisted) resume(); }
  doc.addEventListener("visibilitychange", resume);
  window.addEventListener("pagehide", suspend); window.addEventListener("pageshow", pageShown);
  resume();
  return () => {
    disposed = true; suspend(); svg.remove();
    doc.removeEventListener("visibilitychange", resume);
    window.removeEventListener("pagehide", suspend); window.removeEventListener("pageshow", pageShown);
  };
}

// Reload after the service's existing SSE connection returns. Unchanged options
// do not restart the lap; failed/out-of-order responses retain the last good view.
export function connectBrandAnimation(host, request = globalThis.fetch) {
  let dispose, signature = "", generation = 0, closed = false;
  async function refresh() {
    const current = ++generation;
    try {
      const response = await request("/api/ui", { cache: "no-store" });
      if (!response.ok) return;
      const value = await response.json();
      const entries = [["durationSeconds", 1, 60], ["intervalSeconds", 2, 3600], ["tailLengthPx", 0, 80], ["startIntensity", 0, 25], ["endIntensity", 0, 25]];
      if (typeof value.animationEnabled !== "boolean" || entries.some(([key, min, max]) => !Number.isFinite(value[key]) || value[key] < min || value[key] > max)
          || value.intervalSeconds < value.durationSeconds + brandMotion.tailFadeSeconds) return;
      if (closed || current !== generation) return;
      const next = JSON.stringify(value);
      if (next === signature) return;
      dispose?.(); dispose = undefined; signature = next;
      if (value.animationEnabled) dispose = startBrandAnimation(host, { ...brandMotion, duration: value.durationSeconds, interval: value.intervalSeconds,
        tailLength: value.tailLengthPx, startIntensity: value.startIntensity, endIntensity: value.endIntensity });
    } catch { /* Keep the logo static (or retain the last settings) while offline. */ }
  }
  function connected(event) { if (event.detail) void refresh(); }
  window.addEventListener("taxi-connection", connected);
  void refresh();
  return () => { closed = true; generation++; dispose?.(); window.removeEventListener("taxi-connection", connected); };
}

const host = globalThis.document?.querySelector(".brand");
if (host) connectBrandAnimation(host);
