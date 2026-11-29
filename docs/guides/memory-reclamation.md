# Memory Reclamation

DxMessaging keeps dispatch state in per-message-type and per-context slots so lookups stay O(1) on the hot path. Long-running sessions can otherwise retain a slot for every message
type or `InstanceId` ever touched. The memory reclamation system bounds that growth while preserving dispatch behavior.

This page describes when reclamation runs, what it touches, how to configure it for common scenarios, and the diagnostic counters you can use to verify it is doing its job.

**Fixed in v4.0.0:** Nested global accept-all emissions keep callbacks still owed to outer emissions. When a nested emission replaces a captured snapshot, that old snapshot
releases its captures after its last consumer finishes, including exception exits. Nested registration changes can allocate replacement snapshot lists. Retained snapshot tracking
applies `BufferMaxDistinctEntries` when the last consumer finishes.

A consumed targeted or sourced-broadcast `MessageBusRegistration` does not retain a recycled context map. Keeping that old value cannot pin unrelated registrations when another bus
reuses the map. A handle can still retain its own handler or external state; discard consumed values when their lifecycle ends.

**Fixed in v4.0.0:** `DxMessagingStaticState.Reset()` releases unrelated interceptor targets from the default bus even when a caller keeps an old interceptor handle. An active
emission can retain its captured callbacks until that emission exits. The old handle can still retain its own callback target; discard it when its lifecycle ends. Public reset
preserves registrations on a custom global bus.

Disabled tokens retain their staged callbacks for the next `Enable()`. After a typed registration's teardown succeeds, the token releases that consumed cleanup value so later users
of recycled typed context maps can collect. A failed teardown keeps its cleanup value for retry.

**Added in 4.0.0:** Explicit [sticky messages](sticky-messages.md) retain current state separately from empty dispatch caches. Trim preserves that state. Replacement or
`ClearLatest<T>` releases the previous payload immediately; final clear releases the dictionary, and built-in bus reset clears all retained types. Clear scene and service
references when their owner ends.

## Table of Contents

