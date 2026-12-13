# Black Star Hydra 360 Pro Audit

**Black Star Hydra 360** is a Windows desktop code-audit, analysis, repair, and project-harmonization application. It combines fast pattern scanning with Roslyn syntax-tree analysis, deterministic tool gates, specialist reviews, and a guarded repair workflow.

> Created by **Justin Linwood Ross** · Farmington, Maine · **November 26, 2026**

## At a glance

| Capability | What it does |
|---|---|
| Audit | Six selectable modes, from fast pattern scanning to deep multi-pass review |
| Analysis | Grep rules, Roslyn AST checks, performance/memory analysis, eight specialist domains, external analyzers |
| Verification | Build/test and available deterministic security-tool gates; findings are normalized and verified |
| Repair | Policy-gated repairs, documentation scaffolds, hash/span provenance, replay, mandatory build verification, backups, and rollback |
| Project tools | Dependency graph, architecture refactoring, project/.editorconfig harmonization, and dry-run options |
| Reports | TXT, JSON, HTML, CSV, SARIF, and full-spectrum Markdown |
| Interface | Resizable Windows Forms dashboard with per-file severity graphs, progress, finding review, repair controls, and dependency-graph view |

## Features

### Audit and analysis
- **Fast scan:** Grep-only pattern scan.
- **Secrets scan:** Grep plus Roslyn checks focused on credential-like values.
- **Security scan:** Security-focused checks.
- **Full scan:** Security, quality, memory/performance, specialist, and external analyzer checks.
- **Remediation scan:** Full analysis with the remediation workflow available.
- **Deep scan:** Multi-pass semantic, cross-file, deterministic-gate, and adversarial-verification workflow.
- **GrepAuditor:** Regex/pattern rules for credential candidates, connection strings, keys/tokens, dynamic SQL, process execution, unfinished-code markers, console/debug output, empty catches, event/timer/bitmap risks, forced collection, and blocking sleeps.
- **RoslynAuditor:** Syntax-tree checks for hardcoded string assignments, empty catches, disposal patterns, async-void methods, public fields, timers, unfinished stubs, nullable context, and modernization opportunities. Some checks are syntax-based heuristics; review findings before changing code.
- **PerformanceMemoryAuditor and specialist checks:** Source-level rules for performance, memory, correctness, security, architecture, tests, and operations.
- **External analyzer support:** Synchronizes and loads available Roslyn analyzer packages (including Roslynator, SonarAnalyzer, .NET analyzers, Meziantou, StyleCop, and AsyncFixer when available). Exact rule coverage depends on installed package versions and successfully loaded assemblies.
- **Deterministic gates and adversarial verification:** Reports the status of configured build/test and security-tool checks, then verifies candidate findings. A gate that cannot run is not equivalent to a passing gate.
- **Caching and progress:** Shared audit caches and progress reporting reduce repeat work and show the current scan phase/file.
- **Previously audited files:** Grep and Roslyn findings are persisted by source-content hash and analyzer-options fingerprint. Unchanged files can reuse prior results; content changes invalidate the entry even when file size and timestamp are unchanged. Source snippets are reconstructed from the current file rather than stored in the cache.
- **File ledger:** JSON reports include one row per evaluated file in the audit scope, with content SHA-256, active/suppressed finding counts, and disposition. C# rows include build and verified-clean status; other file types mark compilation as not applicable. Generated `*.g.cs` and `*.generated.cs` files are excluded from the ledger and analyzer scans.
- **File severity graphs:** Open the graph view after an audit to browse each flagged file and inspect its Critical, High, Medium, Warning, Low, and Info finding counts. Active and suppressed totals are shown separately.

### Repair, review, and recovery
- **Fix All / Fix Selected:** Apply supported transforms to all eligible or selected findings.
- **Preview:** Preview an individual supported transformation before applying it.
- **Output-folder mode:** Write changed files under a selected destination and leave source files untouched.
- **In-place mode:** Back up source files before modification. A passing baseline ground-truth gate is not required to start repair. Post-repair verification remains mandatory: existing compiler diagnostics are compared against the baseline, newly introduced diagnostics attributed to modified files are rolled back, and inconclusive build failures are reported without claiming success. Standalone C# files are checked against their baseline syntax-error count. Custom-output repairs are verified in a shadow copy of the source project.
- **Rollback:** Restore backed-up files for the repair session or restore a selected file.
- **Repair outcome:** Count applied corrections, corrections independently verified by a post-repair audit, still-present findings, unavailable verification, rollbacks, modified files, and marked-fixable findings as separate context.
- **Actual correction rate:** The 90% file target is `candidate files where every candidate finding is resolved by post-repair audit / files containing auto-repair candidates x 100`. No-op, rejected, unverifiable, and rolled-back candidate files remain in the denominator. Per-correction accuracy is separately `verified corrections / applied corrections x 100`. Neither metric uses the marked-fixable count as its denominator.
- **Verification policy:** A correction counts as verified only when a supported post-repair source audit observes the corresponding rule count decrease; a rollback, still-present finding, or unavailable verification is not a success. The 90% target is reported as met/not met from measured session evidence; the target is not guaranteed in advance.
- **Repair-session report:** Save a timestamped report in the output directory or backup location with the counts, rates, applied/rolled-back actions, and unresolved findings with reasons.
- **Guardrails:** `policy.json` is fail-closed: only explicitly mapped Class A repairs are automatic; semantic changes require manual review. Every C# edit passes syntax and source-audit checks, and new unfinished-work markers are rejected. A finding marked fixable is not a promise of a behavior-preserving repair.
- **Documentation scaffolds:** Supported StyleCop documentation findings can receive deterministic XML skeletons labeled with `<!-- scaffold -->`; generated text is intentionally not presented as authored documentation.
- **Suppression hygiene:** `suppressions.json` entries require a rule, path glob, justification, owner, and future UTC expiry. Invalid or expired entries fail the audit, and suppression evidence is emitted in JSON/SARIF/CSV reports.
- **Action provenance:** Repair logs include a companion `*.actions.jsonl` journal with monotonic sequence numbers, before/after hashes, and exact edit spans. The journal includes inserted source text; keep it private and local.
- **Finding interpretation:** Findings are diagnostics and heuristics—not a guarantee of a defect, a safe automatic fix, or a successful build.

