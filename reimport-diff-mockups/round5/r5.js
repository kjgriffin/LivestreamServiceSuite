"use strict";
/* ============================================================
   Re-Import Diff — ROUND 5 (conflict resolution rework) · rev 2

   Builds on round4/r4.js (the 3-way row model + viewer core). Adds:

     R5-1  Right-click a line inside a hunk → context menu that splits the
           hunk before/after that line (same engine validity rules as r4's
           applySplit: both halves must keep ≥ 1 changed row). After a split,
           the two sub-hunks PARTITION the original window at the split point —
           no overlapping context (buildItems5 clamps consecutive windows so
           each row is shown under exactly one hunk).
     R5-2  Per-hunk version pick — each hunk header carries a BASE / CUR / NEW
           segmented control deciding which of the three versions feeds that
           whole hunk into the merge product. Clicking the active segment
           clears the decision (back to unresolved). Picks are keyed by row
           span, so they survive re-grouping; on a split both sub-hunks
           inherit the parent's explicit pick.
     R5-3  Live MERGE RESULT pane — ALWAYS visible for every element class:
           what applying the current decisions will write into the project.
             CONFLICT / GENERATED_UPDATED : per-hunk picks, red ⚡ unresolved,
               struck-through dropped ghosts, editable lines (gold ✎) that win
               over the pick; edits are MULTI-LINE — Enter adds a line within
               the edit instead of committing.
             ADDED                        : NEW's content (violet); all
               struck-through when excluded from the project.
             REMOVED                      : CURRENT's content struck-through
               (what will be deleted); amber when kept in the project.
             USER_EDITED / USER_OWNED     : CURRENT's content — changed lines
               amber; adopting NEW (USER_EDITED) shows violet instead.
             UNCHANGED                    : a neutral copy of the element.

   Line numbers: every gutter, hunk header, split button and context-menu item
   uses the CANONICAL aligned row number (row index + 1) — reference-invariant
   and stable when Context ± changes (file-context lines show "·"). This is
   what makes the right-click menu's "split before line N" always point at the
   line you can see.

   Two layout pages share this core:
     variant A — merge product as a 4th grid column (BASE | CURRENT | NEW | MERGE)
     variant B — merge product in a full-width resizable bottom panel

   State additions (on top of r4's per-page `state`):
     state.picks : hunkKey(el,h) -> 'base' | 'current' | 'new'   explicit pick
     state.edits : el.id + ":" + rowIndex -> user text           merge-line edit (may contain \n)
     state.remove: el.id -> bool                                CONFLICT "Remove from project"
     state.decision: el.id -> 'current' | 'new'                USER_EDITED whole-element decision
     state.exclude: el.id -> bool                              ADDED "Exclude"
     state.keep  : el.id -> bool                               REMOVED "Keep in project"
     state._mergePanelH : px (variant B only — persisted panel height)
   ============================================================ */
