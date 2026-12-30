"use strict";
/* BIT TOWN model viewer front end: plain WebGL2, no libraries.
   Game space is right handed with +Y down; the whole scene is turned 180 degrees about X for display. */

const $ = s => document.querySelector(s);
const el = (tag, props = {}, ...kids) => {
  const e = Object.assign(document.createElement(tag), props);
  e.append(...kids.filter(k => k != null));
  return e;
};
const api = (what, q) => `/api/${what}?${new URLSearchParams(q)}`;
const fmt = v => Math.abs(v) < 5e-5 ? "0" : (+v.toFixed(3)).toString();
const vec = v => v ? v.map(fmt).join(", ") : "none";
const size = n => n < 1024 ? n + " B" : n < 1048576 ? (n / 1024).toFixed(0) + " KB" : (n / 1048576).toFixed(1) + " MB";

/* ---------------------------------------------------------------- matrices (column major 4x4) */
const M = {
  id: () => [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1],
  mul(a, b) {
    const o = new Array(16);
    for (let c = 0; c < 4; c++) for (let r = 0; r < 4; r++)
      o[c * 4 + r] = a[r] * b[c * 4] + a[4 + r] * b[c * 4 + 1] + a[8 + r] * b[c * 4 + 2] + a[12 + r] * b[c * 4 + 3];
    return o;
  },
  move: (x, y, z) => [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, x, y, z, 1],
  euler([x, y, z]) { // Ry * Rx * Rz, LightWave heading, pitch, bank
    const sx = Math.sin(x), cx = Math.cos(x), sy = Math.sin(y), cy = Math.cos(y), sz = Math.sin(z), cz = Math.cos(z);
    return [cy * cz + sy * sx * sz, cx * sz, -sy * cz + cy * sx * sz, 0,
      -cy * sz + sy * sx * cz, cx * cz, sy * sz + cy * sx * cz, 0,
      sy * cx, -sx, cy * cx, 0, 0, 0, 0, 1];
  },
  persp(f, a, n, r) {
    const t = 1 / Math.tan(f / 2);
    return [t / a, 0, 0, 0, 0, t, 0, 0, 0, 0, (r + n) / (n - r), -1, 0, 0, 2 * r * n / (n - r), 0];
  },
  apply: (m, [x, y, z]) => [m[0] * x + m[4] * y + m[8] * z + m[12], m[1] * x + m[5] * y + m[9] * z + m[13], m[2] * x + m[6] * y + m[10] * z + m[14]],
};
const FLIP = [1, 0, 0, 0, 0, -1, 0, 0, 0, 0, -1, 0, 0, 0, 0, 1];

/* ---------------------------------------------------------------- GL */
const canvas = $("#gl");
const gl = canvas.getContext("webgl2", { antialias: true, alpha: false, preserveDrawingBuffer: true });
if (!gl) document.body.textContent = "This viewer needs WebGL 2.";

