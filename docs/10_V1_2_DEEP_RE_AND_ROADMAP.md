# SimFluidity v1.2 performance audit and CoreBridge roadmap

## Decision

Start with nested timing, outdoor environment scoring and overdue alarms. The first two algorithms below eliminate identifiable work. No v1.2 speedup has been measured. All eight candidates stay off until their own counters justify a trial. No game DLL, production source, profile or save was changed for this audit.

The input is the supplied three-minute Speed 3 run on Isla Paradiso with v1.1, ErrorTrap, Overwatch and MasterController. The repository's reports do not contain a matching raw trace. The source establishes possible paths, not the stack at a particular spike. The local executable is Steam 1.67.2.024037. [The v1.1 audit](09_V1_1_MODULARIZATION_AND_169_NRAAS.md) covers the separate P169 ScriptCore fixture. Live 1.69 remains open.

### Reading the measurements

| Reported scope | Supplied observation | What needs separating |
| --- | --- | --- |
| Autonomy.Update | 97,589 ms / 2,459 calls, 39.69 ms mean, 5,782.5 ms max | Work before and after suspension, manager callbacks and event cascades. The maximum alone is 5.93% of this total. |
| SimUpdate.Simulate | 94,668 ms / 117,332 iterations, 113,177 tagged LowLOD | 96.46% of samples bear that tag. The mean over both tags is 0.807 ms. Neither value measures the LowLOD share of CPU. |
| Plan, ReplanFromPoint, PlanFromPoint | About 69,057 ms combined, respective means 38.99, 152.41 and 59.69 ms. 317 failures, 27.4% reported | Distinguish real native attempts, preflight aborts, callback recursion and final results. The supplied aggregates do not specify the denominator by route type. |
| Houseboat check | 12,370 ms, 11.11 ms mean, 586.9 ms max | It runs inside post-plan and can call more planners. |
| AlarmManager.Simulate | 9,621 ms / 296,067 calls, 2,799 ms max | 0.0325 ms mean. One sample accounts for 29.1% of the total. Count actual dispatches separately from empty polls. |
| Object and global queries | About 9,236 ms / over 77,000 calls | Split by caller, overload, type and returned length. |
| EventTracker.ProcessEvent | 5,318 ms / 19,960 calls, 198.4 ms max | Nested events, listener time and the subsequent dream update drain overlap. |
| Lot reactions and pulses | 7,561 ms / about 65,000 calls | Parent and child times can overlap. Separate population refresh from processing an existing batch. |

These are inclusive elapsed intervals. Do not sum rows or infer render FPS from them. The loop sampler ends an interval before each directly instrumented sleep and restarts after resumption. A sleep inside a callee can still inflate the parent. The LOD tag reads cached state. See `src/CoreBridge.Patcher/MethodInstrumenter.cs` lines 54–119, 182–318 and the game paths below.

**Memory correction.** 493 MB divided by 180 seconds is 2.74 MB/s in the same units. 1.04 MB/s would imply about 474 seconds. Reconcile the time window, counter reset and units before reporting a rate. The companion sums positive changes between samples of used Mono memory (`src/Companion64/Telemetry/TelemetryAggregator.cs` 363–378, 410–413). Allocation and reclamation between samples can cancel. This counter cannot identify the allocator, collection duration or cause of a freeze. There is no proof here of a collection on the worst frame.

## Ranked experiments

Paths below are relative to `decompiled/cs/`. **G** = `Sims3GameplaySystems/Sims3/Gameplay/`, **S** = `ScriptCore/ScriptCore/`, **I** = `SimIFace/Sims3/SimIFace/`, **U** = `UI/Sims3/UI/`. Line numbers refer to the local decompilation. These are source anchors, not portable IL offsets. Ranking reflects removable work and evidence. Impact is conditional on the distribution in a live trace.

| Rank | Candidate | Potential / risk | Verified mechanism and source |
| --- | --- | --- | --- |
| 1 | Bound environment scoring and skip an unused lot scan | High on dense outdoor lots / medium | G Actors/SimUpdate.cs 361–411, 444–515. G Core/LotManager.cs 2342–2355. All lots scanned, repeated tree scores expanded and sorted. |
| 2 | Advance overdue repeating alarms arithmetically | High tail only on large overdue gaps / low for valid periods | G Utilities/AlarmManager.cs 543–585. G Utilities/SimClock.cs 160–184. One addition per missed period before dispatch. |
| 3 | Short-circuit rejected reaction visibility tests | High on crowded, partitioned lots / medium to high | G Autonomy/ReactionBroadcaster.cs 422–447. G Actors/Sim.cs 56285–56316. Both visibility predicates can execute after room rejection. |
| 4 | Avoid repeated houseboat jig queries during nested plans | Potentially high in recursive traffic / medium, conditional | G Actors/SimRoutingComponent.cs 2342–2426, 2637–2651. G Core/Lot.cs 9525–9533. A lookup materializes an array before duplicate rejection. |
| 5 | Keep motive snapshots but reuse their storage | Allocation pressure on admitted updates / medium | G Autonomy/Motives.cs 320, 642–666. Fresh list across a yielding loop. |
| 6 | Scale the decision-local interaction table | High only for long collision chains / medium | G Autonomy/Autonomy.cs 65–146, 1326–1349, 1370–1380. Fixed 109 buckets, chained equality tests. |
| 7 | Compact deferred listener work in stable order | High only in large mutation bursts / medium to high | G EventSystem/EventTracker.cs 77–150, 233–258. Repeated indexed removals shift the remaining suffix. |
| 8 | Remove repeated weighted-choice snapshots | Allocation and latency in rejection-heavy dream batches / low | G DreamsAndPromises/DreamsAndPromisesManager.cs 1050–1083. G Core/RandomUtil.cs 222–276. Two equivalent selection overloads exist. |

