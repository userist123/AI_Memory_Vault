#!/usr/bin/env node
// Agent-side check for a single-file answer page (templates/answer_page.html).
// Usage: node check_answer_page.mjs PAGE.html [--cases cases.json] [--out DIR]
// Exit: 0 all checks pass, 1 a check failed, 2 usage error or no browser/playwright available.
// Cases file: [{"name": "...", "inputs": {"<input id>": value}, "expect": {"<element id>": value, "tol": 0.01}}]
// An expected value is compared with the element's data-value attribute when present, else its parsed text.
import { createRequire } from "node:module";
import { execSync } from "node:child_process";
import { mkdirSync, readFileSync, existsSync } from "node:fs";
import { resolve, join } from "node:path";
import { pathToFileURL } from "node:url";

const argv = process.argv.slice(2);
const flag = (name) => { const i = argv.indexOf(name); return i < 0 ? null : argv.splice(i, 2)[1]; };
const casesPath = flag("--cases");
const outDir = flag("--out");
const pagePath = argv[0];
if (!pagePath || pagePath.startsWith("--")) {
  console.error("usage: node check_answer_page.mjs PAGE.html [--cases cases.json] [--out DIR]");
  process.exit(2);
}
if (!existsSync(pagePath)) { console.error(`error: page not found: ${pagePath}`); process.exit(2); }

function loadPlaywright() {
  const req = createRequire(import.meta.url);
  try { return req("playwright"); } catch { /* fall through to the global npm root */ }
  try {
    const root = execSync("npm root -g", { encoding: "utf8", stdio: ["ignore", "pipe", "ignore"] }).trim();
    return createRequire(join(root, "noop.js"))("playwright");
  } catch { return null; }
}
const pw = loadPlaywright();
if (!pw) { console.error("error: playwright is not installed (npm i -g playwright)"); process.exit(2); }

async function launch() {
  try { return await pw.chromium.launch(); }
  catch (e1) {
    try { return await pw.chromium.launch({ channel: "msedge" }); }
    catch (e2) { console.error(`error: no browser: ${String(e1.message).split("\n")[0]}; msedge: ${String(e2.message).split("\n")[0]}`); process.exit(2); }
  }
}

const url = pathToFileURL(resolve(pagePath)).href;

// Every request except the page itself is aborted before any DNS lookup or connection; the request event
// still records it, so the "zero network requests" check fails for a page that tries to reach out.
// context.route does not see WebSockets, so every WebSocket is answered by a local mock that records the
// URL and closes; no connection to any server is made.
const wsSeen = [];
const blockForeign = async (ctx) => {
  await ctx.route("**/*", (r) => (r.request().url() === url ? r.continue() : r.abort()));
  await ctx.routeWebSocket(/.*/, (ws) => { wsSeen.push(ws.url()); ws.close(); });
};

// Strict CSP: default-src 'none', no wildcard or http(s) source, data: only in img-src, no eval,
// base-uri 'none' and form-action 'none'. Returns a list of problems (empty when the policy is acceptable).
function cspProblems(csp) {
  if (!csp) return ["missing"];
  const d = new Map();
  for (const part of csp.split(";")) {
    const t = part.trim().split(/\s+/).filter(Boolean);
    if (t.length && !d.has(t[0].toLowerCase())) d.set(t[0].toLowerCase(), t.slice(1));
  }
  const bad = [];
  const eq = (name, want) => { const v = d.get(name); if (!v || v.length !== 1 || v[0] !== want) bad.push(`${name} must be ${want}`); };
  eq("default-src", "'none'"); eq("base-uri", "'none'"); eq("form-action", "'none'");
  for (const [name, vals] of d) {
    for (const v of vals) {
      const l = v.toLowerCase();
      if (l === "data:") { if (name !== "img-src") bad.push(`${name} allows data:`); continue; }
      if (l === "'unsafe-eval'" || l === "'unsafe-hashes'" || l === "'wasm-unsafe-eval'") { bad.push(`${name} has ${v}`); continue; }
      // Only quoted keywords are allowed; any host, scheme, wildcard or path is a remote source.
      if (!/^'(none|self|unsafe-inline|strict-dynamic|nonce-[A-Za-z0-9+/=_-]+|sha(256|384|512)-[A-Za-z0-9+/=_-]+)'$/.test(l)) {
        bad.push(`${name} has non-keyword source ${v}`);
      }
    }
  }
  return bad;
}
const checks = [];
const add = (name, ok, detail = "") => checks.push({ name, ok: !!ok, detail });