function program(vs, fs) {
  const p = gl.createProgram();
  for (const [t, s] of [[gl.VERTEX_SHADER, vs], [gl.FRAGMENT_SHADER, fs]]) {
    const h = gl.createShader(t);
    gl.shaderSource(h, "#version 300 es\nprecision highp float;\n" + s);
    gl.compileShader(h);
    if (!gl.getShaderParameter(h, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(h));
    gl.attachShader(p, h);
  }
  gl.linkProgram(p);
  if (!gl.getProgramParameter(p, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(p));
  const u = {};
  for (let i = 0; i < gl.getProgramParameter(p, gl.ACTIVE_UNIFORMS); i++) {
    const n = gl.getActiveUniform(p, i).name;
    u[n] = gl.getUniformLocation(p, n);
  }
  return { p, u };
}

const meshProg = program(`
layout(location=0) in vec3 aPos; layout(location=1) in vec3 aNrm; layout(location=2) in vec4 aCol; layout(location=3) in vec2 aSt;
uniform mat4 uVP, uM; out vec3 vN; out vec4 vC; out vec2 vT;
void main(){ vN = mat3(uM) * aNrm; vC = aCol / 128.0; vT = aSt; gl_Position = uVP * uM * vec4(aPos, 1.0); }`, `
in vec3 vN; in vec4 vC; in vec2 vT; out vec4 o;
uniform sampler2D uTex; uniform int uTextured, uLit, uVcol, uTfx, uBlend, uSel; uniform float uRef, uFix; uniform vec4 uFlat;
void main(){
  if (uFlat.a > 0.0) { o = uFlat; return; }
  vec4 c = uVcol == 1 ? vC : vec4(1.0, 1.0, 1.0, uTfx == 2 ? 0.0 : 1.0);
  vec4 t = uTextured == 1 ? texture(uTex, vT) : vec4(0.78, 0.78, 0.78, 1.0);
  float light = 1.0, spec = 0.0;
  if (uLit == 1 && dot(vN, vN) > 1e-6) {
    vec3 n = normalize(vN);
    float d = dot(n, normalize(vec3(0.35, 0.85, 0.45)));
    light = 0.5 + 0.22 * n.y + 0.62 * max(d, 0.0);
    spec = pow(max(d, 0.0), 12.0);
  }
  vec3 rgb = t.rgb * c.rgb * light;
  float a = t.a * (uBlend == 1 ? c.a : 1.0);
  if (uTfx == 2) { rgb += c.a * spec; if (uBlend == 1) a = clamp(t.a + c.a, 0.0, 1.0); } // GS HIGHLIGHT
  if (uBlend == 1 && a <= uRef) discard;
  if (uFix >= 0.0) a = uFix;
  if (uSel == 1) rgb = mix(rgb, vec3(1.0, 0.62, 0.2), 0.45);
  o = vec4(rgb, a);
}`);

const lineProg = program(`
layout(location=0) in vec3 aPos; layout(location=1) in vec3 aCol; uniform mat4 uVP, uM; uniform float uSize; out vec3 vC;
void main(){ vC = aCol; gl_Position = uVP * uM * vec4(aPos, 1.0); gl_PointSize = uSize; }`, `
in vec3 vC; out vec4 o; uniform float uA; uniform int uDot;
void main(){ if (uDot == 1 && length(gl_PointCoord - 0.5) > 0.5) discard; o = vec4(vC, uA); }`);

function buffer(data, target = gl.ARRAY_BUFFER) {
  const b = gl.createBuffer();
  gl.bindBuffer(target, b);
  gl.bufferData(target, data, gl.STATIC_DRAW);
  return b;
}
const dynVao = gl.createVertexArray(), dynBuf = gl.createBuffer();
gl.bindVertexArray(dynVao);
gl.bindBuffer(gl.ARRAY_BUFFER, dynBuf);
gl.enableVertexAttribArray(0); gl.vertexAttribPointer(0, 3, gl.FLOAT, false, 24, 0);
gl.enableVertexAttribArray(1); gl.vertexAttribPointer(1, 3, gl.FLOAT, false, 24, 12);
gl.bindVertexArray(null);

function dynamic(list, mode, vp, m, alpha = 1, psize = 1) {
  if (!list.length) return;
  gl.useProgram(lineProg.p);
  gl.uniformMatrix4fv(lineProg.u.uVP, false, vp);
  gl.uniformMatrix4fv(lineProg.u.uM, false, m);
  gl.uniform1f(lineProg.u.uA, alpha);
  gl.uniform1f(lineProg.u.uSize, psize);
  gl.uniform1i(lineProg.u.uDot, mode === gl.POINTS ? 1 : 0);
  gl.bindVertexArray(dynVao);
  gl.bindBuffer(gl.ARRAY_BUFFER, dynBuf);
  gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(list), gl.STREAM_DRAW);
  gl.drawArrays(mode, 0, list.length / 6);
}

/* ---------------------------------------------------------------- state */
const opt = {};
document.querySelectorAll("[data-opt]").forEach(c => {
  opt[c.dataset.opt] = c.checked;
  c.onchange = () => { opt[c.dataset.opt] = c.checked; draw(); };
});
let library = [], game = 0, kind = "model";
let cur = null;        // current document
let garbage = [];      // GL objects of the current document
let loadId = 0;
const cam = { yaw: 0.7, pitch: 0.35, dist: 20, target: [0, 0, 0], scale: 10 };

async function packed(url) {
  const r = await fetch(url);
  if (!r.ok) throw new Error(await r.text());
  const b = await r.arrayBuffer();
  const n = new DataView(b).getUint32(0, true);
  return { head: JSON.parse(new TextDecoder().decode(new Uint8Array(b, 4, n))), data: b, base: 4 + n };
}

/* ---------------------------------------------------------------- library pane */
async function start() {
  library = await (await fetch("/api/library")).json();
  library.forEach((g, i) => $("#games").append(el("button", { textContent: g.name, onclick: () => { game = i; listFiles(); } })));
  for (const [k, label] of [["model", "Models"], ["texture", "Textures"], ["terrain", "Terrain"], ["text", "Scripts"]])
    $("#kinds").append(el("button", { textContent: label, onclick: () => { kind = k; listFiles(); } }));
  $("#search").oninput = listFiles;
  const want = new URLSearchParams(location.hash.slice(1)).get("f");
  if (want) {
    library.forEach((g, i) => { const f = g.files.find(x => x.path === want); if (f) { game = i; kind = f.kind; setTimeout(() => open(f), 0); } });
  }
  listFiles();
}

function listFiles() {
  [...$("#games").children].forEach((b, i) => b.classList.toggle("on", i === game));
  [...$("#kinds").children].forEach((b, i) => b.classList.toggle("on", ["model", "texture", "terrain", "text"][i] === kind));
  const q = $("#search").value.toLowerCase(), box = $("#files"), groups = new Map();
  for (const f of library[game].files)
    if (f.kind === kind && (!q || f.path.toLowerCase().includes(q))) (groups.get(f.dir) || groups.set(f.dir, []).get(f.dir)).push(f);
  box.replaceChildren(...[...groups].map(([dir, files]) => {
    const has = cur && files.some(f => f.path === cur.file.path);
    return el("details", { open: !!q || groups.size < 4 || has || /^(aircraft|huge)$/i.test(dir) },
      el("summary", { textContent: `${dir} (${files.length})` }),
      ...files.map(f => {
        const r = el("div", { className: "row" + (cur && cur.file.path === f.path ? " on" : ""), tabIndex: 0, onclick: () => open(f) },
          el("span", { textContent: f.name }), el("small", { textContent: size(f.size) }));
        r.onkeydown = e => { if (e.key === "Enter") open(f); };
        r.dataset.path = f.path;
        return r;
      }));
  }));
  if (!groups.size) box.append(el("p", { className: "hint", style: "padding:0 10px", textContent: "No files match." }));
}

async function open(f) {
  const id = ++loadId;
  document.querySelectorAll(".row").forEach(r => r.classList.toggle("on", r.dataset.path === f.path));
  $("#status").textContent = `Loading ${f.name}`;
  $("#status").classList.remove("warn");
  history.replaceState(null, "", "#" + new URLSearchParams({ f: f.path }));
  try {
    let doc;
    if (f.kind === "model") doc = await loadModel(f);
    else if (f.kind === "terrain") doc = await loadTerrain(f, 0);
    else if (f.kind === "texture") doc = { sheets: await (await fetch(api("sheets", { f: f.path }))).json() };
    else doc = { texts: await (await fetch(api("text", { f: f.path }))).json() };
    if (id !== loadId) return;
    show(f, doc);
  } catch (e) {
    if (id !== loadId) return;
    $("#status").textContent = `${f.name} could not be opened. ${e.message}`;
    $("#status").classList.add("warn");
  }
}

function dispose() {
  for (const g of garbage) g();
  garbage = [];
}

function show(f, doc) {
  dispose();
  doc.file = f;
  cur = doc;
  $("#flat").hidden = f.kind !== "texture";
  $("#text").hidden = f.kind !== "text";
  $("#toolbar").hidden = f.kind === "texture" || f.kind === "text";
  $("#play").hidden = true;
  for (const p of ["parts", "motion", "textures", "info"]) $("#p-" + p).replaceChildren();
  if (f.kind === "model") showModel(doc);
  else if (f.kind === "terrain") showTerrain(doc);
  else if (f.kind === "texture") showSheets(f, doc.sheets);
  else {
    $("#text").textContent = doc.texts.map(t => `===== ${t.name} =====\n${t.text}`).join("\n\n");
    $("#text").scrollTop = 0;
    $("#status").textContent = `${f.name}: ${doc.texts.length} script${doc.texts.length === 1 ? "" : "s"}`;
  }
  draw();
}

/* ---------------------------------------------------------------- texture files */
function showSheets(f, imgs) {
  const box = $("#flat");
  $("#status").textContent = `${f.name}: ${imgs.length} image${imgs.length === 1 ? "" : "s"}`;
  box.replaceChildren(...imgs.map(s => {
    const url = api("png", { f: f.path, c: s.c }), [w, h] = s.wh;
    const img = el("img", { className: "checker", alt: s.name, width: w, height: h, loading: "lazy", src: url });
    const cap = el("figcaption", {}, el("a", { href: url, title: `Save ${s.name} as PNG`, textContent: imgs.length > 1 ? `#${s.c}` : "Save PNG" }), el("span", { textContent: `${w} x ${h}` }));
    img.onerror = () => cap.append(el("span", { className: "warn", textContent: "could not be decoded" }));
    return el("figure", {}, cap, img);
  }));
  box.scrollTop = 0;
}

/* ---------------------------------------------------------------- models */
async function loadModel(f) {
  const p = await packed(api("model", { f: f.path }));
  return Object.assign(p.head, { data: p.data, base: p.base });
}

const texCache = new Map(); // "path|chunk" -> Promise<{w,h,vx,vy,slot,rgba}>
function sheet(path, chunk) {
  const k = path + "|" + chunk;
  if (!texCache.has(k)) {
    if (texCache.size > 16) texCache.delete(texCache.keys().next().value);
    texCache.set(k, packed(api("tex", { f: path, c: chunk })).then(p =>
      Object.assign(p.head, { rgba: new Uint8Array(p.data, p.base, p.head.w * p.head.h * 4) })));
  }
  return texCache.get(k);
}

function showModel(doc) {
  const f32 = (o, n) => new Float32Array(doc.data, doc.base + o, n), u32 = (o, n) => new Uint32Array(doc.data, doc.base + o, n);
  doc.f32 = f32;
  for (const s of doc.sets) for (const m of s.meshes) {
    if (!m) continue;
    m.P = f32(m.pos, m.n * 3);
    m.vao = gl.createVertexArray();
    gl.bindVertexArray(m.vao);
    const bufs = [[m.P, 3], [f32(m.nrm, m.n * 3), 3], [f32(m.col, m.n * 4), 4], [f32(m.st, m.n * 2), 2]].map(([d, k], i) => {
      const b = buffer(d);
      gl.enableVertexAttribArray(i);
      gl.vertexAttribPointer(i, k, gl.FLOAT, false, 0, 0);
      return b;
    });
    let total = 0;
    for (const g of m.groups) total += g.c;
    const idx = new Uint32Array(total), wire = new Uint32Array(total * 2);
    let at = 0;
    for (const g of m.groups) {
      const src = u32(g.o, g.c);
      idx.set(src, at);
      g.at = at;
      for (let i = 0; i < g.c; i += 3) wire.set([src[i], src[i + 1], src[i + 1], src[i + 2], src[i + 2], src[i]], (at + i) * 2);
      at += g.c;
    }
    m.tris = total / 3;
    m.idx = idx;
    bufs.push(buffer(idx, gl.ELEMENT_ARRAY_BUFFER));
    m.wireVao = gl.createVertexArray();
    gl.bindVertexArray(m.wireVao);
    gl.bindBuffer(gl.ARRAY_BUFFER, bufs[0]);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 3, gl.FLOAT, false, 0, 0);
    bufs.push(buffer(wire, gl.ELEMENT_ARRAY_BUFFER));
    gl.bindVertexArray(null);
    const lo = [1e9, 1e9, 1e9], hi = [-1e9, -1e9, -1e9];
    for (let i = 0; i < m.P.length; i++) { const a = i % 3; lo[a] = Math.min(lo[a], m.P[i]); hi[a] = Math.max(hi[a], m.P[i]); }
    m.lo = lo; m.hi = hi;
    garbage.push(() => { bufs.forEach(b => gl.deleteBuffer(b)); gl.deleteVertexArray(m.vao); gl.deleteVertexArray(m.wireVao); });
  }
  for (const s of doc.juds) for (const j of s.items) {
    if (!j) continue;
    const p = f32(j.pos, j.n * 3), ix = u32(j.idx, j.c);
    j.lines = [];
    for (let i = 0; i < ix.length; i += 3) for (const [a, b] of [[0, 1], [1, 2], [2, 0]])
      for (const v of [ix[i + a], ix[i + b]]) j.lines.push(p[v * 3], p[v * 3 + 1], p[v * 3 + 2], 0.35, 0.9, 0.55);
  }
  doc.set = 0;
  if (!doc.tox) { // effect libraries: start with the set that has the most geometry
    const weight = s => s.meshes.reduce((a, m) => a + (m ? m.tris : 0), 0);
    doc.sets.forEach((s, i) => { if (weight(s) > weight(doc.sets[doc.set])) doc.set = i; });
  }
  doc.jset = 0;
  doc.sel = -1;
  doc.clip = -1;
  doc.frame = 0;
  doc.playing = true;
  doc.pose = {};
  doc.override = {};
  doc.gltex = new Map();
  doc.hidden = new Set();
  if (doc.tox) {
    doc.nodes = doc.tox.nodes;
  } else { // loose objects: lay them out in a row
    doc.loose = true;
    layoutLoose(doc);
  }
  indexNodes(doc);
  if (doc.tox && doc.tox.anims.length) setClip(0);
  buildParts(doc);
  buildMotion(doc);
  buildTextures(doc);
  buildInfo(doc);
  update(doc);
  frameAll();
  statusLine(doc);
}

