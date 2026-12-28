# Benchmark workflows

`BlissBenchMark` has two run modes. Exploratory runs are convenient for local iteration, but their results are not suitable for formal performance claims:

```sh
dotnet run --configuration Release --project BlissBenchMark -- explore --filter '*Timer*'
```

Formal runs use a fixed BenchmarkDotNet configuration and require a unique run ID, a workload description, a preparation description, and an explicit filter:

```sh
dotnet run --configuration Release --project BlissBenchMark -- run \
  --id timer-update-2026-11-20 \
  --workload "update 5000 timers across 100 buckets" \
  --preparation "construct timer state outside the measured method" \
  -- --filter '*Timer*'
```

Formal runs must launch from a Release build and use .NET 8, three launches, five warmup iterations, and ten measured iterations. They accept only the BenchmarkDotNet `--filter` argument, preventing command-line overrides to the fixed configuration. BenchmarkDotNet output and a `manifest.json` containing the commit, worktree fingerprint, workload, preparation, full formal configuration (including logger, columns, exporter, and diagnoser), operating system, architecture, processor description and count, .NET environment, benchmark names, actual parameters, and mean durations are written under `BlissBenchMark/artifacts/<run-id>/`. This directory is intentionally ignored by Git; preserve the artifacts locally when a run needs to be reviewed or compared. The manifest does not contain user names or absolute paths.

Compare only runs with equivalent workload and preparation descriptions, matching BenchmarkDotNet configuration and environment, and exactly matching benchmark cases and parameters:

```sh
dotnet run --configuration Release --project BlissBenchMark -- compare \
  --baseline timer-update-before \
  --candidate timer-update-after
```

If there is no comparable baseline, record that explicitly instead of reporting a percentage:

```sh
dotnet run --configuration Release --project BlissBenchMark -- no-baseline \
  --candidate timer-update-after \
  --reason "No equivalent implementation exists"
```

Exploratory runs do not create formal manifests. A formal manifest is written only after BenchmarkDotNet completes successfully. Benchmark runs are intentionally not part of routine pull-request CI. For a performance conclusion, manually record the run IDs, measured result, environment, and relevant limitations in the project documentation alongside the change.

## Main internal gateway results for #39

Formal comparison: `issue39-main-gateway-baseline-v2` against `issue39-main-gateway-candidate-v4`. Both runs used the workload “MessageSender RPC and one-way batches (1 and 16) over loopback UDP using a local peer” and prepared Root, Main, network drivers, and peer before each measured iteration. Configuration was BenchmarkDotNet 0.15.2 on .NET 8.0.19, three launches, five warmups, and ten measurement iterations, with `MemoryDiagnoser`.

Environment: macOS Darwin 25.6.0, Apple M1 Pro (10 processors), .NET SDK 8.0.413. Mean time and managed allocation are per benchmark invocation (one batch).

| Route | Batch | Baseline mean | Candidate mean | Time change | Baseline allocated | Candidate allocated |
|---|---:|---:|---:|---:|---:|---:|
| RPC | 1 | 11.43 ms | 10.94 ms | -4.25% | 33,127 B | 58,281 B |
| RPC | 16 | 13.58 ms | 16.27 ms | +19.82% | 419,545 B | 477,442 B |
| One-way | 1 | 9.96 ms | 9.94 ms | -0.20% | 41,863 B | 42,009 B |
| One-way | 16 | 9.97 ms | 9.98 ms | +0.12% | 202,698 B | 230,297 B |

One-way timing is effectively unchanged. RPC batch 1 is also inconclusive: baseline and candidate 99.9% confidence intervals overlap (10.30–12.55 ms and 10.25–11.63 ms). RPC batch 16 is noisy and the intervals overlap (11.16–15.99 ms and 13.64–18.89 ms); do not infer a definite timing regression from its +19.82% mean. Managed allocation increased in all candidate cases except that one-way batch 1 remained nearly flat; most notably RPC batch 1 increased by about 76%. This loopback benchmark includes UDP scheduling and polling and does not isolate gateway CPU cost. Treat the results as an end-to-end local comparison, not a claim about production network latency.

## Internal message enqueue results for #40

