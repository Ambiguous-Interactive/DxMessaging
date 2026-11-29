# Runtime Settings

Explicit [sticky state](../guides/sticky-messages.md) has no eviction setting. `Trim` and the idle-eviction settings preserve retained current values. Publishers own their lifetime
through replacement and `ClearLatest<T>`; reset clears the built-in default bus's state.

[Back to Reference](reference.md) | [Memory Reclamation Guide](../guides/memory-reclamation.md) | [Runtime Configuration](../advanced/runtime-configuration.md)

---

The `DxMessagingRuntimeSettings` ScriptableObject controls memory-reclamation policy and pool sizing for DxMessaging. This page is the canonical reference for the asset, its
parameters, and the public APIs that consume them.

In 4.0, empty handler contexts removed during dispatch use the existing idle sweep policy after dispatch returns. `Trim(force: true)` reclaims them once no emission is active.
Empty contexts removed outside dispatch are reclaimed immediately. Per-handler bus storage is released when its last typed slot is trimmed or the bus resets; this needs no
additional setting.

For tuning guidance and scenario-driven recommendations, see the [Memory Reclamation guide](../guides/memory-reclamation.md).

---

## Overview

`DxMessagingRuntimeSettings` is a ScriptableObject that ships with the package and is loaded once per AppDomain during the first message-bus construction via
`Resources.Load<DxMessagingRuntimeSettings>("DxMessagingRuntimeSettings")`. On a load miss the runtime hands out a defaulted in-memory instance so the package always has a usable
settings object. Field changes raise `SettingsChanged`, which live buses subscribe to so they can re-apply caps without recreation. In 4.0, validation queues one notification per
asset until an idle Editor update. Edits made during compilation or import stay pending until the Editor is idle; subscribers then read the latest values.