function statusLine(doc) {
  const t = doc.sets.length ? stats(doc) : null;
  $("#status").textContent = t ? `${doc.file.name}: ${t.tris.toLocaleString()} triangles, ${doc.nodes.length} nodes` : `${doc.file.name}: no meshes`;
}

function indexNodes(doc) {
  doc.byId = new Map(doc.nodes.map(n => [n.i, n]));
  doc.kids = new Map();
  for (const n of doc.nodes) {
    const p = doc.byId.has(n.parent) ? n.parent : -1;
    (doc.kids.get(p) || doc.kids.set(p, []).get(p)).push(n);
  }
}

function layoutLoose(doc) {
  doc.nodes = [];
  if (!doc.sets.length) return;
  let x = 0;
  doc.sets[doc.set].meshes.forEach((m, i) => {
    if (!m) return;
    doc.nodes.push({ i, parent: -1, model: i, alt: -1, pos: [x - m.lo[0], 0, 0], rot: [0, 0, 0], type: 0, typeName: "Object", tex: 0, neg: [], path: [], channels: [], name: `Object ${i}` });
    x += (m.hi[0] - m.lo[0]) * 1.15 + 1e-3;
  });
}

function stats(doc) {
  let tris = 0;
  for (const n of doc.nodes) { const m = meshOf(doc, n); if (m) tris += m.tris; }
  return { tris };
}
// opt.alt shows the replacement meshes; 16383 means the part is removed
const meshOf = (doc, n) => {
  const k = opt.alt && n.alt >= 0 ? n.alt : n.model;
  return k >= 0 && doc.sets[doc.set] ? doc.sets[doc.set].meshes[k] || null : null;
};

/* --- pose evaluation */
const lerp3 = (a, b, t) => [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t];
function posed(n, v) {
  if (!v) return [n.pos, n.rot];
  const list = v < 0 ? (n.neg.length ? n.neg : null) : (n.path.length ? n.path : null);
  if (!list) return [n.pos, n.rot];
  const seq = [[n.pos, n.rot], ...list], t = Math.min(1, Math.abs(v)) * (seq.length - 1);
  const k = Math.min(seq.length - 2, Math.floor(t));
  return [lerp3(seq[k][0], seq[k + 1][0], t - k), lerp3(seq[k][1], seq[k + 1][1], t - k)];
}

function update(doc) {
  const track = new Map();
  if (doc.clip >= 0) for (const t of doc.tox.anims[doc.clip].tracks) track.set(t.node, t);
  const root = FLIP;
  const visit = (n, parent, tex) => {
    let v = 0;
    for (const [g, w] of n.channels) v += (doc.pose[g] || 0) * w;
    let [p, r] = posed(n, Math.max(-1, Math.min(1, v)));
    const t = track.get(n.i);
    if (t) {
      const k = t.pos ? 6 : 3, f = Math.min(doc.frame, t.n - 1), a = Math.floor(f), b = Math.min(a + 1, t.n - 1), w = f - a;
      const d = t.data || (t.data = doc.f32(t.o, t.n * k));
      const at = o => { // do not interpolate across a wrap from +pi to -pi
        const x = d[a * k + o], y = d[b * k + o];
        return Math.abs(y - x) > 3 && o >= k - 3 ? x : x + (y - x) * w;
      };
      if (t.pos) { p = [at(0), at(1), at(2)]; r = [at(3), at(4), at(5)]; } else r = [at(0), at(1), at(2)];
    }
    let m = M.euler(r);
    if (n.ext) m = M.mul(M.euler(n.ext), m);
    m[12] = p[0]; m[13] = p[1]; m[14] = p[2];
    n.world = M.mul(parent, m);
    n.draw = n.pivot ? M.mul(n.world, M.move(...n.pivot)) : n.world;
    const base = doc.tox && doc.tox.version === 4 ? n.draw : n.world; // TOX4 children inherit the pivot offset
    for (const c of doc.kids.get(n.i) || []) visit(c, base);
  };
  for (const n of doc.kids.get(-1) || []) visit(n, root);
}

/* --- textures */
function choice(doc, slot, num) {
  const list = doc.slots[slot] || [];
  const o = doc.override[slot + "." + num];
  if (o != null) return o;
  const k = num ? list.findIndex(c => c.num === num) : -1;
  return k >= 0 ? k : list.length ? 0 : -1;
}

