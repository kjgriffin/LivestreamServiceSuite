"use strict";
/* ============================================================
   Re-Import Diff — UI mockups (shared mock data + builders)
   Invented sample data; mirrors the real window's zones and
   strings (classification names, decision labels) closely.
   ============================================================ */
(function () {

const CLS = {
  CONFLICT:          { label:"Conflicts",  one:"Conflict",  color:"#C0392B", css:"conflict" },
  GENERATED_UPDATED: { label:"Updated",    one:"Updated",   color:"#1E66C7", css:"updated"  },
  USER_EDITED:       { label:"Edited",     one:"Edited",    color:"#2E7D32", css:"edited"   },
  ADDED:             { label:"Added",      one:"Added",     color:"#1B7F79", css:"added"    },
  REMOVED:           { label:"Removed",    one:"Removed",   color:"#B46A0D", css:"removed"  },
  USER_OWNED:        { label:"User-owned", one:"User-owned",color:"#6A3D9A", css:"userowned"},
  UNCHANGED:         { label:"Unchanged",  one:"Unchanged", color:"#8A8A8A", css:"unchanged"},
};
const ORDER = ["CONFLICT","GENERATED_UPDATED","USER_EDITED","ADDED","REMOVED","USER_OWNED","UNCHANGED"];

function A(name, status, hue) { return { name, status, hue }; }

const ELEMENTS = [
  { id:"e1", cls:"CONFLICT", name:"sys:header", caption:"Masthead header block",
    reason:"Source file changed since import", html:true, assets:[A("masthead-bg.jpg","ok",210),A("logo.svg","changed",45)] },
  { id:"e2", cls:"CONFLICT", name:"#scope(amenity)", caption:"Amenity line",
    reason:"Source file changed since import", html:false, assets:[] },
  { id:"e3", cls:"GENERATED_UPDATED", name:"#scope(upnext-hymn)", caption:"Upnext — hymn slide",
    reason:"Generator options changed", html:true,
    assets:[A("hymn-bg.jpg","ok",150),A("mic.png","ok",260),A("band.jpg","changed",25)] },
  { id:"e4", cls:"USER_EDITED", name:"#stitched-title", caption:"Stitched title card",
    reason:"You edited this after the last import", html:true, assets:[A("title-art.png","ok",320)] },
  { id:"e5", cls:"ADDED", name:"#stitched-hymn-3", caption:"New hymn in this run",
    reason:"New element in this run", html:true, assets:[A("new-bg.jpg","ok",190)] },
  { id:"e6", cls:"REMOVED", name:"#scope(read-2)", caption:"Reading 2",
    reason:"Dropped by the new run", html:false, assets:[] },
  { id:"e7", cls:"USER_OWNED", name:"#user-note", caption:"Hand-added note",
    reason:"You created this — generator never touched it", html:true, assets:[] },
  { id:"e8", cls:"UNCHANGED", name:"#scope(amenity-2)", caption:"Amenity line 2",
    reason:"Identical in both runs", html:true, assets:[] },
  { id:"e9", cls:"UNCHANGED", name:"#scope(read-1)", caption:"Reading 1",
    reason:"Identical in both runs", html:true, assets:[] },
];

/* ---------------- helpers ---------------- */

function esc(s) {
  return String(s).replace(/[&<>"]/g, c => ({ "&":"&amp;", "<":"&lt;", ">":"&gt;", '"':"&quot;" }[c]));
}
function slug(name) { return name.replace(/^#/,"").replace(/[()]/g,""); }

function metaFor(el) {
  return [
    ["id", el.name],
    ["type", "block"],
    ["block", "upnext"],
    ["order", String(10 + ELEMENTS.indexOf(el))],
    ["inferred", "true"],
    ["marked", "false"],
    ["malformed", (el.cls === "CONFLICT" && !el.html) ? "true" : "false"],
    ["generator", "slide-creater 2.4.1"],
    ["fingerprint", "9f2c" + (11 * (ELEMENTS.indexOf(el) + 3) % 97) + "…41ab"],
    ["lines", "6"],
    ["change-reason", el.reason],
  ];
}

/* ---------------- status bar (S5) ---------------- */

function status(target, onChip) {
  target.innerHTML = "";
  const sb = document.createElement("div"); sb.className = "sb";
  const row = document.createElement("div"); row.className = "sbrow";
  const count = document.createElement("span"); count.className = "sbcount";
  count.textContent = ELEMENTS.length + " elements";
  row.appendChild(count);
  const chips = document.createElement("span"); chips.className = "chips";
  for (const c of ORDER) {
    const n = ELEMENTS.filter(e => e.cls === c).length;
    if (!n) continue;
    const chip = document.createElement("span");
    chip.className = "chip " + CLS[c].css;
    chip.textContent = n + " " + CLS[c].label.toLowerCase();
    chip.onclick = () => onChip(c);
    chips.appendChild(chip);
  }
  row.appendChild(chips);
  sb.appendChild(row);
  const line = document.createElement("div"); line.className = "sbline";
  line.textContent = "Source HTML changed since import (sha dce2e5ab… → 2b30359e…) · options: no changes";
  sb.appendChild(line);
  target.appendChild(sb);
}

function markChips(target, filter) {
  target.querySelectorAll(".chip").forEach(ch => {
    const key = Object.keys(CLS).find(k => CLS[k].css === ch.className.split(" ")[1]);
    ch.classList.toggle("on", key === filter);
  });
}

/* ---------------- sidebar (S1) ---------------- */

function pillFor(cls) {
  return {
    CONFLICT: ["merge", "#C0392B"], GENERATED_UPDATED: ["→ NEW", "#1E66C7"],
    USER_EDITED: ["→ CUR", "#2E7D32"], ADDED: ["ADD", "#1B7F79"],
    REMOVED: ["KEEP?", "#B46A0D"], USER_OWNED: ["yours", "#6A3D9A"], UNCHANGED: ["—", "#8A8A8A"],
  }[cls];
}

function sidebar(target, ui, onSelect) {
  target.innerHTML = "";
  if (ui.filter) {
    const hint = document.createElement("div"); hint.className = "sidehint";
    hint.innerHTML = "Showing: <b>" + esc(CLS[ui.filter].one) + "</b> <span style='flex:1'></span>";
    const x = document.createElement("button"); x.textContent = "✕ all";
    x.onclick = () => { ui.filter = null; sidebar(target, ui, onSelect); };
    hint.appendChild(x);
    target.appendChild(hint);
  }
  for (const c of ORDER) {
    const items = ELEMENTS.filter(e => e.cls === c);
    if (!items.length) continue;
    const closed = ui.closed.has(c);
    const dimmed = ui.filter && ui.filter !== c;
    if (ui.filter && ui.filter !== c) continue;

    const grp = document.createElement("div");
    grp.className = "grp" + (closed ? " closed" : "");
    if (dimmed) grp.style.opacity = ".55";
    const dot = document.createElement("span"); dot.className = "gdot"; dot.style.background = CLS[c].color;
    const lbl = document.createElement("span"); lbl.textContent = CLS[c].one;
    const cnt = document.createElement("span"); cnt.className = "gcount"; cnt.textContent = items.length;
    const chev = document.createElement("span"); chev.className = "gchev"; chev.textContent = "▼";
    grp.append(dot, lbl, cnt, chev);
    grp.onclick = () => { ui.filter = (ui.filter === c) ? null : c; sidebar(target, ui, onSelect); };
    chev.onclick = (ev) => { ev.stopPropagation(); ui.closed.has(c) ? ui.closed.delete(c) : ui.closed.add(c); sidebar(target, ui, onSelect); };
    target.appendChild(grp);

    if (!closed) {
      for (const el of items) {
        const row = document.createElement("div");
        row.className = "row" + (ui.el && ui.el.id === el.id ? " sel" : "");
        if (ui.el && ui.el.id === el.id) row.style.borderLeftColor = CLS[c].color;
        const p = pillFor(c);
        row.innerHTML =
          '<div class="r1"><span class="name" title="' + esc(el.name) + '">' + esc(el.name) + "</span>" +
          '<span class="pill" style="color:' + p[1] + ';border-color:' + p[1] + '55">' + p[0] + "</span></div>" +
          '<div class="sub">' + esc(el.reason) + (el.assets.length ? " · " + el.assets.length + " asset" + (el.assets.length > 1 ? "s" : "") : "") + (el.html ? "" : " · no html") + "</div>";
        row.onclick = () => onSelect(el);
        target.appendChild(row);
      }
    }
  }
}

/* ---------------- header + decision bar (S2/S4) ---------------- */

function defaultDecision(cls) {
  return {
    CONFLICT: "Decision: none yet — tick the hunks, or pick an action",
    GENERATED_UPDATED: "Default: Adopt NEW — change with the buttons",
    ADDED: "Default: ADD to project — change with the buttons",
    REMOVED: "Default: REMOVE from project — change with the buttons",
    USER_OWNED: "Decision: none — your element, display only",
    UNCHANGED: "Decision: none — display only",
  }[cls];
}
function decisionFor(action) {
  return {
    "Adopt NEW": "Decision: ADOPT NEW — applied to this element",
    "Keep current": "Decision: KEEP CURRENT — new changes discarded",
    "Hand-merge…": "Hand-merge: editor pre-filled with NEW (mock)",
    "Add to project": "Decision: ADD to project",
    "Exclude": "Decision: EXCLUDE — the element will not be added",
    "Remove from project": "Decision: REMOVE from project",
    "Keep in project": "Decision: KEEP in project",
  }[action];
}
function actionsFor(cls) {
  return {
    CONFLICT: [["Adopt NEW", 1], ["Keep current", 0], ["Hand-merge…", 0]],
    GENERATED_UPDATED: [["Adopt NEW", 1], ["Keep current", 0], ["Hand-merge…", 0]],
    ADDED: [["Add to project", 1], ["Exclude", 0]],
    REMOVED: [["Remove from project", 1], ["Keep in project", 0]],
    USER_OWNED: [], UNCHANGED: [],
  }[cls];
}

function header(target, el) {
  target.innerHTML = "";
  const head = document.createElement("div"); head.className = "head";
  const r1 = document.createElement("div"); r1.className = "hrow1";
  const t = document.createElement("span"); t.className = "htitle"; t.textContent = el.name;
  const chip = document.createElement("span");
  chip.className = "hchip chip " + CLS[el.cls].css;
  chip.textContent = CLS[el.cls].one;
  const reason = document.createElement("span"); reason.className = "hreason"; reason.textContent = el.reason;
  r1.append(t, chip, reason);
  if (el.assets.length) {
    const a = document.createElement("span"); a.className = "hassets";
    a.textContent = "▣ " + el.assets.length + " asset" + (el.assets.length > 1 ? "s" : "");
    r1.appendChild(a);
  }
  head.appendChild(r1);
  const acts = actionsFor(el.cls);
  if (acts.length) {
    const bar = document.createElement("div"); bar.className = "dbar";
    const stat = document.createElement("span"); stat.className = "dstat"; stat.textContent = defaultDecision(el.cls);
    bar.appendChild(stat);
    for (const [label, primary] of acts) {
      const b = document.createElement("button");
      b.className = "btn" + (primary ? " primary" : "");
      b.textContent = label;
      b.onclick = () => {
        stat.textContent = decisionFor(label) || "Decision: " + label.toUpperCase();
        stat.classList.add("act");
      };
      bar.appendChild(b);
    }
    head.appendChild(bar);
  } else {
    const bar = document.createElement("div"); bar.className = "dbar";
    const stat = document.createElement("span"); stat.className = "dstat"; stat.textContent = defaultDecision(el.cls);
    bar.appendChild(stat);
    head.appendChild(bar);
  }
  target.appendChild(head);
}

/* ---------------- diff ---------------- */

function diffFor(el) {
  const s = slug(el.name);
  const ctx = t => ["ctx", t];
  const base = [
    ctx('<div id="' + s + '" class="slide">'),
    ctx('  <h2 class="title">' + el.caption + "</h2>"),
    ctx('  <p class="verse">Gathered in one place, we sing'),
    ctx('  <p class="verse">with voices raised to the King.</p>'),
    ctx('  <p class="ref">Hymnal 214 · order 12</p>'),
    ctx("</div>"),
  ];
  const cur = base.map(x => [x[0], x[1]]);
  const neu = base.map(x => [x[0], x[1]]);
  if (el.cls === "GENERATED_UPDATED") {
    base[2] = ["del", base[2][1]]; base[3] = ["del", base[3][1]];
    neu[2] = ["add", '  <p class="verse">Gathered in one place, we lift'];
    neu[3] = ["add", '  <p class="verse">our voices to the King.</p>'];
  } else if (el.cls === "CONFLICT") {
    base[1] = ["del", base[1][1]]; base[4] = ["del", base[4][1]];
    neu[1] = ["add", '  <h2 class="title">' + el.caption + " (2026 wording)</h2>"];
    neu[4] = ["add", '  <p class="ref">Hymnal 217 · renumbered</p>'];
  } else if (el.cls === "USER_EDITED") {
    cur[3] = ["add", '  <p class="verse">— your hand-tuned line stays —</p>'];
    neu[3] = ["del", '  <p class="verse">with voices raised to the King.</p>'];
  } else if (el.cls === "ADDED") {
    return { base: [["note", "(not present in BASE)"]], cur: [["note", "(not present in CURRENT)"]],
             neu: neu.map(x => ["add", x[1]]) };
  } else if (el.cls === "REMOVED") {
    return { base, cur, neu: [["note", "(dropped by the new run)"]] };
  }
  return { base, cur, neu };
}

function renderPane(host, label, lines) {
  const pane = document.createElement("div"); pane.className = "pane";
  const ph = document.createElement("div"); ph.className = "ph";
  ph.innerHTML = "<span>" + esc(label) + '</span><span class="pn">' + lines.length + " lines</span>";
  const pre = document.createElement("pre");
  lines.forEach((ln, i) => {
    const d = document.createElement("div");
    d.className = "ln " + ln[0];
    d.innerHTML = '<span class="no">' + (i + 1) + "</span>" + esc(ln[1]);
    pre.appendChild(d);
  });
  pane.append(ph, pre);
  host.appendChild(pane);
}

function noteFor(el) {
  return {
    CONFLICT: el.html ? "2 hunks disagree — decide per hunk below, then act on the whole element." : "1 hunk disagrees — metadata only, no stored HTML to compare.",
    GENERATED_UPDATED: "NEW differs in 2 lines (generator options changed).",
    USER_EDITED: "CURRENT holds your edit; NEW (regenerated) would drop it.",
    ADDED: "New element — not present in BASE or CURRENT.",
    REMOVED: "Dropped by the new run. Adopting removes it from the project.",
    USER_OWNED: "You own this element — the generator never touched it.",
    UNCHANGED: "Identical across all three runs — nothing to decide.",
  }[el.cls];
}

function diff(target, el) {
  target.innerHTML = "";
  const wrap = document.createElement("div"); wrap.className = "dwrap";
  const tb = document.createElement("div"); tb.className = "toolbar";
  tb.innerHTML =
    '<span class="tlabel">Reference</span><select class="mini"><option>marker range</option><option>whole file</option></select>' +
    '<span class="tlabel">Context</span><select class="mini"><option>±3 lines</option><option>±10 lines</option></select>' +
    '<button class="btn small ghost" onclick="mock.toast(\'mock\')">Colors…</button>' +
    '<span class="legend"><span><span class="sw ctx"></span>context</span><span><span class="sw add"></span>added</span><span><span class="sw del"></span>removed</span></span>';
  wrap.appendChild(tb);
  const panes = document.createElement("div"); panes.className = "panes";
  const d = diffFor(el);
  renderPane(panes, "BASE", d.base);
  renderPane(panes, "CURRENT", d.cur);
  renderPane(panes, "NEW", d.neu);
  wrap.appendChild(panes);
  const note = document.createElement("div"); note.className = "dnote"; note.textContent = noteFor(el);
  wrap.appendChild(note);
  if (el.cls === "CONFLICT") {
    const hk = document.createElement("div"); hk.className = "hunks";
    const hunks = el.html
      ? [["Hunk 1 · title line", "-  <h2 class=\"title\">" + el.caption + "</h2>", "+  <h2 class=\"title\">" + el.caption + " (2026 wording)</h2>"],
         ["Hunk 2 · reference line", "-  <p class=\"ref\">Hymnal 214 · order 12</p>", "+  <p class=\"ref\">Hymnal 217 · renumbered</p>"]]
      : [["Hunk 1 · inferred span (malformed)", "-  amenity line: old wording", "+  amenity line: new wording"]];
    for (const [t, a, b] of hunks) {
      const c = document.createElement("div"); c.className = "hunk";
      c.innerHTML = '<div class="ht">' + esc(t) + "</div>" +
        '<label><input type="checkbox" checked> adopt NEW for this hunk</label>' +
        '<div class="hdiff"><span class="d">' + a + "</span>\n<span class=\"a\">" + b + "</span></div>";
      hk.appendChild(c);
    }
    wrap.appendChild(hk);
  }
  target.appendChild(wrap);
}

/* ---------------- preview ---------------- */

function verse(i) {
  const L = [
    ["Gathered in one place we lift up our voice", "To the King of all glory, the source of our hope", "Let the words that we offer be honest and true", "Till the song is finished and the morning breaks through"],
    ["We come to the table with hungry and open hands", "To give thanks for the bread that is broken for all", "Let the cup that is lifted be filled to the brim", "With the joy of the promise that never grows dim"],
    ["And when we are scattered to valleys and towns", "May the echo of singing still find us all round", "One choir, many voices, a single refrain", "Till the last of the singers has gone home again"],
    ["So let it be spoken in every place we go", "The good news of mercy that will not let go", "A light to the stranger, a rest to the weary", "A song for the sinner, a crown for the weary and weary"],
  ];
  return L[(i - 1) % L.length];
}

function docHtml(el, side) {
  let h = '<div class="doc"><h2>' + esc(el.caption) + "</h2><p class=\"docsub\">" + esc(el.reason) + " · " + (side === "base" ? "BASE" : "NEW") + "</p>";
  for (let i = 1; i <= 14; i++) {
    h += "<h3>Verse " + i + "</h3>";
    const v = verse(i).map((line, j) => {
      if (side === "new" && i === 5 && j === 1 && (el.cls === "GENERATED_UPDATED" || el.cls === "CONFLICT"))
        return "To the King of all glory, who is the hope of our hope";
      return line;
    });
    h += v.map(l => "<p>" + esc(l) + "</p>").join("");
  }
  h += '<p class="ref">— slide-creater 2.4.1 · 9f2c…41ab · ' + (14 * 4) + " lines —</p></div>";
  return h;
}

function preview(target, el) {
  target.innerHTML = "";
  const wrap = document.createElement("div"); wrap.className = "pwrap";
  const bar = document.createElement("div"); bar.className = "pbar";
  const label = document.createElement("span"); label.className = "plabel"; label.textContent = "Source HTML — rendered";
  const btn2 = document.createElement("button"); btn2.className = "btn small on"; btn2.textContent = "BASE | NEW";
  const btn1 = document.createElement("button"); btn1.className = "btn small"; btn1.textContent = "NEW only";
  const raw = document.createElement("button"); raw.className = "btn small ghost"; raw.textContent = "View raw (debug)";
  const brow = document.createElement("button"); brow.className = "btn small ghost"; brow.textContent = "Open in browser…";
  raw.onclick = () => mock.toast("mock: raw HTML window");
  brow.onclick = () => mock.toast("mock: opens in default browser");
  bar.append(label, btn2, btn1, raw, brow);
  const row = document.createElement("div"); row.className = "pvrow c2";
  wrap.append(bar, row);
  target.appendChild(wrap);

  function paint(mode) {
    row.className = "pvrow " + (mode === 2 ? "c2" : "c1");
    row.innerHTML = "";
    const sides = mode === 2 ? ["base", "new"] : ["new"];
    for (const s of sides) {
      const cell = document.createElement("div"); cell.className = "pv";
      cell.innerHTML = docHtml(el, s);
      row.appendChild(cell);
    }
    btn2.classList.toggle("on", mode === 2);
    btn1.classList.toggle("on", mode === 1);
  }
  btn2.onclick = () => paint(2);
  btn1.onclick = () => paint(1);
  paint(2);
}

/* ---------------- details (meta + assets) ---------------- */

function thumb(asset, el, size, font) {
  const d = document.createElement("div");
  d.className = "athumb";
  d.style.width = size + "px"; d.style.height = size + "px";
  d.style.background = "linear-gradient(135deg, hsl(" + asset.hue + ",45%,62%), hsl(" + asset.hue + ",50%,42%))";
  d.style.fontSize = (font || Math.round(size * 0.3)) + "px";
  const init = asset.name.slice(0, 2).toUpperCase();
  d.textContent = init;
  d.title = asset.name + " · " + asset.status;
  const st = document.createElement("span"); st.className = "st " + asset.status;
  d.appendChild(st);
  d.onclick = () => mock.assetPreview(asset, el);
  return d;
}

function details(target, el) {
  target.innerHTML = "";
  const wrap = document.createElement("div"); wrap.className = "dtwrap";
  const meta = document.createElement("div"); meta.className = "meta";
  for (const [k, v] of metaFor(el)) {
    const d = document.createElement("div");
    d.innerHTML = '<span class="mk">' + esc(k) + '</span><span class="mv' + (k === "malformed" && v === "true" ? " warn" : "") + '">' + esc(v) + "</span>";
    meta.appendChild(d);
  }
  wrap.appendChild(meta);
  const ah = document.createElement("div"); ah.className = "assetshead";
  ah.textContent = "Assets (" + el.assets.length + ")";
  wrap.appendChild(ah);
  if (el.assets.length) {
    const grid = document.createElement("div"); grid.className = "assetsgrid";
    el.assets.forEach(a => grid.appendChild(thumb(a, el, 46, 14)));
    wrap.appendChild(grid);
  } else {
    const na = document.createElement("div"); na.className = "noassets";
    na.textContent = "No image assets referenced by this element.";
    wrap.appendChild(na);
  }
  target.appendChild(wrap);
}

function assetsStrip(target, el, size) {
  if (!el.assets.length) return;
  const wrap = document.createElement("span");
  wrap.style.display = "inline-flex"; wrap.style.gap = "8px"; wrap.style.alignItems = "center";
  el.assets.forEach(a => wrap.appendChild(thumb(a, el, size || 28, 9)));
  target.appendChild(wrap);
}

/* ---------------- asset modal ---------------- */

function assetPreview(asset, el) {
  const old = document.querySelector(".ovl");
  if (old) old.remove();
  const ovl = document.createElement("div"); ovl.className = "ovl";
  ovl.innerHTML =
    '<div class="mbox">' +
    '<div class="mhead"><span class="mname">' + esc(asset.name) + "</span>" +
    '<span class="chip ' + (asset.status === "ok" ? "edited" : asset.status === "changed" ? "removed" : "conflict") + '">' + esc(asset.status) + "</span>" +
    '<span style="margin-left:auto" class="mstat">in ' + esc(el.name) + "</span></div>" +
    '<div class="mthumb" style="background:linear-gradient(135deg, hsl(' + asset.hue + ',45%,62%), hsl(' + asset.hue + ',50%,38%))">' + esc(asset.name.slice(0, 3).toUpperCase()) + "</div>" +
    '<div class="mfoot"><span class="mstat">1600×900 · 412 KB · ' + esc(asset.status) + "</span>" +
    '<button class="btn small ghost">Open in browser…</button><button class="btn small">Close</button></div></div>';
  const close = () => ovl.remove();
  ovl.onclick = e => { if (e.target === ovl) close(); };
  ovl.querySelectorAll(".mfoot .btn").forEach(b => b.onclick = close);
  document.body.appendChild(ovl);
}

/* ---------------- footer ---------------- */

function foot(target) {
  target.innerHTML = "";
  const f = document.createElement("div"); f.className = "foot";
  f.innerHTML =
    '<span class="footnote">mock — nothing is applied, exported, or written</span>' +
    '<span class="fbtns"><button class="btn">Apply defaults…</button>' +
    '<button class="btn primary">Apply selection…</button>' +
    '<button class="btn">Export report (HTML)</button>' +
    '<button class="btn ghost">Cancel</button></span>';
  f.querySelectorAll(".btn").forEach(b => b.onclick = () => mock.toast("mock: " + b.textContent.replace("…", "")));
  target.appendChild(f);
}

function toast(msg) {
  let t = document.querySelector(".toast");
  if (!t) {
    t = document.createElement("div"); t.className = "toast";
    t.style.cssText = "position:fixed;bottom:18px;left:50%;transform:translateX(-50%);background:#111827;color:#fff;padding:8px 16px;border-radius:999px;font-size:13px;z-index:99;box-shadow:0 8px 24px rgba(0,0,0,.3)";
    document.body.appendChild(t);
  }
  t.textContent = msg;
  t.style.opacity = "1";
  clearTimeout(t._h);
  t._h = setTimeout(() => { t.style.opacity = "0"; t.style.transition = "opacity .4s"; }, 1400);
}

window.mock = {
  CLS, ORDER, ELEMENTS, esc,
  status, markChips, sidebar, header,
  diff, preview, details, assetsStrip, thumb,
  assetPreview, foot, toast,
};

})();
