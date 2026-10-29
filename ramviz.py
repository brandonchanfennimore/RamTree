#!/usr/bin/env python3
"""Live RAM-by-app dashboard in your browser.

Usage: python3 ramviz.py   (opens http://127.0.0.1:8765, Ctrl+C to stop)
"""
import json
import secrets
import webbrowser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from ramtree import grouped, memory, quit_pids

PORT = 8765
# Other websites could POST to localhost; only the page we serve knows this token.
TOKEN = secrets.token_urlsafe(16)

PAGE = r"""<!doctype html>
<html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>RAM by App</title>
<style>
:root{--bg:#f6f6f4;--card:#fff;--fg:#1d1d1f;--mute:#6e6e73;--line:#e3e3e0;--track:#ececea;--danger:#c2372b}
@media (prefers-color-scheme:dark){:root{--bg:#161617;--card:#1f1f21;--fg:#f2f2f2;--mute:#9a9aa0;--line:#2e2e31;--track:#2a2a2d;--danger:#ff6b5e}}
*{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--fg);font:14px/1.4 -apple-system,BlinkMacSystemFont,sans-serif}
main{max-width:900px;margin:0 auto;padding:24px 16px 60px}
h1{font-size:22px;margin:0 0 4px}
.sub{color:var(--mute);margin-bottom:16px}
.overview{display:flex;height:28px;border-radius:8px;overflow:hidden;background:var(--track);margin-bottom:8px}
.overview div{height:100%;min-width:2px}
.overview .free{display:flex;align-items:center;justify-content:flex-end;padding-right:10px;color:var(--mute);font-size:12px;font-weight:600;white-space:nowrap;overflow:hidden}
.legend{display:flex;flex-wrap:wrap;gap:4px 14px;color:var(--mute);font-size:12px;margin-bottom:20px}
.legend i{display:inline-block;width:9px;height:9px;border-radius:2px;margin-right:5px}
.controls{display:flex;gap:16px;align-items:center;margin-bottom:12px;color:var(--mute)}
.app{background:var(--card);border:1px solid var(--line);border-radius:10px;margin-bottom:8px}
.head{display:grid;grid-template-columns:1fr auto auto;gap:12px;align-items:center;padding:10px 12px;cursor:pointer}
.name{font-weight:600;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.name small{font-weight:400;color:var(--mute);margin-left:6px}
.total{font-variant-numeric:tabular-nums;font-weight:600}
.bar{grid-column:1/-1;display:flex;height:10px;border-radius:4px;overflow:hidden;background:var(--track)}
.bar div{height:100%;border-right:1px solid var(--card)}
button{font:inherit;border:1px solid var(--line);background:transparent;color:var(--danger);border-radius:6px;padding:3px 10px;cursor:pointer}
button:hover{background:var(--danger);color:#fff}
table{width:100%;border-collapse:collapse;font-size:13px}
td{padding:4px 12px;border-top:1px solid var(--line)}
td.r{text-align:right;font-variant-numeric:tabular-nums;white-space:nowrap}
td.m{color:var(--mute)}
#err{color:var(--danger)}
</style></head><body><main>
<h1>RAM by App</h1>
<div class="sub" id="sub">Loading…</div>
<div class="overview" id="overview"></div>
<div class="legend" id="legend"></div>
<div class="controls">
  <label><input type="checkbox" id="sys"> Show system processes</label>
  <span id="err"></span>
</div>
<div id="list"></div>
</main><script>
const TOKEN = "__TOKEN__";
const COLORS = ["#4f7cff","#f2994a","#27ae60","#bb6bd9","#eb5757","#2d9cdb","#f2c94c","#56ccf2","#9b51e0","#6fcf97"];
const open = new Set();
let data = [], mem = {};
const fmt = kb => kb >= 1048576 ? (kb/1048576).toFixed(2)+" GB" : Math.round(kb/1024)+" MB";
const esc = s => s.replace(/[&<>"]/g, c => ({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;"}[c]));

function render() {
  const showSys = document.getElementById("sys").checked;
  const total = data.reduce((s, a) => s + a.total, 0);
  const apps = data.filter(a => showSys || !a.app.startsWith("[system]"));
  const free = mem.total - mem.used;
  document.getElementById("sub").textContent =
    `${fmt(mem.used)} used · ${fmt(free)} free of ${fmt(mem.total)} · refreshes every 3s · click an app to see its processes`;
  const color = i => i < COLORS.length ? COLORS[i] : "#9a9aa0";
  const top = data.slice(0, COLORS.length);
  const rest = total - top.reduce((s, a) => s + a.total, 0);
  // ponytail: per-process RSS double-counts shared memory, so app slices are each app's share of
  // RSS scaled to the real "used" figure; exact per-app numbers would need phys_footprint (private API).
  const pct = kb => kb / total * mem.used / mem.total * 100;
  document.getElementById("overview").innerHTML =
    top.map((a, i) => `<div title="${esc(a.app)}: ${fmt(a.total)}" style="width:${pct(a.total)}%;background:${color(i)}"></div>`).join("") +
    `<div title="Everything else: ${fmt(rest)}" style="width:${pct(rest)}%;background:#9a9aa0"></div>` +
    `<div class="free" title="Free: ${fmt(free)}" style="flex:1">${fmt(free)} free</div>`;
  document.getElementById("legend").innerHTML =
    top.map((a, i) => `<span><i style="background:${color(i)}"></i>${esc(a.app)}</span>`).join("") +
    `<span><i style="background:#9a9aa0"></i>Everything else</span>` +
    `<span><i style="background:var(--track);border:1px solid var(--line)"></i>Free</span>`;
  const max = apps.length ? apps[0].total : 1;
  document.getElementById("list").innerHTML = apps.map(a => {
    const c = color(data.indexOf(a));
    const segs = a.procs.map(p =>
      `<div title="${esc(p.name)} (pid ${p.pid}): ${fmt(p.rss)}" style="width:${p.rss/max*100}%;background:${c}"></div>`).join("");
    const rows = open.has(a.app) ? `<table>${a.procs.map(p =>
      `<tr><td>${esc(p.name)}</td><td class="m">pid ${p.pid}</td><td class="r">${fmt(p.rss)}</td></tr>`).join("")}</table>` : "";
    return `<div class="app"><div class="head" data-app="${esc(a.app)}">
      <div class="name">${esc(a.app)}<small>${a.procs.length} process${a.procs.length > 1 ? "es" : ""}</small></div>
      <div class="total">${fmt(a.total)}</div>
      <button data-quit="${esc(a.app)}">Quit</button>
      <div class="bar">${segs}</div></div>${rows}</div>`;
  }).join("");
}

async function refresh() {
  try {
    mem = await (await fetch("/data")).json();
    data = mem.apps;
    document.getElementById("err").textContent = "";
    render();
  } catch { document.getElementById("err").textContent = "Lost connection to ramviz.py"; }
}

document.getElementById("list").addEventListener("click", async e => {
  const q = e.target.closest("[data-quit]");
  if (q) {
    const a = data.find(x => x.app === q.dataset.quit);
    const warn = a.app.startsWith("[system]") ? "\n\nThis is a system process. Quitting it may destabilize macOS." : "";
    if (!confirm(`Quit ${a.app} (${a.procs.length} processes, ${fmt(a.total)})?${warn}`)) return;
    const r = await (await fetch("/quit", {method: "POST", body: JSON.stringify({token: TOKEN, pids: a.procs.map(p => p.pid)})})).json();
    if (r.denied.length) alert(`No permission to quit ${r.denied.length} process(es) (owned by root/another user).`);
    setTimeout(refresh, 800);
    return;
  }
  const h = e.target.closest("[data-app]");
  if (h) { open.has(h.dataset.app) ? open.delete(h.dataset.app) : open.add(h.dataset.app); render(); }
});
document.getElementById("sys").addEventListener("change", render);
refresh();
setInterval(refresh, 3000);
</script></body></html>
""".replace("__TOKEN__", TOKEN)


