# CAS Index 4 — attached clothing rows and native UI

This supersedes the rejected-layout experiment in `15_CAS_ROW_REUSE_WAVE4.md`.
The switch stays opt-in. The old wave4A/B measurements are a baseline for a
different implementation. They cannot measure this change.

## What the captures establish

Both runs covered five switches, 20 row callbacks, 16 parts and 54 presets.
The supplied aggregate for PopulateGrid was 2,372–3,530 ms. The reported
inclusive ranges were 1,095–1,248 ms for AddItem (36), 546–621 ms for
LoadLayout (34), 350–400 ms for Clear (31), and a 339 ms CreateGridItems
baseline (35) with an isolated 573 ms PartDataGetPreset spike. Do not add
the nested preset sample to its parent or mix extrema from different runs.
The reported ~98% attribution needs the paired raw samples to recompute.

A row callback is not necessarily an insertion. Check probe 36's own count
before dividing by 20. An empty featured list consumes one callback and a
layout in stock code but adds no cell. Clear operates on the previous grid,
including deferred rows. Its denominator is not four. The synchronous probes
do not cover all work until the grid finishes populating.

## Managed call chain

Paths below are relative to `decompiled/cs/UI/Sims3/UI/`.

* `CAS/CASClothingCategory.cs:1083–1124,1267–1370` builds an ArrayList.
  Standard clothing can prepend an empty List<object>. Accessories prepend
  only actual offers. PopulateGrid clears before the career check, resets
  focus, preset and buttons, then requests a stride of three.
* `ItemGrid.cs:1436–1514` uses an inclusive countdown. Four successful
  callbacks can run inline. A rejected part does not decrement it. A null
  callback signals completion. Subsequent ticks own the remaining enumerator.
* `ItemGrid.cs:1568–1616` checks placement, grows the grid and sets the row
  height at a row boundary, hides the incoming window, calls SetCellWindow
  and writes the cell tag. Refresh and UpdateScrollbar are already deferred
  while mPopulating is true. There is no explicit full managed rebuild or
  direct AddChild here. `UIManager.cs:1030–1051` can run Init on attachment.
  `CAS/CASClothingRow.cs:260–291` locates controls, registers handlers,
  captures positions and performs the first PopulateGrid(true). The latter
  includes setting images and selection. A synchronous attach can charge
  that work to 36. The probes cannot separate it from native placement.
* `UIManager.cs:303–306` wraps a new layout handle.
  `Layout.cs:23–26` resolves the exported window separately, outside 34.
  `ItemGrid.cs:1716–1753` aborts pending work, scans used cells, clears
  tooltip callbacks and tags, clears native cells and resets scroll state.
  Clear() passes false for forcing DisposeOnDetach. The existing flag,
  registration and control type determine actual cleanup in
  `UIManager.cs:1070–1105`. A guaranteed DestroyWindow per cell or a GC
  pause cannot be inferred from 31.

## Native trace, TS3W 1.67 only

Read-only PE analysis, preferred image base 0x00400000. SHA-256
`10B2423E2368E161774462B0EF1960231AD0AF298D564A7BB6A6E78C5E880609`.
All numbers in the following trace are hexadecimal virtual addresses or
byte offsets unless marked decimal. No offsets are used by the patch.

The adjacent-pointer heuristic in `re_ghidra/ts3_mono_bridge.json` is
misleading here. Compare the pointer pairs starting at 01161D90 with
`decompiled/cs/ScriptCore/ScriptCore/UIManager.cs:31–37,249,406–408,766`.
The function precedes the string pointer. GridGenericImpl's name at
0100FBD4 is referenced at 01161FE4. The word at 01161FE0 is 0077C030.
The following function 0077CA20 bounds its selector at 0A at 0077CA83.
It cannot dispatch decimal IDs 13 and 15 from `Grid.cs:65–116,817–890`.