The plain [.NET runtime build](compatibility.md#plain-net-runtime) does not include this provider or its `ScriptableObject` settings type. Buses use the built-in defaults; there is
no `Current` property to call outside Unity. Use the bus diagnostics properties, registration-log capacity, and explicit `Trim` APIs for per-bus control.

---

## Asset Location

The asset must live under any `Resources/` folder so that `Resources.Load` can find it at runtime. The recommended path is:

```text
Assets/Resources/DxMessagingRuntimeSettings.asset
```

Two creation paths put the asset in place:

- `Assets > Create > Wallstop Studios > DxMessaging > Runtime Settings`. The asset's `[CreateAssetMenu]` entry; the asset is created in the currently selected folder. Move it under
  a `Resources/` folder afterwards.
- `Assets > Create > Wallstop Studios > DxMessaging > Runtime Settings (in Resources)`. The editor menu helper that creates `Assets/Resources/DxMessagingRuntimeSettings.asset`
  directly, creating the `Assets/Resources` folder if it does not already exist.

After validation, an idle Editor update warns when the asset path lies outside a `Resources/` folder because `Resources.Load` would not find it there.

---

## Parameter Reference

| Name                           | C# property                   | Type  | Default                                      | Min | Tooltip                                                                                                                                                                                                                                                                                                                                                                            | Hot-reload | When to change                                                                                                                |
| ------------------------------ | ----------------------------- | ----- | -------------------------------------------- | --- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ---------- | ----------------------------------------------------------------------------------------------------------------------------- |
| Idle Eviction Seconds          | `IdleEvictionSeconds`         | float | 30.0                                         | 0   | Legacy-named idle-age budget in bus activity ticks, rounded up. Empty slots become eligible when their age exceeds this budget. Wall time controls sweep cadence only.                                                                                                                                                                                                             | Yes        | Lower for leak diagnosis or aggressive reclaim; raise for high-throughput scenarios where slots empty briefly between bursts. |
| Buffer Max Distinct Entries    | `BufferMaxDistinctEntries`    | int   | 512                                          | 0   | Caps retained pool entries, empty priority-leaf size, successful reflexive method lookups, and each reflexive scratch buffer capacity. Zero disables retention. Reflexive method lookups always use LRU; the one-entry spare has no eviction order.                                                                                                                                | Yes        | Lower on memory-constrained targets; raise when profiling shows repeated lookup or scratch allocation from a small cap.       |
| Buffer Use LRU Eviction        | `BufferUseLruEviction`        | bool  | true                                         | --  | When true, shared and per-bus collection pools use LRU eviction; otherwise pools behave as a bounded LIFO stack.                                                                                                                                                                                                                                                                   | Yes        | Switch to LIFO when access patterns are short-lived bursts; keep LRU for steady-state reuse.                                  |
| Enable Trim API                | `EnableTrimApi`               | bool  | true                                         | --  | When true, IMessageBus.Trim performs its work; when false it is a no-op returning default. Lets shipped titles disable on-demand reclamation.                                                                                                                                                                                                                                      | Yes        | Disable in shipped titles that do not call Trim and do not want third-party code to force a sweep.                            |
| Eviction Tick Interval Seconds | `EvictionTickIntervalSeconds` | float | 5.0                                          | 0   | Minimum interval in seconds between idle sweeps. Emit-time idle eviction samples the clock periodically instead of at the top of every Emit, and sweeps only when this much wall time has elapsed since the last sweep. A sweep that evicts nothing leaves dispatch plans valid; a sweep that evicts any slot re-plans every cached message type on that bus on its next emission. | Yes        | Raise to reduce sweep frequency on busy hot paths; lower for tighter reclaim cadence.                                         |
| Eviction Enabled               | `EvictionEnabled`             | bool  | true                                         | --  | Master switch for idle-time eviction. When false neither inline emit-time sweeps nor PlayerLoop sweeps run; explicit Trim still works (gated by EnableTrimApi). A sweep that evicts nothing leaves dispatch plans valid and never forces a re-plan; an eviction invalidates every cached message type on that bus.                                                                 | Yes        | Disable when you only want explicit Trim to reclaim, or during editor safe-mode bring-up.                                     |
| Message Buffer Size            | `MessageBufferSize`           | int   | `IMessageBus.DefaultMessageBufferSize` (100) | 0   | Diagnostic message buffer size used when the bus is constructed. Mirrors IMessageBus.DefaultMessageBufferSize so the runtime asset can override the global default without touching code.                                                                                                                                                                                          | Yes        | Raise for longer history when debugging; set to 0 to discard emission history and skip the ring buffer.                       |
| Registration Log Capacity      | `RegistrationLogCapacity`     | int   | 1024                                         | 0   | Maximum registration-history entries per bus. Oldest entries are overwritten; zero disables storage.                                                                                                                                                                                                                                                                               | Yes        | Raise for a longer registration trace; set to 0 to discard registration history.                                              |

`IdleEvictionSeconds` retains its legacy name. The bus rounds its value up to an integer activity-tick budget and requires a strictly greater age before eviction. Register,
deregister and emit operations advance the counter. A due PlayerLoop sweep advances it once; the hook does not add a tick on every frame. With the default budget of 30, 30
subsequent ticks retain an empty slot and the 31st makes it eligible. `EvictionTickIntervalSeconds` separately controls the minimum wall time between automatic sweeps. Explicit
`Trim` checks the current age without advancing it; use `Trim(force: true)` to reclaim a quiet bus without waiting for more activity.

The `Min` column reflects the `[Min(...)]` attribute that the editor enforces on numeric fields. Editor-time `OnValidate` clamps negative values back to zero immediately.
Asset-path checks and `SettingsChanged` delivery wait for an idle Editor update.

---

## Public Constants

`DxMessagingRuntimeSettings` exposes four `public const` fields so scripts can reference the same defaults the asset ships with:

| Constant                             | Type     | Value                          | Purpose                                                                                                                              |
| ------------------------------------ | -------- | ------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------ |
| `ResourceName`                       | `string` | `"DxMessagingRuntimeSettings"` | Resource name (no extension) used by `Resources.Load`.                                                                               |
| `DefaultBufferMaxDistinctEntries`    | `int`    | 512                            | Default cap for retained pool entries, priority-leaf size, successful reflexive lookups, and each reflexive scratch buffer capacity. |
| `DefaultIdleEvictionSeconds`         | `float`  | 30                             | Default counter-age budget before an empty slot becomes eligible; the legacy name retains Seconds.                                   |
| `DefaultEvictionTickIntervalSeconds` | `float`  | 5                              | Default minimum interval between idle sweeps, in seconds.                                                                            |

Reference these constants from test fixtures and bootstrap code rather than duplicating literal values.

---

## Public Diagnostic API

These APIs let runtime and test code inspect occupancy and request explicit reclamation. All four are stable public surface.

### `IMessageBus.OccupiedTypeSlots`

```csharp
int OccupiedTypeSlots { get; }
```

Number of message-type slots currently occupied on this bus. The read cost grows with the number of distinct message types known to the bus, so snapshot it at region boundaries
rather than reading it in a tight loop.

### `IMessageBus.OccupiedTargetSlots`

```csharp
int OccupiedTargetSlots { get; }
```

Number of currently occupied per-context target or source slots on this bus. Counts (type, target) tuples: five distinct message types each with the same target ID counts as 5,
not 1. Same aggregation behavior as `OccupiedTypeSlots`.

### `IMessageBus.Trim`

```csharp
TrimResult Trim(bool force = false);
```

Reclaim empty message slots and pooled collections owned by this bus. When `force` is true, the call ignores idle-age thresholds and drains shared pools to zero. When `force` is
false, only slots past the configured idle threshold are eligible. The call is a no-op returning `default(TrimResult)` when `EnableTrimApi` is false.

On plain .NET hosts, call `Trim(force: true)` on the owning thread outside dispatch when you need deterministic reclamation. Repeating `Trim()` does not advance idle age, so a
quiet bus may retain empty slots. Unity headless players use the same automatic loop as other players. The automatic PlayerLoop sweep hook is only installed on Unity 2021.3 or
newer player and editor hosts. It runs without new messages. `EvictionEnabled` gates this automatic path; `EnableTrimApi` gates explicit trim calls separately.

`BufferMaxDistinctEntries` limits how many collection objects each shared pool retains. It does not limit total retained bytes or resize every pooled collection. For example,
clearing a pooled list removes its elements but preserves its backing capacity. Forced trim releases pooled objects for collection. Reflexive scratch buffers have the separate
per-buffer capacity limit described above.

### `MessageHandler.TrimAll`

```csharp
public static IMessageBus.TrimResult TrimAll(bool force = false);
```

Convenience wrapper that calls `Trim` on the global message bus. Same `force` semantics as `IMessageBus.Trim`.

### `IMessageBus.TrimResult`

```csharp
public readonly struct TrimResult : IEquatable<TrimResult>
{
    public int TypeSlotsEvicted { get; }
    public int TargetSlotsEvicted { get; }
    public int PooledCollectionsEvicted { get; }
    public int LiveTypeSlotsRemaining { get; }
    public bool Equals(TrimResult other);
}
```

| Field                      | Description                                                                                                                                                                                 |
| -------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `TypeSlotsEvicted`         | Aggregate number of bus type-cache entries, typed-handler slots and global slots reclaimed.                                                                                                 |
| `TargetSlotsEvicted`       | Number of bus target or source context entries removed.                                                                                                                                     |
| `PooledCollectionsEvicted` | Number of pooled collections dropped from shared pools (`DxPools` plus the bus-owned context-dictionary pool), per-bus reflexive-dispatch pools, and the per-bus empty priority-leaf spare. |
| `LiveTypeSlotsRemaining`   | Number of occupied type slots remaining after the trim; equal to a post-trim read of `OccupiedTypeSlots`.                                                                                   |

The struct overrides `ToString()` and implements equality on all four fields.

---

## Hot-Reload Semantics

`DxMessagingRuntimeSettings` raises the static event `DxMessagingRuntimeSettings.SettingsChanged` on an idle Editor update after validation. In 4.0, `OnValidate` clamps only local
fields and queues the asset; it does not inspect the AssetDatabase or invoke subscribers. Repeated validations of one asset coalesce, and subscribers read its latest values on the
main Editor thread. Compilation and import postpone delivery. A destroyed queued asset is discarded. Validation requested by a subscriber waits for another update. Transient
fallback creation does not broadcast defaults on that update. Subscribers should be small and re-entrancy-safe.

```csharp
public static event Action<DxMessagingRuntimeSettings> SettingsChanged;
```

Existing buses subscribe to the event and call `ApplyRuntimeSettings`, which re-applies the eviction toggles, idle threshold, tick interval, pool caps, retention mode, and message
buffer size without recreating the bus. The shared `DxPools` pools, the bus-owned context-dictionary pool, each bus's reentrant reflexive-dispatch pool, and the one-entry per-bus
empty priority-leaf spare reapply the new cap. Lowering the cap below the spare's distinct-handler high-water drains it immediately. LRU selection does not affect a one-entry
spare. Live registrations are not disturbed.

In 4.0, the cap also bounds the shared per-bus reflexive method lookup count and each retained scratch buffer's capacity. Failed lookups are not cached. Method lookup eviction
always uses LRU; `BufferUseLruEviction` still selects the nested scratch pool's retention order. Lowering the cap evicts excess method entries, shrinks their backing dictionary,
drains cached nested scratch states, and drops an oversized idle root. Active traversal checks the current cap when its lease ends. Forced trim clears method lookups and idle
scratch storage; active leases finish safely but do not return their state to the pool after that trim.

The `RuntimeInitializeOnLoadMethod(SubsystemRegistration)` hook clears `SettingsChanged` subscribers when a new domain loads, preventing stale subscriptions from previous Play mode
sessions from firing.

---

## Settings lifetime

Use `DxMessagingRuntimeSettingsProvider.Current` to read the resource asset or its default fallback. The provider clears its cached reference on player subsystem initialization and
`DxMessagingStaticState.Reset()`, then loads settings on the next read. Reset also destroys the default fallback created by the provider. Destruction is immediate outside Play mode
and completes at the end of the frame in a player. Read `Current` again after reset instead of retaining that fallback. Resource assets remain alive. Before an Editor assembly
reload, the provider immediately releases its owned fallback. An Editor-only serialized owner preserves any fallback created by a later reload callback until the provider next
reads or resets it; it creates no settings asset on disk.

4.0 removes the test-only `DxMessagingRuntimeSettingsProvider.Override` API. Configure `Assets/Resources/DxMessagingRuntimeSettings.asset` for application settings. Keep fixture
configuration and restoration in test assemblies.

---

## See Also

- [Memory Reclamation guide](../guides/memory-reclamation.md)
- [Runtime Configuration](../advanced/runtime-configuration.md)
- [Diagnostics](../guides/diagnostics.md)
- [Performance](../architecture/performance.md)
