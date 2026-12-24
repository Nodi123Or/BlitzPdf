namespace BlitzPdf.Preview;

/// <summary>The single page of the live preview (no external resources).</summary>
internal static class PreviewPage
{
    public const string Html = """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>BlitzPdf preview</title>
<style>
  :root { color-scheme: light dark; --bg:#e9ebee; --panel:#fff; --line:#d5d9de; --text:#1d2329; --muted:#66707a; --accent:#1565c0; }
  @media (prefers-color-scheme: dark) { :root { --bg:#15181b; --panel:#1f2327; --line:#343a40; --text:#e6e9ec; --muted:#98a2ac; --accent:#6ab0ff; } }
  * { box-sizing: border-box; }
  body { margin:0; font:13px/1.4 system-ui, sans-serif; color:var(--text); background:var(--bg); height:100vh; display:grid; grid-template:auto 1fr auto / 1fr 340px; }
  header { grid-column:1 / 3; display:flex; gap:12px; align-items:center; padding:6px 12px; background:var(--panel); border-bottom:1px solid var(--line); }
  header b { font-size:14px; }
  header .space { flex:1; }
  button, select { font:inherit; color:inherit; background:transparent; border:1px solid var(--line); border-radius:4px; padding:3px 9px; cursor:pointer; }
  button.on { background:var(--accent); border-color:var(--accent); color:#fff; }
  a { color:var(--accent); }
  #pages { overflow:auto; padding:24px; }
  .page { position:relative; margin:0 auto 24px; background:#fff; box-shadow:0 1px 6px rgba(0,0,0,.35); }
  .page img { display:block; width:100%; height:100%; user-select:none; -webkit-user-drag:none; }
  .page .no { position:absolute; left:0; top:-18px; font-size:11px; color:var(--muted); }
  .mark { position:absolute; pointer-events:none; outline:1.5px solid #e53935; background:rgba(229,57,53,.10); }
  .mark.sel { outline-color:#1565c0; background:rgba(21,101,192,.14); }
  .mark span { position:absolute; left:0; top:-16px; font-size:10px; white-space:nowrap; background:#e53935; color:#fff; padding:0 4px; border-radius:2px; }
  .mark.sel span { background:#1565c0; }
  svg.ruler { position:absolute; inset:0; width:100%; height:100%; pointer-events:none; overflow:visible; }
  aside { overflow:auto; background:var(--panel); border-left:1px solid var(--line); }
  aside h3 { margin:0; padding:8px 12px; font-size:12px; text-transform:uppercase; letter-spacing:.04em; color:var(--muted); border-bottom:1px solid var(--line); position:sticky; top:0; background:var(--panel); }
  #detail { padding:8px 12px; border-bottom:1px solid var(--line); min-height:74px; }
  #detail table { border-collapse:collapse; } #detail td { padding:1px 10px 1px 0; } #detail td:first-child { color:var(--muted); }
  #tree div { padding:1px 8px; white-space:nowrap; cursor:default; font-family:ui-monospace, Consolas, monospace; font-size:12px; }
  #tree div:hover { background:rgba(127,127,127,.18); } #tree div.sel { background:var(--accent); color:#fff; }
  #tree small { color:var(--muted); } #tree div.sel small { color:#dde; }
  footer { grid-column:1 / 3; display:flex; gap:18px; padding:4px 12px; background:var(--panel); border-top:1px solid var(--line); color:var(--muted); font-variant-numeric:tabular-nums; }
  #error { grid-column:1 / 3; display:none; white-space:pre-wrap; background:#b71c1c; color:#fff; padding:10px 14px; font-family:ui-monospace, Consolas, monospace; font-size:12px; max-height:40vh; overflow:auto; }
</style>
</head>
<body>
<header>
  <b>BlitzPdf preview</b>
  <span id="info"></span>
  <span class="space"></span>
  <button id="measure" title="Drag on a page to measure a distance (or hold Shift)">Measure</button>
  <select id="zoom" title="Zoom"><option value="0.5">50%</option><option value="0.75">75%</option><option value="1">100%</option><option value="1.5" selected>150%</option><option value="2">200%</option><option value="3">300%</option></select>
  <button id="refresh">Refresh</button>
  <a href="/document.pdf" target="_blank">PDF</a>
</header>
<div id="error"></div>
<div id="pages"></div>
<aside>
  <h3>Box</h3>
  <div id="detail">Point at a box on a page. Click to keep it selected.</div>
  <h3>Boxes of the page</h3>
  <div id="tree"></div>
</aside>
<footer><span id="pos">–</span><span id="dist"></span><span class="space" style="flex:1"></span><span id="time"></span></footer>
<script>
const $ = id => document.getElementById(id);
let state = null, version = -1, zoom = 1.5, selected = null, hover = null, treePage = 0, measuring = false, drag = null;
const mm = pt => (pt * 25.4 / 72).toFixed(1);
const fmt = v => (Math.round(v * 100) / 100).toString();

async function poll() {
  try {
    const v = +(await (await fetch('/version')).text());
    if (v !== version) { state = await (await fetch('/state')).json(); version = state.version; render(); }
    $('info').textContent = state ? state.pages.length + (state.pages.length === 1 ? ' page' : ' pages') : '';
  } catch (e) { $('info').textContent = 'disconnected'; }
  setTimeout(poll, 400);
}

function render() {
  const keep = $('pages').scrollTop;
  $('error').style.display = state.error ? 'block' : 'none';
  $('error').textContent = state.error || '';
  $('time').textContent = 'drawn in ' + state.milliseconds + ' ms';
  $('pages').innerHTML = '';
  state.pages.forEach((p, i) => {
    const el = document.createElement('div');
    el.className = 'page'; el.dataset.page = i;
    el.style.width = p.width * zoom + 'px'; el.style.height = p.height * zoom + 'px';
    el.innerHTML = '<div class="no">' + (i + 1) + ' · ' + fmt(p.width) + ' × ' + fmt(p.height) + ' pt</div><img src="/page/' + i + '.svg?v=' + version + '" draggable="false">';
    el.addEventListener('mousemove', e => move(e, el, i));
    el.addEventListener('mouseleave', () => { hover = null; marks(); });
    el.addEventListener('mousedown', e => down(e, el, i));
    el.addEventListener('click', e => { if (!measuring && !e.shiftKey) { selected = hit(i, point(e, el)); treePage = i; tree(); marks(); detail(selected); } });
    $('pages').appendChild(el);
  });
  selected = null; hover = null;
  if (treePage >= state.pages.length) treePage = 0;
  tree(); marks();
  $('pages').scrollTop = keep;
}

const point = (e, el) => { const r = el.getBoundingClientRect(); return { x: (e.clientX - r.left) / zoom, y: (e.clientY - r.top) / zoom }; };

function hit(page, p) {
  // The deepest box under the pointer; among equally deep ones the smallest.
  let best = null;
  for (const b of state.boxes) {
    if (b.p !== page || p.x < b.x || p.y < b.y || p.x > b.x + b.w || p.y > b.y + b.h) continue;
    if (!best || b.d > best.d || (b.d === best.d && b.w * b.h < best.w * best.h)) best = b;
  }
  return best;
}

function move(e, el, page) {
  const p = point(e, el);
  $('pos').textContent = 'x ' + fmt(p.x) + '  y ' + fmt(p.y) + ' pt   (' + mm(p.x) + ' × ' + mm(p.y) + ' mm)';
  if (drag && drag.page === page) { drag.to = p; ruler(el); return; }
  const b = hit(page, p);
  if (b !== hover) { hover = b; marks(); if (!selected) detail(b); }
}

function down(e, el, page) {
  if (!measuring && !e.shiftKey) return;
  e.preventDefault();
  drag = { page, from: point(e, el), to: point(e, el) };
  const up = () => { window.removeEventListener('mouseup', up); drag = null; };
  window.addEventListener('mouseup', up);
}

function ruler(el) {
  el.querySelectorAll('svg.ruler').forEach(n => n.remove());
  const a = drag.from, b = drag.to, dx = b.x - a.x, dy = b.y - a.y, d = Math.hypot(dx, dy);
  el.insertAdjacentHTML('beforeend', '<svg class="ruler"><line x1="' + a.x * zoom + '" y1="' + a.y * zoom + '" x2="' + b.x * zoom + '" y2="' + b.y * zoom +
    '" stroke="#e53935" stroke-width="1.5" stroke-dasharray="4 3"/><circle cx="' + a.x * zoom + '" cy="' + a.y * zoom + '" r="3" fill="#e53935"/><circle cx="' + b.x * zoom + '" cy="' + b.y * zoom + '" r="3" fill="#e53935"/></svg>');
  $('dist').textContent = 'distance ' + fmt(d) + ' pt (' + mm(d) + ' mm)   Δx ' + fmt(Math.abs(dx)) + '   Δy ' + fmt(Math.abs(dy));
}

function marks() {
  document.querySelectorAll('.mark').forEach(n => n.remove());
  for (const [b, cls] of [[selected, 'mark sel'], [hover, 'mark']]) {
    if (!b || (cls === 'mark' && b === selected)) continue;
    const el = document.querySelector('.page[data-page="' + b.p + '"]');
    if (!el) continue;
    const m = document.createElement('div');
    m.className = cls;
    m.style.cssText = 'left:' + b.x * zoom + 'px;top:' + b.y * zoom + 'px;width:' + b.w * zoom + 'px;height:' + b.h * zoom + 'px';
    const label = document.createElement('span');
    label.textContent = b.n + '  ' + fmt(b.w) + ' × ' + fmt(b.h);
    m.appendChild(label);
    el.appendChild(m);
  }
}

function detail(b) {
  const d = $('detail');
  if (!b) { d.textContent = 'Point at a box on a page. Click to keep it selected.'; return; }
  d.innerHTML = '';
  const t = document.createElement('table');
  const row = (k, v) => { const r = t.insertRow(); r.insertCell().textContent = k; r.insertCell().textContent = v; return r; };
  row('Content', b.n);
  row('Position', fmt(b.x) + ', ' + fmt(b.y) + ' pt');
  row('Size', fmt(b.w) + ' × ' + fmt(b.h) + ' pt  (' + mm(b.w) + ' × ' + mm(b.h) + ' mm)');
  row('Page', b.p + 1);
  if (b.s) {
    const cell = row('Code', '').cells[1];
    const at = b.s.lastIndexOf(':'), file = b.s.slice(0, at), line = b.s.slice(at + 1);
    const a = document.createElement('a');
    a.href = 'vscode://file/' + encodeURI(file.replace(/\\/g, '/')) + ':' + line;
    a.textContent = file.split(/[\\/]/).pop() + ':' + line;
    a.title = b.s + ' (opens in VS Code)';
    cell.appendChild(a);
  }
  d.appendChild(t);
}

function tree() {
  const t = $('tree');
  t.innerHTML = '';
  // Boxes are recorded when their drawing ends (children before parents): reversed, parents come first.
  const boxes = state.boxes.filter(b => b.p === treePage).reverse();
  for (const b of boxes) {
    const row = document.createElement('div');
    row.style.paddingLeft = 8 + b.d * 12 + 'px';
    row.textContent = b.n + ' ';
    const size = document.createElement('small');
    size.textContent = fmt(b.w) + ' × ' + fmt(b.h);
    row.appendChild(size);
    if (b === selected) row.className = 'sel';
    row.addEventListener('mouseenter', () => { hover = b; marks(); });
    row.addEventListener('click', () => { selected = b; detail(b); tree(); marks(); });
    t.appendChild(row);
  }
}

$('zoom').addEventListener('change', e => { zoom = +e.target.value; render(); });
$('refresh').addEventListener('click', () => fetch('/refresh'));
$('measure').addEventListener('click', e => { measuring = !measuring; e.target.classList.toggle('on', measuring); });
poll();
</script>
</body>
</html>
""";
}
