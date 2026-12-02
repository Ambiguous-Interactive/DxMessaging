# Pilot preregistration (#510)

**Status: proposed protocol.** Owner approval of the final analysis rule is still required. This page consolidates the #510 contract and links the executable inputs; it is not a
confirmatory result and records no native pilot observation.

## Question

Can the protocol control false claims from identical implementations, sentinels, build layout, period, and host noise while detecting a materially useful effect with adequate power
and precision?

## Primary endpoint

The sentinel-normalized paired log-rate effect for each preregistered target row, with a one-sided 95% lower bound.

Target rows are GlobalToOne, StructNoBox, Filtered, SubUnsub, GlobalToMany, and KeyedToOne. FilteredPostProcess is secondary where the paired protocol supports it. Every affected
row declares at least two untouched sentinels.

## Independent unit and hierarchy

One matched clean IL2CPP build pair is the independent unit. Five player launches per binary and the cycles inside a launch are nested subsamples; emits are not replicates. Host
and Unity version remain fixed strata until enough levels exist to generalize.

The pilot requires at least five independently clean identical-source build pairs, five launches per binary, and at least three day/order blocks. Same-implementation A/A controls
and +3%, +5%, and +10% injected effects are included in the same hierarchy.

## Randomization and order

[`scripts/unity/generate-pilot-schedule.py`](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/scripts/unity/generate-pilot-schedule.py) seals the schedule and
assignment key before collection. It balances C/A/C versus A/C/A orientation and uses the complementary `ABBABAAB` and `BAABABBA` within-binary orders. The seed, schedule bytes,
and generator source hash are retained with the assignment key.

## Factors and workloads

- Raw delegate, C# event, MessagePipe, empty bus, direct handler, token handler, and full bus tax ladder.
- GlobalToOne, StructNoBox, Filtered, PostProcess, FilteredPostProcess, GlobalToMany, and KeyedToOne.
- Fan-out 1/16/64/256 and the canonical payloads.
- Period, carryover, clock, warm-up/stationarity, frequency, thermal, power-plan, host, Unity-line, and layout-hash factors.
- Build-pair, day/order block, player launch, and within-binary order.

## Controls and thresholds

- A/A controls must not produce a false win.
- Target superiority requires a one-sided 95% lower effect bound greater than `+3%`.
- A reachable affected row requires a one-sided 95% lower bound greater than `-3%`.
- An untouched sentinel or A/A control uses a TOST 90% interval wholly inside `[-3%, +3%]`.
- #414 parity requires all six co-primary DxMessaging/MessagePipe lower bounds to be at least `0.90`.
- The design must provide at least 90% power at a preregistered true alternative strictly above `+3%`, not at the null boundary, plus a precision target.
- Synthetic bias, coverage, false-reject, power, and precision checks are pinned by
  [`CalibrationControlTests`](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/.net-tests/CalibrationControlTests.cs) and the calibration controls in the
  [performance methodology runbook](perf-benchmark-methodology.md).

## Invalidation

Reject the whole block, retaining its raw data, on manifest drift, pseudo-replication, duplicate builds, changed outer arms, source/tree mismatch, failed controls, moved sentinels,
optional peeking, or outcome-driven run invalidation. A retry or replay does not erase an earlier failure.

## Stopping rule

Stop confirmatory runtime work when positive controls are not detectable, A/A produces false wins, sentinels do not behave as controls, interval coverage fails, or the required
power/precision needs more top-level replication than the preregistered feasible maximum. Improve measurement before resuming.

## Analysis inputs

- [`scripts/unity/reduce-pilot-effects.py`](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/scripts/unity/reduce-pilot-effects.py)
- [`scripts/unity/confirm-pilot-controls.py`](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/scripts/unity/confirm-pilot-controls.py)
- [`scripts/unity/calibrate-pilot-work.py`](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/scripts/unity/calibrate-pilot-work.py)
- [`scripts/unity/simulate-pilot-controls.py`](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/scripts/unity/simulate-pilot-controls.py)
- [`.github/perf/pilot-analysis-controls.v1.json`](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/.github/perf/pilot-analysis-controls.v1.json), which pins the
  analysis source hash, seed, truth levels, and fixed replicates.

The paired hierarchy, randomized schedule, estimator, interval, multiplicity, and stopping rule above define the analysis. SubUnsub uses its separate lifecycle protocol.

## Immutable evidence

Retain raw cycles, hierarchy, randomized schedule, health telemetry, binary and layout hashes, controls, analysis source and environment, variance components, power and precision
calculation, intervals, diagnostics, and the decision. Publish evidence through the
[immutable publication and restore procedure](perf-evidence-bundles.md#durable-publication-contract).

## Limits

No native pilot has been collected. The synthetic controls validate the analysis rule only; they do not estimate host variance, build-pair, period, carryover, or health effects,
and they do not qualify confirmatory inference. SubUnsub calibration and owner approval remain open.
