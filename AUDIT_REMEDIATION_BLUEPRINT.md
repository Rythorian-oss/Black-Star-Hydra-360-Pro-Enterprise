# Audit Remediation Blueprint

**Purpose:** identify the reported files and diagnostic IDs, prioritize safe remediation, and define evidence required to claim 100% file correction.

## 1. Audit baseline and interpretation

Source report: `hydra_audit_20261126_201322.txt`  
Target shown by report: `C:\Users\Drukaz\Music\Elektra`  
Mode and timestamp: Full; 2026-11-26 14:58:07; 124.22 seconds.

| Measure | Audit header | Detailed report parse |
|---|---:|---:|
| Files | 100 scanned | 111 unique report filenames in 113 file sections |
| Findings | 5,557 | 5,557 |
| Critical | 287 | 278 Critical + 9 High |
| Warnings | 5,124 | 5,083 Warning + 41 Medium |
| Informational | 146 | 139 Low + 7 Info |
| Marked fixable | 5,076 | 91.3% of findings |

**Scope discrepancy:** the header says 100 files scanned, but the detailed findings contain 111 distinct filenames. `AudioCaptureService.cs` and `MSTestSettings.cs` each appear in two sections; their counts below are aggregated. The report lists basenames rather than canonical paths, so same-named files in separate directories cannot be distinguished. Reconcile this in a fresh report with full paths before setting the official file-count denominator.

**Do not interpret 91.3% as completed corrections.** It is the share of findings marked fixable, not a repair success rate or a file correction percentage. The report does not say which findings were repaired. A code ID is a diagnostic/rule identifier, not a patch or instruction to blindly change every occurrence; inspect the finding, its suggested fix, and the affected code first.

## 2. Prioritized remediation blueprint

### Phase 0 - establish a trustworthy baseline

1. Confirm the intended source tree is `C:\Users\Drukaz\Music\Elektra` and that the report is for the exact revision to be corrected.
2. Obtain a fresh full report that emits canonical file paths, unique file counts, per-finding severity, rule ID, line, and fixability. Resolve the 100-versus-111 discrepancy and deduplicate repeated sections without dropping findings.
3. Preserve a clean revision/backup and the original report. Create a tracker with: canonical path, rule ID, line, severity, disposition, owner, change reference, test/build evidence, and re-audit result.

**Exit:** agreed list of in-scope files and a reproducible baseline; no edits based solely on ambiguous basenames.

### Phase 1 - investigate critical security and secret indicators

Prioritize the following reported IDs and filenames. These are scanner alerts; verify the underlying content and do not copy any detected secret into the remediation record.

| Report filename(s) | IDs to investigate first |
|---|---|
| `ci.yml` | `KUBERNETES-SECRET-YAML` |
| `appsettings.json`, `MainWindow.xaml`, `PasswordPromptWindow.xaml`, `GlassContextMenu.xaml` | `GENERIC-API-KEY` |
| `PasswordPromptWindow.xaml` | `HASHICORP-TF-PASSWORD` |
| `TwoTierKnowledgeCache.cs`, `LocalLearningService.cs`, `EpisodicMemoryRepository.cs` | `SEC-INJ-001`, `S2077` |
| `copilot-instructions.md`, `Elektra-Build-Guides.html`, `Elektra_Debug_Update.log`, `Elektra_Release_Update.log`, `Test1.cs`, `Install-Elektra-Debug.ps1`, `AcousticAdaptationPipeline.cs`, `BrowserSearchAutomationService.cs`, `CommandValidator.cs`, `WindowsToolLauncher.cs`, `Update-Elektra-Debug.ps1`, `Update-Elektra-Release.ps1` | `SEC013` |
| `WindowsToolLauncher.cs` | `S4036` |

If an exposed credential is confirmed, remove it from tracked content, rotate/revoke it, and verify history/deployment exposure according to the organization's incident process. For injection and process-execution alerts, review data flow and use parameterization/strict argument validation where applicable. Do not treat a filename-only secret alert as proof that a live credential exists.

**Exit:** each security/secret finding is fixed and verified, or explicitly documented as a false positive with evidence and reviewer approval; any confirmed credential is rotated.

### Phase 2 - restore a buildable source tree

Resolve the reported compiler/type diagnostics before broad style cleanup. The report includes `CS8795`, `CS0246`, `CS0103`, `CS1519`, `CS8124`, `CS1022`, `CS0116`, `CS1031`, `CS1003`, `CS1026`, `CS1001`, `CS8803`, `CS1514`, `CS1014`, `CS1002`, and `CS1041`, plus `SYMBOL001`. See the file matrix for affected filenames. Treat compiler output from a fresh build as the ground truth; audit line numbers can shift after edits.

**Exit:** the target solution builds successfully with the repository's normal configuration and no unresolved compiler errors. Fix root causes rather than suppressing compiler diagnostics.

### Phase 3 - correct behavior, safety, and maintainability findings