### 1. Environment scoring

G Actors/SimUpdate.cs 138–153, 226–254 places this work under the admitted high-detail path. The environment threshold is two elapsed simulation minutes or a forced update, subject to motive decay. It does not run on every low-detail iteration. First obtain the separate environment timing.

* At 424 the code captures whether the current lot is residential. At 449–457 it always builds a list of lots in range. Only a true captured flag consumes any of those lots. G Core/LotManager.cs 2342–2355 allocates a list and examines every lot, including corner and distance calculations. For a false flag, bypass that scan and empty environment-object aggregation only. Retain the first spatial query, every Sim and object callback, event and environmental effect. Check the stock position and corner getters for observable behavior on each build before enabling.
* At 496–515 a positive tree score is appended once per tree. At 361–411 the list is sorted and reversed, then scoring stops at the first zero weight. G Abstracts/EnvironmentScore.cs 39–63, 89–101 gives defaults of 10 outside, 5–15 inside and a contribution floor of zero. Read live tuning. A positive floor invalidates a fixed cutoff.
* For the private outdoor path only, derive K from the first zero using the original float expression. Keep at most K largest positive values, including ties. Admit at most K copies from each identical tree run. Sort just the retained values descending and execute the original additions, clamps and negative-score path in order. Never replace repeated float addition by multiplication. Keep all score getters and the light test at 326–359. Do not change the public sort helper for other callers that might observe the mutated list.
* For M explicit scores and T tree instances, the original materialization and sort costs O((M+T) log(M+T)). A bounded heap uses O(K) score storage. Stop inserting identical copies once the minimum cannot improve. Launch the scan guard and bounded scoring as separate switches. Use the stock path for unknown tuning, nonfinite inputs, invalid K or unverified IL. A fallback after callbacks must continue from captured values without replaying events. Compare score bits, ordered events, buffs and lighting, plus lots visited, tree multiplicity and sort sizes.

### 2. Alarm catch-up

G Utilities/AlarmManager.cs 377–445 converts initial delays, schedules all-days alarms daily and expands specified weekdays into separate timers. Lines 302–322 index owner and handle and queue by date. Lines 543–614 read the clock once, remove cleared entries and null callbacks, stop at a head due at or after that snapshot, and discard dead script targets. A repeating timer advances and requeues **before** its callback. One overdue timer does not replay every missed callback.

For previous due tick D, captured tick N and converted period P, require D < N, P > 0 and representable arithmetic. The exact next tick is `D + (1 + (N - D - 1) / P) * P` using nonnegative integer division. This is the first scheduled tick **at or after** N. Equality matters. The load repair code at 1020–1044 instead advances past equality. Do not copy its formula. Keep the single-period path cheap, switch only for overdue gaps and check subtraction, product and sum before changing the queue.

The timer constructor at 142–156 repairs nonpositive input lengths. A positive interval can still truncate to zero in G Utilities/SimClock.cs 160–184. One simulation second converts to zero ticks. The initial-delay clamp at 389–392 does not clamp the repeat period. A due zero-step loop cannot advance. This is a structural hazard, with no observed offending timer in this run. Do not silently normalize, drop or reschedule it. Record the invalid registration before dispatch and treat any occurrence as a separate correctness blocker.

The existing budget controls admission between callbacks. It cannot interrupt one long callback, a catch-up loop or work launched later. Yielding dispatch creates a separate one-shot at 182–211 and 615–624. G Core/Lot.cs 8310–8354 polls the manager before other lot work. Measure queue depth, stale heads, missed periods, callback identity, due lateness, direct versus yielding dispatch and the one-shot runtime. Keep the budget, protected owners, repeat phase, queue ordering, cancellation, reset and error handling intact.

Midnight has two confirmed registrations in G Socializing/SocialComponent.cs 2379–2393 and G Abstracts/GameObject.cs 3355–3387. G Socializing/Relationship.cs 1142–1245 takes per-owner key snapshots, filters pairs and updates relationships. Depreciation visits the active home and household inventories. G Core/LotManager.cs 238, 521–523, 600–639 schedules cleanup at 03:00 by default. It traverses lots and actors. G Core/Lot.cs 7470–7473, 7730–7846 and 7952 onward include separate cleaning, destruction and repair passes. Objects can change between passes. Do not fuse them. No supplied timestamp places the 2,799 ms spike at either hour.