// texel rectangle of a material inside a sheet; some sheets (BALLOON) ignore their stored VRAM position
const rectIn = (m, s) => {
  const x = m.x - s.vx, y = m.y - s.vy % 512;
  return [x < 0 || x >= s.w ? m.x % s.w : x, y < 0 || y >= s.h ? m.y % s.h : y];
};

function glTexture(doc, mi, num) {
  const m = doc.materials[mi];
  if (!m.textured) return null;
  const c = choice(doc, m.slot, num);
  if (c < 0) return null;
  const key = `${m.slot}|${c}|${m.x}|${m.y}|${m.w}|${m.h}`;
  let t = doc.gltex.get(key);
  if (t) return t.ready ? t.id : null;
  t = { ready: false };
  doc.gltex.set(key, t);
  const src = doc.slots[m.slot][c];
  sheet(src.path, src.chunk).then(s => {
    if (cur !== doc) return;
    const [rx, ry] = rectIn(m, s);
    let px = s.rgba;
    if (rx || ry || m.w !== s.w || m.h !== s.h) {
      px = new Uint8Array(m.w * m.h * 4);
      const x0 = Math.max(0, rx), x1 = Math.min(s.w, rx + m.w);
      for (let y = 0; y < m.h && x1 > x0; y++) {
        const sy = ry + y;
        if (sy >= 0 && sy < s.h) px.set(s.rgba.subarray((sy * s.w + x0) * 4, (sy * s.w + x1) * 4), (y * m.w + x0 - rx) * 4);
      }
    }
    t.id = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, t.id);
    gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, false);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, m.w, m.h, 0, gl.RGBA, gl.UNSIGNED_BYTE, px);
    gl.generateMipmap(gl.TEXTURE_2D);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR);
    garbage.push(() => gl.deleteTexture(t.id));
    t.ready = true;
    draw();
  }).catch(e => { $("#status").textContent = `Texture ${src.label} could not be read. ${e.message}`; });
  return null;
}

/* ---------------------------------------------------------------- drawing */
let pending = false;
function draw() {
  if (!pending) { pending = true; requestAnimationFrame(t => { pending = false; render(t); }); }
}

function viewProj() {
  const a = canvas.width / canvas.height || 1, cp = Math.cos(cam.pitch), sp = Math.sin(cam.pitch), cy = Math.cos(cam.yaw), sy = Math.sin(cam.yaw);
  const z = [sy * cp, sp, cy * cp], x = [cy, 0, -sy], y = [z[1] * x[2] - z[2] * x[1], z[2] * x[0] - z[0] * x[2], z[0] * x[1] - z[1] * x[0]];
  const e = cam.target.map((t, i) => t + z[i] * cam.dist);
  const dot = (p, q) => p[0] * q[0] + p[1] * q[1] + p[2] * q[2];
  const v = [x[0], y[0], z[0], 0, x[1], y[1], z[1], 0, x[2], y[2], z[2], 0, -dot(x, e), -dot(y, e), -dot(z, e), 1];
  const far = Math.max(cam.dist * 4, cam.scale * 12);
  return { vp: M.mul(M.persp(0.75, a, Math.max(far / 60000, cam.dist / 200), far), v), eye: e, x, y };
}

let last = 0;
function render(now) {
  const r = canvas.getBoundingClientRect(), dpr = Math.min(devicePixelRatio || 1, 2);
  const w = Math.round(r.width * dpr), h = Math.round(r.height * dpr);
  if (w && h && (canvas.width !== w || canvas.height !== h)) { canvas.width = w; canvas.height = h; }
  gl.viewport(0, 0, canvas.width, canvas.height);
  gl.depthMask(true);
  gl.clearColor(0.165, 0.185, 0.205, 1);
  gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
  const dt = Math.min(0.1, (now - last) / 1000);
  last = now;
  if (!cur) return;
  const { vp, eye } = viewProj();
  gl.enable(gl.DEPTH_TEST);
  if (opt.grid) drawGrid(vp);
  if (cur.terrain) return drawTerrain(vp);
  if (!cur.nodes) return;
  const doc = cur;
  if (doc.clip >= 0 && doc.playing) {
    const n = doc.tox.anims[doc.clip].frames;
    doc.frame = (doc.frame + dt * 30 * +$("#speed").value) % Math.max(1, n - 1);
    $("#time").value = doc.frame;
    $("#timeout").textContent = `${Math.floor(doc.frame) + 1} / ${n}`;
    update(doc);
    draw();
  }
  drawNodes(doc, vp, eye, null);
  overlays(doc, vp);
}

const visible = (doc, n) => !doc.hidden.has(n.i) && (n.type !== 26 || opt.burner);

function drawNodes(doc, vp, eye, pick) {
  const P = meshProg, solid = [], clear = [];
  for (const n of doc.nodes) {
    const m = meshOf(doc, n);
    if (!m || !visible(doc, n)) continue;
    for (const g of m.groups) (doc.materials[g.m].blend ? clear : solid).push([n, m, g]);
  }
  if (clear.length) {
    const d = new Map();
    for (const [n, m] of clear) {
      const c = M.apply(n.draw, m.lo.map((v, i) => (v + m.hi[i]) / 2));
      d.set(n, Math.hypot(c[0] - eye[0], c[1] - eye[1], c[2] - eye[2]));
    }
    clear.sort((a, b) => d.get(b[0]) - d.get(a[0]));
  }
  gl.useProgram(P.p);
  gl.uniformMatrix4fv(P.u.uVP, false, vp);
  gl.uniform1i(P.u.uLit, opt.lit ? 1 : 0);
  gl.uniform1i(P.u.uVcol, opt.vcol ? 1 : 0);
  gl.uniform4f(P.u.uFlat, 0, 0, 0, 0);
  gl.frontFace(gl.CCW);
  if (opt.cull && !pick) gl.enable(gl.CULL_FACE); else gl.disable(gl.CULL_FACE);
  gl.disable(gl.BLEND);
  const one = ([n, m, g]) => {
    const t = doc.materials[g.m];
    gl.uniformMatrix4fv(P.u.uM, false, n.draw);
    if (pick) {
      const k = pick.push(n.i);
      gl.uniform4f(P.u.uFlat, (k & 255) / 255, (k >> 8) / 255, 0, 1);
    } else {
      const tex = opt.textured ? glTexture(doc, g.m, n.tex) : null;
      gl.uniform1i(P.u.uTextured, tex ? 1 : 0);
      if (tex) gl.bindTexture(gl.TEXTURE_2D, tex);
      gl.uniform1i(P.u.uTfx, t.textured ? t.tfx : 0);
      gl.uniform1i(P.u.uBlend, t.blend ? 1 : 0);
      gl.uniform1f(P.u.uRef, t.atest && t.atst === 6 ? t.aref / 128 : 0.004);
      gl.uniform1f(P.u.uFix, t.blend && t.alpha === 0x64 ? t.fix / 128 : -1);
      gl.uniform1i(P.u.uSel, doc.sel === n.i ? 1 : 0);
      if (t.blend) gl.blendFunc(t.alpha === 0x48 ? gl.SRC_ALPHA : gl.SRC_ALPHA, t.alpha === 0x48 ? gl.ONE : gl.ONE_MINUS_SRC_ALPHA);
    }
    gl.bindVertexArray(m.vao);
    gl.drawElements(gl.TRIANGLES, g.c, gl.UNSIGNED_INT, g.at * 4);
  };
  gl.enable(gl.POLYGON_OFFSET_FILL);
  gl.polygonOffset(1, 1);
  solid.forEach(one);
  if (!pick) {
    gl.enable(gl.BLEND);
    for (const c of clear) {
      const t = doc.materials[c[2].m];
      gl.depthMask(t.alpha === 0x44 && !(t.atest && t.atst === 0));
      one(c);
    }
    gl.depthMask(true);
    gl.disable(gl.BLEND);
  } else clear.forEach(one);
  gl.disable(gl.POLYGON_OFFSET_FILL);
  if (opt.wire && !pick) {
    for (const n of doc.nodes) {
      const m = meshOf(doc, n);
      if (!m || !visible(doc, n)) continue;
      gl.uniformMatrix4fv(P.u.uM, false, n.draw);
      if (doc.sel === n.i) gl.uniform4f(P.u.uFlat, 1, 0.64, 0.23, 1); else gl.uniform4f(P.u.uFlat, 0.05, 0.06, 0.07, 1);
      gl.bindVertexArray(m.wireVao);
      gl.drawElements(gl.LINES, m.tris * 6, gl.UNSIGNED_INT, 0);
    }
  }
  gl.disable(gl.CULL_FACE);
}