Address bounds/null correctness (`CORR-BOUNDS-001`, `CORR-NULL-001`), concurrency (`CONC001`), resource/event leaks (`LEAK001`, `LEAK003`), unsafe stubs (`STUB001`), and the test gate (`TEST-GATE-FAIL`) before low-risk formatting. Review `MAINT-LEN-001`, `MAINT-NEST-001`, `PERF-NPLUS1-001`, `PERF004`, `PERF010`, `PERF011`, and `MEM004`/`MEM005` against behavior and measured impact. Add or update tests for each changed behavior.

**Exit:** affected tests pass; no regression in cancellation, resource lifetime, bounds, concurrency, or user-visible behavior.

### Phase 4 - resolve analyzer and consistency findings

After the build and behavior are stable, apply safe, local analyzer fixes in batches. The most frequent IDs are `SA1101` (2,064), `SA1600` (779), `SA1200` (388), `SA1309` (287), `SA1513` (158), `CONST001` (123), `SA1413` (112), `SA1117` (102), `SA1633` (99), `SA1208` (97), and `SA1137` (97). The file matrix records the complete per-file ID set, including less frequent diagnostics.

Use the configured formatter/code-fix tooling where supported, inspect each diff, and avoid bulk transformations that alter semantics. Do not suppress a rule solely to make the count reach zero; document justified suppressions with scope, rationale, and reviewer approval.

**Exit:** every remaining analyzer finding is either corrected or has an evidence-backed, approved disposition.

### Phase 5 - verify and close the audit

1. Build the exact target revision and run its complete relevant test suite, including tests covering each behavioral/security correction.
2. Re-run the same full audit configuration against the same canonical scope; retain the raw report and compare findings by `(canonical path, rule ID, stable location/signature)`, not line number alone.
3. Reconcile any new findings and repeat the fix/build/test/audit loop until the criteria below are met.

**100% file-correction acceptance criteria:**

- The denominator is the reconciled set of in-scope canonical files, not the header's unreconciled count or the number of findings.
- Every in-scope file has zero unresolved, confirmed actionable findings in the final report.
- Any confirmed secret is removed and rotated; no critical/high security or compiler finding remains.
- Builds and required tests pass after the final changes.
- Any accepted false positive or risk exception is listed separately and is not counted as a corrected finding.

Calculate **file correction rate** as `files with zero unresolved actionable findings / reconciled in-scope files x 100`. Track **finding resolution rate** separately as `verified resolved findings / baseline actionable findings x 100`. Report both; neither should be inferred from the 5,076 fixable count.

## 3. File-by-file findings and rule IDs

The report does not include full paths in its filename headings. Counts below are aggregated by displayed filename where the report repeated a section; resolve each basename to its canonical path before editing. The IDs are the distinct rule IDs reported for that filename.

