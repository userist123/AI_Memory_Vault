#!/usr/bin/env node
// Offline Mermaid render: parse, render to SVG, JSON report. Library only, no network, no extra browser download.
// Usage: node render_mermaid.mjs DIAGRAM.mmd [--out DIR]
// Env: MERMAID_HOME (default E:/tools/mermaid) holds node_modules/mermaid, installed once with
//      npm install --prefix E:/tools/mermaid mermaid
// Writes DIR/diagram.svg and DIR/report.json (default DIR: ./mermaid-out) and prints the report on stdout:
//   {"parse_ok", "error", "node_count", "labels", "blocked_requests", "svg"}
// Exit: 0 parsed and rendered, 1 the source does not parse or render, 2 the tool cannot run (no MERMAID_HOME,
//       no playwright or no browser, usage error). On exit 2 deliver the Mermaid source only and say so.
import { createRequire } from "node:module";
import { execSync } from "node:child_process";
import { mkdirSync, mkdtempSync, readFileSync, writeFileSync, existsSync, rmSync } from "node:fs";
import { resolve, join } from "node:path";
import { tmpdir } from "node:os";
import { pathToFileURL } from "node:url";

const argv = process.argv.slice(2);
const flag = (name) => { const i = argv.indexOf(name); return i < 0 ? null : argv.splice(i, 2)[1]; };
const outDir = resolve(flag("--out") || "mermaid-out");
const srcPath = argv[0];
if (!srcPath || srcPath.startsWith("--")) { console.error("usage: node render_mermaid.mjs DIAGRAM.mmd [--out DIR]"); process.exit(2); }
if (!existsSync(srcPath)) { console.error(`error: source not found: ${srcPath}`); process.exit(2); }

const home = process.env.MERMAID_HOME || "E:/tools/mermaid";
const lib = join(home, "node_modules", "mermaid", "dist", "mermaid.min.js");
if (!existsSync(lib)) {
  console.error(`error: mermaid is not installed under ${home} (npm install --prefix "${home}" mermaid). Deliver the Mermaid source only and say it was not rendered.`);
  process.exit(2);
}

function loadPlaywright() {
  const req = createRequire(import.meta.url);
  try { return req("playwright"); } catch { /* fall through to the global npm root */ }
  try {
    const root = execSync("npm root -g", { encoding: "utf8", stdio: ["ignore", "pipe", "ignore"] }).trim();
    return createRequire(join(root, "noop.js"))("playwright");
  } catch { return null; }
}
const pw = loadPlaywright();
if (!pw) { console.error("error: playwright is not installed (npm i -g playwright). Deliver the Mermaid source only."); process.exit(2); }

async function launch() {
  try { return await pw.chromium.launch(); }
  catch (e1) {
    try { return await pw.chromium.launch({ channel: "msedge" }); }
    catch (e2) { console.error(`error: no browser: ${String(e1.message).split("\n")[0]}; msedge: ${String(e2.message).split("\n")[0]}. Deliver the Mermaid source only.`); process.exit(2); }
  }
}

const source = readFileSync(srcPath, "utf8");
const work = mkdtempSync(join(tmpdir(), "mmd-host-"));
const host = join(work, "host.html");
writeFileSync(host, `<!doctype html><html><head><meta charset="utf-8"><script src="${pathToFileURL(lib).href}"></script></head><body></body></html>`);
const hostUrl = pathToFileURL(host).href;

const report = { parse_ok: false, error: null, node_count: 0, labels: [], blocked_requests: [], svg: null };
const browser = await launch();
try {
  const ctx = await browser.newContext({ serviceWorkers: "block" });
  // Only file: requests may pass; everything else is aborted before any DNS lookup and recorded.
  await ctx.route("**/*", (r) => {
    const u = r.request().url();
    if (u.startsWith("file:")) return r.continue();
    report.blocked_requests.push(u);
    return r.abort();
  });
  const page = await ctx.newPage();
  await page.goto(hostUrl, { waitUntil: "load" });
  const res = await page.evaluate(async (src) => {
    const m = window.mermaid;
    m.initialize({ startOnLoad: false, securityLevel: "strict", flowchart: { htmlLabels: false }, htmlLabels: false });
    try { await m.parse(src); } catch (e) { return { parse_ok: false, error: String(e.message || e).split("\n")[0] }; }
    try {
      const { svg } = await m.render("pd-diagram", src);
      const box = document.createElement("div");
      box.innerHTML = svg;
      const text = (e) => (e.textContent || "").replace(/\s+/g, " ").trim();
      let items = [...box.querySelectorAll("g.node")].map(text);
      if (!items.length) items = [...new Set([...box.querySelectorAll("text.actor")].map(text))];
      return { parse_ok: true, svg, labels: items.filter(Boolean) };
    } catch (e) { return { parse_ok: true, error: "render failed: " + String(e.message || e).split("\n")[0], render_failed: true }; }
  }, source);
  report.parse_ok = res.parse_ok;
  report.error = res.error || null;
  if (res.svg) {
    report.labels = res.labels;
    report.node_count = res.labels.length;
    mkdirSync(outDir, { recursive: true });
    report.svg = join(outDir, "diagram.svg");
    writeFileSync(report.svg, res.svg, "utf8");
  }
} finally {
  await browser.close();
  rmSync(work, { recursive: true, force: true });
}
mkdirSync(outDir, { recursive: true });
writeFileSync(join(outDir, "report.json"), JSON.stringify(report, null, 2), "utf8");
console.log(JSON.stringify(report, null, 2));
process.exit(report.parse_ok && report.svg ? 0 : 1);