### 3. Reaction visibility and snapshot ownership

G Core/Lot.cs 8425–8457 snapshots broadcasters because end conditions and callbacks can mutate the source. G Autonomy/ReactionBroadcaster.cs 243–256 accumulates time before pulsing. Lines 271–291 refresh a depleted dictionary, copy its membership, then consume a bounded batch. G Autonomy/ReactionBroadcasterParams.cs 38, 47 declares a default batch of 10 and a species array. Lines 320–412 in the broadcaster invoke callbacks, delete processed keys and snapshot previously considered keys for exits. The retained membership copy answers a different question from the shrinking work dictionary. The v1.1 empty and singleton paths already avoid some work.

At 424–445 a species list, dictionary and spatial query precede filtering. The room result, line-of-sight result and possible-visibility result are evaluated separately before the final conjunction. A failed room check can still cause both visibility tests. G Actors/Sim.cs 56285–56316 uses a vision cone in the first path, slot positions, world visibility and recursive parent checks. The second starts from a different position. They are not interchangeable.

Preserve the initial filter and virtual room test. On a proven pure stock path, stop before visibility if the room result failed, or before the second test if the first failed. Preserve the original order for survivors. Do not move reaction eligibility, distance, vehicle or membership checks ahead of callbacks. A native visibility query and custom target getters have no general purity guarantee. Block deployment until call traces exclude side effects and exceptions on the eligible types. Compare ordered entries, exits, repeated pulses, mounted reactions and disposal during callbacks. Count ray calls avoided by each rejection. No cut is justified if those flags rarely coincide.

### 4. Routing and houseboats

S Route.cs 900–1010 wraps four plans. In `ReplanFromPoint(Vector3 fromPt)` the invalid-destination exit comes first. The pre-plan callback receives the previous destination. The native call at 994 receives the handle and fromPt. Success reads a path start, failure stores an invalid current start and retains fromPt as the plan start. The post-plan callback runs before the result is returned. See also the external declaration at 272–273. A different origin is meaningful even for an identical destination.

G Actors/SimRoutingComponent.cs 2184–2206 calls the houseboat check for a Sim or boat before optional station repair. The houseboat check has no blanket success requirement. At 2342–2393 gangway repair takes precedence. The ordinary path resolves start and destination lot locations, handles same-lot and missing-lot cases, tests houseboat status, obtains the jig, checks depth greater than 10 and registers a route/houseboat pair. At 2394–2426 it chooses gangway, ladder or boat and later unregisters. At 2502–2651 auxiliary plans precede replans from slots. Boat entry at 2654–2699 can first plan from the water approach, then change options and replan the land leg. These are distinct problems.

**Proposed cut.** G Objects/Island/Houseboat.cs 1912–1924, 1964–1967 calls G Core/Lot.cs 9525–9533, which queries all jigs and takes the first. Registration at 2302–2330 checks a per-handle list of houseboat IDs. On the ordinary branch only, test the existing depth limit and read-only duplicate membership before querying jigs. Keep the original authoritative registration after the lookup. Never insert early, skip gangway repair, edit the stack limit or change cleanup. Require stable handle and object getters, stock query semantics and no intervening yield. Separately count redundant lookups in boat exit at G Actors/SimRoutingComponent.cs 2637–2647 and G Objects/Island/Houseboat.cs 2086–2100. Reuse the earlier jig only if the lot, parent, jig and object lifetime remain provably identical. No cache across a plan. This saves queries, not the cost of a required replan. Reject if duplicate hits or their exclusive cost are small.

Other sources of repeated work must remain distinguishable.

* G Actors/SimRoutingComponent.cs 1562–1640 handles push requests, obstruction, temporary blocked-by-people options and an emergency route. Lines 1703–1715 can sleep after base execution. G ObjectComponents/RoutingComponent.cs 395–416, 535–580 selects boat, swimming, owner or path origins. Restart changes transport options before planning again.
* The station path at 2210–2273 checks vehicle ownership, randomness and lot locations, then scans stations for both endpoints. Lines 2290–2339 plan the approach and can replan from the station exit and again from the original start on failure or insufficient savings. Do not assume this path ran in Isla Paradiso.
* G Core/LotManager.cs 44–149, 630–637 schedules stuck checks after cleanup. Delays are randomized from 20 to 60 simulation minutes. The ordinary non-world-lot branch tries up to 10 random positions per attempt by default (G Actors/Sim.cs 45590), with up to three attempts if the Sim remains eligible. This implies at most 30 plan calls on that branch, not 30 observed failures. The world-lot branch tests four directions for selectable Sims. Preserve the position, active-home and rabbit-hole checks, RNG consumption and reset behavior.

The current breaker records failures, not every expensive successful call. The supplied summaries cannot explain the 152.41 ms mean or identify a particular 717 ms attempt. Record parent plan ID, nesting, route kind, origin, destination, plan options, route handle lifetime, gate outcome, native result and final result. Attribute the union of child intervals once. Preserve NRaas callbacks on real attempts and never manufacture failures for recovery plans.