class Handler(BaseHTTPRequestHandler):
    def send(self, body, ctype, code=200):
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.end_headers()
        self.wfile.write(body.encode())

    def do_GET(self):
        if self.path == "/":
            self.send(PAGE, "text/html; charset=utf-8")
        elif self.path == "/data":
            total, used = memory()
            self.send(json.dumps({"total": total, "used": used, "apps": [
                {"app": app, "total": sum(p[0] for p in procs),
                 "procs": [{"rss": r, "pid": pid, "name": n} for r, pid, n in sorted(procs, reverse=True)]}
                for app, procs in grouped()]}), "application/json")
        else:
            self.send("not found", "text/plain", 404)

    def do_POST(self):
        try:
            req = json.loads(self.rfile.read(int(self.headers.get("Content-Length", 0))))
        except ValueError:
            return self.send("bad request", "text/plain", 400)
        if self.path != "/quit" or not secrets.compare_digest(str(req.get("token")), TOKEN):
            return self.send("forbidden", "text/plain", 403)
        denied = quit_pids([int(p) for p in req.get("pids", [])])
        self.send(json.dumps({"denied": denied}), "application/json")

    def log_message(self, *args):
        pass  # keep the terminal quiet


if __name__ == "__main__":
    server = ThreadingHTTPServer(("127.0.0.1", PORT), Handler)
    url = f"http://127.0.0.1:{PORT}"
    print(f"RAM by App running at {url}  (Ctrl+C to stop)")
    webbrowser.open(url)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