function overlays(doc, vp) {
  if (opt.jud && doc.juds.length && doc.juds[doc.jset]) {
    const items = doc.juds[doc.jset].items;
    for (const n of doc.nodes) {
      const j = n.model >= 0 ? items[n.model] : null; // collision meshes share the mesh index
      if (j && !doc.hidden.has(n.i)) dynamic(j.lines, gl.LINES, vp, n.draw, 1);
    }
  }
  gl.disable(gl.DEPTH_TEST);
  if (opt.joints) {
    const lines = [], pts = [];
    for (const n of doc.nodes) {
      const w = n.world, p = [w[12], w[13], w[14]], q = doc.byId.get(n.parent);
      if (q) lines.push(q.world[12], q.world[13], q.world[14], 0.45, 0.62, 0.75, ...p, 0.75, 0.85, 0.92);
      pts.push(...p, ...(doc.sel === n.i ? [1, 0.64, 0.23] : n.channels.length ? [0.45, 0.85, 1] : [0.85, 0.87, 0.9]));
    }
    dynamic(lines, gl.LINES, vp, M.id(), 0.6);
    dynamic(pts, gl.POINTS, vp, M.id(), 1, 7);
  }
  if (opt.points && doc.tox) {
    const pts = [];
    for (const l of doc.tox.lights) { const n = doc.byId.get(l.node); if (n && !doc.hidden.has(n.i)) pts.push(...M.apply(n.world, l.pos), l.color[0] / 255, l.color[1] / 255, l.color[2] / 255); }
    dynamic(pts, gl.POINTS, vp, M.id(), 1, 8);
    const fx = [];
    for (const e of doc.tox.effects) { const n = doc.byId.get(e.node); if (n && !doc.hidden.has(n.i)) fx.push(...M.apply(n.world, e.pos), 1, 0.35, 0.8); }
    dynamic(fx, gl.POINTS, vp, M.id(), 1, 13);
  }
  if (doc.sel >= 0) {
    const n = doc.byId.get(doc.sel), L = cam.scale * 0.12, w = n.world, o = [w[12], w[13], w[14]], ax = [];
    [[0, [1, 0.35, 0.3]], [4, [0.4, 0.9, 0.4]], [8, [0.4, 0.6, 1]]].forEach(([k, c]) => ax.push(...o, ...c, o[0] + w[k] * L, o[1] + w[k + 1] * L, o[2] + w[k + 2] * L, ...c));
    dynamic(ax, gl.LINES, vp, M.id(), 1);
  }
  gl.enable(gl.DEPTH_TEST);
}

function drawGrid(vp) {
  const step = 10 ** Math.round(Math.log10(cam.scale / 4)), L = [], N = 20;
  const y = cur.floor ?? 0;
  for (let i = -N; i <= N; i++) {
    const c = i % 10 ? [0.23, 0.255, 0.28] : [0.33, 0.36, 0.39];
    L.push(i * step, y, -N * step, ...c, i * step, y, N * step, ...c, -N * step, y, i * step, ...c, N * step, y, i * step, ...c);
  }
  dynamic(L, gl.LINES, vp, M.id(), 1);
}

/* ---------------------------------------------------------------- terrain */
const loadTerrain = async (f, c) => {
  const p = await packed(api("terrain", { f: f.path, c }));
  return Object.assign(p.head, { terrain: true, data: p.data, base: p.base });
};

function showGround(doc) { // canyon maps with explicit triangles
  let o = doc.base;
  const part = (T, n) => { const a = new T(doc.data, o, n / 4); o += n; return a; };
  const [pos, st, col, idx] = [part(Float32Array, doc.mesh[0]), part(Float32Array, doc.mesh[1]), part(Float32Array, doc.mesh[2]), part(Uint32Array, doc.mesh[3])];
  const W = doc.tiles * doc.tile, nrm = new Float32Array(pos.length);
  let lo = 1e9, hi = -1e9;
  for (let i = 0; i < pos.length; i += 3) { pos[i] -= W / 2; pos[i + 2] += W / 2; lo = Math.min(lo, pos[i + 1]); hi = Math.max(hi, pos[i + 1]); }
  let v = makeVao([[pos, 3], [nrm, 3], [col, 4], [st, 2]], idx);
  doc.vao = v.vao;
  doc.count = idx.length;
  garbage.push(() => { v.free(); if (doc.tex) gl.deleteTexture(doc.tex); });
  if (doc.sheet) sheet(doc.sheet, 0).then(s => {
    if (cur !== doc) return;
    for (let i = 0; i < st.length; i += 2) { st[i] /= s.w; st[i + 1] /= s.h; } // texels to 0..1
    v.free();
    v = makeVao([[pos, 3], [nrm, 3], [col, 4], [st, 2]], idx);
    doc.vao = v.vao;
    doc.tex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, doc.tex);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, s.w, s.h, 0, gl.RGBA, gl.UNSIGNED_BYTE, s.rgba);
    gl.generateMipmap(gl.TEXTURE_2D);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR);
    draw();
  });
  doc.floor = -hi;
  Object.assign(cam, { target: [0, -(lo + hi) / 2, 0], dist: W * 1.1, scale: W / 2, yaw: 0.5, pitch: 0.75 });
  $("#p-info").append(el("dl", {}, ...row("Tiles", `${doc.tiles} x ${doc.tiles}`), ...row("Triangles", (idx.length / 3).toLocaleString()), ...row("Height range", `${fmt(-hi)} to ${fmt(-lo)}`), ...row("Texture", doc.sheet ? doc.sheet.split("/").pop() : "not found")));
  tab("info");
  $("#status").textContent = `${doc.file.name}: canyon map, ${(idx.length / 3).toLocaleString()} triangles`;
}

function makeVao(attrs, idx) {
  const vao = gl.createVertexArray();
  gl.bindVertexArray(vao);
  const bufs = attrs.map(([d, n], i) => {
    const b = buffer(d);
    gl.enableVertexAttribArray(i);
    gl.vertexAttribPointer(i, n, gl.FLOAT, false, 0, 0);
    return b;
  });
  bufs.push(buffer(idx, gl.ELEMENT_ARRAY_BUFFER));
  gl.bindVertexArray(null);
  return { vao, free() { bufs.forEach(b => gl.deleteBuffer(b)); gl.deleteVertexArray(vao); } };
}

