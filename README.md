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

## Project scope: tick what applies

Each rule is tagged with the BIM uses it belongs to (3D coordination, 4D, 5D, asset management, drawings, IFC exchange).
Per project, choose the BIM uses in scope and tick individual rules on or off in an Excel sheet:

```powershell
bimcheck scope rules\client-qa.rules.json --profile rules\project-profile.json      # writes the tick sheet
bimcheck scope-apply rules\client-qa.rules.json client-qa.rules.scope.xlsx --profile rules\project-profile.json
```

Rules out of scope show as **Not applicable** with the reason and are left out of the pass/fail score.
Example: the KSIA sample profile is set to a 3D-coordination job, so 107 rules apply and 8 (4D, 5D, asset tagging) do not.

## Two kinds of rule set

| Purpose | What it is | Runs against |
|---|---|---|
| `modelQa` | A client's QA/QC checklist | Design models (RVT / DWG) |
| `templateSpec` | A template-creation proposal: what a new DWT / RTE must contain | Only the template file. A later template-builder agent uses the same spec to create the template, then the checker verifies it. |

Import a template proposal with `--purpose template-spec`.

## Samples

| File | Purpose | Items | Automated | Assisted | Manual |
|---|---|---|---|---|---|
| `rulesets/samples/ksia-qa.rules.json` (Revit + Civil 3D model QA) | modelQa | 115 | 62 | 27 | 26 |
| `rulesets/template-specs/c3d-utilities.template-spec.json` (Storm + Potable) | templateSpec | 96 | 86 | 2 | 8 |

Each has a `.review.xlsx` to approve rules and a `*.project-profile.json` with the values still to fill in
(from the BEP for model QA, from the Design Styles Book for template specs).
The `*.proposals.json` files are the saved proposals, rebuilt by `tools/*.py`.

## Layout

```
src/BimChecker.Core       rule model, profile, validation (no dependencies; will load inside Revit / Civil 3D)
src/BimChecker.Importer   Excel reader, Claude proposer, review workbook (stays outside the add-ins)
src/BimChecker.Cli        bimcheck command line
tests/BimChecker.Tests    xUnit tests with synthetic checklists
rulesets/samples          model QA rule sets, review sheets, profiles
rulesets/template-specs   template specifications (build + verify DWT/RTE)
docs/                     rule format
```

Client checklists and models are not stored in this repository.
