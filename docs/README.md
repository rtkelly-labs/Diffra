# Diffra documentation

Start with the [vision](vision.md) for the purpose and boundaries of Diffra, and
[Diffra in testing terms](testing-concepts.md) for how it relates to snapshot, approval and
differential testing. The [repository README](../README.md) has a runnable local workflow.

| Page | Use it for |
| --- | --- |
| [Diffra in testing terms](testing-concepts.md) | The oracle problem, the techniques Diffra builds on, and what it adds |
| [CLI reference](cli.md) | Every command and option, the metrics payload, the rules file, and exit codes |
| [Recording a run](record.md) | The `diffra record` command, the entries file each job writes, and how the collecting job merges them |
| [Dataset types and converters](datasets.md) | What each standard dataset type holds, the converters that fill it, how it is compared and tested |
| [Inventories and contracts](inventory-and-contracts.md) | What a project depends on, and what it promises to others: packages, APIs, schemas and settings |
| [Rules](rules.md) | What a rule can say, whose change it is, how noisy values are judged, and the recommended rules |
| [History](history.md) | What is kept of each commit, where, and which commit a change is compared with |
| [Outputs](outputs.md) | The forms a result is written in, their limits, and how text from a change is made harmless |
| [The GitHub Action](github-action.md) | Setting Diffra up in a workflow, its inputs, outputs and permissions |
| [The companion program](connect.md) | `diffra-connect`, the only part that reaches a CI host or the network |
| [CI hosts and code hosts](ci-hosts.md) | GitLab, Azure, Bitbucket, Jenkins and the others: what each one needs |
| [Sinks](sinks.md) | Chat, alerts, issues, metrics, storage and queues a result can be sent to |
| [Agents](agents.md) | The MCP server, and setting up coding agents |
| [Editors](editors.md) | Completion for the root file, the VS Code extension, the container and commit hooks |
| [The server](server.md) | Keeping the records of many repositories on Cloudflare: setting up, who may send and read, and the API |
| [The pages](web.md) | The web pages, which also open a result or try rules without a server |
| [Diffra on Diffra](dogfooding.md) | What this repository measures about itself, and where |
| [Protocol v1](protocol.md) | Document shapes, result states, and CLI flow |
| [Trust and identity](trust-and-identity.md) | The hash rules and baseline roles the current code implements, and the removed promotion design |
| [Publication](publication.md) | The route into `docs.ryankelly.dev` and its build dependencies |
| [Artifact delivery and CI](artifact-delivery-and-ci.md) | Private and large artifact retrieval, local hosting, CLI packages, and release flow |
| [Parquet.SourceGenerator adopter](adopters/parquet-source-generator.md) | An earlier integration plan; the repository is now second in the rollout |
| [Compatibility](compatibility.md) | What stays the same in every 1.x, and what does not |
| [Glossary](glossary.md) | The words Diffra's documents, settings and output use |
| [Decision records](adr/) | The design Diffra is moving to, and how far the code is from it |

The [plan](../PLAN.md) gives the order of work. The original
[handover vision](../VISION.md) preserves the first project brief. The pages in
this directory describe the repository as it stands and the work still planned.

## Feature status

Most capabilities are in one of three states. **CLI** means a `diffra` command runs it. **Library**
means the code and its tests exist, but no command or script calls it. **Planned** means it is
designed but not built. Anything else is said in words.

