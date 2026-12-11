# BIM Compliance Checker

A rule-driven, human-in-the-loop compliance checker for **Revit 2025/2026** and **Civil 3D 2025/2026**.
It reads a client's QA checklist, turns each line into a rule, checks the model against the approved rules,
and produces findings with suggested fixes, highlighted snapshots, a report and a dashboard.

Nothing changes in a model, and no rule is used, until a person approves it.

## Plan

| Step | What | Status |
|---|---|---|
| 1 | **Checklists to rules**: rule format, project profile (BEP values), Excel checklist reader, Claude-assisted importer, Excel review sheet | **Done (this commit)** |
| 2 | **Checker add-ins** for Revit and Civil 3D on one shared rule engine: model snapshot, findings, suggested fixes, highlighted snapshots | Next |
| 3 | **Review, fix, report**: review window (approve / reject findings), apply approved naming and parameter fixes, Excel report and HTML dashboard | |
| 4 | **Visual checks and installer**: views, sheets, title blocks, layer display; one Windows installer | |

## How step 1 works

```
client checklist (.xlsx)
   │  bimcheck import            reads any layout, asks Claude to map each line to a check
   ▼
rules.json  (all "proposed")  +  rules.review.xlsx  +  project-profile.json (TODO values)
   │  you: Approve / Reject in Excel, fill the BEP values in the profile
   │  bimcheck review-apply
   ▼
rules.json  (approved rules)  ──►  step 2: run inside Revit / Civil 3D
```

- **Rule**: one checklist line, traced to its source (checklist, sheet, ref, text). Has an automation level
  (`automated`, `assisted`, `manual`), a check from a fixed vocabulary, and a suggested fix. See [docs/rule-format.md](docs/rule-format.md).
- **Project profile**: the BEP / EIR values ("units as per BEP" → `"units": { "length": "Meters" }`).
  Rules refer to them as `$profile.units.length`, so the same rule set works for every project of a client.
- **Claude** only *proposes*. Its output is constrained by a JSON schema, validated, and anything invalid is
  downgraded to a manual rule. The checks themselves are plain code, so the same model always gives the same result.

## Try it

Needs the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows.

```powershell
dotnet build
dotnet test

# see what the reader finds in a checklist
dotnet run --project src/BimChecker.Cli -- read "C:\checklists\Client QA.xlsx"

# propose rules with Claude (sign in once with `ant auth login`, or set ANTHROPIC_API_KEY)
dotnet run --project src/BimChecker.Cli -- import "C:\checklists\Client QA.xlsx" --name "Client QA" --prefix CQA --out rules\client-qa.rules.json

# no API key? import every line as a manual rule, or replay saved proposals
dotnet run --project src/BimChecker.Cli -- import "C:\checklists\Client QA.xlsx" --offline
dotnet run --project src/BimChecker.Cli -- import "C:\checklists\Client QA.xlsx" --proposals saved.proposals.json

# after reviewing the Excel sheet
dotnet run --project src/BimChecker.Cli -- review-apply rules\client-qa.rules.json rules\client-qa.rules.review.xlsx
dotnet run --project src/BimChecker.Cli -- validate rules\client-qa.rules.json --profile rules\project-profile.json
```

The AI import uses `claude-opus-5-5` with adaptive thinking and structured outputs; refusals fall back to a
recommended model on the server (`server-side-fallback` beta), and any batch that still fails becomes manual rules.

## Samples

`rulesets/samples/` holds proposed rule sets for two real checklist layouts, ready for review:

| Rule set | Items | Automated | Assisted | Manual |
|---|---|---|---|---|
| `ksia-qa.rules.json` (Revit + Civil 3D model QA) | 115 | 62 | 27 | 26 |
| `c3d-utilities-template.rules.json` (Storm + Potable template audit) | 96 | 86 | 2 | 8 |

Each has a `.review.xlsx` to approve rules and a `*.project-profile.json` with the BEP values still to fill in.
The `*.proposals.json` files are the saved proposals, rebuilt by `tools/*.py`.

## Layout

```
src/BimChecker.Core       rule model, profile, validation (no dependencies; will load inside Revit / Civil 3D)
src/BimChecker.Importer   Excel reader, Claude proposer, review workbook (stays outside the add-ins)
src/BimChecker.Cli        bimcheck command line
tests/BimChecker.Tests    xUnit tests with synthetic checklists
rulesets/samples          sample rule sets, review sheets, profiles
docs/                     rule format
```

Client checklists and models are not stored in this repository.
