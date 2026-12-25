# Inventory and contract datasets

Two dataset types describe what a change does to things outside the code: the packages a build uses
(`diffra/inventory@1`) and the interfaces other people depend on (`diffra/contract@1`). The general
rules for datasets and converters are in [datasets.md](datasets.md).

Both types are proposed in [0011](adr/0011-inventories-and-contracts.md), which is not yet accepted.

## Inventory: `diffra/inventory@1`

### What it holds

| Field | Key | Value |
| --- | --- | --- |
| `packages` | `ecosystem/name` | `{ "version", "licence", "scope" }`. |
| `licences` | Licence | How many packages have it. Absent when the format states no licences. |
| `total` | | How many packages there are. |

A package's key leaves out its version, so an upgrade is one changed package rather than one removed
and one added. Several versions of a package are written together: `1.0.0, 2.0.0`. A package used both
to build and to run counts as one that ships.

### Converters

| Converter | Reads |
| --- | --- |
| `cyclonedx` | CycloneDX, JSON or XML |
| `spdx` | SPDX 2 in JSON, including GitHub's dependency graph export. The package the document describes is left out |
| `npm-lock`, `pnpm-lock`, `yarn-lock` | `package-lock.json` 2 and 3, `pnpm-lock.yaml` 6 and 9, `yarn.lock` classic and Berry |
| `nuget-lock` | `packages.lock.json` and `project.assets.json` |
| `cargo-lock`, `uv-lock`, `poetry-lock` | The file of that name. Packages of the workspace itself are left out |
| `go-mod` | `go.mod` |
| `pip-requirements` | `requirements.txt`. Names are normalised as PyPI does |
| `composer-lock`, `gemfile-lock` | The file of that name |
| `licences` | The licence inventory that rig writes: counts per licence and use, and each policy exception |

## Contract: `diffra/contract@1`

### What it holds

| Field | Key | Value |
| --- | --- | --- |
| `elements` | The element's name | `{ "kind", "shape", "onAdd", "onChange", "onRemove" }`. |
| `byKind` | Kind | How many elements of that kind there are. |
| `total` | | How many elements there are. |

An element is the smallest thing a user of the contract can depend on: a request field, a table's
column, a workflow's permission. `shape` is its type and constraints as text.

`onAdd`, `onChange` and `onRemove` state what each change to the element would mean: `compatible`,
`review` or `breaking`. The converter knows its format, so it decides them. The same field can
differ by where it is: a new required field breaks a request and not a response. A rule may map
the three to other levels.

### Converters

| Converter | Reads | An element is |
| --- | --- | --- |
| `openapi` | OpenAPI 3 and Swagger 2, JSON or YAML | An operation, parameter, body field, enum value or response |
| `graphql` | GraphQL SDL | A type, field, argument, enum value or union member |
| `protobuf` | `.proto` files | A field, by its number rather than its name, a message, an enum value or an RPC |
| `json-schema` | JSON Schema, JSON or YAML. Option `direction`: `input`, `output` or `both` | A property or an enum value |
| `public-api` | Listings with one declaration a line, such as Roslyn's `PublicAPI.Shipped.txt` and Kotlin's `.api` | A declaration |
| `sql-schema` | `CREATE` statements in a schema-only dump | A table, column, constraint, index, view or function |
| `terraform-plan` | `terraform show -json` | A resource the plan would create, change or destroy |
| `kubernetes` | Manifests, including what `helm template` prints | An object, image, port, resource limit or permission |
| `github-workflows` | Workflow files | A trigger, permission, job or action |
| `codeowners` | `CODEOWNERS` | A rule |
| `dotenv` | `.env.example` and similar | A variable |

References inside a schema are followed. A type that holds itself is recorded once and marked
`(recursive)`. References to other files are not followed, so bundle the document first.

### Secrets

`terraform-plan`, `kubernetes` and `dotenv` files can hold secrets. Their converters record which
attributes and variables there are, and never their values.

### Tests

`tests/Converters.Tests/InventoryAndContractTests.cs` covers every converter with small synthetic
files, and checks that values from the three formats above do not reach the record.