| Capability | State | Source | Decision |
| --- | --- | --- | --- |
| Canonical JSON and document identity | CLI | `CanonicalJson.cs`, `DocumentIdentity.cs`, `EvidenceIdentity.cs` | [0004](adr/0004-records-integrity-and-storage.md) |
| Numeric Evidence (`collect`) | CLI | `src/Cli/CollectCommand.cs` | |
| Numeric comparison (`diff`) | CLI | `Comparison.cs` | [0003](adr/0003-comparison-history-and-noise.md) |
| Increase budgets (`eval`) | CLI | `Assessment.cs` | [0006](adr/0006-pr-output-and-attention-levels.md) |
| HTML, JSON and Markdown reports (`report`) | CLI | `Reporting.cs` | |
| One result as a comment, summary, page, agent text, SARIF, JUnit, metrics and more (`show`) | CLI | [`docs/outputs.md`](outputs.md), `src/Reports/`, `schemas/result-v1.schema.json` | [0006](adr/0006-pr-output-and-attention-levels.md) |
| Content-addressed store and portable bundles (`bundle`) | CLI | `ContentAddressedStore.cs`, `EvidenceBundle.cs` | |
| Review bundle and local server (`present`) | CLI; the server is a separate program | `PresentationBundle.cs`, `src/Cli/PresentCommand.cs`, `src/Serve/` | [0015](adr/0015-a-native-cli.md) (proposed) |
| Native build of the CLI | Tested on Linux x64; the other four platforms are built by the deep tier, not run yet | `src/Cli/OtherProgram.cs`, `.github/workflows/deep.yml` | [0015](adr/0015-a-native-cli.md) (proposed) |
| Diffra on Diffra | CI, through the Action; the older package size gate stays | [`docs/dogfooding.md`](dogfooding.md), `diffra.yml`, `scripts/RunDogfood.cs` | [0001](adr/0001-mission-and-scope.md) |
| Enforcement setting `fail-on` | CLI, in `compare` and `merge` | `Enforcement.cs` | [0005](adr/0005-surface-do-not-enforce.md) |
| Git merge-base baseline resolver | Library | `GitBaselineResolver.cs` | [0003](adr/0003-comparison-history-and-noise.md) |
| Keyed and ordered collection comparison | Library | `KeyedCollectionComparator.cs` | [0003](adr/0003-comparison-history-and-noise.md) |
| Cyclomatic complexity evidence | Library | `Complexity.cs`, `schemas/complexity-v1.schema.json` | |
| Code coverage evidence | Library | `Coverage.cs`, `schemas/coverage-v1.schema.json` | [0002](adr/0002-project-file-and-datasets.md) |
| Time-series projections and charts | Library | `TimeSeriesGraph.cs`, `schemas/timeseries-v1.schema.json` | [0003](adr/0003-comparison-history-and-noise.md) |
| CloudEvents envelope | Library | `CloudEvents.cs`, `schemas/cloudevent-diffra-v1.schema.json` | [0008](adr/0008-optional-events-and-telemetry.md) |
| Graph data model and validation, to be reworked for the CI job graph | Library, in the separate `Diffra.Graph` project | `src/Graph/` | [0009](adr/0009-dependencies-and-extensions.md) |
| External command producers | Library | `ExternalCommandAdapter.cs`, `EvidenceDocumentBuilder.cs` | |
| Root file: settings, datasets, named rule sets and projects | Schema, examples and a loader that checks cross-references; `diffra record` and `diffra merge` call the loader | `schemas/root-file-v1.schema.json`, `examples/root-file/`, `src/RootFile/` | [0002](adr/0002-project-file-and-datasets.md) |
| `diffra record` and `diffra merge` | CLI | [`docs/record.md`](record.md), `schemas/record-entry-v1.schema.json`, `RecordCommand.cs`, `MergeCommand.cs`, `Recording.cs` | [0002](adr/0002-project-file-and-datasets.md) |
| Standard dataset types and built-in converters | CLI, for every decided type, and for package inventories and contracts. Parquet is a separate program | [`docs/datasets.md`](datasets.md), `src/Converters/` | [0002](adr/0002-project-file-and-datasets.md) |
| Comparison, rules and noise (`compare`) | CLI | [`docs/rules.md`](rules.md), `src/Engine/` | [0003](adr/0003-comparison-history-and-noise.md) |
| History in a branch or a folder (`history`, `trend`) | CLI | [`docs/history.md`](history.md), `src/History/`, `schemas/record-v1.schema.json` | [0004](adr/0004-records-integrity-and-storage.md) |
| A first root file, and checking one (`init`, `check`, `converters`, `convert`) | CLI | [`docs/cli.md`](cli.md) | [0002](adr/0002-project-file-and-datasets.md) |
| GitHub Action, comment, check and history (`action.yml`, `diffra-connect`) | Action | [`docs/github-action.md`](github-action.md), [`docs/connect.md`](connect.md), `src/Connect/` | [0007](adr/0007-packaging-providers-and-the-action.md) |
| Other CI hosts and code hosts | Companion; tested against stand-ins for their APIs, not yet on the hosts themselves | [`docs/ci-hosts.md`](ci-hosts.md), `src/Connect/Hosts/`, `examples/ci/` | [0012](adr/0012-one-companion-for-every-host.md) (proposed) |
| Sending results to other services (`diffra-connect send`) | Companion; tested against stand-ins for their APIs, not yet with the services themselves | [`docs/sinks.md`](sinks.md), `src/Connect/Sinks/` | [0008](adr/0008-optional-events-and-telemetry.md) |
| MCP server for agents (`mcp`) | CLI | [`docs/agents.md`](agents.md), `src/Cli/McpCommand.cs` | |
| Editor schema and extension, container image, pre-commit hooks | Built; the extension has not been run in VS Code | [`docs/editors.md`](editors.md), `integrations/` | |
| Server for many repositories, and pages | Built and tested in Cloudflare's local runtime; not deployed | [`docs/server.md`](server.md), [`docs/web.md`](web.md), `server/`, `web/` | [0013](adr/0013-an-optional-server-and-pages.md) (proposed) |
| Earlier project file, typed metrics and collection root | Project file superseded by the root file; collection root kept, with no replacement yet | `schemas/project-v1.schema.json`, `schemas/collection-v1.schema.json`, `examples/project-file/` | [0002](adr/0002-project-file-and-datasets.md) |
| `baseline verify`, `baseline update`, promotion commands | Not planned: approval and promotion are not part of the open tool | | [0005](adr/0005-surface-do-not-enforce.md) |
| Reading what an earlier version wrote | From 1.0; a record in an unknown form is skipped and counted | [`docs/compatibility.md`](compatibility.md) | [0014](adr/0014-what-1-0-promises.md) (proposed) |
| Parquet.SourceGenerator integration | Planned | | [adopter plan](adopters/parquet-source-generator.md) |
| Event and OpenTelemetry output | CLI, on request, as files | [`docs/outputs.md`](outputs.md) | [0008](adr/0008-optional-events-and-telemetry.md) |

Source paths are under `src/Protocol/` unless shown otherwise.
