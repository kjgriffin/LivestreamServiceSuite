"use strict";
/* ============================================================
   Re-Import Diff — ROUND 4 (3-way display redesign)
   Self-contained mock data + 3-way row-aligned viewer core.

   The ELEMENTS data carries the engine's ROW MODEL: each element
   has per-side line arrays (base/current/new) plus `rows`, a list
   of {b,c,n} index triples — exactly the shape
   LutheRun\ReImport\ThreeWayLineDiff.Diff will emit (see
   reimport-diff-engine-spec.md, §API). So this prototype validates
   the future WPF UI contract, not just the pixels.

   Color semantics (user-specified, Round 4) — a PURE function of
   one row's cell vs the chosen reference R ∈ {base, current, new}:
     red      = deleted   (reference has the line, this pane dropped it)
     green    = added     (reference lacks the line, this pane has it)
     purple/  = modified  (present in both, text differs)
     blue
     grey     = context   (equal to the reference)
   Element-source vs. surrounding file context is separated by a
   NEUTRAL GREY horizontal rule — never a tint (retires the R3 amber
   span tint). Collapsed context is a CLICKABLE "+N" expander
   (retires the R3 non-clickable "… N lines hidden" marker).

   The three prototype pages pick a style via `opts`:
     A  kdiff3 classic     — every row, no folding
     B  Bitbucket-style    — hunk folding ±ctx, "+N" expanders,
                             hunk headers, per-hunk decision cards
     C  adaptive panes     — panes identical to another collapse
                             into one column (2 or 1 pane views)
   ============================================================ */