| Report filename | Findings | Reported IDs |
|---|---:|---|
| `copilot-instructions.md` | 2 | `SEC013`, `PERF010` |
| `ci.yml` | 1 | `KUBERNETES-SECRET-YAML` |
| `App.xaml.cs` | 88 | `SA1633`, `SA1517`, `SA1200`, `SA1208`, `MOD001`, `SA1309`, `MAINT-LEN-001`, `QUAL103`, `SA1600`, `SA1101`, `SA1413`, `CONST001`, `LEAK001`, `CA1031`, `SA1513`, `SA1202`, `PERF004` |
| `appsettings.json` | 1 | `GENERIC-API-KEY` |
| `AdaptiveEnergyVadDetector.cs` | 11 | `MOD001`, `SA1633`, `SA1600`, `SA1309`, `SA1101` |
| `AudioCaptureService.cs` | 396 | `SA1633`, `SA1208`, `MOD001`, `SA1600`, `SA1601`, `DOC-API-001`, `SA1309`, `CONST001`, `SA1214`, `S2930`, `SA1516`, `SA1101`, `MAINT-LEN-001`, `SA1500`, `SA1413`, `S8949`, `CA1031`, `SA1513`, `SA1202`, `LEAK001`, `S4136`, `QUAL101`, `S3626`, `SA1204`, `CORR-NULL-001`, `SA1025`, `SA1107`, `SA1137`, `CS1519`, `CS8124`, `SA1400`, `CS1002`, `SA1009`, `CS1022`, `SA1008`, `CS8803`, `SA1201`, `SA1512` |
| `AudioTelemetryBridge.cs` | 28 | `MOD001`, `SA1633`, `SA1600`, `SA1602`, `SA1413`, `SA1309`, `SA1504`, `SA1101` |
| `SpectralNeuralVad.cs` | 30 | `MOD001`, `SA1633`, `SA1200`, `SA1600`, `SA1309`, `SA1101`, `SA1513` |
| `Pcm16DownsamplingWaveProvider.cs` | 39 | `SA1633`, `SA1200`, `MOD001`, `SA1208`, `SA1600`, `SA1309`, `SA1201`, `SA1101`, `SA1204` |
| `RecognitionAccuracyMonitor.cs` | 59 | `MOD001`, `SA1633`, `SA1200`, `SA1649`, `SA1402`, `SA1600`, `SA1101`, `DOC-API-001`, `SA1202`, `SA1309`, `SA1132`, `SA1413`, `MAINT-LEN-001`, `CORR-BOUNDS-001`, `SA1143`, `S3358`, `SA1513`, `SA1107`, `SA1501`, `SA1502` |
| `ReplyAudioCatalog.cs` | 33 | `SA1633`, `SA1200`, `SA1600`, `SA1309`, `SA1101`, `SA1413`, `DEAD003` |
| `VadHangoverGate.cs` | 42 | `MOD001`, `SA1633`, `SA1600`, `SA1309`, `SA1101`, `SA1201` |
| `VoiceSynthesisService.cs` | 103 | `SA1633`, `SA1208`, `MOD001`, `SA1601`, `SA1309`, `S4487`, `SA1600`, `S6672`, `SA1101`, `LEAK001`, `SA1407`, `SA1202`, `SA1513`, `SA1025`, `SA1500`, `SA1107`, `SA1137`, `CS1519`, `SA1400`, `CS8124`, `SA1008`, `CS0116`, `CS1022`, `CS8803`, `S1199`, `SA1201` |
| `VoskModelPathResolver.cs` | 7 | `MOD001`, `SA1633`, `SA1200`, `SA1600`, `SA1413`, `CONST001` |
| `CoreBenchmarks.cs` | 49 | `SA1633`, `SA1200`, `MOD001`, `SA1649`, `SA1600`, `SA1309`, `SA1101`, `SA1503`, `SA1402`, `SA1203`, `DOC-API-001`, `OPS-CFG-001`, `S8969`, `SA1513` |
| `Program.cs` | 1 | `SA1633` |
| `AssistantOptions.cs` | 42 | `SA1633`, `SA1600`, `CONST001` |
| `ExternalProviderPolicyAcceptanceService.cs` | 27 | `MOD001`, `SA1633`, `SA1200`, `SA1600`, `DOC-API-001`, `SA1500`, `SA1413`, `SA1116`, `SA1117`, `SA1101`, `SA1402` |
| `OnlineLookupSettingsService.cs` | 4 | `SA1633`, `SA1600` |
| `OnlineLookupSettingsViewModel.cs` | 18 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1600`, `SA1201`, `SA1101` |
| `UserPreferences.cs` | 17 | `SA1633`, `SA1600` |
| `UserPreferencesService.cs` | 94 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1600`, `SA1309`, `SA1101`, `SA1201`, `SA1202`, `S4136`, `S1144`, `QUAL101`, `CA1031`, `SA1513`, `SA1025`, `SA1500`, `SA1107`, `SA1137`, `S1854`, `CS1519`, `CS8124`, `SA1009`, `SA1400`, `CS1001`, `CS1031`, `CS1003`, `CS1022` |
| `IntentProcessingTelemetry.cs` | 54 | `SA1633`, `SA1200`, `MOD001`, `SA1649`, `SA1402`, `SA1600`, `SA1309`, `SA1117`, `SA1101`, `CONST001`, `S6966`, `SA1204`, `QUAL101` |
| `RuntimeProfilerService.cs` | 18 | `MOD001`, `SA1633`, `SA1200`, `SA1649`, `SA1402`, `SA1600`, `SA1516`, `S1118`, `SA1107`, `SA1513`, `S1481`, `S1215` |
| `Elektra-Build-Guides.html` | 1 | `SEC013` |
| `Elektra.sln` | 1 | `TEST-GATE-FAIL` |
| `Elektra_Debug_Update.log` | 1 | `SEC013` |
| `Elektra_Release_Update.log` | 1 | `SEC013` |
| `MSTestSettings.cs` | 2 | `SA1633` |
| `Test1.cs` | 184 | `SA1633`, `SA1200`, `MOD001`, `SA1649`, `SA1600`, `SA1116`, `CONST001`, `SA1101`, `SA1117`, `CS0246`, `SA1501`, `CS0103`, `LEAK001`, `S1854`, `SA1500`, `SA1001`, `SA1413`, `MAINT-LEN-001`, `SEC013`, `SA1513`, `SA1137`, `SA1201` |
| `Install-Elektra-Debug.ps1` | 4 | `QUAL007`, `LEAK003`, `SEC013` |
| `TwoTierKnowledgeCache.cs` | 89 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1600`, `DOC-API-001`, `SA1309`, `SA1101`, `SEC-INJ-001`, `S2077`, `SA1413`, `SA1202`, `MEM005`, `CS1519`, `CS1031`, `CS8124`, `CS1026`, `CS1003`, `CS1514`, `CS1014`, `SA1513`, `SA1008`, `SA1025`, `S1144`, `SA1500`, `SA1400`, `SA1414` |
| `ConversationContextTracker.cs` | 79 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1600`, `SA1602`, `SA1413`, `SA1649`, `SA1402`, `SA1601`, `DOC-API-001`, `SA1309`, `CS8795`, `SYMBOL001`, `SA1202`, `SA1101`, `SA1118`, `SA1513`, `SA1204`, `S3267`, `S3358`, `SA1143` |
| `AdaptiveConversationEngine.cs` | 22 | `MOD001`, `SA1633`, `SA1200`, `SA1649`, `SA1402`, `SA1600`, `SA1101`, `SA1309`, `S3267` |
| `ConversationSessionService.cs` | 14 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `SA1413`, `MAINT-LEN-001`, `CONST001`, `S3267`, `SA1513` |
| `DeterministicMathService.cs` | 53 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1649`, `SA1402`, `SA1600`, `SA1601`, `CS8795`, `SYMBOL001`, `SA1202`, `SA1501`, `SA1107`, `CONST001`, `S2325`, `S3358`, `SA1122`, `SA1500`, `SA1413`, `CORR-NULL-001`, `MAINT-NEST-001` |
| `FactReasoningEngine.cs` | 39 | `MOD001`, `SA1633`, `SA1200`, `SA1649`, `SA1402`, `SA1600`, `SA1101`, `S1118`, `SA1601`, `CONC001`, `SA1413`, `CS8795`, `SYMBOL001`, `SA1201`, `SA1202`, `SA1500`, `SA1117` |
| `QueryResponse.cs` | 7 | `SA1633`, `SA1600` |
| `DuckDuckGoProvider.cs` | 25 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1600`, `CONST001`, `SA1516`, `SA1143`, `S3358`, `SA1101` |
| `IExternalProvider.cs` | 9 | `SA1633`, `SA1600`, `SA1516` |
| `IKnowledgeProvider.cs` | 9 | `SA1633`, `SA1200`, `SA1600`, `SA1516` |
| `LocationSearchService.cs` | 56 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1649`, `SA1402`, `SA1600`, `SA1309`, `MEM004`, `CONST001`, `SA1516`, `SA1201`, `SA1101`, `SA1513`, `MAINT-LEN-001`, `S2696`, `SA1413` |
| `MathApiProvider.cs` | 10 | `SA1633`, `SA1200`, `MOD001`, `SA1208`, `SA1600`, `SA1101` |
| `MathExpressionParser.cs` | 52 | `SA1633`, `SA1200`, `MOD001`, `SA1601`, `CONC001`, `SA1413`, `SA1516`, `SA1600`, `S3267`, `CONST001`, `S1871`, `CS8795`, `SYMBOL001`, `DEAD003`, `SA1309`, `SA1101`, `SA1513` |
| `WatervilleTimeWeatherProvider.cs` | 30 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1600`, `S1075`, `SA1516`, `CONST001`, `SA1413` |
| `WikipediaProvider.cs` | 83 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1601`, `SA1600`, `CONST001`, `SA1516`, `SA1201`, `SA1413`, `CS8795`, `SYMBOL001`, `SA1116`, `SA1202`, `MAINT-LEN-001`, `SA1101`, `S1075`, `SA1204`, `S3267`, `MAINT-NEST-001`, `CORR-BOUNDS-001` |
| `QueryOrchestrator.cs` | 34 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `MAINT-NEST-001`, `MAINT-LEN-001`, `SA1117`, `SA1513`, `SA1101`, `SA1116`, `SA1143`, `S3358`, `STUB001`, `SA1413`, `SA1204`, `S3267` |
| `AcousticAdaptationPipeline.cs` | 63 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `SA1649`, `SA1402`, `SA1516`, `SA1309`, `SA1101`, `SEC013`, `SA1413`, `QUAL101`, `SA1513`, `DOC-API-001`, `SA1500`, `S6966`, `MAINT-LEN-001`, `CA1031`, `SA1204`, `CORR-BOUNDS-001`, `SA1508` |
| `ElektraIntent.cs` | 54 | `SA1633`, `SA1600`, `SA1602`, `SA1413`, `SA1649`, `SA1501`, `SA1502`, `SA1101`, `SA1107` |
| `IntentEntityExtractor.cs` | 72 | `SA1633`, `SA1200`, `SA1601`, `DOC-API-001`, `CS8795`, `SYMBOL001`, `SA1600`, `SA1202`, `SA1143`, `S3358`, `S2325`, `SA1204`, `SA1201` |
| `IntentLearningService.cs` | 28 | `MOD001`, `SA1633`, `SA1600`, `MEM004`, `SA1309`, `AsyncFixer01`, `SA1101`, `SA1143`, `SA1204` |
| `LearningTrainingService.cs` | 12 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `SA1309`, `SA1101`, `CA1031` |
| `LocalLearningService.cs` | 510 | `SA1633`, `SA1210`, `MOD001`, `SA1649`, `SA1402`, `SA1600`, `SA1516`, `DOC-API-001`, `SA1202`, `SA1201`, `SA1309`, `S4487`, `SA1117`, `CONST001`, `SA1101`, `SA1122`, `PERF-NPLUS1-001`, `MAINT-LEN-001`, `SA1513`, `SA1118`, `SA1413`, `CORR-NULL-001`, `MAINT-NEST-001`, `SEC-INJ-001`, `S2077`, `SA1116`, `CA1031`, `SA1204`, `S4136`, `CORR-BOUNDS-001`, `SA1143`, `S3358`, `SA1500`, `SA1025`, `SA1107`, `CS1519`, `CS8124`, `SA1008`, `CS1041`, `CS1031`, `CS1001`, `CS1003`, `SA1400`, `SA1137`, `DEAD003`, `S3903`, `CS1022` |
| `ConversationMemoryModels.cs` | 46 | `SA1633`, `SA1200`, `SA1600`, `SA1602`, `SA1413`, `SA1649`, `SA1402` |
| `EpisodicMemoryRepository.cs` | 146 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1600`, `DOC-API-001`, `SA1309`, `CONST001`, `SA1101`, `SEC-INJ-001`, `S2077`, `SA1201`, `MAINT-LEN-001`, `SA1202`, `MAINT-NEST-001`, `SA1117`, `SA1513`, `S2139`, `SA1116`, `MEM005`, `CS1519`, `CS1031`, `CS8124`, `CS1026`, `CS1003`, `CS1514`, `CS1014`, `SA1008`, `SA1025`, `S1144`, `SA1500`, `SA1400`, `SA1414` |
| `MlNetSemanticMemoryEngine.cs` | 92 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `DOC-API-001`, `SA1309`, `SA1214`, `SA1101`, `SA1202`, `SA1204`, `SA1513`, `SA1413`, `CONST001`, `SA1025`, `SA1500`, `SA1107`, `SA1137`, `CS1022` |
| `AnchorReplayDataset.cs` | 5 | `SA1633`, `SA1200`, `SA1600`, `SA1413` |
| `BertWordPieceTokenizer.cs` | 36 | `SA1633`, `SA1200`, `SA1600`, `SA1309`, `SA1101`, `SA1143`, `S3358`, `SA1513`, `SA1204` |
| `Crc32Checksum.cs` | 4 | `SA1633`, `SA1600`, `SA1513` |
| `NeuralContracts.cs` | 28 | `SA1633`, `SA1200`, `SA1649`, `SA1600`, `SA1201`, `SA1402` |
| `NeuralIntentRouterService.cs` | 116 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `SA1309`, `SA1117`, `SA1101`, `SA1513`, `SA1116`, `CA1031`, `SA1204`, `SA1143`, `SA1202`, `SA1025`, `SA1500`, `SA1107`, `SA1137`, `SA1402`, `S1144`, `S3267`, `CS1022` |
| `SimdNeuralClassifier.cs` | 91 | `MOD001`, `SA1633`, `SA1200`, `SA1649`, `SA1402`, `SA1600`, `MOD003`, `SA1117`, `SA1101`, `SA1204`, `SA1513`, `MAINT-LEN-001`, `SA1500`, `SA1413`, `SA1116`, `S3358`, `S1172`, `SA1508`, `SA1507`, `SA1516`, `DEAD003`, `SA1309`, `SA1201`, `SA1107` |
| `TransformerIntentRouterService.cs` | 144 | `SA1633`, `SA1200`, `SA1600`, `SA1203`, `SA1309`, `S4487`, `SA1116`, `SA1117`, `SA1101`, `SA1413`, `CA1031`, `S3267`, `SA1513`, `SA1204`, `SA1143`, `SA1202`, `SA1025`, `SA1500`, `SA1107`, `CS1519`, `CS8124`, `SA1137`, `CS1031`, `CS1026`, `SA1009`, `SA1400`, `CS1022`, `CS0116` |
| `StorageCeilings.cs` | 13 | `SA1633`, `SA1600` |
| `BrowserSearchAutomationService.cs` | 90 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1600`, `SA1602`, `SA1502`, `SA1136`, `SA1649`, `SA1402`, `SA1516`, `SA1201`, `CONST001`, `SA1101`, `SA1413`, `SA1204`, `SA1601`, `DOC-API-001`, `CS8795`, `SYMBOL001`, `SA1202`, `SA1513`, `SA1107`, `S3267`, `SA1501`, `S1075`, `STUB001`, `SEC013` |
| `CommandValidator.cs` | 24 | `MOD001`, `SA1633`, `SA1200`, `SA1600`, `SA1602`, `SA1413`, `SA1649`, `SA1402`, `S1118`, `SA1601`, `CONC001`, `CS8795`, `SYMBOL001`, `SA1202`, `SEC013` |
| `WindowsToolLauncher.cs` | 118 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1600`, `DOC-API-001`, `SA1413`, `CONC001`, `SA1516`, `MAINT-LEN-001`, `SA1513`, `S3267`, `S1075`, `CONST001`, `SEC013`, `S4036`, `SA1204`, `SA1116`, `SA1117`, `PERF011`, `S1854`, `SA1201` |
| `DirectoryEncryptionService.cs` | 72 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `SA1602`, `SA1413`, `SA1649`, `SA1402`, `DOC-API-001`, `SA1309`, `SA1201`, `SA1101`, `MAINT-LEN-001`, `S2325`, `CONST001`, `SA1513`, `S1199`, `CA1031`, `SA1204`, `SA1202` |
| `EncryptedLearningDatabaseService.cs` | 29 | `SA1633`, `SA1200`, `MOD001`, `SA1208`, `SA1600`, `SA1309`, `SA1101`, `SA1402` |
| `LocalCorpusEncryptionService.cs` | 16 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `DOC-API-001`, `SA1203`, `S2325`, `SA1204`, `SA1513` |
| `SqlCipherKeyProvider.cs` | 60 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1600`, `S1144`, `SA1309`, `SA1101`, `CA1031`, `SA1413`, `SA1513`, `SA1025`, `SA1500`, `SA1107`, `CS1519`, `SA1201`, `SA1137`, `S8969`, `S2325`, `SA1204`, `SA1121` |
| `AcousticAdaptationPipelineTests.cs` | 39 | `SA1633`, `SA1200`, `MOD001`, `SA1208`, `SA1600`, `CONST001`, `SA1101`, `SA1513`, `SA1500`, `SA1413` |
| `AdaptiveEnergyVadDetectorTests.cs` | 7 | `SA1633`, `SA1200`, `SA1600` |
| `BrowserSearchAutomationServiceTests.cs` | 5 | `SA1633`, `SA1200`, `SA1600` |
| `CommandValidatorTests.cs` | 8 | `SA1633`, `SA1200`, `SA1600`, `S1144`, `SA1309` |
| `CopilotBlueprintTests.cs` | 20 | `SA1633`, `SA1200`, `MOD001`, `SA1208`, `SA1600`, `SA1116`, `S1481` |
| `DirectoryEncryptionPathTests.cs` | 6 | `MOD001`, `SA1633`, `SA1200`, `SA1600` |
| `DirectoryEncryptionSafetyTests.cs` | 16 | `MOD001`, `SA1633`, `SA1200`, `SA1600`, `SA1101`, `S1481`, `SA1201` |
| `EpisodicMemoryRepositoryTests.cs` | 43 | `SA1633`, `SA1517`, `SA1200`, `MOD001`, `SA1600`, `MAINT-LEN-001`, `SA1117`, `CONST001`, `SA1116`, `SA1101` |
| `FactReasoningEngineTests.cs` | 17 | `SA1633`, `SA1200`, `SA1600`, `SA1116`, `CONST001` |
| `GoogleEarthCommandTests.cs` | 5 | `SA1633`, `SA1200`, `SA1600` |
| `IntentProcessingTelemetryTests.cs` | 19 | `MOD001`, `SA1633`, `SA1200`, `SA1600`, `SA1101`, `CONST001`, `SA1117`, `S2925`, `PERF011`, `SA1201` |
| `LocalLearningServiceTests.cs` | 105 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `MAINT-LEN-001`, `SA1516`, `SA1413`, `SA1101`, `CONST001`, `SA1513`, `SA1117`, `SA1116` |
| `LocationSearchServiceTests.cs` | 21 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1600`, `SA1516`, `SA1101`, `CONST001`, `SA1413` |
| `MathApiProviderTests.cs` | 17 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `SA1516`, `SA1309`, `SA1201`, `SA1101` |
| `NeuralIntentRouterTests.cs` | 44 | `SA1633`, `SA1200`, `MOD001`, `SA1208`, `SA1600`, `SA1117`, `SA1116`, `CONST001`, `SA1101`, `S6966`, `SA1413`, `SA1137`, `SA1513` |
| `OnlineLookupOptionsTests.cs` | 22 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `SA1101`, `SA1117`, `CONST001`, `SA1516`, `SA1201` |
| `ReplyAudioCatalogTests.cs` | 14 | `SA1633`, `SA1200`, `MOD001`, `SA1208`, `SA1600`, `CONST001`, `SA1413` |
| `SqlCipherKeyProviderTests.cs` | 12 | `SA1633`, `SA1200`, `MOD001`, `SA1208`, `SA1600`, `SA1413`, `SA1513`, `SA1117` |
| `TransformerIntentRouterTests.cs` | 14 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `CONST001`, `SA1117` |
| `VoskMemoryLeakTests.cs` | 14 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `SA1101`, `SA1117`, `SA1201`, `S1215` |
| `VoskModelPathResolverTests.cs` | 15 | `MOD001`, `SA1633`, `SA1200`, `SA1600`, `CONST001` |
| `YouTubeCommandTests.cs` | 9 | `SA1633`, `SA1200`, `SA1600`, `CONST001`, `S1481` |
| `PlasmaIconGenerator.cs` | 38 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1600`, `PERF002`, `SA1107`, `SA1513`, `SA1413`, `STUB001` |
| `PlasmaSphereControl.xaml.cs` | 103 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1309`, `SA1600`, `SA1101`, `LEAK001`, `SA1202`, `STUB001`, `SA1413`, `SA1119`, `SA1119_p` |
| `DatabasePassphraseWindow.cs` | 52 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `SA1309`, `SA1201`, `SA1101`, `SA1413`, `SA1513`, `LEAK001`, `SA1204`, `SA1121` |
| `PlasmaOrbEffect.cs` | 40 | `SA1633`, `SA1200`, `MOD001`, `SA1600`, `S1075`, `SA1413`, `CONST001`, `SA1201`, `SA1202`, `SA1117`, `SA1101` |
| `GlobalHotKeyManager.cs` | 52 | `SA1633`, `SA1200`, `MOD001`, `SA1601`, `SA1309`, `SA1600`, `SA1121`, `SA1101`, `SA1513`, `SA1202`, `SA1025`, `SA1500`, `SA1107`, `CS1519`, `CS8124`, `SA1137`, `CS1026`, `SA1008`, `CS1001`, `SA1400`, `CS0116`, `CS1022`, `SA1201` |
| `WindowsStartupManager.cs` | 6 | `SA1633`, `MOD001`, `SA1200`, `SA1600` |
| `LearningReviewWindow.xaml.cs` | 34 | `SA1633`, `SA1200`, `MOD001`, `SA1208`, `SA1309`, `SA1600`, `SA1101`, `SA1117`, `CA1031` |
| `MainWindow.xaml` | 2 | `GENERIC-API-KEY` |
| `MainWindow.xaml.cs` | 504 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `DOC-API-001`, `SA1309`, `SA1600`, `SA1201`, `SA1101`, `SA1117`, `LEAK001`, `SA1202`, `SA1116`, `CONST001`, `SA1143`, `S3358`, `SA1513`, `SA1413`, `CA1031`, `AsyncFixer01` |
| `OnlineLookupSettingsWindow.cs` | 68 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1600`, `SA1309`, `SA1101`, `LEAK001`, `SA1413`, `SA1513`, `SA1117` |
| `PasswordPromptWindow.xaml` | 4 | `GENERIC-API-KEY`, `HASHICORP-TF-PASSWORD` |
| `PasswordPromptWindow.xaml.cs` | 39 | `SA1633`, `SA1200`, `MOD001`, `SA1309`, `SA1600`, `SA1201`, `SA1101`, `S3358`, `SA1413`, `SA1116` |
| `GlassContextMenu.xaml` | 3 | `GENERIC-API-KEY` |
| `TrayIconManager.cs` | 96 | `SA1633`, `SA1200`, `MOD001`, `SA1208`, `SA1600`, `SA1309`, `SA1101`, `SA1413`, `LEAK001`, `SA1313`, `SA1204`, `STUB001`, `SA1202` |
| `UtteranceCorrectionWindow.xaml.cs` | 12 | `SA1633`, `SA1200`, `SA1600`, `SA1201`, `SA1101` |
| `Update-Elektra-Debug.ps1` | 6 | `QUAL007`, `LEAK003`, `SEC013` |
| `Update-Elektra-Release.ps1` | 6 | `QUAL007`, `LEAK003`, `SEC013` |
| `ElektraBackgroundService.cs` | 182 | `SA1633`, `SA1200`, `SA1208`, `MOD001`, `SA1600`, `CONST001`, `SA1309`, `MAINT-LEN-001`, `SA1101`, `LEAK001`, `SA1118`, `CA1031`, `S5034`, `SA1513`, `SA1116`, `SA1117`, `SA1204`, `SA1413`, `AsyncFixer01`, `SA1202`, `S3267`, `SA1501`, `SA1107` |

## 4. Completion record

Before declaring the work complete, attach the final raw audit, canonical file inventory, build/test results, corrected-finding ledger, and approved exception list. Record both percentages and the denominator used. A zero-finding report without a reconciled scope, successful build/tests, and review of security indicators is not sufficient evidence of 100% file correction.

## 5. Production-grade product enhancement blueprint

This section concerns the Black Star Hydra 360 application itself, not the separate `Elektra` audit snapshot above. The implementation now records a repair-session outcome and emits it in the interactive summary and timestamped text report. It also retains the existing report APIs as overloads for callers that do not yet supply an outcome.

### 5.1 Outcome contract and rate definitions

Use a session-scoped, immutable outcome record as the source of truth for UI, logs, exports, and future automation. Keep separate fields for evaluated findings, applied corrections, independently verified corrections, still-present findings, unavailable verification, rollbacks, modified files, and findings marked fixable as context.

- **Actual file correction rate:** `candidate files where every candidate finding is resolved by post-repair audit / files containing auto-repair candidates x 100`.
- **Per-correction accuracy:** `applied corrections whose target diagnostic is absent on post-repair audit / all corrections applied x 100`.
- **General file correction rate:** for a full re-audit, use `in-scope files with zero unresolved actionable findings / reconciled in-scope files x 100`.

Never use the marked-fixable count or only successfully written files as the denominator for the actual file correction rate. Include files with no-op/rejected candidates and files later rolled back. Use `N/A` when the candidate-file denominator is zero. A correction is verified only when a supported post-repair audit confirms the matching rule occurrence count decreased; a rollback, still-present diagnostic, or unavailable verifier is not a success. The 90% file target is a measured release objective, not a result the application can guarantee without a representative workload. Treat overlapping findings resolved by one correction as explicitly covered, not silently dropped.

### 5.2 Safe correction generation: methods, partial methods, and overloads

Build correction proposals from Roslyn symbols and syntax nodes, not text substitution alone. A proposal should carry a stable finding key, rule/provider ID, canonical source path, source-content hash, affected span, before/after text, rationale, confidence, and required verification. Present generated code as a preview; require explicit approval for generated method bodies, partial implementations, and public API overloads.

Recommended provider surface for a later implementation:

```csharp
public interface IAuditCorrectionProvider
{
	string ProviderId { get; }

