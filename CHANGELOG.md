# Changelog

## Unreleased

- Added persistent content-hash reuse for unchanged Grep and Roslyn file audits.
- Added fail-closed repair dispositions, Class A gating, and XML documentation scaffolding.
- Added expiring, evidence-backed suppressions and suppression-aware verdicts.
- Added mandatory post-repair verification with baseline compiler-diagnostic comparison, replayable edit journals, and an all-file audit ledger.
- Added SDK pinning, root build validation, and Windows CI for Release builds and invariants.
- Added a resizable dashboard with audit metric cards and a per-file severity graph browser.
- Repair no longer blocks on a failed or uncertain baseline gate; post-repair verification compares compiler diagnostics and rolls back only attributable regressions.
- Fixed diff-preview apply to retain mandatory build verification and corrected parsing of Windows absolute-path build diagnostics.
- Enforced post-repair verification for every modified file and made missing verification results explicit in repair summaries.
- Fixed provenance edit spans for length-increasing repairs and added a regression invariant for the reported out-of-range failure.
- Normalized temporary project-path suffixes in compiler diagnostics so shadow builds do not misclassify unchanged baseline errors as regressions.
- Fixed syntax-regression checks to tolerate source-offset shifts while still rejecting additional diagnostics; compiler-syntax repairs now inspect balanced files and remove the reported duplicate orphaned `GC.SuppressFinalize(this);` call.
- Aligned the pinned build SDK and CI with the compiler toolset version so the deterministic build gate runs under the supported MSBuild toolchain.