function showTerrain(doc) {
  if (doc.mesh) return showGround(doc);
  const T = doc.tiles, S = doc.tile / 8, H = new Float32Array(doc.data, doc.base, T * T * 81), V = T * 8 + 1;
  const pos = new Float32Array(V * V * 3), st = new Float32Array(V * V * 2), nrm = new Float32Array(V * V * 3), col = new Float32Array(V * V * 4).fill(128);
  const at = (x, z) => {
    const tx = Math.min(T - 1, x >> 3), tz = Math.min(T - 1, z >> 3);
    return H[(tz * T + tx) * 81 + (z - tz * 8) * 9 + x - tx * 8];
  };
  let lo = 1e9, hi = -1e9;
  for (let z = 0, i = 0; z < V; z++) for (let x = 0; x < V; x++, i++) {
    const h = at(x, z);
    lo = Math.min(lo, h); hi = Math.max(hi, h);
    pos.set([(x - V / 2) * S, h, -(z - V / 2) * S], i * 3);
    st.set([x / (V - 1), z / (V - 1)], i * 2);
    const dx = at(Math.min(V - 1, x + 1), z) - at(Math.max(0, x - 1), z), dz = at(x, Math.min(V - 1, z + 1)) - at(x, Math.max(0, z - 1));
    nrm.set([dx, -2 * S, -dz], i * 3);
  }
  const idx = new Uint32Array((V - 1) * (V - 1) * 6);
  let k = 0;
  for (let z = 0; z < V - 1; z++) for (let x = 0; x < V - 1; x++) {
    const a = z * V + x;
    idx.set([a, a + 1, a + V, a + 1, a + V + 1, a + V], k);
    k += 6;
  }
  const vao = makeVao([[pos, 3], [nrm, 3], [col, 4], [st, 2]], idx);
  doc.vao = vao.vao;
  doc.count = idx.length;
  if (doc.image) {
    doc.tex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, doc.tex);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, doc.image, doc.image, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array(doc.data, doc.base + H.byteLength));
    gl.generateMipmap(gl.TEXTURE_2D);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
  }
  garbage.push(() => { vao.free(); if (doc.tex) gl.deleteTexture(doc.tex); });
  const W = T * doc.tile;
  doc.floor = -hi;
  Object.assign(cam, { target: [0, -(lo + hi) / 2, 0], dist: W * 1.1, scale: W / 2, yaw: 0.5, pitch: 0.75 });
  const sel = el("select", { onchange: async () => { const d = await loadTerrain(doc.file, sel.selectedIndex); const keep = { ...cam }; show(doc.file, d); Object.assign(cam, keep); draw(); } },
    ...doc.maps.map((m, i) => el("option", { textContent: m, selected: i === doc.choice })));
  $("#p-info").append(el("dl", {}, ...row("Tiles", `${T} x ${T}`), ...row("Tile size", `${doc.tile} units`), ...row("Height range", `${fmt(-hi)} to ${fmt(-lo)}`), ...row("Colour map", `${doc.image} x ${doc.image}`)));
  if (doc.maps.length > 1) $("#p-info").append(el("div", { className: "field" }, el("span", { textContent: "Colour map" }), sel));
  tab("info");
  $("#status").textContent = `${doc.file.name}: terrain of ${T} x ${T} tiles`;
}

function drawTerrain(vp) {
  const P = meshProg, u = P.u;
  gl.useProgram(P.p);
  gl.uniformMatrix4fv(u.uVP, false, vp);
  gl.uniformMatrix4fv(u.uM, false, FLIP);
  gl.uniform1i(u.uLit, opt.lit ? 1 : 0);
  gl.uniform1i(u.uVcol, 1);
  gl.uniform4f(u.uFlat, 0, 0, 0, 0);
  gl.uniform1i(u.uTextured, opt.textured && cur.tex ? 1 : 0);
  gl.uniform1i(u.uTfx, 0); gl.uniform1i(u.uBlend, 0); gl.uniform1i(u.uSel, 0); gl.uniform1f(u.uFix, -1); gl.uniform1f(u.uRef, 0);
  gl.disable(gl.CULL_FACE);
  if (cur.tex) gl.bindTexture(gl.TEXTURE_2D, cur.tex);
  gl.bindVertexArray(cur.vao);
  gl.enable(gl.POLYGON_OFFSET_FILL); gl.polygonOffset(1, 1);
  gl.drawElements(gl.TRIANGLES, cur.count, gl.UNSIGNED_INT, 0);
  gl.disable(gl.POLYGON_OFFSET_FILL);
  if (opt.wire) { gl.uniform4f(u.uFlat, 0.05, 0.06, 0.07, 1); gl.drawElements(gl.LINE_STRIP, cur.count, gl.UNSIGNED_INT, 0); }
}

/* ---------------------------------------------------------------- right pane */
const row = (k, v) => [el("dt", { textContent: k }), el("dd", {}, v instanceof Node ? v : String(v))];

function tab(name) {
  document.querySelectorAll("#tabs button").forEach(b => b.classList.toggle("on", b.dataset.tab === name));
  for (const p of ["parts", "motion", "textures", "info"]) $("#p-" + p).hidden = p !== name;
  if (name === "textures" && cur && cur.drawSheets) cur.drawSheets();
}
document.querySelectorAll("#tabs button").forEach(b => b.onclick = () => tab(b.dataset.tab));

function buildParts(doc) {
  const tree = el("div", { id: "tree" }), props = el("div", { id: "props" });
  doc.rows = new Map();
  const add = (n, depth) => {
    const kids = doc.kids.get(n.i) || [], m = meshOf(doc, n);
    const box = el("input", { type: "checkbox", checked: true, title: "Show this part and everything attached to it" });
    box.onclick = e => e.stopPropagation();
    box.onchange = () => {
      const set = k => { box.checked ? doc.hidden.delete(k.i) : doc.hidden.add(k.i); doc.rows.get(k.i).querySelector("input").checked = box.checked; (doc.kids.get(k.i) || []).forEach(set); };
      set(n);
      draw();
    };
    const twist = el("i", { textContent: kids.length ? "\u25be" : "" });
    const label = n.name || (n.model >= 0 ? `Mesh ${n.model}` : `Node ${n.i}`);
    const r = el("div", { className: "node" + (m ? "" : " empty"), onclick: () => select(n.i) }, twist, box,
      el("span", { className: "l", textContent: label }), el("span", { className: "t", textContent: n.type ? n.control || n.typeName : "" }));
    r.style.paddingLeft = 6 + depth * 12 + "px";
    doc.rows.set(n.i, r);
    const wrap = el("div", {}, ...kids.map(k => add(k, depth + 1)));
    twist.onclick = e => { e.stopPropagation(); wrap.hidden = !wrap.hidden; twist.textContent = wrap.hidden ? "\u25b8" : "\u25be"; };
    return el("div", {}, r, wrap);
  };
  tree.append(...(doc.kids.get(-1) || []).map(n => add(n, 0)));
  if (!doc.nodes.length) tree.append(el("p", { className: "hint", style: "padding:0 10px", textContent: "This file has no parts." }));
  $("#p-parts").append(tree, props);
}

