# BIM Compliance Checker

A rule-driven, human-in-the-loop compliance checker for **Revit 2024/2025/2026** and **Civil 3D 2024/2025/2026**.

`BimChecker.Core` (rules, profile, naming schemes) builds for both `netstandard2.0` (loads in the 2024 products, .NET Framework 4.8)
and `net8.0` (2025 and 2026), so one rule engine serves every add-in.
It reads a client's QA checklist, turns each line into a rule, checks the model against the approved rules,
and produces findings with suggested fixes, highlighted snapshots, a report and a dashboard.

Nothing changes in a model, and no rule is used, until a person approves it.

## Plan

The product is an **AI agent** (the BIM Agent). Claude is the brain; everything below becomes its tools.
The work PC is IT-controlled and runs no AI, so the agent runs on the BIM manager's own computer and
the two sides swap files: a **model package** out of Revit / Civil 3D, a **fix package** back.
The upgrade later is one PC with the agent and the add-ins linked live (no packages, same tools).

| Step | What | Status |
|---|---|---|
| 1 | **Checklists to rules**: rule format, project profile (BEP values), Excel checklist reader, Claude-assisted importer, Excel review sheet | Done |
| 1b | **Read the client's standards**: BEP, EIR, naming standard, LOIN (Word, Excel, PDF) → cited profile values, naming schemes, gap report | Done |
| 2 | **Checker add-ins** for Revit and Civil 3D on one shared rule engine: model snapshot, findings, suggested fixes, geometry and connection checks, highlighted snapshots | Test version 2 |
| A | **BIM Agent, phase A**: "Export package" in the add-ins; the BIM Agent app (chat, approval cards) with tools to run checks, read findings, search and inspect elements, look at pictures, compare packages, propose fixes, write the QC report and comment sheet, and set up a new client by chat | **First test version** |
| B | **Fix with approval**: fix package from approved fixes; the add-in previews and applies them as one undoable step | |
| C | **Upgrade and more agents**: agent and add-ins on one PC with a live link; modelling, drawing and clash agents on the same tools and approval rules | |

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

## Reading the client's standards (step 1b)

Checklists say "as per BEP". Step 1b reads the BEP, EIR, naming standard, LOIN and similar documents and fills the
project profile, so those checks can run automatically:

```powershell
bimcheck standards read BEP.docx Naming.xlsx LOIN.xlsx BEP.pdf          # what was read: sections, code tables
bimcheck standards extract BEP.docx Naming.xlsx --rules rules\client-qa.rules.json --profile rules\project-profile.json --out standards.review.xlsx
bimcheck standards apply standards.review.xlsx --profile rules\project-profile.json
bimcheck coverage rules\client-qa.rules.json --profile rules\project-profile.json  # gap report per rule
bimcheck standards name rules\project-profile.json objectNaming "AR-WAL_Partition wall"   # test a name, get a fix
```

- **Every value carries its evidence**: document, revision, location (heading path and table caption, Sheet!Cell, or
  PDF section and page) and the exact quote. They are saved in the profile's `_sources` so each finding can cite them.
- **Naming conventions become schemes**: fields, separators and code lists (read whole from the workbook's code
  tables). The tool builds the checking regex and the suggested-name template, and diagnoses a name field by field,
  e.g. `AR-FLO-Slab` → "'FLO' is not an Architectural category". Each document's own examples are tested against its
  scheme, which exposes contradictions inside the client's documents.
- **Conflicts are not hidden**: when two documents disagree (two file-naming schemes, two unit values) the key is
  recorded under `_conflicts` until one is approved.
- **Gap report**: `coverage` shows per rule whether its values are Supplied, Missing or in Conflict, and which
  document probably holds the missing ones. Keys used only by out-of-scope rules are not counted as gaps.
