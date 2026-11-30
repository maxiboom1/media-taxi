import assert from "node:assert/strict";
import fs from "node:fs";
import vm from "node:vm";

class Target {
  listeners = new Map();
  addEventListener(name, fn) { this.listeners.set(name, fn); }
  removeEventListener(name, fn) { if (this.listeners.get(name) === fn) this.listeners.delete(name); }
  fire(name, value = {}) { this.listeners.get(name)?.(value); }
}
class Node extends Target {
  children = []; attributes = {}; style = {};
  constructor(tag, document) { super(); this.tag = tag; this.ownerDocument = document; this.namespaceURI = "http://www.w3.org/2000/svg"; }
  setAttribute(name, value) { this.attributes[name] = String(value); }
  append(child) { child.parent = this; this.children.push(child); }
  remove() { this.parent.children.splice(this.parent.children.indexOf(this), 1); }
  getTotalLength() { return 5000; }
  getPointAtLength(distance) { return { x: distance, y: 14 }; }
}
const document = new Target(); document.hidden = false;
document.querySelector = () => null; document.createElementNS = (_ns, tag) => new Node(tag, document);
const window = new Target(), reduced = new Target(); reduced.matches = false;
let now = 0, id = 0;
const timers = new Map(), frames = new Map();
const context = vm.createContext({ document, window, matchMedia: () => reduced, performance: { now: () => now },
  setTimeout: (fn, delay) => { timers.set(++id, { fn, delay }); return id; }, clearTimeout: id => timers.delete(id),
  requestAnimationFrame: fn => { frames.set(++id, fn); return id; }, cancelAnimationFrame: id => frames.delete(id) });
const source = fs.readFileSync(new URL("../src/MediaTaxi/wwwroot/brand.js", import.meta.url), "utf8");
const module = new vm.SourceTextModule(source, { context }); await module.link(() => { throw new Error("Brand animation must not import network dependencies"); }); await module.evaluate();
const settings = module.namespace.brandMotion;
assert.deepEqual(JSON.parse(JSON.stringify(settings)), { duration: 4, interval: 20, tailLength: 48, startIntensity: 1, endIntensity: 25, height: 23, tailFadeSeconds: .5, initialDelayMs: 700 });
assert(Object.isFrozen(settings));
const host = new Node("brand", document), dispose = module.namespace.startBrandAnimation(host);
const all = parent => [parent, ...parent.children.flatMap(all)];
const find = predicate => all(host).find(predicate);
const dot = find(n => n.attributes.class === "brand-dot"), trail = find(n => n.attributes.class === "brand-trail");
const halo = find(n => n.attributes.filter === "url(#taxi-brand-soft-glow)");
assert.equal(trail.children.length, 32);
assert.equal(find(n => n.attributes.d?.startsWith("M1231")).attributes.stroke, "none");
assert.equal(timers.size, 1); assert.equal([...timers.values()][0].delay, 700);
function runTimer() { const [key, timer] = timers.entries().next().value; timers.delete(key); timer.fn(); }
function step(time) { now = time; const pending = [...frames.values()]; frames.clear(); for (const fn of pending) fn(now); }
runTimer(); step(0); assert.equal(+halo.attributes.r, 68);
step(2000); assert.equal(+halo.attributes.r, 68 * Math.sqrt(13 / 1.5));
assert.equal(dot.style.opacity, "1"); assert(+trail.children[0].style.opacity > +trail.children.at(-1).style.opacity);
assert(+trail.children[0].attributes["stroke-width"] > +trail.children.at(-1).attributes["stroke-width"]);
step(4000); assert.equal(+halo.attributes.r, 68 * Math.sqrt(25 / 1.5)); assert.equal(dot.style.opacity, "0");
step(4250); assert(+trail.children[0].style.opacity > 0); assert(+trail.children[0].style.opacity < .8);
step(4500); assert.equal(trail.style.opacity, "0"); assert.equal(frames.size, 0); assert.equal([...timers.values()][0].delay, 15500);
document.hidden = true; document.fire("visibilitychange"); assert.equal(timers.size, 0); assert.equal(frames.size, 0);
document.hidden = false; document.fire("visibilitychange"); assert.equal(timers.size, 1);
runTimer(); step(5000); reduced.matches = true; reduced.fire("change"); assert.equal(frames.size, 0); assert.equal(timers.size, 0);
assert.equal(dot.style.opacity, "0"); reduced.matches = false; reduced.fire("change"); assert.equal(timers.size, 1);
window.fire("pagehide"); assert.equal(timers.size, 0); window.fire("pageshow", { persisted: true }); assert.equal(timers.size, 1);
dispose(); assert.equal(host.children.length, 0); assert.equal(timers.size, 0); assert.equal(frames.size, 0);
document.fire("visibilitychange"); assert.equal(timers.size, 0);
console.log("Brand animation passed: approved 4s/48px/1→25/20s values, tapered tail, final fade, idle scheduling, reduced motion, hidden tabs, page lifecycle and disposal.");
