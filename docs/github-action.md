# GitHub Action

The Action runs Diffra in a workflow: each job records what it measured, and the last one compares and
reports. `diffra init` writes a first root file.

```yaml
name: CI
on:
  pull_request:
  push: { branches: [main] }

permissions:
  contents: read

jobs:
  test:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@<commit>
      - run: dotnet test --logger trx --results-directory artifacts/test-results
      - uses: rtkelly-labs/Diffra@<commit>
        if: always()
        with: { command: record, datasets: tests }

  diffra:
    needs: [test]
    if: always()
    runs-on: ubuntu-latest
    permissions:
      contents: write # stores the record on the history branch, on the default branch only
      pull-requests: write # the comment
      checks: write # one line in the checks list
      actions: read # job times
    steps:
      - uses: actions/checkout@<commit>
      - uses: rtkelly-labs/Diffra@<commit>
        with: { timing: ciTiming }
```

## Inputs

| Input | For | Default |
| --- | --- | --- |
| `command` | `record`, `compare` or `setup` | `compare` |
| `datasets` | `record`: the datasets, separated by spaces or lines | |
| `project` | `record`: the project they belong to | `main` |
| `root-file` | Where the root file is | `diffra.yml` |
| `fail-on` | `compare`: `never`, `fail` or `warn` | `never` |
| `timing` | `compare`: a `diffra/ci-timing@1` dataset for this run's job times | |
| `comment` | `compare`: write the comment | `true` |
| `check` | `compare`: add a check | `true` |
| `history` | `compare`: store the record | `true` |
| `send` | `compare`: [sinks](sinks.md) to send the result to, separated by spaces | |
| `version` | A released version; empty builds the Action's own commit | |
| `token` | The credential for all of the above | `github.token` |

`compare` sets the outputs `attention` (`quiet`, `review` or `act`), `findings` and `result`, a folder with
every [form of the result](outputs.md). `setup` only puts `diffra` and `diffra-connect` on the `PATH`.

## What it does

- **Install.** With `version`, it downloads the release's archives and checks them against the published
  checksums. Without, it builds the commit the Action is pinned to, which takes about ten seconds and
  needs the .NET SDK version in Diffra's `global.json`, installed when it is missing. Either is cached.
- **Hand on.** Each recording job uploads its entries as an artifact. Legs of a matrix and later attempts
  have their own.
- **Fetch.** The checkout can be shallow. The last job fetches the history branch, the target and enough
  commits for the window.
- **Compare.** For a pull request GitHub checks out the change merged into its target, so the comparison is
  with exactly what it was merged into.
- **Report.** The summary page and the artifact `diffra-result` are always written. The comment is written
  only when there is something to look at, and an earlier one is brought up to date.
- **Store.** Only a commit on the default branch is stored.

A measured problem never fails the step unless `fail-on` is set, and neither does a problem with
reporting, which is shown as a warning.

## Pull requests from forks

GitHub gives these a credential that may only read. The comparison still runs, and the result is on the
summary page and in the artifact. The comment and the check are skipped with a note. Do not switch to
`pull_request_target` to change that: it would run the fork's code with a credential that may write.

## Job times

`timing` reads the run's jobs from GitHub while the last job is still running, so that job is not in the
total. What each job waits for is read from the workflow file.
