# Diffra

Diffra shows what a pull request changes in everything CI measures: tests, lint findings, coverage, benchmarks, sizes, dependencies, APIs, CI times and more. It reads the files your tools already write, compares them with the commit the change started from and with recent history, and says what matters in one short comment that people and agents can both read.

- **It reports and does not enforce.** By default it never fails a build. `fail-on: fail` or `fail-on: warn` makes its step fail, and your CI settings decide what blocks a merge.
- **A quiet change gets no comment.** Noisy values, such as times, are judged against their own history.
- **Nothing leaves your repository.** History is a branch in it. No account or server is needed, and the core never uses the network.
- **Any language.** It reads formats, not projects.

## Set it up on GitHub

1. Add `diffra.yml` at the root. `diffra init` writes a first one from the files the repository has.

   ```yaml
   schema: https://diffra.net/schemas/root-file-v1.schema.json

   datasets:
     tests:
       type: diffra/test-results@1
       from: { junit: "reports/junit/*.xml" }
     lint:
       type: diffra/findings@1
       from: { sarif: "reports/*.sarif" }

   projects:
     main:
       datasets: { tests: recommended, lint: recommended }
   ```

2. Record in each job that measures something, and compare in one last job.

   ```yaml
   jobs:
     test:
       steps:
         # … check out, build and test, then:
         - uses: rtkelly-labs/Diffra@<commit>
           if: ${{ !cancelled() }}
           with: { command: record, datasets: tests lint }

     diffra:
       needs: [test]
       if: ${{ !cancelled() }}
       runs-on: ubuntu-latest
       permissions: { contents: write, checks: write, pull-requests: write }
       steps:
         - uses: actions/checkout@<commit>
         - uses: rtkelly-labs/Diffra@<commit>
   ```

[The GitHub Action](docs/github-action.md) has the inputs and the permissions, and [CI hosts](docs/ci-hosts.md) the same for GitLab, Azure Pipelines, Jenkins and others.

## What it works with

| | |
| --- | --- |
| [Formats read](docs/datasets.md) | JUnit, TRX, SARIF, ESLint, Cobertura, LCOV, BenchmarkDotNet, hyperfine, lock files, SBOMs, OpenAPI, SQL, flame graphs and more. `diffra converters` lists them all |
| [Outputs](docs/outputs.md) | Comment, summary, web page, agent text, SARIF, JUnit, OpenMetrics, badges |
| [Sinks](docs/sinks.md) | Chat, alerts, issues, metrics and storage, when a workflow asks |
| [Agents](docs/agents.md) and [editors](docs/editors.md) | An MCP server, setup for coding agents, completion for `diffra.yml` |
| [Server and pages](docs/server.md) | Optional: many repositories in one place, on your own Cloudflare account |

## Status

This is a release candidate for 1.0. It is not released yet: the Action builds the commit you name, and the latest [release](https://github.com/rtkelly-labs/Diffra/releases) is an early alpha without most of this page. [Feature status](docs/README.md#feature-status) says what has been tried only against stand-ins, [Compatibility](docs/compatibility.md) what 1.0 will keep, and the [plan](PLAN.md) what is left.

## Run it here

Install the .NET SDK that `global.json` names, then:

```sh
dotnet build Diffra.slnx --configuration Release
alias diffra="dotnet $PWD/src/Cli/bin/Release/net10.0/Diffra.Cli.dll"

diffra check                                             # this repository's own root file
diffra show examples/result/result.json --format agent   # a result, as an agent reads it
diffra --help
```

Every suite under `tests/` is a program, such as `dotnet run --project tests/Engine.Tests -c Release`. [Diffra on Diffra](docs/dogfooding.md) says what CI measures here.

## Install the program

A release has a .NET tool package, `Diffra.Cli`, which needs the ASP.NET Core 10 runtime, and archives for Linux, macOS and Windows that need nothing. `SHA256SUMS` covers all of them:

```sh
sha256sum --check --ignore-missing SHA256SUMS            # macOS: shasum -a 256 -c --ignore-missing SHA256SUMS
dotnet tool install Diffra.Cli --version <version> --add-source .
```

It is not on NuGet.org. The macOS archives are not signed, so macOS may ask for `xattr -d com.apple.quarantine diffra` first.

## Read more

The [documentation](docs/README.md) lists every page. The [vision](docs/vision.md) says what Diffra is for, and the [decision records](docs/adr/) why it is built this way. [VISION.md](VISION.md) is the first project brief, kept as history. To change Diffra, start with [CONTRIBUTING.md](CONTRIBUTING.md).