(function () {

/* ---------------- classification metadata (mirrors shared.js) ---------------- */
const CLS = {
  CONFLICT:          { label:"Conflicts",  one:"Conflict",  color:"#C0392B", css:"conflict"  },
  GENERATED_UPDATED: { label:"Updated",    one:"Updated",   color:"#1E66C7", css:"updated"   },
  USER_EDITED:       { label:"Edited",     one:"Edited",    color:"#2E7D32", css:"edited"    },
  ADDED:             { label:"Added",      one:"Added",     color:"#1B7F79", css:"added"     },
  REMOVED:           { label:"Removed",    one:"Removed",   color:"#B46A0D", css:"removed"   },
  USER_OWNED:        { label:"User-owned", one:"User-owned",color:"#6A3D9A", css:"userowned" },
  UNCHANGED:         { label:"Unchanged",  one:"Unchanged", color:"#8A8A8A", css:"unchanged" },
};
const ORDER = ["CONFLICT","GENERATED_UPDATED","USER_EDITED","ADDED","REMOVED","USER_OWNED","UNCHANGED"];
const PANES = ["base", "current", "new"];
const PANE_LABEL = { base:"BASE", current:"CURRENT", new:"NEW" };
const RK = { base:"b", current:"c", new:"n" };   // row-triple key per pane

/* ---------------- sample data (invented, fixture-grounded XenonCode) ---------------- */
function A(name, status, hue) { return { name, status, hue }; }
function R(b, c, n) { return { b, c, n }; }   // one row of the 3-way alignment

const ELEMENTS = [

  /* 1 ── CONFLICT: all three versions differ (date, time, a user-added line) */
  { id:"e1", cls:"CONFLICT", name:"sys:header", caption:"Masthead header block",
    reason:"Source file changed since import — all three versions differ",
    html:true, assets:[A("masthead-bg.jpg","ok",210),A("logo.svg","changed",45)],
    ctxBefore:[
      '/// @lsb-import v1 id="sys:header"',
      '',
      '//////////////////////////////////////',
      '// XENON AUTO GEN: From Service File \'svc-full.html\'',
      '//////////////////////////////////////',
      '// #DEFINE PEW-BIBLES',
      '// #DEFINE GRAND_PIANO_COMMUNION',
      '/// @lsb-import /v1 id="sys:header"',
      '/// @lsb-import v1 id="el-e739" type="ExternalPrefab" block="TITLEPAGE" order="0"',
    ],
    ctxAfter:[
      '/// @lsb-import /v1 id="el-e739"',
      '/// @lsb-import v1 id="el-68a6" type="ExternalPrefab" block="HYMN_INTRO" order="3"',
    ],
    base:[
      '#scope(copytitle)', '{',
      '    #var("html.Layout", "Xenon.Titles::CopyTitle")', '    #html', '    {',
      '        text[service-name]{Grace Community Worship}',
      '        text[service-date]{November 8, 2026}',
      '        text[service-time]{11:00 a.m.}',
      '        text[ack-lsb]{Music copyright placeholder}', '    }', '}',
    ],
    current:[
      '#scope(copytitle)', '{',
      '    #var("html.Layout", "Xenon.Titles::CopyTitle")', '    #html', '    {',
      '        text[service-name]{Grace Community Worship}',
      '        text[service-date]{November 8, 2026}',
      '        text[service-time]{11:15 a.m.}',
      '        text[ack-lsb]{Music copyright placeholder}',
      '        text[ack-ccli]{CCLI License # 524846}', '    }', '}',
    ],
    new:[
      '#scope(copytitle)', '{',
      '    #var("html.Layout", "Xenon.Titles::CopyTitle")', '    #html', '    {',
      '        text[service-name]{Grace Community Worship}',
      '        text[service-date]{November 15, 2026}',
      '        text[service-time]{10:30 a.m.}',
      '        text[ack-lsb]{Music copyright placeholder}', '    }', '}',
    ],
    rows:[ R(0,0,0),R(1,1,1),R(2,2,2),R(3,3,3),R(4,4,4),R(5,5,5),
           R(6,6,6),R(7,7,7),R(8,8,8),R(null,9,null),R(9,10,9),R(10,11,10) ],
  },

  /* 2 ── GENERATED_UPDATED: O==B (user untouched), new run differs */
  { id:"e2", cls:"GENERATED_UPDATED", name:"#scope(upnext-hymn)", caption:"Upnext — hymn intro",
    reason:"Generator options changed", html:true, assets:[A("hymn-bg.jpg","ok",150)],
    ctxBefore:[
      '/// @lsb-import /v1 id="el-e739"',
      '/// @lsb-import v1 id="el-68a6" type="ExternalPrefab" block="HYMN_INTRO" order="3"',
      '// #DEFINE GRAND_PIANO_COMMUNION',
    ],
    ctxAfter:[
      '/// @lsb-import /v1 id="el-68a6"',
      '/// @lsb-import v1 id="el-ada3" type="LSBElementHymn" block="HYMN" order="4"',
    ],
    base:[
      '#scope(upnext-hymn)', '{',
      '    #var("html.Layout", "Xenon.HymnTitles::UpNext")', '    #html', '    {',
      '        text[annotation]{Great Is Thy Faithfulness}', '        text[hymn]{}', '    }', '}',
    ],
    current:[
      '#scope(upnext-hymn)', '{',
      '    #var("html.Layout", "Xenon.HymnTitles::UpNext")', '    #html', '    {',
      '        text[annotation]{Great Is Thy Faithfulness}', '        text[hymn]{}', '    }', '}',
    ],
    new:[
      '#scope(upnext-hymn)', '{',
      '    #var("html.Layout", "Xenon.HymnTitles::UpNext")', '    #html', '    {',
      '        text[annotation]{A Mighty Fortress Is Our God}', '        text[hymn]{}', '    }', '}',
    ],
    rows:[ R(0,0,0),R(1,1,1),R(2,2,2),R(3,3,3),R(4,4,4),R(5,5,5),R(6,6,6),R(7,7,7),R(8,8,8) ],
  },

  /* 3 ── USER_EDITED: T==B (new run = base), user edited one line (long element → folding demo) */
  { id:"e3", cls:"USER_EDITED", name:"#texthymn(When I Survey)", caption:"Hymn — 6 verses, one edited",
    reason:"You edited this after the last import", html:true, assets:[A("hymn-bg.jpg","ok",150)],
    ctxBefore:[
      '/// @lsb-import /v1 id="el-68a6"',
      '/// @lsb-import v1 id="el-ada3" type="LSBElementHymn" block="HYMN" order="4"',
      '// [Top LSB Element]; (E) => E.C:hymn',
    ],
    ctxAfter:[
      '/// @lsb-import /v1 id="el-ada3"',
      '/// @lsb-import v1 id="sys:pilot-a"',
    ],
    base:[
      '#texthymn("Hymn", "When I Survey the Wondrous Cross", "", "", "")', '{',
      '    #verse(Verse 1)', '    {', '        When I survey the wondrous cross',
      '        On which the Prince of glory died', '    }',
      '    #verse(Verse 2)', '    {', '        My ransomed soul has found in thee',
      '        A fountain sealed for evermore', '    }',
      '    #verse(Verse 3)', '    {', '        O that I, like the dove, would fly',
      '        To Jesus, and there dwell', '    }',
      '    #verse(Verse 4)', '    {', '        My faithful God, what can I give',
      '        In return for so much love', '    }',
      '    #verse(Verse 5)', '    {', '        Let all my be, and all my sin',
      '        Be buried in that grave', '    }',
      '    #verse(Verse 6)', '    {', '        O Lamb of God, thou art the way',
      '        To heaven, to the throne', '    }', '}',
    ],
    current:[
      '#texthymn("Hymn", "When I Survey the Wondrous Cross", "", "", "")', '{',
      '    #verse(Verse 1)', '    {', '        When I survey the wondrous cross',
      '        On which the Prince of glory died', '    }',
      '    #verse(Verse 2)', '    {', '        My ransomed soul has found in thee',
      '        A fountain sealed for evermore', '    }',
      '    #verse(Verse 3)', '    {', '        O that I, like the dove, would fly',
      '        To Jesus, and there dwell', '    }',
      '    #verse(Verse 4)', '    {', '        My faithful God, what can I give',
      '        In return for such boundless love', '    }',
      '    #verse(Verse 5)', '    {', '        Let all my be, and all my sin',
      '        Be buried in that grave', '    }',
      '    #verse(Verse 6)', '    {', '        O Lamb of God, thou art the way',
      '        To heaven, to the throne', '    }', '}',
    ],
    new:[
      '#texthymn("Hymn", "When I Survey the Wondrous Cross", "", "", "")', '{',
      '    #verse(Verse 1)', '    {', '        When I survey the wondrous cross',
      '        On which the Prince of glory died', '    }',
      '    #verse(Verse 2)', '    {', '        My ransomed soul has found in thee',
      '        A fountain sealed for evermore', '    }',
      '    #verse(Verse 3)', '    {', '        O that I, like the dove, would fly',
      '        To Jesus, and there dwell', '    }',
      '    #verse(Verse 4)', '    {', '        My faithful God, what can I give',
      '        In return for so much love', '    }',
      '    #verse(Verse 5)', '    {', '        Let all my be, and all my sin',
      '        Be buried in that grave', '    }',
      '    #verse(Verse 6)', '    {', '        O Lamb of God, thou art the way',
      '        To heaven, to the throne', '    }', '}',
    ],
    rows:[ R(0,0,0),R(1,1,1),R(2,2,2),R(3,3,3),R(4,4,4),R(5,5,5),R(6,6,6),
           R(7,7,7),R(8,8,8),R(9,9,9),R(10,10,10),R(11,11,11),
           R(12,12,12),R(13,13,13),R(14,14,14),R(15,15,15),R(16,16,16),
           R(17,17,17),R(18,18,18),R(19,19,19),R(20,20,20),R(21,21,21),
           R(22,22,22),R(23,23,23),R(24,24,24),R(25,25,25),R(26,26,26),
           R(27,27,27),R(28,28,28),R(29,29,29),R(30,30,30),R(31,31,31),R(32,32,32) ],
  },

  /* 4 ── ADDED: new element this run (only in NEW) */
  { id:"e4", cls:"ADDED", name:"#reading(Isaiah 53)", caption:"New reading",
    reason:"New element in this run", html:true, assets:[A("read-bg.jpg","ok",190)],
    ctxBefore:[
      '/// @lsb-import /v1 id="el-ada3"',
      '/// @lsb-import v1 id="sys:pilot-a"',
      '>>pilot{ <0>{ run[lectern](READING)@15:READING; } }',
    ],
    ctxAfter:[
      '/// @lsb-import /v1 id="sys:pilot-a"',
      '/// @lsb-import v1 id="sys:pilot-b"',
    ],
    base:[], current:[],
    new:[
      '#reading("The Word of God", "Isaiah 53:4-6")', '{',
      '    For we all did wander like sheep astray,',
      '    Turning each one to his own way;',
      '    And the Lord has laid on him the guilt',
      '    Of us all, that we might be set free.', '}',
    ],
    rows:[ R(null,null,0),R(null,null,1),R(null,null,2),R(null,null,3),
           R(null,null,4),R(null,null,5),R(null,null,6) ],
  },

  /* 5 ── REMOVED: dropped by the new run (in BASE+CURRENT, not NEW) */
  { id:"e5", cls:"REMOVED", name:"#scope(Sermon)", caption:"Sermon title bar",
    reason:"Dropped by the new run", html:true, assets:[],
    ctxBefore:[
      '/// @lsb-import /v1 id="el-46db"',
      '/// @lsb-import v1 id="el-361b" type="LSBElementIsPrefab" block="CREED" order="7"',
      '#nicenecreed',
    ],
    ctxAfter:[
      '/// @lsb-import /v1 id="el-361b"',
      '/// @lsb-import v1 id="sys:pilot-c"',
    ],
    base:[
      '#scope(Sermon)', '{',
      '    #var("html.Layout", "Xenon.Sermons::html.SermonTitleBar")', '    #html', '    {',
      '        text[preacher]{PREACHER}', '        text[title]{The Cross and the Crown}',
      '        text[reference]{Galatians 6:14}', '    }', '}',
    ],
    current:[
      '#scope(Sermon)', '{',
      '    #var("html.Layout", "Xenon.Sermons::html.SermonTitleBar")', '    #html', '    {',
      '        text[preacher]{PREACHER}', '        text[title]{The Cross and the Crown}',
      '        text[reference]{Galatians 6:14}', '    }', '}',
    ],
    new:[],
    rows:[ R(0,0,null),R(1,1,null),R(2,2,null),R(3,3,null),R(4,4,null),
           R(5,5,null),R(6,6,null),R(7,7,null),R(8,8,null),R(9,9,null) ],
  },

  /* 6 ── USER_OWNED: hand-added, generator never touched (identical in all three) */
  { id:"e6", cls:"USER_OWNED", name:"#liturgy(note)", caption:"Hand-added liturgy note",
    reason:"You created this — the generator never touched it", html:true, assets:[],
    ctxBefore:[ '/// @lsb-import /v1 id="sys:pilot-b"', '>>pilot{ <0>{ run[center](FRONT)@15:FRONT; } }' ],
    ctxAfter: [ '/// @lsb-import /v1 id="sys:pilot-b"', '/// @lsb-import /v1 id="el-46db"' ],
    base:   [ '#liturgy{', '    All: Please stand as we open in prayer.', '}::postset(first=2)' ],
    current:[ '#liturgy{', '    All: Please stand as we open in prayer.', '}::postset(first=2)' ],
    new:    [ '#liturgy{', '    All: Please stand as we open in prayer.', '}::postset(first=2)' ],
    rows:[ R(0,0,0),R(1,1,1),R(2,2,2) ],
  },

  /* 7 ── UNCHANGED: identical across all three runs */
  { id:"e7", cls:"UNCHANGED", name:"#scope(amenity)", caption:"Amenity line",
    reason:"Identical in all three runs", html:true, assets:[],
    ctxBefore:[ '/// @lsb-import /v1 id="el-0a81"', '/// @lsb-import /v1 id="el-0fc7" type="ExternalPrefab" block="HYMN_INTRO" order="9"' ],
    ctxAfter: [ '/// @lsb-import /v1 id="el-0fc7"', '// end of service file' ],
    base:   [ '#scope(amenity)', '{', '    #var("html.Layout", "Xenon.Amenity::Default")', '    #html', '    {',
              '        text[line]{Grace Community Worship · 11:00 a.m.}', '    }', '}' ],
    current:[ '#scope(amenity)', '{', '    #var("html.Layout", "Xenon.Amenity::Default")', '    #html', '    {',
              '        text[line]{Grace Community Worship · 11:00 a.m.}', '    }', '}' ],
    new:    [ '#scope(amenity)', '{', '    #var("html.Layout", "Xenon.Amenity::Default")', '    #html', '    {',
              '        text[line]{Grace Community Worship · 11:00 a.m.}', '    }', '}' ],
    rows:[ R(0,0,0),R(1,1,1),R(2,2,2),R(3,3,3),R(4,4,4),R(5,5,5),R(6,6,6),R(7,7,7) ],
  },
];

/* ---------------- small utils ---------------- */
function esc(s) { return String(s).replace(/[&<>"']/g, c => ({ "&":"&amp;", "<":"&lt;", ">":"&gt;", '"':"&quot;", "'":"&#39;" }[c])); }

function sameArr(a, b) {
  if (a.length !== b.length) return false;
  for (let i = 0; i < a.length; i++) if (a[i] !== b[i]) return false;
  return true;
}

/* ---------------- char-level diff (mirrors LutheRun CharDiff: capped LCS) ----------------
   Tie-break matches the engine: on a DP tie the OLD side (the reference) is
   consumed first — same convention as LineDiff/ChunkAligner.            */
function charDiff(ref, text) {
  if (ref === text) return [{ t:"same", s:text }];
  const a = ref, b = text, n = a.length, m = b.length;
  if (n * m > 200000) return [{ t:"same", s:text }];        // degradation cap
  const dp = [];
  for (let i = 0; i <= n; i++) dp.push(new Array(m + 1).fill(0));
  for (let i = n - 1; i >= 0; i--)
    for (let j = m - 1; j >= 0; j--)
      dp[i][j] = (a[i] === b[j]) ? dp[i + 1][j + 1] + 1 : Math.max(dp[i + 1][j], dp[i][j + 1]);
  const out = []; const push = (t, s) => { const l = out[out.length - 1]; if (l && l.t === t) l.s += s; else out.push({ t, s }); };
  let i = 0, j = 0;
  while (i < n && j < m) {
    if (a[i] === b[j]) { push("same", a[i]); i++; j++; }
    else if (dp[i + 1][j] >= dp[i][j + 1]) { push("del", a[i]); i++; }   // in ref, not in pane
    else { push("add", b[j]); j++; }                                       // in pane, not in ref
  }
  while (i < n) { push("del", a[i]); i++; }
  while (j < m) { push("add", b[j]); j++; }
  return out;
}
/* one pane cell's text with intra-line changed-char marks (vs the reference) */
function cellText(ref, text) {
  let h = "";
  for (const tk of charDiff(ref, text)) {
    if (tk.t === "add") h += "<ins>" + esc(tk.s) + "</ins>";
    else if (tk.t === "del") h += "<del>" + esc(tk.s) + "</del>";
    else h += esc(tk.s);
  }
  return h;
}

/* ---------------- pure per-cell state vs the chosen reference R ----------------
   ri = this row's index in the reference pane (null = no line there)
   pi = this row's index in this pane            (null = no line here)     */
function cellState(el, row, pane, ref) {
  const ri = row[RK[ref]], pi = row[RK[pane]];
  if (pi === null && ri === null) return "gap";   // no line on either side
  if (pi === null) return "del";                  // pane dropped the ref's line (ghost it)
  if (ri === null) return "add";                  // pane added a line the ref lacks
  if (pane === ref) return "ctx";                 // the reference pane itself
  return (el[ref][ri] === el[pane][pi]) ? "ctx" : "mod";
}
function isHunkRow(el, row, ref) {
  return PANES.some(p => { const s = cellState(el, row, p, ref); return s === "add" || s === "del" || s === "mod"; });
}

/* ---------------- adaptive panes (style C) ----------------
   Collapse panes whose full content is identical to another pane. */
function panesFor(el, showAll) {
  if (showAll) return [
    { keys:["base"],    label:"BASE" },
    { keys:["current"], label:"CURRENT" },
    { keys:["new"],     label:"NEW" },
  ];
  const { base, current, new: nw } = el;
  if (!base.length && !current.length) return [{ keys:["new"], label:"NEW (added this run)" }];
  if (!nw.length) {
    const merged = sameArr(base, current) ? ["base","current"] : ["base"];
    return [{ keys:merged, label: merged.length > 1 ? "BASE = CURRENT" : "BASE" },
            { keys:["new"], label:"NEW (empty — removed)" }];
  }
  if (base.length && sameArr(base, current) && sameArr(base, nw))
    return [{ keys:["base","current","new"], label:"ALL PANES (identical)" }];
  if (base.length && sameArr(base, current)) return [
    { keys:["base","current"], label:"BASE = CURRENT" }, { keys:["new"], label:"NEW" }];
  if (base.length && sameArr(base, nw)) return [
    { keys:["base","new"], label:"BASE = NEW" }, { keys:["current"], label:"CURRENT" }];
  return [
    { keys:["base"],    label:"BASE" },
    { keys:["current"], label:"CURRENT" },
    { keys:["new"],     label:"NEW" },
  ];
}

/* ---------------- chrome helpers (adapted from shared.js to the new data) ---------------- */
function pillFor(cls) {
  return {
    CONFLICT: ["merge", "#C0392B"], GENERATED_UPDATED: ["→ NEW", "#1E66C7"],
    USER_EDITED: ["→ CUR", "#2E7D32"], ADDED: ["ADD", "#1B7F79"],
    REMOVED: ["KEEP?", "#B46A0D"], USER_OWNED: ["yours", "#6A3D9A"], UNCHANGED: ["—", "#8A8A8A"],
  }[cls];
}
function defaultDecision(cls) {
  return {
    CONFLICT: "Decision: none yet — tick the hunks, or pick an action",
    GENERATED_UPDATED: "Default: Adopt NEW — change with the buttons",
    USER_EDITED: "Default: Keep current — your edit is preserved",
    ADDED: "Default: ADD to project — change with the buttons",
    REMOVED: "Default: REMOVE from project — change with the buttons",
    USER_OWNED: "Decision: none — your element, display only",
    UNCHANGED: "Decision: none — display only",
  }[cls];
}
function actionsFor(cls) {
  return {
    CONFLICT: [["Adopt NEW",1],["Keep current",0],["Hand-merge…",0]],
    GENERATED_UPDATED: [["Adopt NEW",1],["Keep current",0],["Hand-merge…",0]],
    USER_EDITED: [["Keep current",1],["Adopt NEW",0],["Hand-merge…",0]],
    ADDED: [["Add to project",1],["Exclude",0]],
    REMOVED: [["Remove from project",1],["Keep in project",0]],
    USER_OWNED: [], UNCHANGED: [],
  }[cls];
}
function toast(msg) {
  let t = document.querySelector(".toast");
  if (!t) {
    t = document.createElement("div"); t.className = "toast";
    t.style.cssText = "position:fixed;bottom:18px;left:50%;transform:translateX(-50%);background:#111827;color:#fff;padding:8px 16px;border-radius:999px;font-size:13px;z-index:99;box-shadow:0 8px 24px rgba(0,0,0,.3);opacity:0;transition:opacity .25s";
    document.body.appendChild(t);
  }
  t.textContent = msg; t.style.opacity = "1"; clearTimeout(t._h);
  t._h = setTimeout(() => { t.style.opacity = "0"; }, 1400);
}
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
    chip.dataset.cls = c;
    chip.textContent = n + " " + CLS[c].label.toLowerCase();
    chip.onclick = () => onChip(c);
    chips.appendChild(chip);
  }
  row.appendChild(chips); sb.appendChild(row);
  const line = document.createElement("div"); line.className = "sbline";
  line.textContent = "Source HTML changed since import (sha dce2e5ab… → 2b30359e…) · options: no changes";
  sb.appendChild(line); target.appendChild(sb);
}
function markChips(target, filter) {
  target.querySelectorAll(".chip[data-cls]").forEach(ch => ch.classList.toggle("on", ch.dataset.cls === filter));
}
function sidebar(target, ui, onSelect) {
  target.innerHTML = "";
  if (ui.filter) {
    const hint = document.createElement("div"); hint.className = "sidehint";
    hint.innerHTML = "Showing: <b>" + esc(CLS[ui.filter].one) + "</b>";
    const x = document.createElement("button"); x.textContent = "✕ all";
    x.onclick = () => { ui.filter = null; sidebar(target, ui, onSelect); markChips(document.getElementById("sb"), null); };
    hint.appendChild(x); target.appendChild(hint);
  }
  for (const c of ORDER) {
    const items = ELEMENTS.filter(e => e.cls === c);
    if (!items.length) continue;
    if (ui.filter && ui.filter !== c) continue;
    const closed = ui.closed.has(c);
    const grp = document.createElement("div"); grp.className = "grp" + (closed ? " closed" : "");
    const dot = document.createElement("span"); dot.className = "gdot"; dot.style.background = CLS[c].color;
    const lbl = document.createElement("span"); lbl.textContent = CLS[c].one;
    const cnt = document.createElement("span"); cnt.className = "gcount"; cnt.textContent = items.length;
    const chev = document.createElement("span"); chev.className = "gchev"; chev.textContent = "▼";
    grp.append(dot, lbl, cnt, chev);
    grp.onclick = () => {
      ui.filter = (ui.filter === c) ? null : c;
      sidebar(target, ui, onSelect); markChips(document.getElementById("sb"), ui.filter);
    };
    chev.onclick = (ev) => { ev.stopPropagation(); ui.closed.has(c) ? ui.closed.delete(c) : ui.closed.add(c); sidebar(target, ui, onSelect); };
    target.appendChild(grp);
    if (!closed) for (const el of items) {
      const row2 = document.createElement("div");
      row2.className = "row" + (ui.el && ui.el.id === el.id ? " sel" : "");
      if (ui.el && ui.el.id === el.id) row2.style.borderLeftColor = CLS[c].color;
      const p = pillFor(c);
      row2.innerHTML =
        '<div class="r1"><span class="name" title="' + esc(el.name) + '">' + esc(el.name) + "</span>" +
        '<span class="pill" style="color:' + p[1] + ';border-color:' + p[1] + '55">' + p[0] + "</span></div>" +
        '<div class="sub">' + esc(el.reason) + (el.assets.length ? " · " + el.assets.length + " asset" + (el.assets.length > 1 ? "s" : "") : "") + "</div>";
      row2.onclick = () => onSelect(el);
      target.appendChild(row2);
    }
  }
}
function header(target, el) {
  target.innerHTML = "";
  const head = document.createElement("div"); head.className = "head";
  const r1 = document.createElement("div"); r1.className = "hrow1";
  const t = document.createElement("span"); t.className = "htitle"; t.textContent = el.name;
  const chip = document.createElement("span");
  chip.className = "hchip chip " + CLS[el.cls].css; chip.textContent = CLS[el.cls].one;
  const reason = document.createElement("span"); reason.className = "hreason"; reason.textContent = el.reason;
  r1.append(t, chip, reason);
  if (el.assets.length) {
    const a = document.createElement("span"); a.className = "hassets";
    a.textContent = "▣ " + el.assets.length + " asset" + (el.assets.length > 1 ? "s" : "");
    r1.appendChild(a);
  }
  head.appendChild(r1);
  const bar = document.createElement("div"); bar.className = "dbar";
  const stat = document.createElement("span"); stat.className = "dstat"; stat.textContent = defaultDecision(el.cls);
  bar.appendChild(stat);
  for (const [label, primary] of actionsFor(el.cls)) {
    const b = document.createElement("button"); b.className = "btn" + (primary ? " primary" : "");
    b.textContent = label;
    b.onclick = () => { stat.textContent = "Decision: " + label.toUpperCase().replace("…", "") + " — applied to this element"; stat.classList.add("act"); };
    bar.appendChild(b);
  }
  head.appendChild(bar); target.appendChild(head);
}
function foot(target) {
  target.innerHTML = "";
  const f = document.createElement("div"); f.className = "foot";
  f.innerHTML =
    '<span class="footnote">mock — nothing is applied, exported, or written</span>' +
    '<span class="fbtns"><button class="btn">Apply defaults…</button>' +
    '<button class="btn primary">Apply selection…</button>' +
    '<button class="btn">Export report (HTML)</button>' +
    '<button class="btn ghost">Cancel</button></span>';
  f.querySelectorAll(".btn").forEach(b => b.onclick = () => toast("mock: " + b.textContent.replace("…", "")));
  target.appendChild(f);
}

/* ============================================================
   THE 3-WAY VIEWER (shared core; `opts` select the style)
   ============================================================
   buildItems → ordered render list for one element:
     {k:'ctx',    text}             neutral file-context line (all panes identical)
     {k:'sep',    label}            grey element-boundary separator
     {k:'row',    row}              one 3-way element row (row ∈ el.rows)
     {k:'hunkhdr', hnum, lo, hi, s, e}   Bitbucket-style hunk header (fold styles)
     {k:'collapse', key, count}     "+N" expander for a hidden context stretch
   A collapse is re-rendered expanded when its `key` is in state.open
   (state-driven re-render keeps per-pane line-number counters exact).  */
function hunkSpans(el, ref, ctx) {
  if (ctx == null) ctx = 3;
  const n = el.rows.length, runs = [];
  let p = 0;
  while (p < n) {
    if (isHunkRow(el, el.rows[p], ref)) {
      let q = p; while (q < n && isHunkRow(el, el.rows[q], ref)) q++;
      runs.push([p, q - 1]); p = q;
    } else p++;
  }
  /* spec §3.3 (mirrors LineDiff.BuildHunks): runs closer than 2·context
     merge into one hunk; distant runs stay separate. */
  const spans = [];
  for (const r of runs) {
    if (spans.length && r[0] - spans[spans.length - 1][1] - 1 < 2 * ctx) {
      spans[spans.length - 1][1] = r[1];
    } else spans.push([r[0], r[1]]);
  }
  return spans;
}
/* ---------------- user-driven hunk splitting (Round 4.1) ----------------
   A hunk is a changed-row span [s,e] (runs already merged per §3.3).
   The user may SPLIT any hunk at a boundary i (s < i <= e) such that
   BOTH sides keep at least one changed row; each side is then trimmed
   to its own changed span. Splitting is progressive — a sub-hunk can
   be split again — down to one changed line per hunk, which gives
   per-line decision granularity. Splits are per-element, per (ref, ctx)
   snapshot: changing reference or context re-derives the default hunks. */
function sliceHunk(el, ref, s, e) {
  let a = null, b = null;
  for (let r = s; r <= e; r++) {
    if (isHunkRow(el, el.rows[r], ref)) { if (a === null) a = r; b = r; }
  }
  return a === null ? null : { s: a, e: b };
}
/* valid split boundaries: row index i where a new run may begin, i.e.
   both [s,i) and [i,e) contain a changed row */
function splitPoints(el, ref, hunk) {
  const pts = [];
  for (let i = hunk.s + 1; i <= hunk.e; i++) {
    if (sliceHunk(el, ref, hunk.s, i - 1) && sliceHunk(el, ref, i, hunk.e)) pts.push(i);
  }
  return pts;
}
function hunkKey(el, h) { return el.id + ":" + h.s + "-" + h.e; }
/* default hunks, or the user's manual list if it matches this element
   AND the (ref, ctx) snapshot it was created under */
function effectiveHunks(el, ref, ctx, state) {
  const m = state.manual;
  if (m && m.el === el.id && m.ref === ref && m.ctx === ctx) return m.list;
  return hunkSpans(el, ref, ctx).map(sp => ({ s: sp[0], e: sp[1] }));
}
function applySplit(el, ref, ctx, state, hunkIdx, i) {
  const list = effectiveHunks(el, ref, ctx, state).map(h => ({ s: h.s, e: h.e }));
  const h = list[hunkIdx];
  const left = sliceHunk(el, ref, h.s, i - 1);
  const right = sliceHunk(el, ref, i, h.e);
  if (!left || !right) return false;
  list.splice(hunkIdx, 1, left, right);
  state.manual = { el: el.id, ref, ctx, list };
  return true;
}
function resetSplits(state) { state.manual = null; state.adopted = null; state.rejected = null; }

/* 1-based row numbers → compact "7–8, 10" style list */
function compactRows(nums) {
  if (!nums.length) return "—";
  const parts = [];
  let i = 0;
  while (i < nums.length) {
    let j = i;
    while (j + 1 < nums.length && nums[j + 1] === nums[j] + 1) j++;
    parts.push(j > i ? nums[i] + "–" + nums[j] : String(nums[i]));
    i = j + 1;
  }
  return parts.join(", ");
}
function changedRows(el, sp, ref) {
  const out = [];
  for (let r = sp.s; r <= sp.e; r++) if (isHunkRow(el, el.rows[r], ref)) out.push(r + 1);
  return out;
}
function buildItems(el, opts, ref, state) {
  const items = [];
  const ctx = Math.max(0, state.context || 0);
  const cb = el.ctxBefore || [], ca = el.ctxAfter || [];
  const n = el.rows.length;

  const ctxAll = (list) => list.forEach(t => items.push({ k:"ctx", text:t }));

  if (!opts.fold) {
    ctxAll(cb);
    items.push({ k:"sep", label:"element begins — " + el.name });
    for (const row of el.rows) items.push({ k:"row", row });
    items.push({ k:"sep", label:"element ends" });
    ctxAll(ca);
    return items;
  }

  /* --- fold: ±ctx around each hunk span; hidden stretches → "+N" --- */
  const spans = effectiveHunks(el, ref, ctx, state);

  if (cb.length > ctx) {
    const key = "above", count = cb.length - ctx;
    if (state.open.has(key)) for (let i = 0; i < count; i++) items.push({ k:"ctx", text:cb[i] });
    else items.push({ k:"collapse", key, count });
    for (let i = count; i < cb.length; i++) items.push({ k:"ctx", text:cb[i] });
  } else ctxAll(cb);

  items.push({ k:"sep", label:"element begins — " + el.name });

  /* Each hunk renders its OWN context window [lo,hi] — git-consistent:
     close hunks each show their own context, so a hunk always shows its
     changed lines (critical once the user SPLITs a hunk into sub-hunks
     whose windows overlap). A true gap between consecutive windows
     (more than context on each side) collapses to "+N". */
  let prevHi = -1;
  spans.forEach((sp, i) => {
    const lo = Math.max(0, sp.s - ctx), hi = Math.min(n - 1, sp.e + ctx);
    if (lo > prevHi + 1) {
      const key = "gap" + i, count = lo - (prevHi + 1);
      if (state.open.has(key)) for (let k = prevHi + 1; k < lo; k++) items.push({ k:"row", row:el.rows[k] });
      else items.push({ k:"collapse", key, count });
    }
    if (opts.hunkHeaders) items.push({ k:"hunkhdr", hnum:i + 1, lo, hi, sp:sp,
      changed: compactRows(changedRows(el, sp, ref)) });
    for (let k = lo; k <= hi; k++) items.push({ k:"row", row:el.rows[k] });
    if (hi > prevHi) prevHi = hi;
  });
  if (prevHi + 1 < n) {
    const key = "tail", count = n - (prevHi + 1);
    if (state.open.has(key)) for (let k = prevHi + 1; k < n; k++) items.push({ k:"row", row:el.rows[k] });
    else items.push({ k:"collapse", key, count });
  }

  items.push({ k:"sep", label:"element ends" });

  if (ca.length > ctx) {
    for (let i = 0; i < ctx; i++) items.push({ k:"ctx", text:ca[i] });
    const key = "below", count = ca.length - ctx;
    if (state.open.has(key)) for (let i = ctx; i < ca.length; i++) items.push({ k:"ctx", text:ca[i] });
    else items.push({ k:"collapse", key, count });
  } else ctxAll(ca);

  return items;
}

/* Render one grid item. `cols` = visible columns [{keys,label}];
   each column renders its FIRST key's pane (merged columns show the
   shared content). `counters` = per-PANE running line numbers.     */
function emitItem(grid, el, item, cols, ref, opts, state, counters) {
  const P = (t) => document.createElement(t);
  if (item.k === "sep") {
    const d = P("div"); d.className = "dsep";
    const lbl = P("span"); lbl.className = "seplbl"; lbl.textContent = item.label;
    d.appendChild(lbl); grid.appendChild(d);
    return;
  }
  if (item.k === "hunkhdr") {
    const d = P("div"); d.className = "dhunkhdr";
    d.innerHTML = 'HUNK <span class="hl">' + item.hnum + "</span> · shown " +
      (item.lo + 1) + "–" + (item.hi + 1) + " · changed " + item.changed;
    const pts = splitPoints(el, ref, item.sp);
    if (pts.length) {
      const sep = P("span"); sep.className = "hsep"; sep.textContent = "⎇ split before ";
      d.appendChild(sep);
      pts.forEach((i) => {
        const b = P("button"); b.className = "splitbtn"; b.textContent = String(i + 1);
        b.title = "Split this hunk into two: lines " + (item.sp.s + 1) + "–" + i +
          " and " + (i + 1) + "–" + (item.sp.e + 1) + " (each gets its own decision card)";
        b.onclick = () => { if (applySplit(el, ref, Math.max(0, state.context || 0), state, item.hnum - 1, i)) opts.rerender(); };
        d.appendChild(b);
      });
    }
    const m = state.manual;
    if (m && m.el === el.id && m.ref === ref && m.ctx === (state.context || 0)) {
      const r = P("button"); r.className = "splitbtn reset"; r.textContent = "reset splits";
      r.title = "Restore the default hunk grouping for this element";
      r.onclick = () => { resetSplits(state); opts.rerender(); };
      d.appendChild(r);
    }
    grid.appendChild(d);
    return;
  }
  if (item.k === "collapse") {
    const d = P("div"); d.className = "dcollapse"; d.title = "Click to reveal " + item.count + " hidden line" + (item.count > 1 ? "s" : "");
    const plus = P("span"); plus.className = "plus"; plus.textContent = "+" + item.count;
    const rule = P("span"); rule.className = "rule";
    const txt = P("span"); txt.className = "dctxt";
    txt.textContent = item.count + " hidden line" + (item.count > 1 ? "s" : "") + " — click to reveal";
    d.append(plus, rule, txt);
    d.onclick = () => { state.open.has(item.key) ? state.open.delete(item.key) : state.open.add(item.key); opts.rerender(); };
    grid.appendChild(d);
    return;
  }
  if (item.k === "ctx") {
    const d = P("div"); d.className = "drow";
    for (const pane of PANES) counters[pane] = (counters[pane] || 0) + 1;  // exists in every file
    for (const col of cols) {
      const cell = P("div"); cell.className = "dcell ctxcell";
      const gut = P("span"); gut.className = "gut";
      const k = col.keys[0];
      gut.textContent = counters[k];
      const txt = P("span"); txt.className = "txt"; txt.textContent = item.text;
      cell.append(gut, txt); d.appendChild(cell);
    }
    grid.appendChild(d);
    return;
  }
  /* item.k === "row" */
  const row = item.row;
  const d = P("div"); d.className = "drow";
  for (const col of cols) {
    const k = col.keys[0];
    const st = cellState(el, row, k, ref);
    const cell = P("div");
    const gut = P("span"); gut.className = "gut";
    const txt = P("span"); txt.className = "txt";
    if (st === "gap") {
      cell.className = "dcell gap";
      gut.textContent = "·"; txt.textContent = "";
    } else if (st === "del") {
      /* pane dropped the reference's line → ghost the reference text */
      cell.className = "dcell del";
      const ri = row[RK[ref]];
      gut.textContent = ri + 1;
      txt.textContent = el[ref][ri];
    } else {
      const pi = row[RK[k]];
      counters[k] = (counters[k] || 0) + 1;
      gut.textContent = counters[k];
      if (st === "add") {
        cell.className = "dcell add";
        txt.innerHTML = state.charMarks ? cellText("", el[k][pi]) : esc(el[k][pi]);
      } else if (st === "mod") {
        cell.className = "dcell mod" + (el.cls === "CONFLICT" ? " conflict" : "");
        const rt = (row[RK[ref]] !== null) ? el[ref][row[RK[ref]]] : "";
        txt.innerHTML = state.charMarks ? cellText(rt, el[k][pi]) : esc(el[k][pi]);
      } else {
        cell.className = "dcell ctx";
        txt.textContent = el[k][pi];
      }
    }
    cell.append(gut, txt); d.appendChild(cell);
  }
  grid.appendChild(d);
}

/* ---------------- the full viewer (toolbar + grid + note) ---------------- */
function noteFor(el, cols) {
  const base = {
    CONFLICT: "All three versions differ — decide per hunk, then act on the whole element.",
    GENERATED_UPDATED: "NEW differs from BASE (generator changed); CURRENT is untouched. Adopt NEW or keep current.",
    USER_EDITED: "CURRENT holds your edit; NEW (regenerated) would drop it. Keep current or hand-merge.",
    ADDED: "New element — not present in BASE or CURRENT. Add to project or exclude.",
    REMOVED: "Dropped by the new run. Adopting removes it from the project.",
    USER_OWNED: "You own this element — the generator never touched it.",
    UNCHANGED: "Identical across all three runs — nothing to decide.",
  }[el.cls];
  const extra = {
    ADDED: " — BASE and CURRENT are empty, so they collapse out of this view.",
    REMOVED: " — NEW is empty, so it collapses out of this view.",
    UNCHANGED: " — all three panes are identical, so they collapse into one.",
  }[el.cls];
  if (cols && cols.length < 3 && extra && el.cls) return base + extra;
  return base;
}

/* opts (static style):
   { fold, hunkHeaders, decisionCards, context, adaptive, rerender }
   state (live):
   { ref:'base'|'current'|'new', context, hue:'purple'|'blue',
     charMarks:true|false, showAll:false|true, open:Set of collapse keys } */
function renderViewer(container, el, opts, state) {
  container.innerHTML = "";
  const wrap = document.createElement("div"); wrap.className = "dwrap";
  const cols = opts.adaptive ? panesFor(el, state.showAll) :
    [ {keys:["base"],label:"BASE"}, {keys:["current"],label:"CURRENT"}, {keys:["new"],label:"NEW"} ];

  /* ---- toolbar ---- */
  const tb = document.createElement("div"); tb.className = "dtoolbar";
  const grp = (label, children) => {
    const g = document.createElement("span"); g.className = "group";
    const t = document.createElement("span"); t.className = "tlabel"; t.textContent = label;
    g.appendChild(t); children.forEach(c => g.appendChild(c)); tb.appendChild(g);
  };

  grp("Reference", [
    (function () {
      const sel = document.createElement("select");
      sel.innerHTML = '<option value="base">BASE (default)</option><option value="current">CURRENT</option><option value="new">NEW</option>';
      sel.value = state.ref;
      sel.onchange = () => { state.ref = sel.value; opts.rerender(); };
      return sel;
    })(),
  ]);

  if (opts.fold) grp("Context ±", [
    (function () {
      const b = document.createElement("button"); b.className = "btn small"; b.textContent = "−";
      b.onclick = () => { state.context = Math.min(10, Math.max(0, state.context - 1)); opts.rerender(); };
      return b;
    })(),
    (function () {
      const s = document.createElement("span"); s.className = "dctxnum"; s.textContent = state.context;
      return s;
    })(),
    (function () {
      const b = document.createElement("button"); b.className = "btn small"; b.textContent = "+";
      b.onclick = () => { state.context = Math.min(10, Math.max(0, state.context + 1)); opts.rerender(); };
      return b;
    })(),
  ]);

  grp("Style", [
    (function () {
      const b = document.createElement("button");
      b.className = "btn small" + (state.charMarks ? " on" : "");
      b.textContent = "changed chars: " + (state.charMarks ? "on" : "off");
      b.onclick = () => { state.charMarks = !state.charMarks; opts.rerender(); };
      return b;
    })(),
    (function () {
      const b = document.createElement("button");
      b.className = "btn small" + (state.hue === "blue" ? " on" : "");
      b.textContent = "modified: " + state.hue;
      b.onclick = () => { state.hue = (state.hue === "blue" ? "purple" : "blue"); opts.rerender(); };
      return b;
    })(),
  ]);

  if (opts.adaptive) {
    const b = document.createElement("button");
    b.className = "btn small" + (state.showAll ? " on" : "");
    b.textContent = state.showAll ? "panes: all" : "panes: collapsed";
    b.onclick = () => { state.showAll = !state.showAll; opts.rerender(); };
    tb.appendChild(b);
  }

  const legend = document.createElement("span"); legend.className = "legend";
  legend.innerHTML =
    '<span class="li"><span class="sw ctx"></span>context</span>' +
    '<span class="li"><span class="sw add"></span>added</span>' +
    '<span class="li"><span class="sw del"></span>deleted</span>' +
    '<span class="li"><span class="sw mod' + (state.hue === "blue" ? " blue" : "") + '"></span>modified</span>' +
    '<span class="li"><span class="sw sep"></span>element boundary</span>';
  tb.appendChild(legend);
  wrap.appendChild(tb);

  /* ---- pane headers + grid ---- */
  const body = document.createElement("div"); body.className = "dbody";
  const ph = document.createElement("div");
  ph.className = "dpanes-head h" + cols.length;
  for (const col of cols) {
    const c = document.createElement("div"); c.className = "dph";
    const isRef = col.keys.includes(state.ref);
    c.innerHTML = (isRef ? '<span class="ref">REF</span>' : "") + esc(col.label) +
      '<span class="pn">' + el[col.keys[0]].length + " lines</span>";
    ph.appendChild(c);
  }
  body.appendChild(ph);

  const grid = document.createElement("div");
  grid.className = "dgrid dgrid-" + cols.length + (state.hue === "blue" ? " hue-blue" : "");
  const counters = { base:0, current:0, new:0 };
  const items = buildItems(el, opts, state.ref, state);
  for (const it of items) emitItem(grid, el, it, cols, state.ref, opts, state, counters);
  body.appendChild(grid);
  wrap.appendChild(body);

  /* ---- note ---- */
  const note = document.createElement("div"); note.className = "dnote";
  note.textContent = noteFor(el, opts.adaptive ? cols : null);
  wrap.appendChild(note);

  /* ---- per-hunk decision cards (style B; conflict / generated-updated) ----
     One card PER HUNK — after a split each sub-hunk is independent, so
     "adopt NEW" can be ticked for some changed lines and not others.
     Checkbox state persists per hunk (key = element + row span).      */
  if (opts.decisionCards && (el.cls === "CONFLICT" || el.cls === "GENERATED_UPDATED")) {
    const hk = document.createElement("div"); hk.className = "hunks";
    const ctx = Math.max(0, state.context || 0);
    const spans = effectiveHunks(el, state.ref, ctx, state);
    if (!state.adopted) state.adopted = new Set();
    if (!state.rejected) state.rejected = new Set();
    const defaultAdopt = (el.cls === "GENERATED_UPDATED");
    spans.forEach((sp, i) => {
      const key = hunkKey(el, sp);
      const lines = [];
      for (let r = sp.s; r <= sp.e; r++) {
        const row = el.rows[r];
        for (const pane of PANES) {
          const st = cellState(el, row, pane, state.ref);
          if (st === "mod") lines.push({ st, text: el[pane][row[RK[pane]]] });
          else if (st === "add") lines.push({ st, text: el[pane][row[RK[pane]]] });
          else if (st === "del") lines.push({ st, text: el[state.ref][row[RK[state.ref]]] });
        }
      }
      const decided = state.adopted.has(key) ? true : state.rejected.has(key) ? false : defaultAdopt;
      const c = document.createElement("div"); c.className = "hunk" + (decided === defaultAdopt && !state.adopted.has(key) && !state.rejected.has(key) ? "" : " decided");
      let hd = "";
      for (const L of lines) {
        if (L.st === "add") hd += '<span class="a">+ ' + esc(L.text) + "</span>";
        else if (L.st === "del") hd += '<span class="d">- ' + esc(L.text) + "</span>";
        else hd += '<span class="m">~ ' + esc(L.text) + "</span>";
      }
      c.innerHTML = '<div class="ht"><span class="tag">HUNK ' + (i + 1) + "</span> lines " +
        compactRows(changedRows(el, sp, state.ref)) + "</div>" +
        '<label><input type="checkbox"' + (decided ? " checked" : "") + '> adopt NEW for this hunk</label>' +
        '<div class="hdiff">' + hd + "</div>";
      c.querySelector("input").onchange = (ev) => {
        if (ev.target.checked) { state.adopted.add(key); state.rejected.delete(key); }
        else { state.rejected.add(key); state.adopted.delete(key); }
        opts.rerender();
      };
      hk.appendChild(c);
    });
    wrap.appendChild(hk);
  }
  container.appendChild(wrap);
}

function tag(t) { const s = document.createElement("span"); s.className = "tlabel"; s.textContent = t; return s; }

window.r4 = {
  CLS, ORDER, PANES, ELEMENTS, RK,
  esc, sameArr, charDiff, cellText, cellState, isHunkRow, hunkSpans, compactRows, changedRows, panesFor,
  status, markChips, sidebar, header, foot, toast, noteFor,
  buildItems, emitItem, renderViewer,
  /* round-5 additions: the split/decision primitives (no behavior change) */
  hunkKey, effectiveHunks, applySplit, sliceHunk, splitPoints, resetSplits,
};

})();