- Nothing reaches the profile until approved in the review sheet. Client documents and extractions stay outside
  this repository.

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
src/BimChecker.Pdf        reads title blocks from drawing PDFs (PdfPig, no AI, offline)
src/BimChecker.AddinUi    checker window shared by both add-ins (WinForms, net48 + net8.0-windows)
src/BimChecker.Dwg        reads DWG drawings without Civil 3D (ACadSharp, MIT)
src/BimChecker.App        the standalone app: the folder check without opening Civil 3D
src/BimChecker.Civil3D.Engine  the readers for Civil 3D's Core Console, started by the app for each model
src/BimChecker.Reader     the background program that reads one drawing; the add-in starts several at once
src/BimChecker.Revit      Revit 2024/2025/2026 add-in: reads the model, MEP connections, snapshots
src/BimChecker.Civil3D    Civil 3D 2024/2025/2026 add-in: reads the drawing, networks, property sets, snapshots
tools/build-addins.sh     builds all six add-ins and the installer zip (tools/installer)
tools/navisworks/build.sh  builds the Navisworks federated model reader (src/BimChecker.Navisworks) and its installer zip
tests/BimChecker.Tests    xUnit tests with synthetic checklists
rulesets/samples          model QA rule sets, review sheets, profiles
rulesets/template-specs   template specifications (build + verify DWT/RTE)
docs/                     rule format
```

Client checklists and models are not stored in this repository.

## The add-ins (step 2)

The add-ins only read the model: each fills a `ModelSnapshot` (document values, named collections, elements with
the parameters the rules ask for), and the same `CheckRunner` checks it in Revit, Civil 3D, the tests and `bimcheck check`.
Built-in geometry rules (`src/BimChecker.Core/BuiltIn/geometry.rules.json`) run with every client rule set:

| Revit | Civil 3D |
|---|---|
| Open MEP connectors | Pipes with no structure at an end |
| Connectors touching but not connected | Pipe ends at a structure they are not attached to |
| Connected parts with different size or system | Invert jumps at structures |
| Duplicate / overlapping instances | Backfalls, flat pipes, slope jumps |
| | Pressure parts not joined |
| | Duplicate pipes, structures and linework |

False geometry (Civil 3D, `src/BimChecker.Core/Reference/FalseGeometry.cs`, rules GEO-FG-01 to 11) looks for modelling that is
wrong to the eye whatever the design is: a pipe that misses its chamber, ducts to a missing pole, an end in nothing, pipes meeting
without a fitting, clashes inside the model, parts of another system, a cable leaving its duct bank, loose parts, tiny pieces,
objects far away and doubled parts. Design values (cover, spacing, clearances, slopes) are never checked there. Each finding is an
issue, minor (with room for a justification) or can be ignored. Pipes that bend between their ends are judged on their route only
when that route was read and its length agrees with the length Civil 3D records (`PipePath`).

Tolerances come from `geometry.*` in the project profile, or the defaults in `GeometryTolerances`. Findings of rules with
`fix.snapshot` get a picture in the HTML report: Revit uses a temporary section-boxed 3D view with the element in red
(made in a transaction group that is rolled back), Civil 3D an off-screen plan view with a red ring.

Build (needs the full .NET 8 SDK with the Windows desktop targets):

```
tools/build-addins.sh out/ rulesets/samples/ksia-qa.rules.json <profile.json> ...
```

## The BIM Agent (phase A)

`src/BimAgent` is a small local web app (.NET 8) for Mac or Windows: it listens on `127.0.0.1:5055` only and opens in the browser.

- **Brain:** Claude Opus 5.5 through the Claude API (Messages API, adaptive thinking, server-side refusal fallback, prompt caching). The loop runs in the app (`AgentSession`), so the approval gate is enforced in code: tools that change something (`propose_fixes`, `approve_rules`, `approve_values`) wait for the person's answer on a card.
- **Tools** (`src/BimAgent/Tools`): `list_files`, `open_package`, `run_checks`, `get_findings`, `search_elements`, `inspect_element`, `view_pictures`, `compare_packages`, `propose_fixes`, `write_qc_report`, `read_checklist`, `approve_rules`, `read_standards`, `approve_values`. Pass / fail always comes from the check engine.
- **Model package** (`.bimpkg`, `BimChecker.Core.Packages.ModelPackage`): zip of `manifest.json`, `model.json` (the model snapshot), `rules/` (rule set and profile chosen on the work PC) and `pictures/<element id>.png`. Written by the add-in's "Export package for BIM Agent" button; no model files, no network code.
- **Folder:** `~/BIM Agent` (Mac) or `Documents\BIM Agent` (Windows) with Packages, Rules, Documents, Outputs and Log (every conversation, approvals included).
- **Build:** `tools/agent-installer/build.sh <out> <sample.bimpkg> [rules and profiles...]` makes "BIM Agent for Mac.zip" (Apple silicon and Intel) and "BIM Agent for Windows.zip". `tools/sample-package` makes the made-up sample storm network package.
- **Tests:** `AgentTests.cs` runs the loop with a scripted brain. For a full browser test without an API key, point the app at a stand-in server with `BIM_AGENT_API_URL`.