function select(i, scroll) {
  const doc = cur;
  doc.sel = doc.sel === i && !scroll ? -1 : i;
  doc.rows.forEach((r, k) => r.classList.toggle("on", k === doc.sel));
  const box = $("#props"), n = doc.byId.get(doc.sel);
  box.replaceChildren();
  if (n) {
    if (scroll) { for (let p = doc.rows.get(i); p && p.id !== "tree"; p = p.parentElement) p.hidden = false; doc.rows.get(i).scrollIntoView({ block: "center" }); tab("parts"); }
    const m = meshOf(doc, n), d = el("dl");
    d.append(...row("Node", n.i), ...row("Type", `${n.typeName} (${n.type})`));
    if (n.name) d.append(...row("Source name", n.name));
    if (n.control) d.append(...row("Control", `${n.control} (${n.code})`)); else if (n.code) d.append(...row("Code", n.code));
    if (n.sub) d.append(...row("Sub index", n.sub));
    d.append(...row("Position", vec(n.pos)), ...row("Rotation", vec(n.rot.map(v => v * 180 / Math.PI)) + " deg"));
    if (n.pivot) d.append(...row("Pivot offset", vec(n.pivot)));
    if (n.ext) d.append(...row("Hinge frame", vec(n.ext.map(v => v * 180 / Math.PI)) + " deg"));
    [["Pose -", n.neg], ["Pose +", n.path]].forEach(([k, l]) => l.forEach(p => d.append(...row(k, `${vec(p[1].map(v => v * 180 / Math.PI))} deg` + (Math.hypot(...p[0].map((v, j) => v - n.pos[j])) > 1e-3 ? ` at ${vec(p[0])}` : "")))));
    if (m) {
      d.append(...row("Mesh", `${n.model}: ${m.tris} triangles, ${m.n} vertices, ${m.strips} strips`));
      d.append(...row("Materials", m.groups.map(g => { const t = doc.materials[g.m]; return t.textured ? `slot ${t.slot} at ${t.x},${t.y} ${t.w}x${t.h}${t.blend ? " blended" : ""}` : "untextured"; }).join("; ")));
    }
    const j = doc.juds.length && n.model >= 0 ? doc.juds[doc.jset].items[n.model] : null;
    if (j) d.append(...row("Collision", `${j.c / 3} triangles, radius ${fmt(j.sphere[3])}`));
    if (n.alt >= 0) d.append(...row("Destroyed mesh", n.alt === 16383 ? "none, the part is removed" : n.alt));
    if (n.tex) d.append(...row("Texture sheet", n.tex));
    box.append(d);
  }
  draw();
}

function buildMotion(doc) {
  const box = $("#p-motion"), groups = new Map();
  for (const n of doc.nodes) for (const [g, , k] of n.channels) groups.set(g, k);
  const order = ["Pitch", "Roll", "Yaw", "Flaps", "Slats", "Airbrake", "Wing sweep", "Nozzles", "Landing gear", "Gear doors", "Missile bays", "Canopy", "VTOL nozzles", "Turrets"];
  const rank = g => order.includes(g) ? order.indexOf(g) : 99;
  const names = [...groups.keys()].sort((a, b) => rank(a) - rank(b));
  if (names.length) {
    box.append(el("h3", { textContent: "Moving parts" }));
    const all = [];
    for (const g of names) {
      const out = el("output", { textContent: "0" });
      const s = el("input", { type: "range", min: groups.get(g) === "bi" ? -1 : 0, max: 1, step: 0.01, value: 0 });
      s.setAttribute("aria-label", g);
      s.oninput = () => { doc.pose[g] = +s.value; out.textContent = (+s.value).toFixed(2); update(doc); draw(); };
      s.ondblclick = () => { s.value = 0; s.oninput(); };
      all.push(s);
      box.append(el("div", { className: "slider" }, el("span", { textContent: g }), s, out));
    }
    box.append(el("div", { className: "btns" }, el("button", { textContent: "Reset pose", onclick: () => all.forEach(s => { s.value = 0; s.oninput(); }) })));
  }
  if (doc.tox && doc.tox.anims.length) {
    box.append(el("h3", { textContent: "Recorded motion" }));
    const t = el("table", {}, el("tr", {}, ...["Clip", "Frames", "Parts moved"].map(h => el("th", { textContent: h }))));
    doc.tox.anims.forEach((a, i) => t.append(el("tr", {}, el("td", {}, el("button", { textContent: `Motion ${i + 1}`, onclick: () => setClip(i) })), el("td", { textContent: a.frames }), el("td", { textContent: a.tracks.length }))));
    box.append(t, el("p", { className: "hint", textContent: "Played at 30 frames per second. The files store no rate." }));
    const sel = $("#clip");
    sel.replaceChildren(el("option", { textContent: "Rest pose", value: -1 }), ...doc.tox.anims.map((a, i) => el("option", { textContent: `Motion ${i + 1}`, value: i, selected: i === doc.clip })));
    sel.onchange = () => setClip(+sel.value);
    $("#play").hidden = false;
  }
  if (!box.children.length) box.append(el("p", { className: "hint", textContent: "Nothing in this model moves." }));
}

function setClip(i) {
  const doc = cur;
  doc.clip = i;
  doc.frame = 0;
  $("#clip").value = i;
  $("#time").max = i < 0 ? 1 : Math.max(1, doc.tox.anims[i].frames - 1);
  $("#time").value = 0;
  $("#timeout").textContent = i < 0 ? "" : `1 / ${doc.tox.anims[i].frames}`;
  setPlaying(i >= 0);
  if (doc.byId) { update(doc); draw(); }
}
function setPlaying(v) {
  cur.playing = v;
  $("#toggle").textContent = v ? "Pause" : "Play";
  last = performance.now();
  draw();
}
$("#toggle").onclick = () => cur.clip < 0 ? setClip(0) : setPlaying(!cur.playing);
$("#time").oninput = e => {
  if (cur.clip < 0) return;
  setPlaying(false);
  cur.frame = +e.target.value;
  $("#timeout").textContent = `${Math.floor(cur.frame) + 1} / ${cur.tox.anims[cur.clip].frames}`;
  update(cur);
  draw();
};

function buildTextures(doc) {
  const box = $("#p-textures"), used = new Map();
  for (const n of doc.nodes) {
    const m = meshOf(doc, n);
    if (m) for (const g of m.groups) { const t = doc.materials[g.m]; if (t.textured) used.set(t.slot + "." + n.tex, [t.slot, n.tex]); }
  }
  if (!used.size) { box.append(el("p", { className: "hint", textContent: "The meshes in this file are not textured." })); return; }
  doc.drawSheets = () => {
    box.replaceChildren();
    for (const [key, [slot, num]] of [...used].sort()) {
      const list = doc.slots[slot] || [], c = choice(doc, slot, num);
      box.append(el("h3", { textContent: `Palette slot ${slot}${num ? `, sheet ${num}` : ""}` }));
      if (!list.length) { box.append(el("p", { className: "warn", textContent: "No texture file for this slot was found. The parts are drawn grey." })); continue; }
      const sel = el("select", { onchange: () => { doc.override[key] = sel.selectedIndex; doc.drawSheets(); draw(); } },
        ...list.map((x, i) => el("option", { textContent: x.label, selected: i === c })));
      box.append(el("div", { className: "field" }, el("span", { textContent: "Image" }), sel));
      const src = list[c], cv = el("canvas", { className: "checker" }), cap = el("p", { className: "hint" });
      box.append(el("div", { className: "sheet" }, cv), cap, el("div", { className: "btns" }, el("a", { href: api("png", { f: src.path, c: src.chunk }), textContent: "Save PNG", style: "color:var(--hot)" })));
      sheet(src.path, src.chunk).then(s => {
        cv.width = s.w; cv.height = s.h;
        const g = cv.getContext("2d");
        g.putImageData(new ImageData(new Uint8ClampedArray(s.rgba), s.w, s.h), 0, 0);
        g.strokeStyle = "#f2a33a"; g.lineWidth = Math.max(1, s.w / 400);
        for (const m of doc.materials) if (m.textured && m.slot === slot && (m.w < s.w || m.h < s.h)) { const [x, y] = rectIn(m, s); g.strokeRect(x + .5, y + .5, m.w - 1, m.h - 1); }
        cap.textContent = `${s.w} x ${s.h}, ${s.note}`;
      }).catch(e => { cap.textContent = e.message; cap.className = "warn"; });
    }
  };
  if (!$("#p-textures").hidden) doc.drawSheets();
}

