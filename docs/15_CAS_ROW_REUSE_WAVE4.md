> **Superseded:** This earlier rejected-layout experiment was replaced by [15 · Attached clothing rows and native UI](15_CAS_ROW_REUSE_AND_NATIVE_UI_RE.md). Kept for historical reference.

# CAS Index revision 4 — clothing row lifetime

## Decision

Keep attached rows under EA ownership. The opt-in `clothingRowReuse` switch borrows one **rejected, uninitialized** row within a single synchronous clothing batch. It avoids the next layout load and export lookup when filtering would otherwise discard that row. It does not remove any successful insertion, skip a preset scan or retain a window between category changes.

This distinction matters for the reported benchmark. If every loaded row was inserted, there was no reuse opportunity. The extra checks and one two-element array per initial batch could cost time. Leave the switch off by default until a filtered run demonstrates a net benefit.

## Wave 3 measurements

User-reported live totals in ms, after removal of the Mono thread-static counter. No crashes reported. Each run had six category switches, 24 rows and 83 visible-part queries. Both preset switches changed in the old comparison, so individual causality remains unproven.

| Probe | Operation | A | B |
|---|---|---:|---:|
| 28 | PopulateGrid | 1923.6 | 2979.3 |
| 36 | AddItem | 820.3 | 1475.1 |
| 34 | LoadLayout | 492.0 | 732.1 |
| 31 | Clear | 351.1 | 473.5 |
| 35 | CreateGridItems | 227.7 | 277.6 |
| 41 | ObjectMatchesFilter | 43.0 | 4.3 |

31 + 34 + 35 + 36 sum to 1891.1 ms (98.3%) and 2958.3 ms (99.3%). Probe 41 sits inside row creation. Adding it again would double-count. Faster filter calls coincided with slower overall switches. These timings include callbacks and native work. They do not identify disk reads, GPU work or the time spent in any single native function.

## Ownership audit

Paths below are relative to `decompiled/cs/UI/Sims3/UI/`.

- `CAS/CASClothingCategory.cs:205–226, 465–544, 1083–1124, 1262–1374`. Unload disconnects callbacks and shuts down the category layout. Loading assembles parts and featured lists. Population clears first, including the career early return, then resets focus, buttons and selection. An ordinary part only consumes a successful slot when it produced items. A Store list can consume a slot without insertion. Accessory selection depends on the worn part and previous accessory type.
- `ItemGrid.cs:1436–1555, 1568–1617`. Stride 3 allows four successes because the counter includes zero. Rejected parts can extend that scan. AddItem grows the grid, sets cell size, hides and attaches the window and writes its tag. The existing population flag already batches refresh. Later ticks run a separate callback loop.
- `ItemGrid.cs:1716–1753, 1952–1967`, `Grid.cs:370–380, 829–836, 885–889, 950–954`. Clear aborts pending ticks, clears callbacks and tags, calls native cell clearing, resets counts and scroll state. The no-argument overload passes false. It does not guarantee disposal or preservation of every cell. Grid property setters and cell operations cross the UI bridge.
- `UIManager.cs:303–305, 1029–1049, 1085–1105, 1124–1155, 1169–1194, 1385–1391, 1471–1474`. LoadLayout returns a new wrapper around a native handle. No proof of a disk reload per call. Attachment can initialize the control. Detachment can unregister handlers and conditionally dispose it. The managed instance pools do not list CASClothingRow. Caching Layout across calls would share a handle, not instantiate a fresh control tree.
- `Layout.cs:15–46`, `WindowBase.cs:334–346, 462–480, 634, 1461–1486`. Layout finalization destroys its handle. Window disposal destroys a native window and clears the handle. Neither contract makes a detached row safe to transplant.
- `CAS/CASClothingRow.cs:260–332, 337–405, 905–1021, 1036–1140, 1188–1213`. Init wires focus, wheel, click and fade events. Store cells also bind purchase, tooltip and focus handlers. Dispose releases thumbnails. CreateGridItems clears the collection without doing that teardown. Temporary slots, wardrobe icons, animation, offset and selection are independent state. A default preset can set selection before being rejected. Equal row counts alone do not justify recycling.

## Patch contract

1. Match the original category, callback, row builder, preset, property accessors and grid method before editing. Revision 4 uses the existing clothing-only copy of BeginPopulating even with timing off. Shared ItemGrid and OnPopulateTick remain stock. Unexpected layouts reject this optimization independently. Strict mode rejects the plan.
2. Keep a local pair of references to Layout and CASClothingRow. Pass it only to the original delegate for ordinary CASPart values. The grid's stored context stays unchanged. A replaced callback, Store item, completion callback and deferred tick receive their usual context.
3. Only the zero-count branch with SelectedItem equal to -1 can return a candidate. It has no accepted thumbnails or temporary preset. Consume the candidate before binding. Missing layout, disposed window or InitCalled takes the ordinary allocation path. The existing code sets EP5 mode, part and controller and runs creation, filtering, selection and insertion unchanged.
4. There is no pool field, serialized data, thread static, detach override or cleanup hook. The local dies on return or unwind. No candidate crosses into a later batch, Sim or CAS session. A native exception still propagates as in stock. Replaying a partly executed callback could duplicate side effects. No recovery from native access violations is claimed.

## Validation and live protocol

The verifier checks the local slot, original shared methods, layout and insertion sites, selection writes and absence of injected thread statics. A modified CreateGridItems fixture tests independent fallback and strict rejection. Equivalence tests cover 10,000 modeled batches and execute the emitted take/return branches with managed window stand-ins. They cannot certify native lifetime, tooltip rendering or event delivery.

Run `tools/stage_cas_index.ps1 -Launch A`, close the game, then repeat with `-Launch B`. Both plans enable Waves 1–3 and probes 1–54. Only B enables clothingRowReuse. Repeat in reverse order with the same save, worn design, CC and filters.

- First repeat the six unfiltered switches as a negative control. Then use restrictive content filters with consecutive rejected parts. Record calls as well as elapsed times. Successful reuse should lower 34 and 51 counts relative to 35 while preserving 36 counts, row order, Store entries and selections.
- Compare total 28 and 26 per matched switch, including warm and cold runs separately. Check empty results, temporary and accessory presets, scrolling, rapid switches before population finishes, career mode, Sim changes and close/reopen. Stop on any stale image, event duplication, missing row or exception.
- If no rejected candidates occur or overall timing regresses, keep the option disabled. A new live measurement is required before claiming a speedup.