### 5. Autonomy update and motive snapshots

G Autonomy/Autonomy.cs 990–1031 saves the prior clock, rejects negative elapsed time and intervals below one simulation minute for non-active Sims, and restores the clock on rejection. Admitted updates run motives, check destruction, then update buffs, mood, skills, careers, relationships, optional opportunities, balloons and tags. Two events precede a possible full dream update request. Keep the original time accounting. The earlier tick-budget regression is documented in [the v1.0 audit](08_SIMFLUIDITY_V1_AUDIT_AND_TUNING.md).

G Actors/SimUpdate.cs 119–153, 226–254, 281–318 puts the direct update inside the high-detail quota. The low-detail path includes hiding checks and queue timer work. The active loop updates mood and motive display after sleep. G Autonomy/Autonomy.cs 1070–1147 runs the low-detail update **before** the second overload checks the interaction queue. Moving that check earlier would skip simulation state. Lines 453–468 support forced local searches. G Autonomy/AutonomyRestrictions.cs 143–199 distinguishes decay, auto-solving and local autonomy. A work or sleep state cannot justify suppressing all three.

**Concrete suspension site.** G Autonomy/Motives.cs 41, 642–666 snapshots the dictionary values, updates each motive and checks a millisecond stopwatch every ten motives. Above 1 ms it calls `Simulator.Sleep(0u)`, checks destruction on resume and restarts timing. A long resume delay can be charged to the parent. The source does not show that this caused the 5,782.5 ms sample. G Autonomy/Motive.cs 801–830, 876–988 and 1909–1948 includes lifetime rewards, cheat handling, randomized auto-satisfaction, decay, UI updates, buff changes and reflective callbacks. Never remove the yield or iterate the live dictionary through it.

Test a bounded lease of a private motive-reference array. Copy the current values once in the original enumeration order. Iterate only the captured length, preserving every tenth-item check, early return and final change callback. Rent a different array for every suspended or nested invocation. Clear all used references on every exit, discard oversize leases, and never expose them to callbacks. Use the original path if continuation cleanup cannot be guaranteed. Compare snapshot order and counts, suspensions, live leases, retained bytes, buff order and selected-Sim UI. One snapshot per admitted call is an upper bound of 2,459 in this sample, not evidence of 493 MB. Drop this candidate if measured allocation is low.

Other child sites to instrument before changing behavior, all relative to G:

| File and lines | Reason |
| --- | --- |
| ActorSystems/BuffManager.cs 1563–1629 | Source expiry, active-buff callbacks, prioritization and deferred removals survive the existing empty-delay optimization. |
| ActorSystems/MoodManager.cs 496–639, Skills/SkillManager.cs 887–893, Careers/CareerManager.cs 608–618 | Separate mood work, per-skill calls and occupation/school updates. |
| Socializing/SocialComponent.cs 2818–2844 | Removes stale targets, may create a relationship, updates both directions and long-term liking. |
| MapTags/MapTagManager.cs 849–893 | Creates a removal list, visits multiple collections and may request UI refresh. Allocate that list lazily only if empty passes dominate. |
| Autonomy/Motive.cs 1938–1942 | An object array is allocated only for a custom trigger. Record the actual target and duration before considering any specialization. |

### 6. Decision-local scoring

There is no `CommodityManager` declaration or reference in this decompiled tree. The relevant code is G Autonomy/Commodities.cs 373–393, 531–553 and G Autonomy/CommodityInteractionMap.cs 15–25, 188–212. The former resolves motive values. The latter indexes lists by commodity. G Autonomy/InteractionObjectPair.cs 75–130, 133–149, 199–239, 301–331 stores mutable target and tuning state, already caches tuning, invokes the interaction test and permits a custom score. The parameter and priority types are structs (G Interactions/InteractionInstanceParameters.cs 8 and InteractionPriority.cs 5). Their construction alone proves no heap allocation.

G Autonomy/Autonomy.cs 2091–2193 initializes search-local state, then scores the chosen lot, actor, other Sims on that lot where allowed, inventory, situations and solo actions. Lines 1272–1349 traverse eligible use values and desires, then only the corresponding interaction lists. On errors the source can remove a pair while iterating. Lines 1370–1380 test uniqueness **before** scoring. Work scales with maps times eligible commodity checks, total visited list entries, chain comparisons and unique interaction tests. This is not an unconditional all-lots cross product. The separate closest-lot path at 2195–2214 joins public and known objects. Meta scoring at 2272–2340 and 2547–2567 already has conditional yield points. Disabled autonomy is a counter check at 538.

The table at 65–146 already recycles nodes and tables. It uses 109 buckets and compares stored hashes before equality. Instrument maximum chain length, probes per insertion, repeated keys and distinct full hashes. Only if chains dominate, grow once per crowded decision and re-bucket by the stored hash. Preserve traversal order for equal hashes, the equality call direction, insertion order and cleanup at 1252–1269. Updating only the modulus would corrupt lookups and clearing. Bound retained capacity and skip growth if most collisions share the full hash. Preserve G Autonomy/BestScores.cs 65–81, 109–136 and the original RNG sequence. Never reuse a score across decisions.

