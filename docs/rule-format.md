# Rule format (schema 1.1)

A rule set is a JSON file:

```json
{
  "schemaVersion": "1.1",
  "name": "KSIA Model QA Checklist (Appendix F)",
  "client": "KSIADC",
  "purpose": "modelQa",
  "rules": [ { ...rule... } ]
}
```

`purpose` is `modelQa` (client QA/QC checklist, runs on design models) or `templateSpec`
(what a new DWT / RTE must contain; used to build the template and to verify the template file, never run on design models).
In template specs, naming items check the template's naming formats: `target.kind` `NameTemplate`, `where.ObjectType`, `property` `Template`.

## Rule

| Field | Meaning |
|---|---|
| `id` | Stable id: `PREFIX-SHEET-REF`, e.g. `KSIA-CIVIL3D-1.9` |
| `title` | Short name shown in reports |
| `platform` | `any`, `revit`, `civil3D` |
| `severity` | `low`, `medium`, `high` (from the client's importance when given) |
| `automation` | `automated` (tool decides), `assisted` (tool gathers evidence, you decide), `manual` (tick box in the report) |
| `status` | `proposed`, `approved`, `rejected`. Only approved rules run. |
| `bimUses` | BIM uses the rule belongs to: `designAuthoring`, `3dCoordination`, `drawingProduction`, `4d`, `5d`, `assetManagement`, `openBimExchange`. Empty = applies to every project. |
| `source` | `checklist`, `sheet`, `ref`, `text`: where the rule came from |
| `check` | What to test (below). Null for manual rules and evidence-only assisted rules. |
| `fix` | What to suggest when it fails (below) |
| `rationale` | Why this mapping was chosen and what it cannot catch |
| `reviewerNote` | Your note from the review sheet |

## Checks

| `type` | Fields | Example |
|---|---|---|
| `property_required` | `target`, `properties` | Classification and BoQ codes filled |
| `property_pattern` | `target`, `property`, `pattern` | View names match `$profile.naming.view` |
| `property_in_list` | `target`, `property`, `values` | Reference surface is the FGL surface |
| `property_not_in_list` | `target`, `property`, `values` | Layer is not `0` or `Defpoints` |
| `layer_mapping` | `target.kind` | Each object on the layer mapped in `$profile.layers` |
| `connectivity` | `target.kind` | Pipes connected to structures, fittings fully connected |
| `no_duplicates` | `target.kind` | No duplicated / overlapping elements |
| `document_value` | `property`, `expected` or `pattern` | Units, coordinate system, file name, `FileSizeMb` `<= $profile.limits.fileSizeMb` |
| `collection_contains` | `collection`, `values` | Template has the required pipe styles |
| `collection_max_count` | `collection`, `max` | Fewer than 50 warnings, no views off sheets |
| `field_match` | `target`, `property` or `properties`, `expected`, `values` | Splash screen model number = MIDP number + stage ending |

`target` is `{ "kind": "Pipe", "category": null, "where": { "NetworkName": "*Storm*" } }`.

## Fixes

| `type` | Applied after approval? |
|---|---|
| `rename` (`template`) | Yes |
| `set_property` (`property`, `value`) | Yes |
| `move_to_layer` | Yes |
| `remove` | Yes, always one by one or as an approved batch |
| `highlight` | No. Geometry is never moved automatically; you get a highlighted view and a snapshot. |
| `instruction` | No. Written guidance only. |

`snapshot: true` saves a highlighted image of the failing elements as evidence in the report.

## Profile references

Any string can refer to the project profile: `"$profile.naming.view"`, `"<= $profile.limits.fileSizeMb"`.
`bimcheck validate --profile` lists references the profile does not have, and values still marked `TODO`.

## Project scope (which rules apply)

A client checklist often covers more than a project delivers. The project profile says what is in scope:

```json
"scope": {
  "bimUses": ["designAuthoring", "3dCoordination", "drawingProduction", "openBimExchange"],
  "rules": { "KSIA-REVIT-5.22": { "applies": true, "reason": "Client wants phasing data anyway" } }
}
```

- A rule tagged with BIM uses applies only when the project has at least one of them. Untagged rules always apply.
- A per-rule tick in `scope.rules` always wins, with its reason.
- No `scope.bimUses` at all = every rule applies.
- Rules that do not apply are reported as **Not applicable** with the reason and left out of the pass/fail score.

`bimcheck scope` writes an Excel tick sheet (BIM uses + every rule); `bimcheck scope-apply` saves it into the profile.
Only ticks you change, or rows where you type a reason, become per-rule overrides.

## Register checks (`field_match`)

For `field_match` with a pattern only, `fix.suggestFrom` can name a register value (`"{Scale Name}"`): it is shown as the fix when it follows the pattern.

Compares what a title block or splash screen shows with the project's deliverables register (the MIDP Manager
Excel export), loaded in the checker window or with `bimcheck check ... --register midp.xlsx`.

- The model's row is found by file name = the register's key column (`$profile.register.keyColumn`, default `Number`).
  A local copy (`<number>_user`) still finds its row.
- `property` names the field. A profile list (`$profile.splashScreen.fields.modelNumber`) gives alternative names;
  case, spaces and punctuation in names are ignored. When none is found, the result lists the fields it did find.
- `expected` is a template: `{Column}` from the register row, `{doc:SoftwareVersion}` from the model,
  `{Column|$profile.table}` looked up in a profile table (`{"DCP2": "-2"}`). A value missing from the table goes to Review.
- `values`: allowed values (e.g. `$profile.software.civil3d`), checked as well as `expected`.
- No `expected` and no `values`: the fields in `properties` must be filled in (`Name.*` matches every field starting with Name).
- No `property`: the model must be listed in the register.
- Values are compared ignoring case and spaces; a label in front (`PKG. B1_SB1_HYW_002`) is allowed.
- `RevisionTable.LatestRev` and `RevisionTable.LatestRow.<column>` come from numbered fields (REV1, DATE1...):
  the latest row is the highest revision code.