Formal comparison: `issue40-enqueue-baseline-v2` against `issue40-enqueue-candidate-v2`. Both runs measured one-message and 16-message internal queue admission batches, draining the target queue immediately after each batch. The live unmanaged Root route, process options, reusable message, and drain list were prepared outside measurement. Configuration was BenchmarkDotNet 0.15.2 on .NET 8.0.19, three launches, five warmups, and ten measurement iterations, with `MemoryDiagnoser`.

Environment: macOS Darwin 25.6.0, Apple M1 Pro (10 processors), .NET SDK 8.0.413. Mean time and managed allocation are per message; confidence intervals are 99.9%.

| Workload | Baseline mean | Candidate mean | Time change | Baseline allocated | Candidate allocated |
|---|---:|---:|---:|---:|---:|
| Single-message admission and drain | 44.87 ns | 44.16 ns | -1.58% | 0 B | 0 B |
| 16-message admission batch and drain | 39.68 ns | 39.73 ns | +0.13% | 0 B | 0 B |

Both confidence intervals overlap (single-message baseline 44.13–45.61 ns, candidate 43.98–44.35 ns; batch baseline 39.58–39.77 ns, candidate 39.62–39.84 ns). The measurements do not show a clear timing change or managed allocation from the admission lock. This benchmark includes queue draining and does not isolate concurrent stop transitions or network dispatch.

## Root ownership in benchmark preparation

Root benchmarks create their Roots through `BenchmarkRootAccess.createRoot`, which binds each Root to the creating thread with `AssignScheduling(MainThread, current thread)` during setup, matching the unmanaged test fixtures. The ownership binding belongs to preparation: measured methods, parameters, and the timing boundary are unchanged. When no logger is installed, the helper installs a silent logger so setup logging does not fail with a null reference.

## Entity read-only view baseline for #129

Run `dotnet run --configuration Release --project BlissBenchMark -- explore --filter '*EntityReadOnlyView*'` for exploration. The formal baseline used:

```sh
dotnet run --configuration Release --project BlissBenchMark -- run --id issue129-readonly-baseline-v3 --workload "Entity children/components empty, first, cached and release-remount; 64x1024 reads or 256 independent owners" --preparation "prepare registered Root and entities outside timing; clear dictionary pool before lifecycle iteration; retain and probe exposed views outside timing" -- --filter '*EntityReadOnlyView*'
dotnet run --configuration Release --project BlissBenchMark -- no-baseline --candidate issue129-readonly-baseline-v3 --reason "No equivalent historical read-only view benchmark exists"
```

The second command reported `NO COMPARABLE BASELINE for issue129-readonly-baseline-v3: No equivalent historical read-only view benchmark exists`. This run is the future baseline, not a historical improvement: the earlier writable getter is not the same API. The manifest and raw JSON/log are retained locally under ignored `BlissBenchMark/artifacts/issue129-readonly-baseline-v3/`. Source: `d303dcd04b2c70542f495242fdc22fe91cf203f9`, dirty worktree fingerprint `f8381a6de6eb0ec0330160428c4808c0f2a23f6cfbedbe8030c982ce6add2a05`; the pre-measurement snapshot includes both new source files and the then-current README.

Release, BDN 0.15.2, .NET SDK 8.0.413/runtime 8.0.19, macOS 26.6.2 arm64/Darwin 25.6.0, Apple M1 Pro. Three launches each used five warmups and ten measurements. Results are per getter or per removal/remount pair, with 99.9% confidence intervals; `N` is retained/actual measurements (the difference is removed outliers). B/op comes from the full JSON MemoryDiagnoser report.

| Case | Relation / exposed | Mean ns | 99.9% CI ns | N | B/op |
|---|---|---:|---:|---:|---:|
| Empty | Children | 3.193 | 3.187–3.198 | 29/30 | 0 |
| Cached | Children | 3.180 | 3.174–3.187 | 29/30 | 0 |
| First | Children | 21.294 | 21.065–21.522 | 29/30 | 40 |
| Empty | Components | 2.880 | 2.861–2.900 | 30/30 | 0 |
| Cached | Components | 2.867 | 2.863–2.870 | 29/30 | 0 |
| First | Components | 21.520 | 21.411–21.629 | 28/30 | 40 |
| Release/remount | Children / false | 528.772 | 513.833–543.710 | 30/30 | 153 |
| Release/remount | Children / true | 595.791 | 569.142–622.440 | 30/30 | 265 |
| Release/remount | Components / false | 549.484 | 533.535–565.432 | 30/30 | 129 |
| Release/remount | Components / true | 617.011 | 592.008–642.014 | 30/30 | 241 |