function buildInfo(doc) {
  const box = $("#p-info");
  const exp = el("button", { textContent: "Export GLB", onclick: () => { location.href = api("glb", { f: doc.file.path, set: doc.set, o: Object.entries(doc.override).map(([k, v]) => `${k}.${v}`).join(",") }); } });
  if (doc.sets.length) box.append(el("div", { className: "btns" }, exp), el("p", { className: "hint", textContent: "The GLB holds the mesh tree, textures and every motion and moving part as animation clips." }));
  const pickSet = (label, list, key) => {
    if (list.length < 2) return;
    const s = el("select", { onchange: () => {
      doc[key] = s.selectedIndex;
      if (key === "set") { // part names, textures and loose layouts depend on the mesh set
        if (doc.loose) { layoutLoose(doc); indexNodes(doc); }
        doc.sel = -1;
        $("#p-parts").replaceChildren(); buildParts(doc);
        $("#p-textures").replaceChildren(); buildTextures(doc);
        update(doc);
        if (doc.loose) frameAll();
        statusLine(doc);
      }
      draw();
    } }, ...list.map((x, i) => el("option", { textContent: x.name || `set ${i}`, selected: i === doc[key] })));
    box.append(el("div", { className: "field" }, el("span", { textContent: label }), s));
  };
  pickSet("Mesh set", doc.sets, "set");
  pickSet("Collision set", doc.juds, "jset");
  const t = el("table", {}, el("tr", {}, ...["Chunk", "Kind", "Size"].map(h => el("th", { textContent: h }))));
  const kinds = { RSX: "Meshes", JUD: "Collision", TOX: "Node tree", TIM: "Texture", "TIM++": "Texture", INF: "Settings", EMPTY: "Empty", RAW: "Unknown", TEXT: "Text" };
  doc.chunks.forEach(c => t.append(el("tr", {}, el("td", { textContent: c.name }), el("td", { textContent: `${kinds[c.kind]} (${c.kind})` }), el("td", { textContent: size(c.size) }))));
  box.append(el("h3", { textContent: "File contents" }), t);
  const d = el("dl");
  doc.sets.forEach(s => { const m = s.meshes.filter(Boolean); d.append(...row(s.name, `${m.length} meshes, ${m.reduce((a, x) => a + x.tris, 0).toLocaleString()} triangles, RSX version ${s.version}`)); });
  if (doc.tox) d.append(...row("Node tree", `${doc.nodes.length} nodes, TOX version ${doc.tox.version}`), ...row("Lights", doc.tox.lights.length), ...row("Effect points", doc.tox.effects.length), ...row("Motions", doc.tox.anims.length));
  box.append(el("h3", { textContent: "Totals" }), d);
  if (doc.tox) {
    const c = new Map();
    doc.nodes.forEach(n => n.type && c.set(n.typeName, (c.get(n.typeName) || 0) + 1));
    if (c.size) { const q = el("dl"); [...c].sort((a, b) => b[1] - a[1]).forEach(([k, v]) => q.append(...row(k, v))); box.append(el("h3", { textContent: "Node types" }), q); }
  }
  doc.warnings.forEach(w => box.append(el("p", { className: "warn", textContent: w })));
  doc.texts.forEach(x => box.append(el("h3", { textContent: x.name }), el("pre", { className: "dump", textContent: x.text })));
}

/* ---------------------------------------------------------------- camera */
function bounds(nodes) {
  const lo = [1e9, 1e9, 1e9], hi = [-1e9, -1e9, -1e9];
  for (const n of nodes) {
    const m = meshOf(cur, n);
    if (!m || !visible(cur, n)) continue;
    for (let c = 0; c < 8; c++) {
      const p = M.apply(n.draw, [c & 1 ? m.hi[0] : m.lo[0], c & 2 ? m.hi[1] : m.lo[1], c & 4 ? m.hi[2] : m.lo[2]]);
      for (let a = 0; a < 3; a++) { lo[a] = Math.min(lo[a], p[a]); hi[a] = Math.max(hi[a], p[a]); }
    }
  }
  return lo[0] > hi[0] ? null : [lo, hi];
}
function frameAll() {
  if (!cur || !cur.nodes) return;
  const pick = cur.sel >= 0 ? bounds([cur.byId.get(cur.sel)]) : null, b = pick || bounds(cur.nodes);
  if (!b) return;
  const [lo, hi] = b, r = Math.hypot(hi[0] - lo[0], hi[1] - lo[1], hi[2] - lo[2]) / 2 || 1;
  cam.target = lo.map((v, i) => (v + hi[i]) / 2);
  cam.dist = r * 2.2 * Math.max(1, 1.1 * canvas.clientHeight / canvas.clientWidth);
  if (!pick) { cam.scale = r; cur.floor = lo[1]; }
  draw();
}
$("#frame").onclick = frameAll;
let drag = null;
canvas.onpointerdown = e => { drag = { x: e.clientX, y: e.clientY, b: e.button, moved: 0 }; canvas.setPointerCapture(e.pointerId); };
canvas.onpointermove = e => {
  if (!drag) return;
  const dx = e.clientX - drag.x, dy = e.clientY - drag.y;
  drag.x = e.clientX; drag.y = e.clientY; drag.moved += Math.abs(dx) + Math.abs(dy);
  if (drag.b === 0 && !e.shiftKey) {
    cam.yaw -= dx * 0.008;
    cam.pitch = Math.max(-1.55, Math.min(1.55, cam.pitch + dy * 0.008));
  } else {
    const { x, y } = viewProj(), k = cam.dist * 0.78 / canvas.clientHeight;
    cam.target = cam.target.map((t, i) => t - x[i] * dx * k + y[i] * dy * k);
  }
  draw();
};
canvas.onpointerup = e => {
  if (drag && drag.moved < 4 && drag.b === 0 && cur && cur.nodes) pickAt(e);
  drag = null;
};
canvas.oncontextmenu = e => e.preventDefault();
canvas.onwheel = e => { e.preventDefault(); cam.dist *= Math.exp(e.deltaY * 0.0012); draw(); };
function pickAt(e) {
  const r = canvas.getBoundingClientRect(), ids = [], { vp, eye } = viewProj();
  gl.clearColor(0, 0, 0, 1);
  gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
  gl.enable(gl.DEPTH_TEST);
  drawNodes(cur, vp, eye, ids);
  const px = new Uint8Array(4);
  gl.readPixels((e.clientX - r.left) * canvas.width / r.width, canvas.height - (e.clientY - r.top) * canvas.height / r.height, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, px);
  const k = px[0] | px[1] << 8;
  if (k) select(ids[k - 1], true); else if (cur.sel >= 0) select(cur.sel);
  draw();
}
addEventListener("keydown", e => {
  if (/INPUT|SELECT/.test(e.target.tagName)) return;
  if (e.key === "f" || e.key === "F") frameAll();
  if (e.key === " " && cur && cur.clip >= 0) { e.preventDefault(); setPlaying(!cur.playing); }
});
new ResizeObserver(draw).observe(canvas);
start().catch(e => { $("#status").textContent = "The file list could not be loaded. " + e.message; });