A separate allocation to count is the loner branch at 1762–1782. G Core/Lot.cs 662–664, 4379–4391 builds a combined list of Sims and animals for every qualifying target. G Abstracts/GameObject.cs 2000 returns a stored room ID. A private count over both lists could avoid the copy if mutation and re-entry are excluded. Match the original comparison against the actor's room, exclude only the actor and preserve duplicates. Do not generalize this to a room cache. G Autonomy/Situation.cs 37–61, 493–524, 568–579 and G Autonomy/Autonomy.cs 1394–1450, 2227–2247 show mutable checks, child situations, per-lot tests and specific interactions. Skipping checks merely because an interaction list is empty may suppress a test with effects.

### 7. Event dispatch and deferred list compaction

G EventSystem/EventTracker.cs 17–23, 44–66, 77–173 looks up an event ID, visits the specific key then key zero once, snapshots each listener count and pushes the active list. G EventSystem/EventListener.cs 88, 105–110 supplies the applicability test and virtual dispatch contract. Completion or exceptions can request removal. Lines 190–258 of the tracker defer edits to active lists. Nested dispatch may leave an outer list active. No measured bucket lengths support a claim of thousands of dead listeners.

After popping, each pending queue repeatedly removes eligible entries by index. Draining n eligible entries from the front shifts up to n(n−1)/2 entries. Test a stable read/write cursor per queue. Apply eligible operations immediately in original order, retain still-active items at the front and trim the tail once. Finish additions before removals. This removes quadratic shifting of the **pending** list only. Active-stack membership and target-list removal still cost time. Preserve both cleanup points, completion events, exception behavior and empty-bucket deletion. Reject this change if listener equality, an exception or reentrant code can observe a partially compacted queue. Start with an additions-only comparison. Count pending sizes, shifts, nesting and retained operations before implementing either half.

An empty listener bucket is not an event early return. Lines 153–173 can drain pending dream managers, then call life events and the challenge harness. G ActorSystems/LifeEventManager.cs 1929–1964 can traverse household members. G DynamicChallenges/DynamicChallengeManager.cs 1899–1933 checks a test flag first. G DreamsAndPromises/DreamsAndPromisesManager.cs 354, 3394–3408 uses a public pending list and membership checks. Replacing that shared list or coalescing heartbeat events changes externally visible semantics.

### 8. Weighted dreams without per-draw arrays

G DreamsAndPromises/DreamsAndPromisesManager.cs 826–895, 954–976 builds completion groups for full and partial updates. Lines 1050–1083 call the array overload on a fresh copy for every draw, remove rejected nodes and try again. Rejecting all n items copies n(n+1)/2 references. The weighted scans and removals still remain.

G Core/RandomUtil.cs 222–247 and 250–276 implement the array and generic list overloads with the same empty/singleton handling, forward float accumulation, one random draw for multiple entries, inclusive comparison and first-item fallback. The weight getter at G DreamsAndPromises/DreamsAndPromisesManager.cs 220–236 returns a field. The draw at G Core/RandomUtil.cs 21–29 uses the same generator. Pass the existing list to the generic overload only at this call site. Keep rejection, order and callbacks unchanged. Confirm no list mutation during weighting, identical selected identities and draw counts, including zero weights and ties. Count retries and copied references before promoting. Do not replace the sampler with a different probability algorithm.

## Query and allocation boundaries

G Queries.cs 54–111 forwards requests and casts returned arrays, creating empty typed arrays on null. I Queries.cs 39–61 delegates to the implementation. S Queries.cs 21–31, 63–82 crosses the native boundary. G Core/WorldLot.cs 29–41 queries globally and preserves non-Sims while filtering Sims by lot. G Core/Lot.cs 4290–4325 consults room caches or evaluates portals and connecting objects. A global substitute, a shared mutable result array or a native room-only filter cannot preserve all these paths.

* G Actors/SimUpdate.cs 541–548 uses a lot-wide array and subtracts a room count before adding a prefix. A zero-length array cannot contribute, but the previous audit already identified this case. Do not claim a new win. The sleep statement itself proves no recurring container allocation.
* G Core/Lot.cs 7737–7741 copies a fresh filtered result from 7470–7473 and 4168–4183. Consuming that private snapshot directly avoids one extra list per cleanup. It does not eliminate the scan or justify a new feature by itself.
* G Utilities/GenericManager.cs 14 exposes a collection interface. G Skills/SkillManager.cs 21, 889 and G ActorSystems/BuffManager.cs 20, 1580 enumerate it. Interface dispatch may box a value enumerator. The C# view alone cannot prove a box. Verify emitted IL and runtime allocation samples. An indexed loop over a dictionary value collection is not equivalent.
* The explicit enumerator at G Autonomy/ReactionBroadcaster.cs 290, the array loops and a concrete list loop do not establish boxing either. The one-shot delegate at G Utilities/AlarmManager.cs 196–206 binds a callback. S LoadSaveManager.cs 146–155 captures save-world state. Neither proves a per-frame closure. Do not assign a fixed 30 Hz or 6 Hz to paths gated by simulation time, LOD, object count or yielding.
* A single thread-static buffer fails under nested callbacks and cooperative suspension. Only private scratch with exclusive ownership, bounded capacity, reference clearing and reset-safe release qualifies. Do not pool returned query arrays, active dictionaries, listeners, event objects, interaction pairs or game-owned state.