Empty/cached batches read 64 owners 1,024 times and write each result to a preallocated array; first access uses 256 newly prepared owners. First and lifecycle iterations ran with invocation/unroll count 1. Lifecycle prepares 256 owners, clears the dictionary pool, removes all last members, then remounts 256 prepared members. It retains old dictionary references for identity verification; exposed views remain empty and no old dictionary is reused, while unexposed runs verify actual reuse. After timing, a temporary insertion into each old exposed dictionary verifies the old view follows that dictionary and is removed again. Global fixture setup also retains 64 empty and 64 prewarmed owners in every case. Setup, validation, and cleanup are outside timing; loops, branches, array writes, entity destruction, mounting and registration are included where applicable. These costs and retained objects affect interpretation; B/op is not retained memory.

The `BlissBenchMark.Test` cases exercise benchmark preparation and verification, not production behavior; each runs in a separate `dotnet vstest` process to isolate registry and pool state.

High-priority setup was denied on every process, including a separate retry. First/lifecycle iterations are short and their confidence intervals reflect substantial variation; treat timing as environment-specific, not a regression claim. No other BDN warning sections appeared. MemoryDiagnoser's JSON reports 0 B/op for empty/cached (shown as `-` in the console) and zero Gen0/1/2 collections in its diagnostic sample; this is not a universal zero-allocation or GC guarantee. Exposed/unexposed and empty/first/cached are different states, not interchangeable historical comparisons. This .NET benchmark does not measure Unity Editor/Player or a real Server runtime.

## Entity read-only view cleanup boundary for #140

Formal run `issue140-readonly-candidate` repeated the #129 workload and preparation above with the same 10 cases and formal configuration. Its manifest records base `667107c9d3764ecf45400427a36a0d62e58dfe5c` and pre-measurement worktree fingerprint `e4ee925387227a53f420d3b2a098c0bee98316b6e3cf6c88ae4b113d21d696f3`. Manifest, full JSON and log are retained under ignored `BlissBenchMark/artifacts/issue140-readonly-candidate/`. The `compare` command accepted the matching manifest metadata against `issue129-readonly-baseline-v3`; however, removing the completion flag deliberately changed the timed harness, so this is not a production performance comparison.

Release, BDN 0.15.2, .NET SDK 8.0.413/runtime 8.0.19, macOS 26.6.2 arm64/Darwin 25.6.0, Apple M1 Pro; three launches, five warmups and ten measurements. Values are per getter or removal/remount pair. `N` is retained/actual workload measurements; intervals are 99.9%.

| Case | Relation / exposed | #129 mean ns | #140 mean ns | #140 99.9% CI ns | N | B/op |
|---|---|---:|---:|---:|---:|---:|
| Empty | Children | 3.193 | 2.931 | 2.914–2.948 | 27/30 | 0 |
| Cached | Children | 3.180 | 3.139 | 2.913–3.365 | 29/30 | 0 |
| First | Children | 21.294 | 22.595 | 21.846–23.344 | 30/30 | 40 |
| Empty | Components | 2.880 | 2.938 | 2.927–2.950 | 28/30 | 0 |
| Cached | Components | 2.867 | 2.952 | 2.933–2.971 | 28/30 | 0 |
| First | Components | 21.520 | 22.267 | 21.775–22.760 | 27/30 | 40 |
| Release/remount | Children / false | 528.772 | 546.661 | 528.156–565.166 | 29/30 | 153 |
| Release/remount | Children / true | 595.791 | 607.422 | 576.824–638.020 | 30/30 | 265 |
| Release/remount | Components / false | 549.484 | 560.076 | 545.198–574.953 | 29/30 | 129 |
| Release/remount | Components / true | 617.011 | 646.358 | 609.827–682.890 | 30/30 | 241 |