- [Memory Reclamation](#memory-reclamation)
  - [Overview](#overview)
  - [Quick Start](#quick-start)
  - [How Reclamation Works](#how-reclamation-works)
  - [Tuning by Scenario](#tuning-by-scenario)
  - [Reading TrimResult](#reading-trimresult)
  - [Diagnostics Counters](#diagnostics-counters)
  - [Troubleshooting](#troubleshooting)
    - [I called Trim but nothing changed](#i-called-trim-but-nothing-changed)
    - [Memory keeps growing across scenes](#memory-keeps-growing-across-scenes)
    - [Idle sweeps don't seem to fire](#idle-sweeps-dont-seem-to-fire)
  - [See Also](#see-also)

---

## Overview

Reclamation targets these kinds of state:

- **Empty handler and interceptor slots** kept on the bus per message type and, for targeted and broadcast messages, per `InstanceId`. A slot becomes empty after every registration
  that used it has been deregistered. Empty slots are retained until reclamation runs because a freshly empty slot is often about to be used again on the next dispatch.
- **Pooled collections** held by `DxPools`, the bus-owned context-dictionary pool, and each bus's reentrant reflexive-dispatch pool. Pools cap their retained entries with either
  LRU or bounded LIFO retention. The cap counts collection objects, not their backing arrays or total retained bytes. A cleared list or dictionary can keep its largest allocated
  storage while pooled. `Trim(force: true)` drops those pooled objects so their storage can be collected.
- **One detached empty priority leaf per bus.** Register/remove churn reuses this leaf instead of rebuilding its dictionary and ordered list every cycle. Its distinct-handler
  high-water must stay within `BufferMaxDistinctEntries`; a cap of zero disables retention. Because the spare holds one leaf, `BufferUseLruEviction` does not affect it.
- **Empty contexts in live message handlers (4.0).** Deregistration removes an empty context priority outside dispatch. Removal during dispatch preserves frozen callbacks and
  defers cleanup until a later eligible sweep or trim. A listener can keep its live targets without retaining every former target.
- **Per-handler bus storage (4.0).** A handler allocates storage only for buses it uses. Trimming the last empty typed slot or resetting the bus releases that bus entry. Creating
  unrelated buses does not increase a handler's storage. Reset also clears typed caches for handlers whose final registration was already removed, dropping frozen callback
  references before sweep tracking is cleared. Reusing a handler after reset starts with fresh callback state. Distinct `MessageHandler` instances can have equal owners and
  separate callback storage. Default-bus reset clears each known instance's storage while preserving their public owner-based equality.
- **Registration history (4.0).** Each bus keeps at most `RegistrationLogCapacity` entries (1,024 by default). New entries overwrite the oldest. Records retain numeric owner
  identity without retaining Unity objects. Reading history before the first entry returns a live empty view without allocating storage.
- **Reflexive lookups and scratch buffers (4.0).** All successful component-type and signature lookups share one per-bus LRU cache bounded by `BufferMaxDistinctEntries`. Missing or
  ambiguous methods are not retained. The same setting caps each retained recipient, component, or transform buffer's capacity. An oversized root or nested scratch state is dropped
  after dispatch, after its references are cleared. A zero cap disables lookup and scratch retention, so later sends resolve methods and create scratch storage again.

Active registrations are never reclaimed. A handler that has not been deregistered or an interceptor that is still wired up is treated as live state and left alone, no matter how
old it is. Reclamation can remove empty context leaves inside a live typed-handler slot; it only resets whole slots that are empty.

The system exists for long-running sessions. Editor play sessions, dedicated servers, and shipped titles that keep the same process running across many scene changes accumulate
distinct message types and target `InstanceId`s over time. Without reclamation, those slots stay around for the lifetime of the process. With reclamation, idle empty slots are
reset on a sweep cadence you control, and shared collection pools stay below the configured cap.

---

## Quick Start

Default behavior works without any setup. The first bus construction calls `Resources.Load<DxMessagingRuntimeSettings>("DxMessagingRuntimeSettings")` and, on a miss, hands out a
defaulted in-memory instance so the package runs out-of-the-box. If you do not need to change defaults, you do not need an asset.

To customize, create the asset:

1. In the Project window, run `Assets > Create > Wallstop Studios > DxMessaging > Runtime Settings`. The default `[CreateAssetMenu]` path creates the asset in the currently
   selected folder.
1. Move or place the asset under any `Resources/` folder. The file name must stay `DxMessagingRuntimeSettings.asset` because that is the resource name `Resources.Load` looks up.
1. Alternatively, use `Assets > Create > Wallstop Studios > DxMessaging > Runtime Settings (in Resources)` from the menu bar. That helper creates
   `Assets/Resources/DxMessagingRuntimeSettings.asset` directly, ensuring the asset is picked up at runtime.

The recommended path is `Assets/Resources/DxMessagingRuntimeSettings.asset`. After validation, an idle Editor update warns when the asset is outside a `Resources/` folder because
`Resources.Load` cannot find it there.

In 4.0, field validation queues `DxMessagingRuntimeSettings.SettingsChanged` for an idle Editor update. Repeated edits to one asset coalesce until delivery; compilation and import
postpone it. Live buses then re-apply caps, retention modes, and toggles without recreation. Validation itself normalizes local fields without changing live buses or shared pools.

The provider caches the resource asset until player subsystem initialization or `DxMessagingStaticState.Reset()`. 4.0 removes the test-only runtime-settings override API; configure
the resource asset for application behavior and keep fixture configuration in test assemblies.

When the resource asset is absent, reset also releases the provider's default fallback object. A player completes destruction at the end of the frame; outside Play mode,
destruction is immediate. Read the provider again after reset rather than keeping its old fallback. Reset preserves the resource asset. Editor assembly reload also releases the
owned fallback. A serialized Editor owner keeps track of a fallback created by a later reload callback, so the next read can reuse it and the next reset can release it without
searching for or destroying unrelated objects.

For the full list of fields, defaults, and tooltip text, see the [Runtime Settings reference](../reference/runtime-settings.md).

---

## How Reclamation Works

There are two reclamation paths and they share the same underlying sweep code. A sweep reclaims only empty slots; active registrations are never touched.

### Idle Sweep

Idle sweeps run on a wall-clock cadence. Two triggers can drive a sweep:

- **Emit-time sampling.** Every 16th emit samples the wall clock against `EvictionTickIntervalSeconds`. When that interval has elapsed, the bus runs a sweep before dispatching the
  message.
- **Unity PlayerLoop hook.** `EvictionPlayerLoopHook` inserts a sweep callback into Unity's PlayerLoop so that idle sweeps still run when no emits are happening. The hook is
  installed automatically on Unity 2021.3 and newer player and editor hosts. Non-Unity hosts must drive cadence by emitting messages or calling `Trim` directly.

Idle sweeps are gated by two settings. When `EvictionEnabled` is false neither the inline emit-time path nor the PlayerLoop path runs. When `EvictionTickIntervalSeconds` is large,
sweeps run less often.

Empty slots become eligible when their bus activity-tick age is strictly greater than the rounded-up `IdleEvictionSeconds` value. This setting retains its legacy name; it is a
counter-age budget. Emit, register and deregister operations advance the counter. The Unity PlayerLoop advances it once when a sweep is due, rather than on every frame. With the
default budget of 30, the 31st subsequent tick makes an untouched empty slot eligible. The bus tracks per-slot dirty state by stamping touched slots with an internal tick counter,
then revisits only the types, targets, interceptors, and handlers that have changed since the previous sweep.

A sweep that evicts nothing does not invalidate otherwise-valid dispatch plans. Plans that an earlier registration mutation already invalidated remain stale and are cleared, so
they re-plan as they would have without the sweep. A sweep that evicts a type or target slot invalidates every cached message type on that bus through the shared plan stamp, and
those plans re-plan on their next emission. A periodic idle tick that reclaims nothing therefore adds no re-plan and cannot introduce allocation on the next emission.

On non-Unity hosts the tick counter only advances on bus activity, so an inactive bus does not age out empty slots just because wall time passes. Nonforced `Trim` checks the
current age without advancing it. Continue bus activity to age slots, or call `Trim(force: true)` on the bus's owning thread outside dispatch for deterministic reclamation. The
message bus does not support concurrent access.

### Explicit Trim

Two public APIs reclaim synchronously:

- `IMessageBus.Trim(bool force = false)` runs a sweep on a single bus.
- `MessageHandler.TrimAll(bool force = false)` is the convenience entry point for the global bus.

When `force` is true, the sweep ignores the idle threshold and drains shared collection pools to zero. Empty storage still used by an active dispatch snapshot remains scheduled for
a later sweep or trim after that emission ends. When `force` is false, the explicit call uses the same idle threshold as the sweep cadence. It also preserves in-flight storage for
later cleanup, even when that storage has already passed the idle threshold.

Both APIs return a `TrimResult` so callers can log or assert what was reclaimed. The master switch `EnableTrimApi` controls whether explicit trim performs work; when the switch is
false, both APIs become a no-op that returns a default `TrimResult`. `EnableTrimApi` and `EvictionEnabled` are independent. A shipped title can keep idle sweeps on while disabling
the explicit API, or disable idle sweeps and reclaim only at scene boundaries.

Forced trim also clears reflexive method lookups and idle scratch storage. Active traversal keeps its leased scratch state until it unwinds; a forced trim prevents that state from
returning to the pool. Lowering the cap evicts excess method entries, shrinks their backing dictionary, drains cached nested scratch states, and drops an oversized idle root.
Active states apply the cap on return. Method lookup recency always uses LRU, independent of `BufferUseLruEviction`.

---

## Tuning by Scenario

The defaults (30 activity ticks of idle age, 5 seconds between sweeps, LRU pool retention with 512 distinct entries, both master switches on) are tuned for general-purpose
projects. Use the table below as a starting point when defaults do not fit.

| Scenario                         | Recommended settings                                                                                       | Rationale                                                                                                                                                       | When to call Trim explicitly                                                                                                                                                  |
| -------------------------------- | ---------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| High-throughput stable types     | `EvictionEnabled = true`, larger `IdleEvictionSeconds` (60 to 120), default tick, default pools            | A small set of message types is touched constantly. Long idle thresholds prevent sweeping slots that briefly empty between bursts.                              | Rarely. Defaults already match this shape.                                                                                                                                    |
| Mobile or low-memory titles      | `BufferMaxDistinctEntries` lowered (128 to 256), `BufferUseLruEviction = true`, default tick, default idle | Shrinking the pool cap reduces the number of retained collection objects, not the capacity of each object. LRU retains the most recently returned entries.      | Call `Trim(force: true)` on scene-load completion to drop pool entries that the loaded scene will not reuse.                                                                  |
| Dynamic types across scenes      | Default eviction, `EnableTrimApi = true`                                                                   | Each scene introduces a different set of targets and message types. Idle eviction handles steady-state cleanup; explicit trim handles transitions.              | `Trim(force: true)` on scene unload, scene additive load, or after a teardown of a scoped subsystem.                                                                          |
| Shipped title with minimal churn | `EvictionEnabled = false`, `EnableTrimApi = true`, `EvictionTickIntervalSeconds` left at default           | When the set of types and targets is fixed at startup, idle sweeps are pure overhead. Keeping the explicit API on lets you reclaim at well-defined transitions. | At explicit transitions: scene boundaries, post-bootstrap, before extended idle screens.                                                                                      |
| Leak diagnosis                   | `EvictionEnabled = true`, low `IdleEvictionSeconds` (1 to 5), low `BufferMaxDistinctEntries` (32 to 64)    | Aggressive caps and a short idle threshold expose slots that are not getting evicted because something is holding a registration live.                          | After a suspected leak, call `Trim(force: true)` and read `OccupiedTypeSlots` and `OccupiedTargetSlots`. Slots that survive a forced trim correspond to active registrations. |
| Editor safe-mode                 | `EvictionEnabled = false`, `EnableTrimApi = false`                                                         | Domain reload races and editor-time enter/exit play transitions can race a running sweep. Disabling both switches removes that risk in safe-mode bring-up.      | Re-enable the switches after the editor stabilizes.                                                                                                                           |

The settings asset hot-reloads, so you can change a row of this table by editing the asset rather than restarting the editor.

---

## Reading TrimResult

Every successful `Trim` call returns an `IMessageBus.TrimResult`. Its fields are read-only counters for the work the sweep performed:

- `TypeSlotsEvicted` aggregates bus type-cache entries, typed-handler slots and global slots reclaimed across all message types.
- `TargetSlotsEvicted` is the number of bus-side target or source context entries removed across all reclaimed `InstanceId`s.
- `PooledCollectionsEvicted` is the number of pooled collections dropped from shared pools (`DxPools` plus the bus-owned context-dictionary pool), per-bus reentrant
  reflexive-dispatch pools, and the detached per-bus priority leaf.
- `LiveTypeSlotsRemaining` is the count of occupied type slots remaining on the bus after the sweep. This is the same value `OccupiedTypeSlots` returns immediately after the sweep.

The struct also overrides `ToString()` so it renders as a single line in logs.

```csharp
using DxMessaging.Core;
using DxMessaging.Core.MessageBus;
using UnityEngine;

public static class MemoryReclamationLogger
{
    public static void LogForcedTrim()
    {
        IMessageBus.TrimResult result = MessageHandler.TrimAll(force: true);
        Debug.Log($"[DxMessaging] {result}");
        Debug.Log(
            $"[DxMessaging] reclaimed {result.TypeSlotsEvicted} type slots, "
                + $"{result.TargetSlotsEvicted} target slots, "
                + $"{result.PooledCollectionsEvicted} pooled collections; "
                + $"{result.LiveTypeSlotsRemaining} type slots still live."
        );
    }
}
```

For non-global buses, call `bus.Trim(force: true)` and inspect the result the same way.

---

## Diagnostics Counters

Two public counters on `IMessageBus` report current slot occupancy:

- `OccupiedTypeSlots` is the count of distinct per-message-type slots that are currently occupied on the bus.
- `OccupiedTargetSlots` is the count of distinct target or source context slots that are currently occupied on the bus.

Reading either counter has a cost proportional to the number of message types known to the bus. Snapshot the values at region boundaries, such as the start of a scene unload or
test and the end, rather than polling them every frame. A typical verification pattern:

1. Snapshot `OccupiedTypeSlots` and `OccupiedTargetSlots` at the start of a scoped operation.
1. Run the operation.
1. Call `Trim(force: true)` outside dispatch so empty slots can be reset.
1. Compare the post-trim counters against the snapshot. A difference can reveal registrations or retained empty storage that survived the operation.

The `TrimResult.LiveTypeSlotsRemaining` field is identical to a post-trim read of `OccupiedTypeSlots` and is the cheaper option when you have just called `Trim`.

---

## Troubleshooting

### I called Trim but nothing changed

`Trim` only reclaims empty slots. If a message type's typed-handler slot still has at least one active registration, the slot is preserved. Confirm with `OccupiedTypeSlots` before
and after the call and check that the registrations you expected to be torn down were actually deregistered.

If the result really is empty, check `EnableTrimApi` on the active settings asset. When it is false, both `IMessageBus.Trim` and `MessageHandler.TrimAll` return a default
`TrimResult` without doing any work. Set it to true (the default) or use a different settings asset.

If empty slots exist but were not reclaimed, the call may have run with `force: false` and slots may not yet have aged out. Pass `force: true` to ignore `IdleEvictionSeconds` and
reclaim every empty candidate.

### Memory keeps growing across scenes

Cross-scene growth usually comes from new `InstanceId`s introduced by each scene. Idle eviction will eventually reclaim the empty slots, but you can reclaim deterministically at
the transition. Call `MessageHandler.TrimAll(force: true)` (or `bus.Trim(force: true)` for non-global buses) on scene unload, after the previous scene's components have finished
tearing down. The result's `TargetSlotsEvicted` and `PooledCollectionsEvicted` fields confirm that the transition's targets were cleared.

If forced trim does not reduce the counters, an active registration is keeping the slot live. Audit components that survive scene boundaries (singletons, `DontDestroyOnLoad`
objects, container-managed services) and verify their tokens are deregistered when their owners go away.

### Idle sweeps don't seem to fire

Three settings gate idle sweeps:

- `EvictionEnabled` must be true. When it is false neither the inline emit-time path nor the PlayerLoop hook runs.
- `EvictionTickIntervalSeconds` controls the minimum interval between sweeps. A very large value defers sweeps; zero allows back-to-back sweeps but does not force one to run on
  every emit.
- `IdleEvictionSeconds` controls the activity-tick budget. Repeated touches reset a slot's age. Wall time alone does not advance this counter; the bus needs activity or due
  PlayerLoop sweeps. Lower the budget or call `Trim(force: true)` for a deterministic reclaim.

In the [plain .NET runtime build](../reference/compatibility.md#plain-net-runtime), the PlayerLoop hook and settings asset are unavailable. Buses use the built-in defaults.
Continue bus activity to drive idle sweeps, or call `Trim(force: true)` at a maintenance boundary on the same thread that owns the bus. Concurrent dispatch and maintenance are
unsupported.

---

## See Also

- [Runtime Settings reference](../reference/runtime-settings.md)
- [Runtime Message Bus Configuration](../advanced/runtime-configuration.md)
- [Diagnostics](diagnostics.md)
- [Performance](../architecture/performance.md)