## Native findings on Steam 1.67

Read-only inputs were `re_ghidra/ts3_native_map.json`, `re_ghidra/ts3_mono_bridge.json`, `re_ghidra/ts3_pe_imports.json` and `The Sims 3/Game/Bin/TS3W.exe`. Executable SHA-256 is `10B2423E2368E161774462B0EF1960231AD0AF298D564A7BB6A6E78C5E880609`. The native map reports 27,164 functions and 1,778 internal calls. The bridge inventory has 1,780 entries. Neither is an execution trace. I mapped preferred virtual addresses through the PE sections, read the registration name and handler pointers and checked the names against the strings. The addresses below identify this image only. Never ship them as patch constants.

| Managed boundary | Registration pair VA → handler VA | Evidence |
| --- | --- | --- |
| S Route.cs 272–273, 994, `Route_ReplanFromPosition` | `0x011608EC → 0x00765160` | Bridge 3969. At `0x007651BF` the wrapper calls `0x0074B2C0`. At `0x007651DC` it calls `0x007641D0`. A result copy follows at `0x007651F0`. |
| S Route.cs 221, 910, `Route_Plan` | `0x011608F4 → 0x00765240` | Bridge 3977 has no handler. The executable pair contains the exact name and pointer. Its call at `0x007652AA` also targets `0x0074B2C0`. |
| S Route.cs 224, 938, `Route_PlanFromPoint` | `0x011608FC → 0x0074C820` | Bridge 3984. The call at `0x0074C83E` shares that target. |
| S Queries.cs 21–31, 63–82, `Query_GetObjects` | `0x01160714 → 0x00749D30` | Bridge 3826 has no handler. The executable pair resolves it. Calls at `0x00749D7B` and `0x00749DA9` include an indirect dispatch. |
| Lot, range and global queries in the same file | `0x0116071C → 0x007496E0`, `0x01160724 → 0x00749DD0`, `0x0116072C → 0x0074A0C0` | Bridge 3833, 3841, 3849. The range path calls `0x00749B40` at `0x00749E0F`, derives a count from a pointer difference and calls indirectly at `0x00749E3D`. |
| S World.cs 166, 398, 990, 1520–1522, 1938, 2909–2911 | Trees `0x007868A0`, lot location `0x007850F0`, visibility `0x0078F110` | Bridge 9637, 10109, 11549. These are useful boundaries for caller-specific counters. |

The replan callee calls `0x0075D920` at `0x0076424F` and has a branch reaching `0x007606E0` at `0x00764298`. This does not identify a redundant path search, its algorithm or its duration. No C++ bypass is approved. First time the managed call immediately around the external call and time callbacks separately. A wrapper interval still includes marshalling.

S CacheManager.cs 33–42, 66, 118, 159–174 and bridge lines 1984–2032 show cache entry points. Imports of file reads and writes in the PE inventory give no thread, frequency or wait duration. The S3SA load chain is not evidence of frame-time DBPF stalls. No measured GC threshold, collection pause, input or camera bottleneck was established. Do not change heap growth, force collections, intercept rendering, add an allocator, adjust TPS or compete with other loaders.

## CoreBridge Base and independent modules

This is a proposed contract. The existing loader does not discover these files yet. The current configuration and cache behavior can be checked in `src/CoreBridge.Native/src/patch_bridge.cpp` 225–237, 308–325, 351–358, 399–415, `src/CoreBridge.Patcher/corebridge_patches.json` and [the build guide](03_PHASE1_COREBRIDGE_GUIDE.md). The native cache can answer before the external patcher runs. A merge performed only inside that patcher would reuse stale DLLs.

### Ownership and layout

| Owner | Responsibilities |
| --- | --- |
| Base | Host detection and build capabilities, original image identity, CLR-compatible references, hook ownership, manifest resolution, patch ordering, verification, cache, telemetry transport and rollback. No gameplay toggles. |
| SimFluidity | The existing 14 settings, compatibility guards, route cooperation between both assemblies, optional new experiments and their counters. |
| Other modules | Own settings, resources, probe definitions and lifetimes. Request shared data from Base. Never load another proxy or independently rewrite a shared method. |

Keep the current proxy, ASI and patcher locations. Proposed layout relative to the base game:

```text
Game/Bin/corebridge_patches.json              legacy input, preserved
Game/Bin/CoreBridge/base.json                 global policy and enabled module IDs
Game/Bin/CoreBridge/modules/simfluidity.json  one descriptor per module
Game/Bin/CoreBridge/modules/memoryguard.json
Game/Bin/CoreBridge/modules/routewatch.json
Game/Bin/CoreBridge/modules/casindex.json
```