Empty/cached verification now runs in target-specific global cleanup instead of setting a flag inside the measured method; all other workload and fixture boundaries remain as described above. An exploratory run with `--keepFiles` retained the generated runner and confirmed each target's cleanup binding. High-priority setup was denied; the cached Children interval is particularly wide, and first/lifecycle iterations remain short. Allocation figures are MemoryDiagnoser samples, not retained-memory measurements or universal zero-allocation guarantees. Do not infer a production speedup or regression from these measurements.

## Root setup refactor results for #72

Formal comparison: `char-sched-before-b72` against `char-sched-after-b72`. Both runs used the workload “character scheduling update with 100 and 1000 characters” and the preparation “Root, World and characters constructed outside the measured method”. The baseline is commit `4529901` in a temporary worktree with a minimal patch that only binds Root ownership and installs a silent logger during setup (the same preparation the #73 fix introduced), because `4529901` alone cannot run Root benchmarks. Configuration was BenchmarkDotNet 0.15.2 on .NET 8.0.19, three launches, five warmups, and ten measurement iterations, with `MemoryDiagnoser`.

Environment: macOS Darwin 25.6.0, Apple M1 Pro (10 processors), .NET SDK 8.0.413.

| Benchmark | Baseline mean (99.9% CI) | Candidate mean (99.9% CI) | Mean change |
|---|---:|---:|---:|
| Frame, 100 characters | 167,964 ns (158,069–177,860) | 161,140 ns (151,619–170,661) | -4.06% |
| FrameWithMotors, 100 characters | 519,181 ns (499,903–538,458) | 487,589 ns (471,929–503,249) | -6.08% |
| CreateAndDispose, 100 characters | 2,914,274 ns (2,849,135–2,979,412) | 2,869,978 ns (2,789,900–2,950,055) | -1.52% |
| Frame, 1000 characters | 1,712,009 ns (1,609,450–1,814,568) | 1,628,587 ns (1,496,105–1,761,069) | -4.87% |
| FrameWithMotors, 1000 characters | 4,994,943 ns (4,604,665–5,385,221) | 4,617,951 ns (4,374,456–4,861,447) | -7.55% |
| CreateAndDispose, 1000 characters | 28,070,806 ns (22,028,244–34,113,368) | 27,609,231 ns (21,215,480–34,002,982) | -1.64% |

Every 99.9% confidence interval overlaps between the two runs. The setup-boundary refactor shows no measurable timing change; the lower candidate means are inside the observed noise and must not be reported as an improvement. This comparison covers `CharacterSchedulingBenchmark` only; the other benchmarks were reviewed for code movement and were not formally compared.

## RootSchedulingMode benchmark for #169

`RootSchedulingModeBenchmark.CompleteFrame` compares `MainThread` and `DedicatedThread` over the same completed-frame workload: 1, 10, or 100 top-level Roots, each with one child Root and two active GameplayWorlds. Both modes use `RootManager.Create(..., useInitializationGate:true)`. The benchmark performs World Early/Update/Late and waits until every participant's update count advances; setup and cleanup (including the root initializer callback that adds the child and worlds on the owner) are outside the measured method.

The final Formal run ID, environment, descriptive means and evidence paths are recorded in the #169 completion-gate issue comment and the run's `manifest.json` under `BlissBenchMark/artifacts/<run-id>/` (raw JSON alongside). Configuration: BDN 0.15.2, .NET 8.0.19, macOS 26.6.2 arm64 / Apple M1 Pro, 3 launches, 5 warmups, 10 iterations, MemoryDiagnoser. The runner validates commit/worktree fingerprint and host environment, requires both modes for all three counts, and rejects incomplete or malformed manifests as invalid reports (not N/A).

The Dedicated values include dispatch/poll/completion wait for a frame and are not a throughput improvement claim. This is descriptive evidence only: no threshold, automatic scheduling switch, or cross-machine claim. See `docs/plans/Bliss.ServerTestEnvironmentPlan.md` #169 S3 for the method and limits.
