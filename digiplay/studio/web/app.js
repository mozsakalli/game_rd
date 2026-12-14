const ENUM_PROPS = {
  'flex-direction': ['row', 'column', 'row-reverse', 'column-reverse'],
  'align-items': ['flex-start', 'center', 'flex-end', 'stretch'],
  'justify-content': ['flex-start', 'center', 'flex-end', 'space-between', 'space-around'],
  'position': ['relative', 'absolute'],
  'background-size': ['contain', 'cover', 'stretch'],
  'text-align': ['left', 'center', 'right'],
  'overflow': ['visible', 'hidden', 'scroll']
};

let state = null, activeTab = 'css', activeClassIdx = 0;
// Global dirty deposu: eleman degistirince kaybolmaz, tek Save All (Ctrl+S) ile hepsi yazilir.
// key = cssFile + '||' + className -> { cssFile, className, updates: {}, removals: Set }
let dirtyCss = new Map();
let dirtyPresetNodes = new Set(); // veri dosyasi olan (orn. ParticleNode) degismis dugum ID'leri
let undoStack = [], redoStack = [];
let lastSelId = 0, lastReload = -1;

function ruleKey(cssFile, className) { return cssFile + '||' + className; }
function getDirtyRule(cssFile, className, create = false) {
  const k = ruleKey(cssFile, className);
  let e = dirtyCss.get(k);
  if (!e && create) { e = { cssFile, className, updates: {}, removals: new Set() }; dirtyCss.set(k, e); }
  return e;
}
function totalDirtyCount() {
  let n = dirtyPresetNodes.size;
  for (const e of dirtyCss.values()) n += Object.keys(e.updates).length + e.removals.size;
  return n;
}
function updateHeaderButtons() {
  const n = totalDirtyCount();
  const bSave = document.getElementById('btnSaveAll');
  const bRev = document.getElementById('btnRevertAll');
  const bUndo = document.getElementById('btnUndo');
  const bRedo = document.getElementById('btnRedo');
  if (bSave) { bSave.disabled = n === 0; bSave.textContent = n > 0 ? `Save All (${n})` : 'Save All'; }
  if (bRev) bRev.disabled = n === 0;
  if (bUndo) bUndo.disabled = undoStack.length === 0;
  if (bRedo) bRedo.disabled = redoStack.length === 0;
}
function pushUndo(entry) {
  undoStack.push(entry);
  if (undoStack.length > 100) undoStack.shift();
  redoStack.length = 0;
  updateHeaderButtons();
}

async function api(url, body) {
  const opt = body ? { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) } : {};
  const r = await fetch(url, opt);
  return r.json();
}

function flash(msg) {
  const el = document.getElementById('statusMsg');
  el.textContent = msg;
  setTimeout(() => { if (el.textContent === msg) el.textContent = ''; }, 2000);
}

function renderTree(nodes, depth, out) {
  for (const n of nodes) {
    const sel = state.selected && state.selected.id === n.id;
    const div = document.createElement('div');
    div.className = 'tnode' + (sel ? ' sel' : '');
    div.style.paddingLeft = (8 + depth * 14) + 'px';
    div.onclick = () => selectNode(n.id);
    const cls = n.cssClass ? ` <span class="cls">.${n.cssClass.split(' ')[0]}</span>` : '';
    const rt = !n.isAuthored ? ` <span class="rt">${n.type}</span>` : '';
    const ln = n.htmlLine > 0 ? `<span class="ln">:${n.htmlLine}</span>` : '';
    div.innerHTML = `<span>${n.name}</span>${cls}${rt}${ln}`;
    out.appendChild(div);
    if (n.children && n.children.length) renderTree(n.children, depth + 1, out);
  }
}