	ValueTask<CorrectionProposal?> CreateProposalAsync(
		IssueModel finding,
		CancellationToken cancellationToken);
}
```

Implement narrowly scoped proposal methods such as `TryCreateMethodCorrectionAsync`, `TryCreatePartialMethodPairCorrectionAsync`, and `TryCreateOverloadCorrectionAsync`. Each should reject an ambiguous symbol, preserve accessibility/nullability/generic constraints, verify the expected declaration or call sites, and return no proposal when behavior cannot be inferred. Method synthesis must not convert a heuristic into an asserted defect or fabricate a successful implementation for an unknown business rule.

Partial methods are compile-time hooks, not a runtime plugin contract. If generated correction code needs optional instrumentation, use a small partial declaration on the repair engine and an implementation owned by the application:

```csharp
public sealed partial class RepairEngine
{
	partial void OnCorrectionProposed(CorrectionProposal proposal);
	partial void OnCorrectionValidated(CorrectionProposal proposal, bool passed);
}
```

Use provider interfaces for independently versioned or third-party correction rules. Use partial methods only for build-time-owned hooks; do not make repair correctness depend on an optional hook being present. For overloads, preserve existing signatures and add an overload only when the new parameter set is unambiguous. The outcome-aware `WriteSessionReport` and `WriteSessionReportAsync` overloads are examples; their legacy signatures remain available.

### 5.3 Delivery roadmap and engineering gates

| Priority | Workstream | Production enhancement | Exit criteria |
|---|---|---|---|
| P0 | Outcome integrity | Assign a session ID; use UTC timestamps; record a terminal disposition per finding (`verified`, `still present`, `verification unavailable`, `not attempted`, `covered by companion`, or `rolled back`); keep action count separate from finding count. | For each session, outcome totals reconcile with applied corrections; verified counts exclude still-present, unverified, and rolled-back corrections; zero denominators render `N/A`. |
| P0 | Safe writes | Stage edits, verify source hashes before commit, constrain output paths to the chosen root, preserve encoding, and make backup/rollback records session-specific. | A concurrent or stale-file change cannot be overwritten silently; rollback restores the exact pre-session bytes. |
| P1 | Correction providers | Move rule transformations behind provider contracts with explicit applicability, proposal, validation, apply, and reasoned rejection outcomes. | Each provider has isolated tests and a deterministic unsupported/no-op path; no broad catch hides provider failures. |
| P1 | Generated API corrections | Add symbol-aware method, partial-method pair, and overload proposals with signature/conflict checks, XML documentation, and diff preview. | Generated output parses and binds; overload resolution and call-site compatibility are checked; user approval precedes mutation. |
| P1 | Verification | Re-audit changed files, run configured build/test gates, capture each gate result, and associate rollback with the responsible actions. | Reports distinguish passed, failed, skipped, and unavailable gates; an unavailable gate is never presented as passing. |
| P2 | Reporting | Version a JSON session-report schema alongside the human-readable report; include session ID, target/revision, denominators, counts, rates, action outcomes, build/test results, and disclaimer. | JSON schema validation succeeds; report files are atomic, collision-safe, and contain no raw secrets. |
| P2 | UI and operations | Add filters for repaired/unresolved/rolled-back results, copy/export controls, cancellation status, report retention settings, and accessible labels. | Long sessions remain responsive; cancellation leaves a complete, explicitly partial report; settings do not leak source code or credentials. |
| P3 | Quality and governance | Add provider contract tests, regression fixtures, fault-injection for write/rollback failures, dependency/security scanning, and a reviewed rule allowlist. | Release requires passing build/tests, schema checks, rollback tests, and an audit of generated diffs. |

### 5.4 Report, privacy, and acceptance requirements

Repair-session output must state the target and mode, start/end time and duration, applied/verified/still-present/unverifiable/rolled-back counts, actual per-correction accuracy, the actual file correction rate and its numerator/denominator, the 90% target status, marked-fixable context, modified and rolled-back files, build/test gate status, and reasons for skipped or rejected corrections. Preserve the exact disclaimer: **Findings are diagnostics and heuristics—not a guarantee of a defect, a safe automatic fix, or a successful build.**

Keep reports local by default. Redact credential-like literals in summaries, restrict report and backup permissions where supported, avoid logging full source snippets by default, and provide configurable retention/deletion. A report should reference the source revision and configuration hash without embedding secrets. A repair is not considered verified merely because a transformation wrote bytes: a successful build, relevant tests, and post-repair review/re-audit are separate evidence.

**Release acceptance:** all outcome denominators are explicit; the 90% target is calculated from verified files rather than marked-fixable labels; all actions reconcile to a terminal state; rolled-back, still-present, and unverifiable corrections are not counted as successes; generated methods/partials/overloads are previewed and semantically validated; report serialization is versioned and tested; and no completion claim exceeds the build, test, and review evidence recorded for that session.
