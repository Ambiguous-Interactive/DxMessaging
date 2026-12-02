# Pilot preregistration (#510)

**Status: proposed protocol.** Owner approval of the final analysis rule is still required. This page consolidates the #510 contract and links the executable inputs; it is not a
confirmatory result and records no native pilot observation.

## Question

Can the protocol control false claims from identical implementations, sentinels, build layout, period, and host noise while detecting a materially useful effect with adequate power
and precision?

## Primary endpoint

The sentinel-normalized paired log-rate effect for each preregistered target row, with a one-sided 95% lower bound.

The dispatch targets are GlobalToOne, StructNoBox, Filtered, PostProcess, and FilteredPostProcess. GlobalToMany and KeyedToOne are untouched sentinels. SubUnsub uses a separate
lifecycle protocol.

## Independent unit and hierarchy

The executable pilot implements the issue's clean-pair design as a three-build palindrome. One palindrome is the independent unit. Each palindrome uses three independently clean
IL2CPP builds from the same source tree, with five launches per build. Cycles and emits are nested within launches. Host and Unity version remain fixed strata.

The checked-in schedule fixes 24 palindromes, 72 builds, and 360 launches across three day/order blocks. Each block contains both orientations for A/A, +3% boundary, +5% positive,
and +10% positive. This yields six independent units per condition.

## Randomization and order

[The schedule generator](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/scripts/unity/generate-pilot-schedule.py) balances C/A/C and A/C/A orientations, encoded
as ABA and BAB before unblinding. Launches use the complementary `ABBABAAB` and `BAABABBA` within-binary orders. Retain the seed, schedule bytes, and generator source hash. Verify
the assignment key against the hash in [the sealed schedule](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/.github/perf/pilot-schedule.v1.json).

## Estimator and interval

For each launch, subtract the mean log-rate ratio of the two sentinels from the row's log-rate ratio. Average the five launch effects per build. Compare the center build to the
mean of the outer builds, with the sign set by the treatment orientation. This contrast cancels linear elapsed-time drift only when the center measurement is halfway between the
outer measurements. Retain the elapsed times and check the effect of unequal spacing, period, and carryover before confirmation. The current reducer uses equal outer weights and
has no carryover term.

For each condition and row, the current reducer reports a one-sided 95% Student-t lower bound with five degrees of freedom. The same critical value gives the two-sided 90%
equivalence interval. Treat these per-row flags as pilot diagnostics. Each block contributes two palindromes per condition, and shared block effects can invalidate the independence
assumption. The [synthetic block sensitivity study](https://github.com/Ambiguous-Interactive/DxMessaging/issues/510#issuecomment-6874279085) records this limitation. Before
confirmation, validate interval coverage under the observed block structure and preregister the interval model, primary row, and either gatekeeping or Holm correction for any
selected secondary claims.

## Factors and workloads

- Raw delegate, C# event, MessagePipe, empty bus, direct handler, token handler, and full bus tax ladder.
- GlobalToOne, StructNoBox, Filtered, PostProcess, FilteredPostProcess, GlobalToMany, and KeyedToOne.
- Fan-out 1/16/64/256 and the canonical payloads.
- Period, carryover, clock, warm-up/stationarity, frequency, thermal, power-plan, host, Unity-line, and layout-hash factors.
- Build-pair, day/order block, player launch, and within-binary order.

## Controls and thresholds

Express each log bound as a rate change with `exp(bound) - 1` before comparing it to a percentage threshold. The reducer makes the equivalent comparisons against `log(0.97)` and
`log(1.03)` on the log scale.

- A/A controls must not produce a false win.
- Target superiority requires a one-sided 95% lower effect bound greater than `+3%`.
- A reachable affected row requires a one-sided 95% lower bound greater than `-3%`.
- An untouched sentinel or A/A control uses a TOST 90% interval wholly inside `[-3%, +3%]`.
- The pilot reducer centers sentinel rows on their shared mean. Equal movement can cancel in both normalized rows, as shown by the
  [synthetic sentinel check](https://github.com/Ambiguous-Interactive/DxMessaging/issues/510#issuecomment-7355727939). Require raw sentinel contrasts for equivalence before using
  these diagnostics to qualify a claim.
- #414 parity requires all six co-primary DxMessaging/MessagePipe lower bounds to be at least `0.90`.
- The design must provide at least 90% power at a preregistered true alternative strictly above `+3%`, not at the null boundary, plus a precision target.
- Synthetic bias, coverage, false-reject, power, and precision checks are pinned by
  [`CalibrationControlTests`](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/.net-tests/CalibrationControlTests.cs) and the calibration controls in the
  [performance methodology runbook](perf-benchmark-methodology.md).

## Invalidation

Reject the whole block, retaining its raw data, on manifest drift, pseudo-replication, duplicate builds, changed outer arms, source/tree mismatch, failed controls, moved sentinels,
optional peeking, or outcome-driven run invalidation. Apply health invalidation before revealing the assignment. Retain failed attempts alongside retries.

## Stopping rule

Stop confirmatory runtime work when positive controls are not detectable, A/A produces false wins, sentinels do not behave as controls, interval coverage fails, or the required
power or precision target needs more top-level replication than the preregistered feasible maximum. Keep the pilot sample fixed. The checked-in reducer enforces the original
54,000-second serialized runner cap. The [owner amendment](https://github.com/Ambiguous-Interactive/DxMessaging/issues/510#issuecomment-6094413182) raises the campaign cap to
64,800 seconds including prior usage. The checked-in reducer still needs the reviewed cap amendment and complete accounting before native collection can resume. Set the
confirmation sample size and numeric precision target before collecting fresh confirmation data.

## Analysis inputs

- [`scripts/unity/reduce-pilot-effects.py`](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/scripts/unity/reduce-pilot-effects.py)
- [`scripts/unity/confirm-pilot-controls.py`](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/scripts/unity/confirm-pilot-controls.py)
- [`scripts/unity/calibrate-pilot-work.py`](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/scripts/unity/calibrate-pilot-work.py)
- [`scripts/unity/simulate-pilot-controls.py`](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/scripts/unity/simulate-pilot-controls.py)
- [`.github/perf/pilot-analysis-controls.v1.json`](https://github.com/Ambiguous-Interactive/DxMessaging/blob/master/.github/perf/pilot-analysis-controls.v1.json), which pins the
  analysis source hash, seed, truth levels, and fixed replicates.

Pin the reducer and extractor source hashes in the work settings. Verify the source commit and tree, physical control calibration, and the audited Actions job ledger before
reduction.

## Immutable evidence

Retain raw cycles, hierarchy, randomized schedule, health telemetry, binary and layout hashes, controls, analysis source and environment, variance components, power and precision
calculation, intervals, diagnostics, and the decision. Publish evidence through the
[immutable publication and restore procedure](perf-evidence-bundles.md#durable-publication-contract).

## Limits

The complete native pilot is still pending. The synthetic controls validate the analysis rule only; they do not estimate host variance, build-pair, period, carryover, or health
effects, and they do not qualify confirmatory inference. SubUnsub calibration and owner approval remain open.
