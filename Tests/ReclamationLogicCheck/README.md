# ReclamationLogicCheck (M3.4 #35, offline)

This is a host-only (net8.0) console check. It never starts RimWorld and never
writes to the game, saves, or the Core repository.

It reads the real `MindExpansion_ASFR/Defs` XML files, then evaluates the same
pure production functions used at runtime (`AsfrReclamationRules`) against all
72 rows of the supplied material-case table. It also checks the extra broken
mapping / marble-fallback refusals, the statue safety switches
(`smeltable=false`, `burnableByRecipe=false`), the new JobDef, and the
Chinese/English key and placeholder parity.

Run from the ASFR repo root after `Tools/Build-All.ps1` has built the ASFR DLL
(and Core has been built):

```powershell
dotnet run --project Tests\ReclamationLogicCheck\ReclamationLogicCheck.csproj -c Release -p:RimWorldDir='<RimWorld 1.6 root>'
```

Optional arguments after `--`:

```powershell
dotnet run --project Tests\ReclamationLogicCheck\ReclamationLogicCheck.csproj -c Release -p:RimWorldDir='<RimWorld 1.6 root>' -- --csv 'C:\path\to\35-Material-Cases.csv' --repo 'C:\path\to\mind-expansion-petrification'
```

`Cases/35-Material-Cases.csv` is a verbatim copy of
`M3-Next/Review-M33/35-Material-Cases.csv` (SHA-256
`F1AE4115CEA458E6B2A0A52AED5294D53185627813EA085743FE9E194F5B7EB2`).
Pass `--csv` to read the original file from another directory.

Exit code 0 means all checks passed. The summary line is
`SUMMARY passed=<n> failed=0`.