function renderInspector() {
  const box = document.getElementById('inspector');
  const sel = state && state.selected;
  const canHtml = !!(sel && sel.isAuthored && sel.htmlLine > 0);
  ['btnUp', 'btnDown', 'btnDup', 'btnDel'].forEach(id => document.getElementById(id).disabled = !canHtml);

  if (!sel) {
    box.innerHTML = '<div class="card" style="color:var(--muted)">Select an element in Hierarchy or press <b>F1</b> in Digiplay Studio and click on the game canvas.</div>';
    return;
  }

  const rules = sel.rules || [];
  if (rules.length === 0 && activeTab === 'css') activeTab = 'props';
  if (activeClassIdx >= rules.length) activeClassIdx = Math.max(0, rules.length - 1);

  let html = `<div class="card"><h3><span>${sel.name} <span style="color:var(--muted);font-weight:400">(${sel.type})</span></span>
    <span class="meta">${sel.htmlFileName ? sel.htmlFileName + ':' + sel.htmlLine : 'C# Node'}</span></h3>
    <div class="tabs">`;
  if (rules.length > 0)
    html += `<div class="tab ${activeTab === 'css' ? 'active' : ''}" onclick="setMode('css')">Authored CSS</div>`;
  html += `<div class="tab ${activeTab === 'props' ? 'active' : ''}" onclick="setMode('props')">Properties (Schema)</div>`;
  html += '</div></div>';

  if (activeTab === 'css' && rules.length > 0) {
    const curRule = rules[activeClassIdx];
    html += `<div class="card"><h3><span>CSS Rules</span><span class="meta">Changes accumulate — Ctrl+S saves all</span></h3><div class="tabs" style="margin-bottom:10px">`;
    rules.forEach((r, idx) => {
      const dr = getDirtyRule(r.cssFile, r.className, false);
      const dot = dr && (Object.keys(dr.updates).length + dr.removals.size > 0) ? ' ●' : '';
      html += `<div class="tab ${idx === activeClassIdx ? 'active' : ''}" onclick="switchClass(${idx})">.${r.className}${dot} <span class="meta">:${r.line || '?'}</span></div>`;
    });
    html += `</div><div id="propsHost"></div>
      <div class="add-row">
        <input id="newPropName" type="text" placeholder="property (e.g. margin-top)" style="width:42%" />
        <input id="newPropVal" type="text" placeholder="value (e.g. 8px)" style="width:42%" />
        <button onclick="addProp()">+ Add</button>
      </div></div>`;
  } else {
    const dirtyBadge = dirtyPresetNodes.has(sel.id) ? ' ● unsaved' : '';
    html += `<div class="card"><h3><span>Generic Schema Inspector — ${sel.type}${dirtyBadge}</span>
      <span class="meta">${sel.hasDataFile ? '0ms live + Save All' : '0ms live (runtime)'}</span></h3><div id="schemaHost"></div></div>`;
  }

  const c = sel.computed;
  html += `<div class="card"><h3>Computed (Runtime — Read Only)</h3>
    <div class="computed">Rect: (${c.x}, ${c.y})  ${c.w} × ${c.h}   |   Alpha: ${c.alpha}   |   Layout: ${c.layout}<br/>
    ${c.text ? `Text: "${c.text}" (${c.font || 'default'} ${c.textSize}px)<br/>` : ''}Path: ${sel.path}</div></div>`;
  box.innerHTML = html;

  if (activeTab === 'css' && rules.length > 0) buildCssRows(rules[activeClassIdx]);
  else buildSchemaRows(sel.schema || [], document.getElementById('schemaHost'));
}