const browser = await launch();
try {
  const context = await browser.newContext({ viewport: { width: 1280, height: 800 }, serviceWorkers: "block" });
  await blockForeign(context);
  const page = await context.newPage();
  const consoleErrors = [];
  const foreign = [];
  page.on("console", (m) => { if (m.type() === "error") consoleErrors.push(m.text()); });
  page.on("pageerror", (e) => consoleErrors.push(String(e.message || e)));
  page.on("request", (r) => {
    const u = r.url();
    if (u === url || u.startsWith("data:") || u.startsWith("about:")) return;
    foreign.push(u);
  });
  await page.goto(url, { waitUntil: "load" });
  await page.waitForTimeout(200);

  const csp = await page.evaluate(() => {
    const m = document.querySelector('meta[http-equiv="Content-Security-Policy" i]');
    return m ? m.getAttribute("content") : null;
  });
  const cspBad = cspProblems(csp);
  add("csp meta present", cspBad.length === 0, cspBad.length ? cspBad.join("; ") : csp);

  const setValue = (id, value) => page.evaluate(([i, v]) => {
    const e = document.getElementById(i);
    if (!e) return false;
    e.value = String(v);
    e.dispatchEvent(new Event("input", { bubbles: true }));
    e.dispatchEvent(new Event("change", { bubbles: true }));
    return true;
  }, [id, value]);
  const readOutputs = () => page.evaluate(() => [...document.querySelectorAll("output[id^='out-']")]
    .map((o) => ({ id: o.id, text: (o.textContent || "").trim(), dv: o.getAttribute("data-value") })));

  const ranges = await page.evaluate(() => [...document.querySelectorAll("input[type=range]")]
    .map((e) => ({ id: e.id, min: Number(e.min || 0), max: Number(e.max || 100), step: Number(e.step || 1) })));
  add("has range inputs", ranges.length > 0, `${ranges.length} sliders`);
  const bad = /NaN|Infinity|undefined|null/;
  for (const r of ranges) {
    const mid = r.min + Math.round((r.max - r.min) / 2 / r.step) * r.step;
    for (const [label, v] of [["min", r.min], ["mid", mid], ["max", r.max]]) {
      await setValue(r.id, v);
      const outs = await readOutputs();
      const broken = outs.filter((o) => !o.text || bad.test(o.text) || o.text === "—"
        || o.dv === null || o.dv.trim() === "" || !Number.isFinite(Number(o.dv)));
      add(`slider ${r.id}=${label}`, outs.length > 0 && broken.length === 0, broken.map((b) => `${b.id}:"${b.text}" data-value=${b.dv}`).join(", "));
    }
  }

  if (casesPath) {
    let cases;
    try { cases = JSON.parse(readFileSync(casesPath, "utf8")); } catch (e) { console.error(`error: cases file: ${e.message}`); process.exit(2); }
    for (const [idx, c] of cases.entries()) {
      for (const [id, v] of Object.entries(c.inputs || {})) {
        if (!(await setValue(id, v))) add(`case ${idx + 1} input ${id}`, false, "no such element");
      }
      const tol = typeof c.expect?.tol === "number" ? c.expect.tol : 0.01;
      for (const [id, want] of Object.entries(c.expect || {})) {
        if (id === "tol") continue;
        const got = await page.evaluate((i) => {
          const e = document.getElementById(i);
          if (!e) return null;
          const raw = e.getAttribute("data-value");
          if (raw !== null && raw !== "") return Number(raw);
          const t = (e.textContent || "").replace(/\./g, "").replace(",", ".").replace(/[^0-9eE+.-]/g, "");
          return t === "" ? NaN : Number(t);
        }, id);
        const ok = got !== null && Number.isFinite(got) && Math.abs(got - want) <= tol;
        add(`case ${idx + 1}${c.name ? ` (${c.name})` : ""} ${id}`, ok, `expected ${want} +-${tol}, got ${got}`);
      }
    }
  }

  if (outDir) {
    mkdirSync(outDir, { recursive: true });
    await page.screenshot({ path: join(outDir, "desktop.png"), fullPage: true });
  }
  const phone = await browser.newContext({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true, deviceScaleFactor: 2, serviceWorkers: "block" });
  await blockForeign(phone);
  const pp = await phone.newPage();
  pp.on("console", (m) => { if (m.type() === "error") consoleErrors.push(m.text()); });
  pp.on("pageerror", (e) => consoleErrors.push(String(e.message || e)));
  pp.on("request", (r) => { const u = r.url(); if (u !== url && !u.startsWith("data:") && !u.startsWith("about:")) foreign.push(u); });
  await pp.goto(url, { waitUntil: "load" });
  const overflow = await pp.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
  add("phone: no horizontal scroll", overflow <= 1, `overflow ${overflow}px`);
  if (outDir) await pp.screenshot({ path: join(outDir, "phone.png"), fullPage: true });

  add("zero console errors", consoleErrors.length === 0, consoleErrors.slice(0, 3).join(" | "));
  add("zero network requests besides the file", foreign.length === 0, foreign.slice(0, 3).join(" | "));
  add("zero WebSocket connections", wsSeen.length === 0, wsSeen.slice(0, 3).join(" | "));
} catch (e) {
  // Navigation away (form.submit, location change) or a crashed page: fail closed, but still report.
  add("checker ran to the end", false, String(e && e.message || e).split(/\r?\n/)[0]);
  add("zero WebSocket connections", wsSeen.length === 0, wsSeen.slice(0, 3).join(" | "));
} finally {
  await browser.close();
}

const failed = checks.filter((c) => !c.ok);
console.log(JSON.stringify({ page: pagePath, ok: failed.length === 0, passed: checks.length - failed.length, failed: failed.length, checks }, null, 2));
process.exit(failed.length ? 1 : 0);
