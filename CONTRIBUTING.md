# Contributing

## Build and verification

Use the SDK selected by `global.json`, then run:

```powershell
dotnet restore BlackStarHydra360.csproj
dotnet build BlackStarHydra360.csproj -c Release --no-restore -warnaserror
dotnet run --project BlackStarHydra360.csproj -c Release --no-build -- --invariants
```

## Repair governance

- Keep `policy.json` and `suppressions.json` human-reviewed; the repair engine must not edit either file.
- Unmapped repair rules fail closed. Automatic repairs must be explicitly classified Class A and pass syntax, source-audit, and build verification.
- Class B renames and Class C semantic changes remain manual.
- Do not commit generated action journals, audit reports, backups, or cache contents.
- Changes that introduce behavior must add a focused invariant and preserve the rollback path.