// --- 1) Generic Schema Renderer (herhangi bir Node / Component / struct icin 0 satir tip-ozel kod) ---
function buildSchemaRows(items, host) {
  for (const item of items) {
    if (item.kind === 'group') {
      const det = document.createElement('details');
      det.className = 'grp';
      det.open = item.name === 'emission' || item.name === 'noise' || item.name === 'color' || item.name === 'size' || item.name === 'speed';
      const sum = document.createElement('summary');
      sum.textContent = `${item.name} (${item.typeName})`;
      det.appendChild(sum);
      buildSchemaRows(item.children || [], det);
      host.appendChild(det);
      continue;
    }

    const row = document.createElement('div');
    row.className = 'prop-row';
    const lbl = document.createElement('div');
    lbl.className = 'prop-name';
    lbl.title = item.path;
    lbl.textContent = item.name;
    const ctrl = document.createElement('div');
    ctrl.className = 'prop-ctrl';

    if (item.kind === 'float' || item.kind === 'int') {
      const step = item.kind === 'int' ? 1 : (Math.abs(item.value) < 1 ? 0.01 : 0.5);
      const inp = document.createElement('input');
      inp.type = 'number'; inp.step = step; inp.value = item.value;
      let prev = item.value;
      inp.oninput = () => { const v = item.kind === 'int' ? parseInt(inp.value, 10) : parseFloat(inp.value); if (!isNaN(v)) { setNodeProp(item.path, v, prev); prev = v; } };
      const mk = (d, t) => {
        const b = document.createElement('button'); b.className = 'nudge'; b.textContent = t;
        b.onclick = () => {
          const cur = parseFloat(inp.value) || 0;
          const nv = item.kind === 'int' ? Math.round(cur + d) : Math.round((cur + d) * 1000) / 1000;
          inp.value = nv; setNodeProp(item.path, nv, prev); prev = nv;
        };
        return b;
      };
      const delta = item.kind === 'int' ? 1 : (Math.abs(item.value) < 0.2 ? 0.005 : 1);
      ctrl.append(mk(-delta * 5, '-'), inp, mk(delta * 5, '+'));
    } else if (item.kind === 'bool') {
      const cb = document.createElement('input'); cb.type = 'checkbox'; cb.checked = !!item.value;
      let prev = !!item.value;
      cb.onchange = () => { setNodeProp(item.path, cb.checked, prev); prev = cb.checked; };
      ctrl.appendChild(cb);
    } else if (item.kind === 'enum') {
      const s = document.createElement('select');
      for (const o of (item.options || [])) {
        const op = document.createElement('option'); op.value = o; op.textContent = o;
        if (o === item.value) op.selected = true;
        s.appendChild(op);
      }
      let prev = item.value;
      s.onchange = () => { setNodeProp(item.path, s.value, prev); prev = s.value; };
      ctrl.appendChild(s);
    } else if (item.kind === 'color') {
      const cp = document.createElement('input'); cp.type = 'color'; cp.value = item.value || '#ffffff';
      const tx = document.createElement('input'); tx.type = 'text'; tx.value = item.value || '#ffffff';
      let prev = { hex: item.value || '#ffffff', a: item.a ?? 255 };
      const send = hex => { const nv = { hex, a: item.a ?? 255 }; setNodeProp(item.path, nv, prev); prev = nv; };
      cp.oninput = () => { tx.value = cp.value.toUpperCase(); send(tx.value); };
      tx.onchange = () => { if (/^#[0-9a-fA-F]{6}$/.test(tx.value)) { cp.value = tx.value; send(tx.value); } };
      ctrl.append(cp, tx);
    } else if (item.kind === 'vec2' || item.kind === 'vec3') {
      const g = document.createElement('div'); g.className = 'vec-grid';
      const mkAxis = (ax, v) => { const i = document.createElement('input'); i.type = 'number'; i.step = 1; i.value = v; i.title = ax.toUpperCase(); return i; };
      const ix = mkAxis('x', item.x), iy = mkAxis('y', item.y);
      const iz = item.kind === 'vec3' ? mkAxis('z', item.z) : null;
      let prev = item.kind === 'vec3' ? { x: item.x, y: item.y, z: item.z } : { x: item.x, y: item.y };
      const send = () => {
        const nv = item.kind === 'vec3'
          ? { x: parseFloat(ix.value)||0, y: parseFloat(iy.value)||0, z: parseFloat(iz.value)||0 }
          : { x: parseFloat(ix.value)||0, y: parseFloat(iy.value)||0 };
        setNodeProp(item.path, nv, prev); prev = nv;
      };
      ix.oninput = iy.oninput = send;
      g.append(ix, iy);
      if (iz) { iz.oninput = send; g.append(iz); }
      ctrl.appendChild(g);
    } else {
      const tx = document.createElement('input'); tx.type = 'text'; tx.value = item.value ?? '';
      let prev = item.value ?? '';
      tx.onchange = () => { setNodeProp(item.path, tx.value, prev); prev = tx.value; };
      ctrl.appendChild(tx);
    }

    row.append(lbl, ctrl, document.createElement('div'));
    host.appendChild(row);
  }
}

function setNodeProp(path, value, oldVal, recordUndo = true) {
  if (!state || !state.selected) return;
  const sel = state.selected;
  if (recordUndo)
    pushUndo({ kind: 'node', nodeId: sel.id, path, oldVal, newVal: value, hasDataFile: !!sel.hasDataFile });
  if (sel.hasDataFile) dirtyPresetNodes.add(sel.id);
  updateHeaderButtons();
  api('/api/node/set', { id: sel.id, path, value });
}

// --- 2) Authored CSS Renderer ---
function buildCssRows(rule) {
  const host = document.getElementById('propsHost');
  const dr = getDirtyRule(rule.cssFile, rule.className, false);
  const merged = new Map();
  for (const p of rule.props) if (!dr || !dr.removals.has(p.name)) merged.set(p.name, p.value);
  if (dr) for (const [k, v] of Object.entries(dr.updates)) if (!dr.removals.has(k)) merged.set(k, v);

  for (const [name, val] of merged.entries()) {
    const row = document.createElement('div');
    row.className = 'prop-row';
    const lbl = document.createElement('div'); lbl.className = 'prop-name'; lbl.textContent = name;
    const ctrl = document.createElement('div'); ctrl.className = 'prop-ctrl';
    const isDirty = !!(dr && dr.updates[name] !== undefined);

    if (name === 'font-family' && state.fonts && state.fonts.length) {
      const s = document.createElement('select'); if (isDirty) s.className = 'dirty';
      for (const f of state.fonts) { const o = document.createElement('option'); o.value = f; o.textContent = f; if (f === val) o.selected = true; s.appendChild(o); }
      s.onchange = () => editCssProp(name, s.value, val);
      ctrl.appendChild(s);
    } else if (ENUM_PROPS[name]) {
      const s = document.createElement('select'); if (isDirty) s.className = 'dirty';
      for (const opt of ENUM_PROPS[name]) { const o = document.createElement('option'); o.value = opt; o.textContent = opt; if (opt === val) o.selected = true; s.appendChild(o); }
      s.onchange = () => editCssProp(name, s.value, val);
      ctrl.appendChild(s);
    } else if (/^#[0-9a-fA-F]{6}$/.test(val)) {
      const cp = document.createElement('input'); cp.type = 'color'; cp.value = val;
      const tx = document.createElement('input'); tx.type = 'text'; tx.value = val; if (isDirty) tx.className = 'dirty';
      cp.oninput = () => { tx.value = cp.value; editCssProp(name, cp.value, val, false); };
      tx.onchange = () => { if (/^#[0-9a-fA-F]{6}$/.test(tx.value)) cp.value = tx.value; editCssProp(name, tx.value, val); };
      ctrl.append(cp, tx);
    } else if (/^-?\d+(\.\d+)?px$/.test(val)) {
      const tx = document.createElement('input'); tx.type = 'text'; tx.value = val; if (isDirty) tx.className = 'dirty';
      tx.onchange = () => editCssProp(name, tx.value, val);
      const mk = (d, txt) => { const b = document.createElement('button'); b.className = 'nudge'; b.textContent = txt; b.onclick = () => editCssProp(name, (Math.round(((parseFloat(tx.value)||0) + d) * 10) / 10) + 'px', val); return b; };
      ctrl.append(mk(-10, '-10'), mk(-1, '-1'), tx, mk(1, '+1'), mk(10, '+10'));
    } else {
      const tx = document.createElement('input'); tx.type = 'text'; tx.value = val; if (isDirty) tx.className = 'dirty';
      tx.onchange = () => editCssProp(name, tx.value, val);
      ctrl.appendChild(tx);
    }

    const del = document.createElement('button');
    del.className = 'nudge danger'; del.textContent = '×'; del.title = 'Remove property';
    del.onclick = () => removeCssProp(name, val);

    row.append(lbl, ctrl, del);
    host.appendChild(row);
  }
}

function setMode(m) { activeTab = m; renderInspector(); }
function switchClass(idx) { activeClassIdx = idx; renderInspector(); }

function editCssProp(name, val, oldVal, rerender = true, recordUndo = true) {
  const sel = state && state.selected;
  const rule = sel && sel.rules && sel.rules[activeClassIdx];
  if (!rule) return;
  const dr = getDirtyRule(rule.cssFile, rule.className, true);
  if (recordUndo)
    pushUndo({ kind: 'css', nodeId: sel.id, cssFile: rule.cssFile, className: rule.className, prop: name, oldVal: oldVal ?? null, newVal: val });
  dr.updates[name] = val;
  dr.removals.delete(name);
  updateHeaderButtons();
  api('/api/css/preview', { id: sel.id, prop: name, value: val });
  if (rerender) renderInspector();
}

function removeCssProp(name, oldVal) {
  const sel = state && state.selected;
  const rule = sel && sel.rules && sel.rules[activeClassIdx];
  if (!rule) return;
  const dr = getDirtyRule(rule.cssFile, rule.className, true);
  pushUndo({ kind: 'css', nodeId: sel.id, cssFile: rule.cssFile, className: rule.className, prop: name, oldVal, newVal: null });
  dr.removals.add(name);
  delete dr.updates[name];
  updateHeaderButtons();
  renderInspector();
}

function addProp() {
  const n = document.getElementById('newPropName').value.trim();
  const v = document.getElementById('newPropVal').value.trim();
  if (!n || !v) return;
  editCssProp(n, v, null, true, true);
}

async function saveAll() {
  if (totalDirtyCount() === 0) return;
  const cssRules = [];
  for (const e of dirtyCss.values()) {
    if (Object.keys(e.updates).length > 0 || e.removals.size > 0)
      cssRules.push({ cssFile: e.cssFile, className: e.className, updates: e.updates, removals: Array.from(e.removals) });
  }
  const presetNodeIds = Array.from(dirtyPresetNodes);
  const r = await api('/api/save-all', { cssRules, presetNodeIds });
  if (r.ok) {
    dirtyCss.clear();
    dirtyPresetNodes.clear();
    updateHeaderButtons();
    flash(`Saved (${r.savedCss} CSS, ${r.savedPresets} preset)`);
    setTimeout(poll, 350);
  }
}

async function revertAll() {
  dirtyCss.clear();
  dirtyPresetNodes.clear();
  undoStack.length = 0; redoStack.length = 0;
  updateHeaderButtons();
  await api('/api/reload', {});
  flash('Reverted all');
  setTimeout(poll, 350);
}

async function applyHistoryEntry(entry, isUndo) {
  if (entry.kind === 'css') {
    const val = isUndo ? entry.oldVal : entry.newVal;
    const dr = getDirtyRule(entry.cssFile, entry.className, true);
    if (val === null) { dr.removals.add(entry.prop); delete dr.updates[entry.prop]; }
    else { dr.updates[entry.prop] = val; dr.removals.delete(entry.prop); api('/api/css/preview', { id: entry.nodeId, prop: entry.prop, value: val }); }
    renderInspector();
  } else if (entry.kind === 'node') {
    const val = isUndo ? entry.oldVal : entry.newVal;
    if (entry.hasDataFile) dirtyPresetNodes.add(entry.nodeId);
    await api('/api/node/set', { id: entry.nodeId, path: entry.path, value: val });
    setTimeout(poll, 100);
  } else if (entry.kind === 'file') {
    const content = isUndo ? entry.before : entry.after;
    await api('/api/file/restore', { file: entry.file, content });
    setTimeout(poll, 350);
  }
  updateHeaderButtons();
}

async function doUndo() {
  if (undoStack.length === 0) return;
  const e = undoStack.pop();
  redoStack.push(e);
  await applyHistoryEntry(e, true);
  flash('Undo');
}

async function doRedo() {
  if (redoStack.length === 0) return;
  const e = redoStack.pop();
  undoStack.push(e);
  await applyHistoryEntry(e, false);
  flash('Redo');
}

async function htmlAct(action) {
  const sel = state && state.selected;
  if (!sel || !sel.isAuthored) return;
  const r = await api('/api/html/action', { htmlFile: sel.htmlFile, line: sel.htmlLine, action });
  if (r.ok) {
    if (r.file && r.before !== r.after)
      pushUndo({ kind: 'file', file: r.file, before: r.before, after: r.after });
    flash('HTML: ' + action);
    setTimeout(poll, 350);
  }
}

async function selectNode(id) {
  activeClassIdx = 0;
  state = await api('/api/select', { id });
  activeTab = (state.selected && state.selected.rules && state.selected.rules.length > 0) ? 'css' : 'props';
  lastSelId = state.selected ? state.selected.id : 0;
  updateDom(true);
}

async function doReload() { await api('/api/reload', {}); flash('Reloaded'); setTimeout(poll, 350); }

function updateDom(forceInspector) {
  document.getElementById('projMeta').textContent = `${state.project}  #${state.reloadCount}`;
  document.getElementById('vpMeta').textContent = `${state.viewport.w}×${state.viewport.h}`;
  const treeEl = document.getElementById('tree');
  treeEl.innerHTML = '';
  renderTree(state.tree || [], 0, treeEl);
  const selId = state.selected ? state.selected.id : 0;
  if (forceInspector || selId !== lastSelId || state.reloadCount !== lastReload) {
    if (selId !== lastSelId) {
      activeClassIdx = 0;
      activeTab = (state.selected && state.selected.rules && state.selected.rules.length > 0) ? 'css' : 'props';
    }
    lastSelId = selId; lastReload = state.reloadCount;
    renderInspector();
  }
  updateHeaderButtons();
}

async function poll() {
  try {
    const s = await api('/api/state');
    if (s && s.ok) { state = s; updateDom(false); }
  } catch {}
}

window.addEventListener('keydown', e => {
  const mod = e.ctrlKey || e.metaKey;
  if (!mod) return;
  const k = e.key.toLowerCase();
  if (k === 's') { e.preventDefault(); saveAll(); }
  else if (k === 'z' && !e.shiftKey) { e.preventDefault(); doUndo(); }
  else if (k === 'y' || (k === 'z' && e.shiftKey)) { e.preventDefault(); doRedo(); }
});
poll();
setInterval(poll, 500);
