# Black Star Hydra 360 Pro Audit — Runtime Benchmark

**Benchmark date:** 2026-12-09  
**Target:** Black Star Hydra 360 Pro Audit source tree  
**Mode:** Full CLI audit; repair mode was not enabled

## Test setup

- Windows 11 Pro, version 10.0.26300
- Intel Core i5-6300U, 2 cores / 4 logical processors
- 15.9 GiB visible RAM
- .NET SDK 11.0.100; application target `net8.0-windows`
- The Release build succeeded with 0 warnings and 0 errors. The current build completed in 7.23 seconds.
- Three separate CLI processes audited Hydra's own project root with the full analyzer packs present. The runs did not use `--fix`.

The reported audit duration is Hydra's own elapsed time. Wall time was measured around the complete CLI process and includes process startup. Full mode runs deterministic gates, so these numbers represent end-to-end audit latency, not isolated scanner throughput.

## Full-pack benchmark

These three measurements were collected after correcting the SDK/compiler mismatch and before the latest auditor-precision changes.

| Run | Audit duration | CLI wall time | Findings | Critical / High / Medium / Warning / Low / Info | Policy-actionable | Files | Cached analyzer results reused |
|---|---:|---:|---:|---|---:|---:|---:|
| 1 | 66.9 s | 68.45 s | 5,567 | 51 / 11 / 64 / 5,333 / 100 / 8 | 528 | 86 | 58 |
| 2 | 60.3 s | 62.28 s | 5,568 | 51 / 11 / 64 / 5,333 / 100 / 9 | 528 | 86 | 144 |
| 3 | 67.5 s | 69.89 s | 5,568 | 51 / 11 / 64 / 5,333 / 100 / 9 | 528 | 86 | 144 |

- **Median audit duration:** 66.9 s
- **Median end-to-end wall time:** 68.45 s
- Finding totals varied by one low-severity item between runs; treat the count as slightly nondeterministic.

## Post-repair verification

After the latest auditor and code-quality changes, a new full-pack audit completed in **74.1 s** (**75.96 s CLI wall time**) and reported **5,539 findings** across 86 files: 17 critical, 5 high, 65 medium, 5,344 warning, 101 low, and 7 info. The application classified 528 as policy-actionable and reused 77 cached analyzer results. This is a single run on a changed source tree, so it is not included in the benchmark medians. The CLI returned exit code 1 because critical findings remain.

The Release build passed with 0 warnings and 0 errors, and all 38 built-in invariants passed.

## Corrections and limitations

- The initial 424–426 finding measurements are superseded: that temporary application output lacked `Analyzers\Roslyn` and did not load the full analyzer pack. They are not comparable to the full-pack results above.
- Audit findings are not equivalent to individually verified defects; full-pack analyzer output includes heuristic and style findings. The 528 policy-actionable figure is the application's policy classification, not a claim that every finding is a confirmed bug.
- No repair was run as part of this benchmark. Full mode may refresh normal build outputs and application caches.
- The previously supplied Elektra audit log is not part of this benchmark; it describes a different target.

## Conclusion

With the complete analyzer configuration, the three benchmark runs completed in **60.3–67.5 seconds** of audit time, with a **66.9-second median**. The post-repair single run completed in 74.1 seconds and reported 5,539 findings. These results supersede the earlier incomplete 424–426 finding benchmark.