1. 0077C030 validates the handle and queries interface AF1EE902 via
   virtual +0C. The selector is decremented and bounded at 0077C08C,
   with jump table 0077C950. The implementation at 005237C0 compares
   that interface ID and returns this+250. At 0052B301–0052B30E the
   primary table is 00FBD3F8 and the subobject table is 00FBD078.
   The former's +0C points back to 005237C0. This identifies a concrete
   implementation without assuming every mod supplies the same table.
2. SetCellWindow (15 decimal) enters 0077C282, resolves the child handle,
   converts the stretch argument and calls slot +1EC at 0077C2FE.
   00FBD264 points to 00531390. The non-null path includes conditional
   storage creation (004E3F90 at 005314D7), a call on the +130 member
   at 0053154D and a call on the containing object to 00529ED0 at
   00531569. Only then does 0053156E check byte +08 of the grid interface.
   When clear, a +74 virtual call takes 8 and 1, then the byte is set.
   This is consistent with coalescing a notification. It is not evidence
   of a public layout lock. Forcing it cannot bypass the preceding work.
3. ClearAllCells (13 decimal) enters 0077C219, slot +1A0 at 0077C223
   resolves to 005253C0. It queries bounds (+F8), computes inclusive
   dimensions and calls +19C at 00525416. The target 005252C0 contains
   nested loops (back edges 00525383 and 00525392) calling +198 at
   0052537C for individual cells. That resolves to 0052ABB0, including
   conditional cleanup at 0052ACAB and another +08 check at 0052ACDF.
   Bulk clear therefore includes per-cell work even below the managed scan.
4. LoadLayoutImpl's name at 0100ECEC is referenced at 01161DB4. The
   preceding pointer is 00782BC0. The path requests C0 bytes at 00782C0A,
   calls 007E7B30, 007E91D0 and 007E7C30, computes a pointer count from
   +64/+68 and calls 0069DB60 at 00782C6F. The loop at 00782C98–00782CC9
   queries 03F29FC8 on non-null entries and invokes virtual methods.
   This is real per-load construction and traversal. The disassembly
   does not identify a cache miss, XML parse, disk wait or fixed child count.

No evidence supports patching a global dirty byte, suppressing events,
forcing visibility, or bypassing disposal. No native hook was installed.
To partition the remaining cost, time the existing CAS AddItem call's
row-count write, height setter and SetCellWindow separately, and bracket
OnCustomAttach/Init within that scope. Time ClearAllCells separately from
the managed scan. Use inclusive and exclusive totals and resolve the
interface again before any 1.69 native investigation.

## Attached prefix

`clothingRowReuse` defaults to false in revision 4. The category owns only
a Sim identity, a hot flag and an insertion cursor, all instance fields
marked Persistable(false). There is no TLS, detached pool or retained Layout.
The template in AttachedRows.cs is rebound to UI.dll and mscorlib by
AttachedRowEmitter.cs. No template assembly is needed in the game.

* First population, changed Sim, career, active filtering,
  fewer than four inputs, unsupported grid geometry, temporary
  grid entry, too few attached rows, moving/hovered/disposed controls or
  different controllers take the original path. Unload drops the Sim marker.
  Stock ownership and Dispose remain in place.
* Keep three part rows after an empty Store prefix, otherwise four. The
  empty prefix preserves the filter indicator from
  `CatalogProductFilter.cs:584–589` and still counts as one success.
  A nonempty Store prefix now keeps four slots. Slot zero receives a
  fresh Store layout via the temporary-entry replacement branch of
  ItemGrid.AddItem (1595-1607), then the last row index returns to three.
  The other three attached rows are rebound. A previous Store window cannot
  become a clothing row. CASClothingRow.cs:771-784 queues a purchase against
  the window and reads its tag later. Rebinding it to a different offer or
  appending handlers from lines 932-940 would be unsafe.
  Cancel deferred work, clear selection, remove excess cells from the end,
  reset the vertical scroll and preserve the attached prefix. This is
  **bounded reuse**, not virtualization. Deferred tail rows are recreated.
  A long tail can offset the benefit through individual ClearCell calls.
