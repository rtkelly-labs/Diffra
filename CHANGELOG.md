# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## 1.0.0-rc.1 - Unreleased

The first version that does what the [vision](docs/vision.md) describes: record what CI measures, compare a change
with the commit it started from, and say what matters. The commands of the alpha still work.

### Added

- **`diffra.yml`**, one root file with datasets, rule sets and projects. `diffra init` writes a first one, and
  `diffra check` says whether it fits together.
- **Converters** for test results, findings, coverage, tables, sizes, files, CI timing, flame graphs, module graphs,
  package inventories and contracts such as OpenAPI and SQL. `diffra converters` lists them. Parquet is a separate
  program.
- **`diffra compare`**: rules by threshold, percentage and transition, noise judged against history, and a statement
  of what it was compared with, or that it could not be.
- **History** on the branch `diffra-history` or in a folder, with `diffra history` and `diffra trend`.
- **Outputs**: pull request comment, summary, web page, agent text, SARIF, JUnit, Code Quality, OpenMetrics,
  CloudEvents, OTLP and badges.
- **A GitHub Action**, and `diffra-connect`, the companion for other CI hosts, code hosts and services.
- **`diffra mcp`** for agents, a schema and a VS Code extension for editors, a container image and commit hooks.
- **A server** for Cloudflare Workers, and pages in Blazor WebAssembly that also work on a file without uploading it.

### Changed

- `diffra record` reads files through the converter the root file names, and names every missing setting at once.
- `diffra merge` no longer reports a dataset that belongs to another workflow file.
- The release archives of `diffra` are native builds, which start in about 10 ms. On Linux they need glibc 2.34.
- `diffra present serve` runs the separate program `diffra-serve`, so the `Diffra.Cli` tool no longer needs the
  ASP.NET Core runtime. The tool package has no debug symbols, and is a quarter smaller.
- The data of an Assessment's CloudEvent is named as its schema says, in camel case.

### Not yet tried for real

CI hosts other than GitHub, the sinks and the server have been tested against stand-ins, not against the services
themselves. [Feature status](docs/README.md#feature-status) has the details.

## 0.0.1-alpha.1 - 2026-11-10

Diffra 0.0.1-alpha.1 is an initial unstable alpha release. The protocol contracts, schemas, document shapes, and CLI flags may change in any 0.0.x release.

In this release, only the `Diffra.Cli` .NET tool package and standalone single-file executables are published. The protocol library (`Diffra.Protocol`) is bundled inside the tool package.

### CLI Commands

- `diffra collect`: Turn a numeric metrics payload into a canonical Evidence document recording environment, producer, and commit provenance.
- `diffra diff`: Compare candidate Evidence against baseline Evidence and a Baseline Reference to produce a policy-free Delta document.
- `diffra eval`: Evaluate Delta changes against policy rules and increase budgets to produce an Assessment verdict (`pass`, `warn`, `fail`, `needs-review`, or `inconclusive`).
- `diffra report`: Render standalone review reports in HTML, JSON, or Markdown formats.
- `diffra bundle`: Move evidence through a content-addressed store (CAS) with `bundle export` and `bundle import` zip archives.
- `diffra present`: Materialize self-contained review presentation bundles (`present bundle`) and host local reviews on loopback using ASP.NET Core (`present serve`).

### Library Capabilities (`Diffra.Protocol`)

The core protocol library provides the following capabilities (callable directly via the .NET API):

- **Canonical JSON & Identity**: RFC 8785 (JCS) deterministic subset and SHA-256 document hashing (`CanonicalJson.cs`, `DocumentIdentity.cs`, `EvidenceIdentity.cs`).
- **Baseline Resolution & Trust**: Git merge-base baseline resolver (`GitBaselineResolver.cs`).
- **Promotion & Verification**: Two-run promotion and verification approval records (`Promotion.cs`).
- **Collection Comparison**: Keyed and ordered collection comparison (`KeyedCollectionComparator.cs`).
- **Complexity Evidence**: Cyclomatic complexity evidence models and schemas (`Complexity.cs`).
- **Code Coverage Evidence**: Standardized code coverage evidence models and schemas (`Coverage.cs`).
- **Time-Series & Charting**: Time-series point projections and SVG chart generation (`TimeSeriesGraph.cs`).
- **CloudEvents**: CloudEvents envelope serialization and parsing (`CloudEvents.cs`).
- **Composition Graph**: DAG pipeline node validation and execution (`Graph.cs`, `GraphValidator.cs`, `GraphExecutor.cs`).
- **External Command Adapters**: Subprocess execution adapters and document building (`ExternalCommandAdapter.cs`, `EvidenceDocumentBuilder.cs`).

### Distribution

- `Diffra.Cli` .NET tool package (`Diffra.Cli.0.0.1-alpha.1.nupkg`) attached to the GitHub Release (publication to NuGet.org will come in a later release).
- Published self-contained single-file binary archives for `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`, and `win-x64` with SHA-256 checksums (`SHA256SUMS`).