### Project and repository tools
- **Dependency graph:** Analyze project dependencies and surface cycles in the graph view.
- **Architecture refactoring:** Run the configured project-structure migration with progress, backups, and a WhatIf/dry-run option.
- **Project harmonization:** Preview or apply supported `.csproj` and `.editorconfig` updates.
- **Git safety utilities:** Inspect repository state and provide the available safety/diff operations before changes.

### Audit modes
| Mode | Description |
|---|---|
| `Fast` | Grep-only pattern scan; skips semantic analyzer phases. |
| `Secrets` | Grep and Roslyn checks focused on hardcoded credentials. |
| `Security` | Security-focused scan. |
| `Full` | Full configured audit, including semantic and specialist checks. |
| `Remediation` | Full audit with disk mutation permitted through the repair flow. |
| `Deep` | Exhaustive multi-pass semantic, cross-file, and adversarial review. |

### Reports and command line
The desktop report exporter supports **TXT, JSON, HTML, CSV, and SARIF**. `AuditEngine` also generates a full-spectrum Markdown report. Repair sessions create a timestamped report and replayable JSONL action journal. The headless CLI accepts `--audit <path>`, optional `--sarif <output>`, `--fix`, and `--harmonize <directory>`. Use `--invariants` to run the built-in correctness checks and return a non-zero exit code if any invariant fails. Replay an action journal from a clean baseline snapshot into a new directory with `--replay <actions.jsonl> --snapshot <baseline-dir> --replay-output <new-dir>`; replay validates each intermediate content hash and never overwrites the snapshot.

## Measured audit snapshot (not a repair-rate benchmark)

The supplied report `hydra_audit_20261126_201322.txt` records a **Full** audit of `C:\Users\Drukaz\Music\Elektra` at **2026-11-26 14:58:07**, lasting **124.22 seconds**:

| Measure | Reported value |
|---|---:|
| Files scanned | 100 |
| Findings | 5,557 |
| Critical / warning / info | 287 / 5,124 / 146 |
| Findings marked fixable | 5,076 (91.3% of findings) |

**Important interpretation:** 91.3% is the share of findings marked fixable, **not** the percentage of files corrected or the success rate of repairs. The report does not include a count of repaired files. The file-level correction percentage is therefore **not available from this report**. It also represents one target and one scan, not a general benchmark.

New repair-session reports calculate post-audit correction accuracy and an actual file correction rate from applied and independently verified corrections. The historical scan above has no repair session attached, so neither rate can be reconstructed from it.

See [Audit Remediation Blueprint](AUDIT_REMEDIATION_BLUEPRINT.md) for the file-by-file rule IDs, priority order, and evidence-based 100% completion criteria.

## Build and run

```powershell
dotnet restore BlackStarHydra360.csproj
dotnet build BlackStarHydra360.csproj -c Release
dotnet run --project BlackStarHydra360.csproj -c Release
```

Requirements: Windows and the .NET 11 SDK for building. The application targets `net8.0-windows`, uses Windows Forms, and enables Windows targeting for non-Windows build hosts. Release builds treat warnings as errors. Run the application with the .NET 8 Windows Desktop Runtime. Analyzer package/rule availability depends on restore and runtime analyzer loading.

## Repository map

```text
Auditors/   Grep, Roslyn, performance/memory, specialist, refactor, harmonizer
Engine/     Audit orchestration, repair policy, deterministic gates, verification, build rollback
Mode/       Audit modes and pipeline phases
Cache/      Shared audit cache
Core/       Layered cache and lifecycle/resolution helpers
Model/      Findings, audit results, and supporting models
Backup/     Backup management and application logging
Results/    TXT, JSON, HTML, CSV, SARIF report generation
Theme/      Windows Forms presentation and graph/progress controls
Program.cs  Windows Forms startup and headless CLI entry point
policy.json Human-owned repair dispositions and mandatory gate policy
suppressions.json Expiry-backed finding suppressions
```

## Logs and backups

Application logs are written under `%TEMP%\BlackStarHydra\logs`. Repair backups are managed under the application's temporary BlackStarHydra backup location. The repair summary/log identifies the actual session output path; retain it with the corresponding source revision.

## Documentation and visual guide

`BlackStarHydra360_Users_Guide_v2.html` is the interactive guide, with animated presentation, SVG diagrams, audit charts, searchable rule references, and a print-to-PDF control. The companion PDF is generated from that guide. Visual effects are presentation only; chart figures are labeled with their source and should not be read as evidence beyond the cited report.

---

**Black Star Hydra 360 was created by Justin Linwood Ross | Farmington, Maine. 11/26/2026.**