(function () {

  const R = window.r4;
  if (!R) throw new Error("r5.js requires round4/r4.js to be loaded first");

  /* ---------------- extra fixture: two SEPARATE conflict hunks ----------------
     Title line (row 5): all three versions differ → Conflict.
     Reference line (row 13): only CURRENT has text → ModifiedCurrent.
     Seven equal rows between them keep the hunks separate at context 3. */
  function row(b, c, n) { return { b, c, n }; }

  const E8 = {
    id: "e8", cls: "CONFLICT", name: "#scope(sermon-notes)", caption: "Sermon notes — two separate conflicts",
    reason: "Source file changed since import — title and reference lines diverge separately",
    html: true, assets: [],
    ctxBefore: ['/// @lsb-import /v1 id="el-46db"', '// #DEFINE SERMON_NOTES'],
    ctxAfter:  ['/// @lsb-import v1 id="sys:pilot-c"'],
    base: [
      '#scope(sermon-notes)', '{',
      '    #var("html.Layout", "Xenon.Sermons::Notes")', '    #html', '    {',
      '        text[title]{The Cross and the Crown}', '',
      '        text[ref1]{Galatians 6:14}', '',
      '        text[body]{We glory in the Lord Jesus Christ.}', '',
      '        text[body2]{He is our righteousness and peace.}', '',
      '        text[ref2]{}', '    }', '}',
    ],
    current: [
      '#scope(sermon-notes)', '{',
      '    #var("html.Layout", "Xenon.Sermons::Notes")', '    #html', '    {',
      '        text[title]{The Cross, the Crown, and the King}', '',
      '        text[ref1]{Galatians 6:14}', '',
      '        text[body]{We glory in the Lord Jesus Christ.}', '',
      '        text[body2]{He is our righteousness and peace.}', '',
      '        text[ref2]{Philippians 3:8-9}', '    }', '}',
    ],
    new: [
      '#scope(sermon-notes)', '{',
      '    #var("html.Layout", "Xenon.Sermons::Notes")', '    #html', '    {',
      '        text[title]{The Cross and the Crown — Rev. J. Miller}', '',
      '        text[ref1]{Galatians 6:14}', '',
      '        text[body]{We glory in the Lord Jesus Christ.}', '',
      '        text[body2]{He is our righteousness and peace.}', '',
      '        text[ref2]{}', '    }', '}',
    ],
    rows: [ row(0,0,0), row(1,1,1), row(2,2,2), row(3,3,3), row(4,4,4),
            row(5,5,5), row(6,6,6), row(7,7,7), row(8,8,8), row(9,9,9),
            row(10,10,10), row(11,11,11), row(12,12,12), row(13,13,13),
            row(14,14,14), row(15,15,15) ],
  };
  R.ELEMENTS.push(E8);

  const PANE_LABEL = { base: "BASE", current: "CURRENT", new: "NEW" };
  const ORIGIN_TAG = { base: "B", current: "C", new: "N" };
  const isDecidable = (el) => el.cls === "CONFLICT" || el.cls === "GENERATED_UPDATED";

  /* ---------------- per-hunk pick state (R5-2) ---------------- */

  function pickFor(el, key, state) {
    if (state.picks && state.picks[key] !== undefined) return state.picks[key];
    // classification default: GENERATED_UPDATED adopts NEW per hunk; CONFLICT starts unresolved.
    return el.cls === "GENERATED_UPDATED" ? "new" : null;
  }

  /* Q6 (user decision): changing a hunk's version clears the line edits inside it —
     they re-derive from the new pick. Clearing back to unresolved keeps them. */
  function clearEditsInSpan(el, state, s, e) {
    if (!state.edits) return;
    for (let r = s; r <= e; r++) delete state.edits[el.id + ":" + r];
  }

  function setPick(el, state, sp, side) {
    const key = R.hunkKey(el, sp);
    if (!state.picks) state.picks = {};
    if (side == null) delete state.picks[key];
    else { state.picks[key] = side; clearEditsInSpan(el, state, sp.s, sp.e); }
  }

  function bulkPick(el, ref, ctx, state, side) {
    for (const h of R.effectiveHunks(el, ref, ctx, state)) setPick(el, state, h, side);
  }

  /* ---------------- splitting (R5-1) ---------------- */

  function hasChanged(el, ref, a, b) {
    for (let r = a; r <= b; r++) if (R.isHunkRow(el, el.rows[r], ref)) return true;
    return false;
  }

  /* valid split boundaries i (s < i <= e): both halves keep ≥ 1 changed row */
  function splitPts(el, ref, h) {
    const pts = [];
    for (let i = h.s + 1; i <= h.e; i++)
      if (hasChanged(el, ref, h.s, i - 1) && hasChanged(el, ref, i, h.e)) pts.push(i);
    return pts;
  }

  function splitAt(el, ref, ctx, state, hunkIdx, i) {
    const list = R.effectiveHunks(el, ref, ctx, state);
    const parent = list[hunkIdx];
    if (!parent || !R.applySplit(el, ref, ctx, state, hunkIdx, i)) return false;
    // inherit the parent's explicit pick into both sub-hunks (fresh ones stay at default)
    const pk = R.hunkKey(el, parent);
    if (state.picks && state.picks[pk] !== undefined) {
      const list2 = R.effectiveHunks(el, ref, ctx, state);
      [list2[hunkIdx], list2[hunkIdx + 1]].forEach(h => {
        const k = R.hunkKey(el, h);
        if (state.picks[k] === undefined) state.picks[k] = state.picks[pk];
      });
    }
    return true;
  }

  /* ---------------- item stream with PARTITIONED hunk windows (fix #2) --------
     Like r4.buildItems, but consecutive hunk context windows are clamped to be
     DISJOINT: when two hunks' ±ctx windows would overlap (which happens exactly
     after a split), the shared boundary is placed at the midpoint of the
     overlap. Splitting [5..8] before line 7 with ctx=3 therefore renders
     HUNK 1 = lines …–6 and HUNK 2 = lines 7–… — each row appears under exactly
     one hunk, and each sub-hunk contains only its own changed rows (plus the
     context that fits on its outer side). */
  function buildItems5(el, opts, ref, state) {
    const items = [];
    const ctx = Math.max(0, state.context || 0);
    const cb = el.ctxBefore || [], ca = el.ctxAfter || [];
    const n = el.rows.length;

    const ctxAll = (list) => list.forEach(t => items.push({ k: "ctx", text: t }));

    if (!opts.fold) {
      ctxAll(cb);
      items.push({ k: "sep", label: "element begins — " + el.name });
      for (const rw of el.rows) items.push({ k: "row", row: rw });
      items.push({ k: "sep", label: "element ends" });
      ctxAll(ca);
      return items;
    }

    const spans = R.effectiveHunks(el, ref, ctx, state);

    if (cb.length > ctx) {
      const key = "above", count = cb.length - ctx;
      if (state.open.has(key)) for (let i = 0; i < count; i++) items.push({ k: "ctx", text: cb[i] });
      else items.push({ k: "collapse", key, count });
      for (let i = count; i < cb.length; i++) items.push({ k: "ctx", text: cb[i] });
    } else ctxAll(cb);

    items.push({ k: "sep", label: "element begins — " + el.name });

    /* No changed rows at all → show the whole element (no folding). */
    if (!spans.length) {
      for (const rw of el.rows) items.push({ k: "row", row: rw });
      items.push({ k: "sep", label: "element ends" });
      ctxAll(ca);
      return items;
    }

    /* natural ±ctx windows, then clamp consecutive overlaps to a shared boundary */
    const wins = spans.map(sp => ({ lo: Math.max(0, sp.s - ctx), hi: Math.min(n - 1, sp.e + ctx) }));
    for (let i = 1; i < wins.length; i++) {
      if (wins[i].lo <= wins[i - 1].hi) {
        const mid = Math.floor((wins[i - 1].hi + wins[i].lo) / 2);
        wins[i - 1].hi = mid;
        wins[i].lo = mid + 1;
      }
    }

    let prevHi = -1;
    spans.forEach((sp, i) => {
      const lo = wins[i].lo, hi = wins[i].hi;
      if (lo > prevHi + 1) {
        const key = "gap" + i, count = lo - (prevHi + 1);
        if (state.open.has(key)) for (let k = prevHi + 1; k < lo; k++) items.push({ k: "row", row: el.rows[k] });
        else items.push({ k: "collapse", key, count });
      }
      if (opts.hunkHeaders) items.push({ k: "hunkhdr", hnum: i + 1, lo, hi, sp: sp,
        changed: R.compactRows(R.changedRows(el, sp, ref)) });
      for (let k = lo; k <= hi; k++) items.push({ k: "row", row: el.rows[k] });
      if (hi > prevHi) prevHi = hi;
    });
    if (prevHi + 1 < n) {
      const key = "tail", count = n - (prevHi + 1);
      if (state.open.has(key)) for (let k = prevHi + 1; k < n; k++) items.push({ k: "row", row: el.rows[k] });
      else items.push({ k: "collapse", key, count });
    }

    items.push({ k: "sep", label: "element ends" });

    if (ca.length > ctx) {
      for (let i = 0; i < ctx; i++) items.push({ k: "ctx", text: ca[i] });
      const key = "below", count = ca.length - ctx;
      if (state.open.has(key)) for (let i = ctx; i < ca.length; i++) items.push({ k: "ctx", text: ca[i] });
      else items.push({ k: "collapse", key, count });
    } else ctxAll(ca);

    return items;
  }

  /* ---------------- merge product computation (R5-3) ---------------- */

  function firstPresent(row, el) {
    if (row.b !== null) return el.base[row.b];
    if (row.c !== null) return el.current[row.c];
    if (row.n !== null) return el.new[row.n];
    return "";
  }

  function hunkAt(el, ref, ctx, state, r) {
    const spans = R.effectiveHunks(el, ref, ctx, state);
    for (const h of spans) if (r >= h.s && r <= h.e) return h;
    return null;
  }

  /* One line of the composed merge product per aligned row — for EVERY class.
     kind:
       ctx        — neutral (identical / unchanged content)
       pick       — from a version (origin = 'base' | 'current' | 'new')
       user       — user-edited in the merge display (wins over everything; may be multi-line)
       unresolved — changed line inside a hunk with no pick yet (reference-side text, red ⚡)
       dropped    — not present in the result (struck-through ghost): absent from the
                    picked version, or the whole element is removed/excluded */
  function mergeLines(el, ref, state) {
    const ctx = Math.max(0, state.context || 0);
    const out = [];
    for (let r = 0; r < el.rows.length; r++) {
      const rw = el.rows[r];
      const editKey = el.id + ":" + r;

      /* user edits win over everything (decidable classes only) */
      if (isDecidable(el) && state.edits && state.edits[editKey] !== undefined) {
        out.push({ r, kind: "user", text: state.edits[editKey], origin: "user" });
        continue;
      }

      /* CONFLICT / GENERATED_UPDATED — per-hunk picks */
      if (isDecidable(el)) {
        /* "Remove from project" wins over content picks: the result is empty. */
        if (el.cls === "CONFLICT" && state.remove && state.remove[el.id]) {
          out.push({ r, kind: "dropped", text: firstPresent(rw, el), origin: null });
          continue;
        }
        const h = hunkAt(el, ref, ctx, state, r);
        if (!h || !R.isHunkRow(el, rw, ref)) {
          out.push({ r, kind: "ctx", text: firstPresent(rw, el), origin: null });
          continue;
        }
        const pick = pickFor(el, R.hunkKey(el, h), state);
        if (pick == null) {
          const ri = rw[R.RK[ref]];
          out.push({ r, kind: "unresolved", text: ri !== null ? el[ref][ri] : firstPresent(rw, el), origin: null });
          continue;
        }
        const pi = rw[R.RK[pick]];
        if (pi === null) out.push({ r, kind: "dropped", text: firstPresent(rw, el), origin: pick });
        else out.push({ r, kind: "pick", text: el[pick][pi], origin: pick });
        continue;
      }

      /* ADDED — the element enters the project with its NEW content */
      if (el.cls === "ADDED") {
        const t = rw.n !== null ? el.new[rw.n] : firstPresent(rw, el);
        const excluded = !!(state.exclude && state.exclude[el.id]);
        out.push(excluded
          ? { r, kind: "dropped", text: t, origin: "new" }
          : { r, kind: "pick", text: t, origin: "new" });
        continue;
      }

      /* REMOVED — the element leaves the project (CURRENT content is what's deleted) */
      if (el.cls === "REMOVED") {
        const t = rw.c !== null ? el.current[rw.c] : firstPresent(rw, el);
        const kept = !!(state.keep && state.keep[el.id]);
        out.push(kept
          ? { r, kind: "pick", text: t, origin: "current" }
          : { r, kind: "dropped", text: t, origin: "current" });
        continue;
      }

      /* USER_EDITED — keep the user's CURRENT edit by default; adopting NEW drops it */
      if (el.cls === "USER_EDITED") {
        const adoptNew = state.decision && state.decision[el.id] === "new";
        if (adoptNew) {
          out.push({ r, kind: "pick", text: rw.n !== null ? el.new[rw.n] : firstPresent(rw, el), origin: "new" });
        } else if (R.isHunkRow(el, rw, ref)) {
          out.push({ r, kind: "pick", text: rw.c !== null ? el.current[rw.c] : firstPresent(rw, el), origin: "current" });
        } else {
          out.push({ r, kind: "ctx", text: firstPresent(rw, el), origin: null });
        }
        continue;
      }

      /* USER_OWNED / UNCHANGED — a neutral copy of the element */
      out.push({ r, kind: "ctx", text: firstPresent(rw, el), origin: null });
    }
    return out;
  }

  function unresolvedCount(lines) {
    let n = 0;
    for (const l of lines) if (l.kind === "unresolved") n++;
    return n;
  }

  /* merge-pane header badge per class */
  function mergeBadge(el, lines, state) {
    const cls = el.cls;
    if (cls === "CONFLICT" || cls === "GENERATED_UPDATED") {
      if (cls === "CONFLICT" && state.remove && state.remove[el.id])
        return { css: "bad", text: "⌫ will be removed from project" };
      const unres = unresolvedCount(lines);
      return unres ? { css: "bad", text: "⚡ " + unres + " unresolved" } : { css: "ok", text: "✓ resolved" };
    }
    if (cls === "ADDED") return state.exclude && state.exclude[el.id]
      ? { css: "bad", text: "⌫ excluded — not in the result" }
      : { css: "ok", text: "✓ will be added to project" };
    if (cls === "REMOVED") return state.keep && state.keep[el.id]
      ? { css: "ok", text: "✓ kept in project" }
      : { css: "bad", text: "⌫ will be removed from project" };
    if (cls === "USER_EDITED") return state.decision && state.decision[el.id] === "new"
      ? { css: "warn", text: "→ adopting NEW — your edit is dropped" }
      : { css: "ok", text: "✓ keeping your edit" };
    if (cls === "USER_OWNED") return { css: "ok", text: "✓ yours — untouched by reimport" };
    return { css: "ok", text: "✓ unchanged" };
  }

  /* ---------------- context menu ---------------- */

  function hideMenu() { const m = document.querySelector(".ctxmenu"); if (m) m.remove(); }

  function showMenu(x, y, items) {
    hideMenu();
    const m = document.createElement("div"); m.className = "ctxmenu";
    for (const it of items) {
      const b = document.createElement("button");
      b.textContent = it.label;
      if (it.disabled) { b.disabled = true; if (it.hint) b.title = it.hint; }
      else b.onclick = () => { hideMenu(); it.action(); };
      m.appendChild(b);
    }
    document.body.appendChild(m);
    const rct = m.getBoundingClientRect();
    m.style.left = Math.max(4, Math.min(x, window.innerWidth - rct.width - 8)) + "px";
    m.style.top = Math.max(4, Math.min(y, window.innerHeight - rct.height - 8)) + "px";
  }
  document.addEventListener("click", hideMenu);

  /* right-click on a source row: split the hunk before/after that line.
     Numbers are canonical aligned row numbers (r+1) — exactly what the gutters show. */
  function rowMenu(el, ref, ctx, state, opts, r) {
    const spans = R.effectiveHunks(el, ref, ctx, state);
    let hi = -1;
    for (let i = 0; i < spans.length; i++) if (r >= spans[i].s && r <= spans[i].e) { hi = i; break; }
    if (hi < 0) return [{ label: "Not inside a change hunk", disabled: true, hint: "Only lines inside a hunk can be split" }];
    const h = spans[hi];
    const beforeOk = r > h.s && hasChanged(el, ref, h.s, r - 1) && hasChanged(el, ref, r, h.e);
    const afterOk = r < h.e && hasChanged(el, ref, h.s, r) && hasChanged(el, ref, r + 1, h.e);
    return [
      { label: "Split hunk before line " + (r + 1), disabled: !beforeOk,
        hint: beforeOk ? undefined : "Both halves must keep at least one changed line",
        action: () => { if (splitAt(el, ref, ctx, state, hi, r)) opts.rerender(); } },
      { label: "Split hunk after line " + (r + 1), disabled: !afterOk,
        hint: afterOk ? undefined : "Both halves must keep at least one changed line",
        action: () => { if (splitAt(el, ref, ctx, state, hi, r + 1)) opts.rerender(); } },
    ];
  }

  /* right-click on a merge-result line */
  function mergeMenu(el, state, opts, ml) {
    const editKey = el.id + ":" + ml.r;
    const edited = !!(state.edits && state.edits[editKey] !== undefined);
    return [
      { label: "Revert this line to the picked version", disabled: !edited,
        action: () => { if (state.edits) delete state.edits[editKey]; opts.rerender(); } },
      { label: "Copy line text", action: () => {
          try { navigator.clipboard.writeText(ml.text); R.toast("copied"); } catch (e) { /* file:// may block */ }
        } },
    ];
  }

  /* ---------------- merge-result line element ---------------- */

  function mlClass(ml) {
    if (ml.kind === "user") return "user";
    if (ml.kind === "unresolved") return "unresolved";
    if (ml.kind === "dropped") return "dropped";
    if (ml.kind === "ctx") return "ctx";
    return "from-" + ml.origin; // from-base / from-current / from-new
  }

  function makeMergeLine(el, ml, num, state, opts, editable) {
    const d = document.createElement("div");
    d.className = "ml " + mlClass(ml);
    d.dataset.row = String(ml.r);

    const gut = document.createElement("span"); gut.className = "gut";
    gut.textContent = num < 0 ? "·" : String(num); // dropped lines get no product number

    const tag = document.createElement("span"); tag.className = "otag";
    tag.textContent = ml.kind === "user" ? "✎"
      : ml.kind === "unresolved" ? "⚡"
      : ml.kind === "dropped" ? "—"
      : (ml.origin && ml.origin !== "ctx") ? ORIGIN_TAG[ml.origin] : "";

    const txt = document.createElement("span"); txt.className = "mtxt";
    txt.contentEditable = editable ? "true" : "false";
    txt.spellcheck = false;
    txt.textContent = ml.text;
    if (ml.kind === "dropped") txt.title = "Dropped — not present in the result";
    else if (ml.kind === "unresolved") txt.title = "Unresolved — pick a version for this hunk, or edit this line directly";

    if (editable) {
      /* live multi-line edit: store innerText (keeps \n from Enter) and restyle THIS
         line only — no rebuild, so the caret stays where it is. */
      txt.addEventListener("input", () => {
        const key = el.id + ":" + ml.r;
        if (!state.edits) state.edits = {};
        state.edits[key] = txt.innerText;
        d.className = "ml user";
        tag.textContent = "✎";
        /* live-update the merge badge + element status without rebuilding the body (caret-safe) */
        const mb = document.querySelector(".mpanel .mbadge");
        if (mb) {
          const b2 = mergeBadge(el, mergeLines(el, state.ref, state), state);
          mb.textContent = b2.text; mb.className = "mbadge " + b2.css;
        }
        const head = document.getElementById("head");
        if (head) header5(head, el, state, opts);
      });

      d.addEventListener("contextmenu", (ev) => {
        ev.preventDefault(); ev.stopPropagation();
        showMenu(ev.clientX, ev.clientY, mergeMenu(el, state, opts, ml));
      });
    }

    d.append(gut, tag, txt);
    return d;
  }

  /* render all merge lines into a host with product line numbering */
  function renderMergeLines(host, el, ref, state, opts) {
    host.innerHTML = "";
    const editable = isDecidable(el);
    const lines = mergeLines(el, ref, state);
    let num = 0;
    for (const ml of lines) {
      if (ml.kind !== "dropped") num++;
      host.appendChild(makeMergeLine(el, ml, ml.kind === "dropped" ? -1 : num, state, opts, editable));
    }
    return lines;
  }

  /* ---------------- hunk header: pick control + status pill (decidable only) ---- */

  function hunkHeaderEl(el, item, ref, ctx, state, opts) {
    const d = document.createElement("div"); d.className = "dhunkhdr";

    const t = document.createElement("span"); t.className = "hhtitle";
    t.innerHTML = 'HUNK <span class="hl">' + item.hnum + "</span> · shown " + (item.lo + 1) + "–" + (item.hi + 1)
      + " · changed " + item.changed;
    d.appendChild(t);

    if (!isDecidable(el)) return d; // other classes: informational header only

    /* split buttons — kept from round 4; right-click is the new precision path */
    const pts = splitPts(el, ref, item.sp);
    if (pts.length) {
      const sep = document.createElement("span"); sep.className = "hsep"; sep.textContent = "⎇ split before ";
      d.appendChild(sep);
      for (const i of pts) {
        const b = document.createElement("button"); b.className = "splitbtn"; b.textContent = String(i + 1);
        b.title = "Split this hunk into two: lines " + (item.sp.s + 1) + "–" + i + " and " + (i + 1) + "–" + (item.sp.e + 1);
        b.onclick = () => { if (splitAt(el, ref, ctx, state, item.hnum - 1, i)) opts.rerender(); };
        d.appendChild(b);
      }
    }

    const m = state.manual;
    if (m && m.el === el.id && m.ref === ref && m.ctx === ctx) {
      const rbtn = document.createElement("button"); rbtn.className = "splitbtn reset"; rbtn.textContent = "↺ reset";
      rbtn.title = "Restore the default hunk grouping for this element (picks are kept where their span still exists)";
      rbtn.onclick = () => { R.resetSplits(state); opts.rerender(); };
      d.appendChild(rbtn);
    }

    /* per-hunk version pick — the new decision control */
    const key = R.hunkKey(el, item.sp);
    const pick = pickFor(el, key, state);
    const seg = document.createElement("span"); seg.className = "pickseg";
    for (const side of ["base", "current", "new"]) {
      const b = document.createElement("button");
      b.textContent = side === "base" ? "BASE" : side === "current" ? "CUR" : "NEW";
      if (pick === side) b.classList.add("on");
      b.title = pick === side
        ? "This hunk is taken from " + PANE_LABEL[side] + " — click to clear the decision"
        : "Take this whole hunk from " + PANE_LABEL[side];
      b.onclick = () => { setPick(el, state, item.sp, pick === side ? null : side); opts.rerender(); };
      seg.appendChild(b);
    }
    d.appendChild(seg);

    const pill = document.createElement("span");
    if (pick) { pill.className = "hpill ok"; pill.textContent = "✓ from " + PANE_LABEL[pick]; }
    else { pill.className = "hpill bad"; pill.textContent = "⚡ unresolved"; }
    d.appendChild(pill);

    return d;
  }

  /* ---------------- toolbar (reference / context / style) ---------------- */

  function makeToolbar(el, state, opts) {
    const tb = document.createElement("div"); tb.className = "dtoolbar";
    const grp = (label, children) => {
      const g = document.createElement("span"); g.className = "group";
      const t = document.createElement("span"); t.className = "tlabel"; t.textContent = label;
      g.appendChild(t); children.forEach(c => g.appendChild(c)); tb.appendChild(g);
    };

    grp("Reference", [(function () {
      const sel = document.createElement("select");
      sel.innerHTML = '<option value="base">BASE (default)</option><option value="current">CURRENT</option><option value="new">NEW</option>';
      sel.value = state.ref;
      sel.onchange = () => { state.ref = sel.value; opts.rerender(); };
      return sel;
    })()]);

    grp("Context ±", [
      (function () { const b = document.createElement("button"); b.className = "btn small"; b.textContent = "−";
        b.onclick = () => { state.context = Math.min(10, Math.max(0, state.context - 1)); opts.rerender(); }; return b; })(),
      (function () { const s = document.createElement("span"); s.className = "dctxnum"; s.textContent = state.context; return s; })(),
      (function () { const b = document.createElement("button"); b.className = "btn small"; b.textContent = "+";
        b.onclick = () => { state.context = Math.min(10, Math.max(0, state.context + 1)); opts.rerender(); }; return b; })(),
    ]);

    grp("Style", [
      (function () { const b = document.createElement("button");
        b.className = "btn small" + (state.charMarks ? " on" : "");
        b.textContent = "changed chars: " + (state.charMarks ? "on" : "off");
        b.onclick = () => { state.charMarks = !state.charMarks; opts.rerender(); }; return b; })(),
      (function () { const b = document.createElement("button");
        b.className = "btn small" + (state.hue === "blue" ? " on" : "");
        b.textContent = "modified: " + state.hue;
        b.onclick = () => { state.hue = (state.hue === "blue" ? "purple" : "blue"); opts.rerender(); }; return b; })(),
    ]);

    /* legend — diff swatches + merge-origin swatches */
    const legend = document.createElement("span"); legend.className = "legend";
    legend.innerHTML =
      '<span class="li"><span class="sw ctx"></span>context</span>' +
      '<span class="li"><span class="sw add"></span>added</span>' +
      '<span class="li"><span class="sw del"></span>deleted</span>' +
      '<span class="li"><span class="sw mod' + (state.hue === "blue" ? " blue" : "") + '"></span>modified</span>' +
      '<span class="li msep">merge:</span>' +
      '<span class="li"><span class="sw" style="background:#f3f5f8;border-color:#64748b"></span>B = from BASE</span>' +
      '<span class="li"><span class="sw" style="background:#fff9eb;border-color:#d97706"></span>C = from CURRENT</span>' +
      '<span class="li"><span class="sw" style="background:#f5f1fd;border-color:#7c3aed"></span>N = from NEW</span>' +
      '<span class="li"><span class="sw" style="background:#fefce8;border-color:#ca8a04"></span>✎ your edit</span>' +
      '<span class="li"><span class="sw" style="background:#fef2f2;border-color:#ef4444"></span>⚡ unresolved</span>' +
      '<span class="li"><span class="sw" style="background:#f4f5f7;border-color:#c3c9d1"></span>— dropped / removed</span>';
    tb.appendChild(legend);

    return tb;
  }

  /* ---------------- note under the viewer ---------------- */

  function noteFor5(el, state) {
    const base = R.noteFor(el);
    switch (el.cls) {
      case "CONFLICT":
      case "GENERATED_UPDATED":
        return base + " — <b>right-click any line in a hunk</b> to split it there · each hunk header has a " +
          "<b>BASE / CUR / NEW</b> pick for which version feeds the merge result (click the active one to clear) · " +
          "the <b>MERGE RESULT</b> updates live: colored by origin, red ⚡ = unresolved, struck-through = dropped from " +
          "the picked version · click any merge line to edit it — gold ✎ = your edit wins over the pick (changing a " +
          "hunk's version clears edits inside that hunk), and <b>Enter adds a new line within the edit</b>";
      case "ADDED":
        return base + " — the <b>MERGE RESULT</b> shows the element as it will be added to the project" +
          (state.exclude && state.exclude[el.id] ? " (currently excluded — struck through)" : "");
      case "REMOVED":
        return base + " — the <b>MERGE RESULT</b> shows what will be removed from the project" +
          (state.keep && state.keep[el.id] ? " (currently kept — shown in full)" : " (struck-through lines are deleted)");
      case "USER_EDITED":
        return base + " — the <b>MERGE RESULT</b> keeps your CURRENT edit by default; [Adopt NEW] would drop it";
      case "USER_OWNED":
        return base + " — the <b>MERGE RESULT</b> is a copy of your element (nothing changes on apply)";
      default:
        return base + " — the <b>MERGE RESULT</b> duplicates the element (nothing changes on apply)";
    }
  }

  /* ---------------- element header with decision bar (all classes) ------------- */

  function header5(target, el, state, opts) {
    target.innerHTML = "";
    const head = document.createElement("div"); head.className = "head";
    const r1 = document.createElement("div"); r1.className = "hrow1";
    const t = document.createElement("span"); t.className = "htitle"; t.textContent = el.name;
    const chip = document.createElement("span");
    chip.className = "hchip chip " + R.CLS[el.cls].css; chip.textContent = R.CLS[el.cls].one;
    const reason = document.createElement("span"); reason.className = "hreason"; reason.textContent = el.reason;
    r1.append(t, chip, reason);
    if (el.assets.length) {
      const a = document.createElement("span"); a.className = "hassets";
      a.textContent = "▣ " + el.assets.length + " asset" + (el.assets.length > 1 ? "s" : "");
      r1.appendChild(a);
    }
    head.appendChild(r1);

    const bar = document.createElement("div"); bar.className = "dbar";
    const ref = state.ref, ctx = Math.max(0, state.context || 0);
    const lines = mergeLines(el, ref, state);
    const unres = unresolvedCount(lines);

    const btn = (label, active, title, onclick) => {
      const b = document.createElement("button");
      b.className = "btn" + (active ? " primary on" : "");
      b.textContent = label;
      if (title) b.title = title;
      b.onclick = onclick;
      bar.appendChild(b);
      return b;
    };

    let statText, statAct = true;
    if (isDecidable(el)) {
      /* bulk-pick actions replace the old [Adopt NEW] [Keep current] [Hand-merge…] */
      btn("Adopt NEW", false, "Set every hunk of this element to take its lines from NEW",
        () => { bulkPick(el, ref, ctx, state, "new"); opts.rerender(); });
      btn("Keep current", false, "Set every hunk of this element to take its lines from CURRENT",
        () => { bulkPick(el, ref, ctx, state, "current"); opts.rerender(); });

      if (el.cls === "CONFLICT") {
        const cb = document.createElement("label"); cb.className = "rmcb";
        cb.innerHTML = '<input type="checkbox"' + (state.remove && state.remove[el.id] ? " checked" : "") + "> Remove from project";
        cb.querySelector("input").onchange = (ev) => {
          if (!state.remove) state.remove = {};
          state.remove[el.id] = ev.target.checked;
          opts.rerender();
        };
        bar.appendChild(cb);
      }

      if (el.cls === "CONFLICT" && state.remove && state.remove[el.id]) { statText = "Decision: REMOVE from project"; statAct = false; }
      else if (unres) { statText = null; /* set as HTML below */ statAct = false; }
      else if (el.cls === "CONFLICT") statText = "✓ All lines resolved — the merge result is final";
      else statText = "✓ Adopting NEW by default — flip any hunk to BASE / CUR as needed";
    } else if (el.cls === "USER_EDITED") {
      const adoptNew = state.decision && state.decision[el.id] === "new";
      btn("Keep current", !adoptNew, "Keep your CURRENT edit in the project",
        () => { if (!state.decision) state.decision = {}; state.decision[el.id] = "current"; opts.rerender(); });
      btn("Adopt NEW", adoptNew, "Take this element from NEW — your edit is dropped",
        () => { if (!state.decision) state.decision = {}; state.decision[el.id] = "new"; opts.rerender(); });
      statText = adoptNew ? "⚠ Adopting NEW — your edit will be dropped" : "✓ Keeping current — your edit is preserved";
    } else if (el.cls === "ADDED") {
      const excluded = !!(state.exclude && state.exclude[el.id]);
      btn("Add to project", !excluded, "Include this element in the re-imported project",
        () => { if (!state.exclude) state.exclude = {}; state.exclude[el.id] = false; opts.rerender(); });
      btn("Exclude", excluded, "Leave this element out of the project",
        () => { if (!state.exclude) state.exclude = {}; state.exclude[el.id] = true; opts.rerender(); });
      statText = excluded ? "⌫ Excluded from the project" : "✓ Adding to project (default)";
    } else if (el.cls === "REMOVED") {
      const kept = !!(state.keep && state.keep[el.id]);
      btn("Remove from project", !kept, "Delete this element from the project (the new run dropped it)",
        () => { if (!state.keep) state.keep = {}; state.keep[el.id] = false; opts.rerender(); });
      btn("Keep in project", kept, "Preserve this element even though the new run dropped it",
        () => { if (!state.keep) state.keep = {}; state.keep[el.id] = true; opts.rerender(); });
      statText = kept ? "✓ Kept in the project" : "⌫ Removing from project (default)";
    } else if (el.cls === "USER_OWNED") {
      statText = "Decision: none — your element, display only";
    } else {
      statText = "Decision: none — identical in all three runs";
    }

    const stat = document.createElement("span"); stat.className = "dstat" + (statAct ? " act" : "");
    if (el.cls === "CONFLICT" && unres && !(state.remove && state.remove[el.id]))
      stat.innerHTML = "⚡ <b>" + unres + "</b> unresolved line" + (unres > 1 ? "s" : "") +
        " — pick a version per hunk, or edit the merge result directly";
    else stat.textContent = statText;
    bar.appendChild(stat);

    head.appendChild(bar);
    target.appendChild(head);
  }

  /* ---------------- the full element view (all classes) ---------------- */

  function renderElement(container, el, opts, state) {
    container.innerHTML = "";
    const ref = state.ref;
    const ctx = Math.max(0, state.context || 0);
    const editable = isDecidable(el);
    const lines = mergeLines(el, ref, state);
    const badge = mergeBadge(el, lines, state);

    const wrap = document.createElement("div"); wrap.className = "dwrap";
    wrap.appendChild(makeToolbar(el, state, opts));

    /* ---- source viewer (3 panes) ---- */
    const ph = document.createElement("div");
    ph.className = "dpanes-head h3";
    for (const pane of R.PANES) {
      const cell = document.createElement("div"); cell.className = "dph";
      cell.innerHTML = (pane === ref ? '<span class="ref">REF</span>' : "") + PANE_LABEL[pane] +
        '<span class="pn">' + el[pane].length + " lines</span>";
      ph.appendChild(cell);
    }

    const grid = document.createElement("div");
    grid.className = "dgrid dgrid-3" + (state.hue === "blue" ? " hue-blue" : "");
    const idxOf = new Map(); el.rows.forEach((rw, i) => idxOf.set(rw, i));

    for (const it of buildItems5(el, { fold: true, hunkHeaders: true }, ref, state)) {
      if (it.k === "sep") {
        const d = document.createElement("div"); d.className = "dsep";
        const l = document.createElement("span"); l.className = "seplbl"; l.textContent = it.label;
        d.appendChild(l); grid.appendChild(d); continue;
      }
      if (it.k === "hunkhdr") { grid.appendChild(hunkHeaderEl(el, it, ref, ctx, state, opts)); continue; }
      if (it.k === "collapse") {
        const d = document.createElement("div"); d.className = "dcollapse";
        d.title = "Click to reveal " + it.count + " hidden line" + (it.count > 1 ? "s" : "");
        const plus = document.createElement("span"); plus.className = "plus"; plus.textContent = "+" + it.count;
        const rule = document.createElement("span"); rule.className = "rule";
        const txt = document.createElement("span"); txt.className = "dctxt";
        txt.textContent = it.count + " hidden line" + (it.count > 1 ? "s" : "") + " — click to reveal";
        d.append(plus, rule, txt);
        d.onclick = () => { state.open.has(it.key) ? state.open.delete(it.key) : state.open.add(it.key); opts.rerender(); };
        grid.appendChild(d); continue;
      }
      if (it.k === "ctx") {
        const d = document.createElement("div"); d.className = "drow";
        for (const pane of R.PANES) {
          const cell = document.createElement("div"); cell.className = "dcell ctxcell";
          const gut = document.createElement("span"); gut.className = "gut"; gut.textContent = "·"; // file context: no element line number
          const txt = document.createElement("span"); txt.className = "txt"; txt.textContent = it.text;
          cell.append(gut, txt); d.appendChild(cell);
        }
        grid.appendChild(d); continue;
      }

      /* item.k === "row" — three source cells.
         Gutter = canonical aligned row number (r+1): stable under Context ± and
         identical to the numbers used by hunk headers, split buttons and menus. */
      const r = idxOf.get(it.row);
      const d = document.createElement("div"); d.className = "drow"; d.dataset.row = String(r);
      for (const pane of R.PANES) {
        const st = R.cellState(el, it.row, pane, ref);
        const cell = document.createElement("div");
        const gut = document.createElement("span"); gut.className = "gut";
        const txt = document.createElement("span"); txt.className = "txt";
        if (st === "gap") {
          cell.className = "dcell gap"; gut.textContent = "·"; txt.textContent = "";
        } else {
          gut.textContent = r + 1; // canonical aligned row number, every pane
          const pi = it.row[R.RK[pane]];
          if (st === "del") {
            /* pane dropped the reference's line → ghost the reference text */
            cell.className = "dcell del";
            const ri = it.row[R.RK[ref]];
            txt.textContent = el[ref][ri];
          } else if (st === "add") {
            cell.className = "dcell add";
            txt.innerHTML = state.charMarks ? R.cellText("", el[pane][pi]) : R.esc(el[pane][pi]);
          } else if (st === "mod") {
            cell.className = "dcell mod" + (el.cls === "CONFLICT" ? " conflict" : "");
            const rt = (it.row[R.RK[ref]] !== null) ? el[ref][it.row[R.RK[ref]]] : "";
            txt.innerHTML = state.charMarks ? R.cellText(rt, el[pane][pi]) : R.esc(el[pane][pi]);
          } else {
            cell.className = "dcell ctx";
            txt.textContent = el[pane][pi];
          }
        }
        cell.append(gut, txt); d.appendChild(cell);
      }

      /* R5-1: right-click any source cell of this row → split menu (decidable classes only) */
      if (editable) {
        d.addEventListener("contextmenu", (ev) => {
          ev.preventDefault(); ev.stopPropagation();
          showMenu(ev.clientX, ev.clientY, rowMenu(el, ref, ctx, state, opts, r));
        });
      }

      grid.appendChild(d);
    }

    const srcWrap = document.createElement("div"); srcWrap.className = "vwrap";
    srcWrap.append(ph, grid);

    /* ---- the MERGE RESULT pane — always visible, ALWAYS the complete product
       document (independent scroll; not clipped by source folding) ---- */
    const mp = document.createElement("div"); mp.className = "mpanel" + (opts.layout === "pane4" ? " mpanel-side" : "");
    const mh = document.createElement("div"); mh.className = "mhead";
    mh.innerHTML = 'MERGE RESULT' +
      '<span class="mbadge ' + badge.css + '" title="What applying the current decisions will write into the project">' + badge.text + "</span>" +
      '<span class="mhint">' + (editable
        ? "click a line to edit it · Enter adds a new line within the edit · right-click for revert/copy"
        : "read-only preview of what applying will produce") + "</span>";
    const mb = document.createElement("div"); mb.className = "mbody";
    renderMergeLines(mb, el, ref, state, opts);
    mp.append(mh, mb);

    if (opts.layout === "pane4") {
      /* variant A: source viewer on the left, full-height MERGE pane on the right */
      const hs = document.createElement("div"); hs.className = "hsplit";
      const handle = document.createElement("div"); handle.className = "vhandle";
      handle.title = "Drag to resize the merge panel";

      if (state._mergePanelW) { mp.style.flex = "none"; mp.style.width = state._mergePanelW + "px"; }

      handle.addEventListener("mousedown", (ev) => {
        ev.preventDefault();
        const startX = ev.clientX;
        let startW = mp.offsetWidth || 380;
        if (!state._mergePanelW) state._mergePanelW = startW; else startW = state._mergePanelW;
        const move = (e2) => {
          const w = Math.max(260, Math.min(startW + (startX - e2.clientX), hs.clientWidth * 0.7));
          state._mergePanelW = w;
          mp.style.flex = "none"; mp.style.width = w + "px";
        };
        const up = () => { document.removeEventListener("mousemove", move); document.removeEventListener("mouseup", up); };
        document.addEventListener("mousemove", move); document.addEventListener("mouseup", up);
      });

      hs.append(srcWrap, handle, mp);
      wrap.appendChild(hs);
    } else {
      /* variant B: viewer on top, resizable merge panel below */
      const vs = document.createElement("div"); vs.className = "vsplit";
      const handle = document.createElement("div"); handle.className = "handle";
      handle.title = "Drag to resize the merge panel";

      if (state._mergePanelH) { mp.style.flex = "none"; mp.style.height = state._mergePanelH + "px"; }

      handle.addEventListener("mousedown", (ev) => {
        ev.preventDefault();
        const startY = ev.clientY;
        let startH = mp.offsetHeight || 260;
        if (!state._mergePanelH) state._mergePanelH = startH; else startH = state._mergePanelH;
        const move = (e2) => {
          const h = Math.max(110, Math.min(startH + (startY - e2.clientY), vs.clientHeight - 150));
          state._mergePanelH = h;
          mp.style.flex = "none"; mp.style.height = h + "px";
        };
        const up = () => { document.removeEventListener("mousemove", move); document.removeEventListener("mouseup", up); };
        document.addEventListener("mousemove", move); document.addEventListener("mouseup", up);
      });

      vs.append(srcWrap, handle, mp);
      wrap.appendChild(vs);
    }

    /* ---- note ---- */
    const note = document.createElement("div"); note.className = "dnote";
    note.innerHTML = noteFor5(el, state);
    wrap.appendChild(note);

    container.appendChild(wrap);
  }

  window.r5 = {
    E8, PANE_LABEL, ORIGIN_TAG, isDecidable, buildItems5,
    pickFor, setPick, bulkPick, splitPts, splitAt, hasChanged,
    mergeLines, unresolvedCount, mergeBadge, renderMergeLines, makeMergeLine, mlClass,
    hunkHeaderEl, makeToolbar, noteFor5, header5, renderElement,
  };

})();