* The original category body still resets buttons and focus. The hot
  callback gets the existing cell, clears glow, temp/target state, tags,
  tooltips, overlays and image bindings, releases previous thumbnails and
  runs the original part/controller assignment and CreateGridItems(true).
  PopulateGrid(true) repaints without running Init twice. The three
  selection branches use the insertion cursor instead of final grid Count.
  See `CAS/CASClothingRow.cs:293–366,914–1024,1139–1215` and the attached
  update precedent in `CAS/CASClothingCategory.cs:953`.
* A rejected part changes the success count. Abort the hot batch, restore
  accessory selection, roll back appended presets and replay cold once.
  The cold call is outside the catch. External callback side effects are
  not transactional. Reentrant mods and native faults need live validation.
  IL layout mismatch skips reuse in ordinary mode and fails strict mode.

## Follow-up on the first attached A/B

The 14:55:14 A and 15:01:59 B hotspots exports both show five clears,
20 loads, 20 insertions and 16 SetCASPart calls. In the matching IL,
AddGridItem branches past the Store insertion at instruction 165 if the
result count is zero. The extra four insertions are consistent with four
nonempty Store rows. The previous prefix test rejected those inputs. The
aggregate cannot identify the first failed guard on each switch.

ItemGrid.cs:1436-1557 and the old B image (manifest cbf0f2f7...) show that
BeginPopulating resets mPopulating at IL_00c4 before it subscribes for
deferred work. OnPopulateTick sets it at IL_0014 and resets at IL_0076.
AbortPopulating removes Tick at IL_0015 and clears the enumerator and
callback at IL_001c/0023. It cannot unwind a live loop. Cancel pending ticks
before testing geometry and row state. Keep the active-callback exclusion,
also needed during the grid rebuild at ItemGrid.cs:1069-1100.

With timing and reuse enabled, one zero-duration count sample per attempt
goes through EmitProfileSample. IDs 5500-5519 encode RowOutcome in
AttachedRows.cs. They require no manifest probes, managed allocation or disk
writes on the game thread. The wrapper reads the full hotspots CSV, since
top-N reports can omit zero-duration samples. A hit means the hot call
returned, even if slot zero required one Store insertion. A replay means
the attempted hot path threw and the category retried cold. Missing counters
are not a measured zero. For an existing new-format export run
`powershell -ExecutionPolicy Bypass -File tools/show_cas_rows.ps1 -Hotspots <path>`.
The first switch is expected to be cold. Compare the sum of hits and misses
with probe 28 and check Store prices, tooltips, selection and scrolling live.
No live gain has been measured for this revision.

## Reproduction

Build CoreBridge.Patcher and Companion64 in Release. Run
`powershell -ExecutionPolicy Bypass -File tools/stage_cas_index.ps1`.
The flat plans share Waves 1–3, SimFluidity and probes 1–54. Only B enables
attached reuse. The build identity participates in planVersion and launch
uses separate cache-attached-A/B directories.

Run `powershell -ExecutionPolicy Bypass -File tools/run_cas_rows.ps1 -Case A`.
Use the benchmark profile, same Sim, catalog, sort, camera and category order.
Press Enter after the last grid settles. Close the game and repeat with B.
The wrapper starts its own local collector and exports under
`build/cas-dev/benchmark/reports`. CollectorOnly is a synthetic smoke test.
Compare summary JSON with tools/compare_cas_ab.py and inspect hotspots CSV.
Match switches and actual parts. On eligible hits 31/34/36 should fall,
35 remains for real parts, and 28 includes repaint and trimming. Also compare
time to the last visible row, selection after scrolling, accessory removal,
custom presets, Store offers, career, undo, Sim changes and exit/re-entry.
Check memory over repeated cycles. A lower call count alone is not a speedup.
