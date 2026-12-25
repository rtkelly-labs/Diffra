# Diffra on Diffra

Diffra reports on its own changes with the same Action, root file and commands anyone else uses. What it gets
wrong or leaves out is then seen here first.

[`diffra.yml`](../diffra.yml) names what is measured. Diffra is built from the change under test, so a pull
request that breaks a report shows its own broken report.

## On every pull request

`ci.yml` measures in the jobs that already do the work:

| Job | Datasets |
| --- | --- |
| `compile` | tests, analyzer findings, the package's size and contents, lines of code, the projects' graph and layers, NuGet packages, the JSON schemas and the workflows |
| `server` | the server's tests, npm packages, API and database |
| `web` | the pages' browser tests, and what a first visit downloads |
| `diffra` | how long each job of the run took |

The `diffra` job compares them and writes the comment, the check and the `diffra-result` artifact. It uses
`fail-on: never`: only an error in Diffra itself fails it. A pull request from a fork has a token that cannot
write, so its report is in the job summary.

## On main

`diffra-store` puts the record on the branch `diffra-history`, which later pull requests are compared with. It is
the only job that may write there, and it runs [`store-record.yml`](../.github/workflows/store-record.yml), which
checks that the record is of the commit it was given.

Where the repository variable `DIFFRA_SERVER_URL` is set, it also sends the result to a [Diffra server](server.md).
Without it, nothing leaves GitHub. A server that cannot be reached gives a warning.

## Once a night

After the scheduled Deep run, `deep-report.yml` records what is too slow or too noisy for a pull request:

| Dataset | From |
| --- | --- |
| `coverage` | the Deep run's Cobertura report |
| `mutants` | the Deep run's Stryker report; each surviving mutant is a finding |
| `speed` | `hyperfine`, 20 runs each of `check`, `convert` and `show` |
| `profile` | a CPU flame graph of `convert`, from `dotnet-trace` |

They are compared with the night before, and are in that run's summary.

## The older gate

The package size gate in [cli.md](cli.md) stays. It decides with a pinned, earlier build of Diffra, so a change
cannot approve itself. The reports above use the change's own build and so decide nothing.

## The same on your machine

```bash
dotnet build Diffra.slnx -c Release
export DIFFRA_PROJECT=main DIFFRA_JOB=local DIFFRA_COMMIT=$(git rev-parse HEAD) DIFFRA_RUN_DIR=temp/diffra
diffra record --name lines
diffra record --name schemas
diffra compare --entries temp/diffra/entries -o temp/result
```

A dataset nothing recorded is reported as not collected, which is right here.

## Adding a measurement

Add the dataset to `diffra.yml`, and its name to the `datasets` of the step that records it. A test fails when a
dataset is in one and not the other.