Example proposed base file:

```json
{
  "schemaVersion": 1,
  "enabled": true,
  "enabledModules": ["simfluidity"],
  "telemetry": { "enabled": true }
}
```

Example proposed module file. The first two options illustrate explicit legacy overrides, without silently enabling every optimization.

```json
{
  "schemaVersion": 1,
  "id": "simfluidity",
  "version": "1.2.0",
  "requiresBase": ">=1.2.0 <2.0.0",
  "revision": 1,
  "options": {
    "lowLodSleepTicks": 15,
    "lowLodSleepJitter": true,
    "boundedEnvironmentScores": false,
    "alarmCatchUp": false
  }
}
```

The descriptor revision versions the proposed module configuration. It is independent of the legacy SimFluidity revision. The compiled module registry owns supported targets, option types, defaults, capabilities, required and optional dependencies, incompatibilities, transform identities and validator definitions. Descriptors are data only. Do not accept executable paths, arbitrary IL, native addresses or runtime downloads from JSON.

### Resolution and backward compatibility

1. Resolve configuration once before any patched-image cache lookup. Honor the existing explicit manifest override as an isolated legacy input for reproducible runs. Do not merge ambient module files into that override.
2. With no base file or module descriptors, keep the legacy parser, explicit off values, numeric settings, target assemblies, enabled probes and IDs 1–24. Keep revision 5 and 6 inputs readable. Do not edit the original JSON or silently switch a player to the release preset. No valid input means stock game behavior.
3. In modular mode the base enable switch and a disabled legacy master switch are vetoes. The base allowlist selects modules. Files alone cannot enable one. Without a base file, use the valid legacy configuration only and report any unselected descriptors. A new installation without legacy input starts with the compiled off defaults. Missing options inherit legacy values, explicit false and zero override them. New switches always default off. An explicit migration tool should preview the effective diff and write separate files only on request.
4. Require unique lowercase IDs matching filenames, bounded regular files, no path traversal or reparse targets, valid UTF-8, supported schema, exact types and known options. Reject duplicate JSON keys before deserialization. Resolve dependencies as a directed acyclic graph with ordinal ID tie-breaking. Disable conflicting writers and their hard dependents, never choose by directory order. Log the reason. Invalid global policy disables modification. Strict validation fails on any requested component that cannot be delivered.
5. Freeze one canonical plan for native and managed consumers. Include the base ABI and emitter versions, module revisions, validated options, dependency order, probe schema, target identities and capabilities. Pass the same immutable bytes to the patcher and verify the digest. Sort object keys ordinally and preserve order-sensitive arrays. Use a versioned cache namespace keyed by original image SHA-256 plus effective plan SHA-256. Include the host build and any contributing reference fingerprints. Do not consult old raw-manifest cache entries for new transforms. Commit only validated bytes by atomic replacement. Distinguish profiler-only results from optimized results.
6. Resolve by actual assembly identity and structural preconditions on the supplied image, including an ErrorTrap replacement. Plan all transforms on pristine methods, apply compatible edits once, instrument last and validate the serialized result. A shared timer or route probe has one owner and multiple consumers. Keep existing probe IDs stable and allocate deterministic module-local IDs with a versioned mapping. Older consumers receive only known records.
7. Discard a failed rewrite and rebuild that image from the original without the failing dependency group. A method already loaded by Mono cannot be rolled back by replacing a disk entry. For cross-image behavior require inert helpers and a two-sided capability handshake before activation. If either side fails, stay on the original path for both. Reject any cross-image edit that cannot meet this condition. Restart for changes. Clear transient caches on world exit, travel, reset and shutdown. Persist no new game state.
8. Installation receipts track owned files and digests per module. Preserve changed files, other loaders, mods, saves and unrelated caches. Removal of one module must leave other modules usable. No additional ASI loader, graphics proxy or scheduler.

Acceptance cases include legacy-only revisions 5/6, all-off, all-on, explicit false over inherited true, missing base, disabled legacy, duplicate keys and IDs, dependency cycle, two writers, changed module with unchanged legacy file, different original images, warm fallback, partial pair failure, unknown host, old telemetry reader and uninstall with another active module.

## Three independent modules

### MemoryGuard — save diagnostics

**Evidence.** G UI/OptionsModel.cs 933–961, 1101–1135 separates normal saves from world-builder saving and displays error codes. I LoadSaveManager.cs 9–28 defines the zero-based value 12 as `kWorldFileSaveFailure`. That is a failure category, not a memory diagnosis. I LoadSaveManager.cs 181, 207 and S LoadSaveManager.cs 52–62, 126–155 distinguish regular, travel and world requests. Bridge 2816 and 2839 map the regular and world boundaries to `0x00742AA0` and `0x00742B10`.

**Critical exclusion.** S GameUtils.cs 215, 608–610 declares a float memory query. Bridge 14120 and the PE pair at `0x0119626C` point to `0x00C0FD60`. The file contains `C3 CC CC CC CC CC` there. The entry immediately returns without computing a value. Do not use it as a reliable memory sensor on this build.

**First delivery.** Read-only, low-frequency process address-space summaries using the capability evidenced by `re_ghidra/ts3_pe_imports.json` line 8 (`VirtualQuery`). Record committed and reserved regions, total free VA and largest free extent separately. Sample outside the save-critical path. Correlate prior snapshots with save kind, result and elapsed time. Distinguish stale and unavailable samples. Report trends without an invented safe threshold or a promise to prevent Error 12. Never block saving, collect garbage, patch the heap or rewrite save files. Validate normal and travel saves, cancellations, reload and a simulated error result on a disposable profile.

### RouteWatch — stuck-route diagnostics

**Evidence.** G Core/LotManager.cs 44–149, 630–637, G Actors/Sim.cs 45590, G Actors/SimRoutingComponent.cs 1562–1640 and 2184–2426, S Route.cs 900–1010 and the verified routing pairs above. The existing engine already schedules retries and can reset Sims. Overwatch also observes real plans as documented in the v1.1 review.

**First delivery.** Subscribe to Base's route observations and distinguish blocked attempts, native failures, post-plan repairs, movement and reset. Keep bounded, world-scoped counters by transient actor identity, origin/destination area and transport phase. Aggregate repeated failures by location for the player. Invalidate on movement, replacement, travel and reset. Do not keep Sim references, replace delegates, queue probes that themselves plan routes, teleport, delete objects or perform automatic cleanup. Compare alerts against observed stuck cases and Overwatch logs. Report false positives from waiting, boats and legitimate transfers. This module can operate with SimFluidity disabled.

### CAS Index — category filtering

**Evidence.** G CAS/CASLogic.cs 7108, 8120–8152 loads, filters and sorts parts. Lines 13154–13173 scan the entire list per requested body type and apply the current category and Sim predicate. U CAS/CASClothingCategory.cs 561–574, 1091–1112 requests multiple categories, then 1267–1312 clears and populates the grid. I CAS/PartSearch.cs 8–41 owns the native search handle. S CASUtils.cs 15–26, 741–751 and bridge 144, 160, 168 map creation, advancement and current item to `0x005A5120`, `0x005A7890` and `0x005AA820`. These addresses identify enumeration, not the cost of UI layout.

**First delivery.** Build ordered body-type buckets from the already sorted, filtered source. Retain original indices, order and duplicates. On each request reapply current category adjustment and matching to just the relevant bucket and return a fresh collection. Do not cache visibility decisions, thumbnails or native handles. Rebuild on database replacement and invalidate on content or mode changes. If a mod can mutate the source without an observed invalidation, use the original scan. Measure cold load separately from repeated category switches, parts tested, grid population time and additional retained VA. Require exact resource-key sequences across outfits, ages, species, accessories, custom content and MasterController workflows. Build/Buy needs independent evidence.

## Validation and stop conditions

**Offline checks performed here.** Small deterministic models ran in memory. They validate specific identities and leave the executable and production sources untouched.

| Model | Result | Boundary |
| --- | --- | --- |
| Repeated additions versus integer advance | 131,072 matches | Lateness 1–1,024 and period 1–128 ticks, including exactly divisible gaps. No zero or overflow case accepted. |
| Stable deferred compaction versus repeated indexed removal | 29,524 matches | All sequences of length 0–9 over one retained and two eligible targets. Compared surviving entries and action order. No callback mutation modeled. |
| Bounded scores versus sorted expanded prefix | 2,827 matches | Seed 169, K from 5–15, lengths 0–256, positive eighth-unit scores and 0–1,024 repeated copies. This checks retained values only, not Mono float evaluation or gameplay. |

**Next recording.** Keep the save, versions, installed mods, speed and start clock fixed. Capture a profiler-only control with the same recorder overhead. Compare v1.1 to one experimental flag at a time in alternating order, with repeated three-minute runs and separate runs spanning midnight and 03:00. Record simulation progress, P50/P95/P99 interval, longest stall, counts per simulated time and per wall second, plus callback and allocation distributions. Use a bounded trace around outliers with a logical simulation-task ID, parent span, nesting, tick, LOD, suspend/resume and dropped-record count. A thread-only stack is insufficient across cooperative task switches. Keep suspended wall time separate from running time. Collect actual presentation evidence independently before making FPS claims.

**Release gate.** Reject a candidate when its removable work is rare, the gain stays inside run-to-run noise, simulated progress falls, callback order or RNG changes, active or selectable Sims regress, retained memory grows, a reset leaks state or saving and reloading differ. Run cold and warm strict checks with the original game images and matching ErrorTrap variants, then live runs on actual 1.67 and 1.69 with Overwatch, MasterController, Smooth Patch and Apex Radiance. Verify host signatures separately. Do not infer a live 1.69 pass from P169. Leave D3D9 Present/Reset, allocator ownership, TPS control and loader selection alone. No live compatibility or speedup is claimed for this proposed work.
