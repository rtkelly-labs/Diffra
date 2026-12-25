# Diffra vision

CI produces many signals: test results, lint findings, coverage, benchmark tables, package
sizes, CI timing, and files such as reports and images. Each tool writes its own format, so a
reader who wants to know what a pull request changed must collect the output, compare it with
earlier runs by hand, and pick out what matters. Diffra began as hand-written Markdown summaries
given to an agent to steer a pull request that was going wrong.

Diffra is a tool that does this work. It reads the output of the tools a repository already
uses, records it as typed datasets for each commit, and compares a pull request with the commit
it branched from and with recent history. It shows what changed in one short summary that people
and agents can both read. It works with any tooling stack and starts with GitHub. Its record
formats, schemas and comparison rules are the means, not the product.

This page is kept true: it changes in the same pull request as any change to scope, behaviour or
a decision, so it describes what Diffra is now rather than what it was once planned to be. The
words used here are defined in the [glossary](glossary.md). The [decision records](adr/) set out
the design, and the [plan](../PLAN.md) gives the order of work.

## Surface, do not enforce

The point of Diffra is to surface problems. It is not a tool for managing workflow. Whether a
pull request can merge is CI's business, and the adopter decides it. By default Diffra's step
never fails a build; an adopter who wants that sets the `fail-on` input of Diffra's step to
`fail` or `warn`, and uses CI's own settings to decide which jobs block a merge. Diffra has no
approval step, no promotion of baselines and no trusted reference: a pull request is compared
with the record stored for the commit it branched from on the target branch. When that commit
has no record, Diffra uses the nearest earlier one in its history window and says how far back
it is; when none has a record, it says it cannot attribute the change rather than guessing.
There is no comparison with the previous release for now.

## What a reader sees

Each pull request gets at most one comment, headed by one attention level: `act`, `review` or
`quiet`. The level comes from rule findings, never from the size of a change. The comment fits
on one screen and lists only what the pull request caused; the rest of the repository's state
goes to the full report. A quiet pull request gets no comment. Every run leaves the same traces:
a result uploaded as the artifact `diffra-result`, one line in the checks list, and a collapsed
command that an agent can run with the CI host's own CLI to fetch the full result. A person
reads the HTML report; an agent reads the Markdown. Both are produced together. An optional
dataset that was never collected in the history window gets one line in the full report and none
in the comment.

## How it fits into CI

One root file in the repository defines the datasets, the rule sets on each dataset, and the
projects that select them. Each CI job that produces data runs one command, `diffra record`,
which reads the tool's output through the converter the root file declares, or takes a single
number with `--value`. A value that does not fit the root file is saved as rejected and reported
at the end rather than failing the job. One collecting job in each workflow file gathers the
records for the commit; the root file says which workflow file is responsible for which
datasets, so that a workflow does not report another's datasets as missing. A required dataset
that is missing or only rejected counts as a warning, so it fails the step under `fail-on: warn`
and not under `fail-on: fail`. One whose collector reported that it failed is a failure of the
build, so it counts as `fail` and fails the step under either setting.

Diffra reads the formats tools already write: test results, coverage, lint findings, sizes,
tables such as benchmark results and OpenMetrics, with declared columns, and flame graphs as
collapsed stacks. Readers that need a large library, such as Parquet, ship as separate packages
outside the core. [Dataset types and converters](datasets.md) specifies each type and the
converters that fill it. History is stored in a branch of the repository by default, one
record per commit, and the adopter can choose another store. On GitHub, provider work started as
Action steps and has moved into a small companion, `diffra-connect`, beside the one core CLI, which never
reaches a CI host or the network. CI already schedules jobs; Diffra records the job graph and its timing as data
and does not run work itself. Measures that are noisy from run to run are judged against a
window of recent history rather than one earlier value.

## Diffra uses Diffra

Diffra installs itself the way an adopter does: the same root file, the same Action and collecting
job. [Diffra on Diffra](dogfooding.md) lists what it measures here, on each pull request and each
night. Capabilities that no adopter has yet, such as visual comparison, run in a separate lane that
never fails the build. An older gate on the package's size keeps using the scripts in `scripts/`,
because it decides with an earlier build of Diffra that a change cannot influence.

## Who it is for first

Diffra is first for its owner's own repositories, adopted one at a time so that each one tests a
different language and set of signals. The [plan](../PLAN.md) names the repositories, their
order, and the conditions that pause the rollout. After that, one installation in a repository
the owner does not own tests whether the setup works for someone else.

## What exists today

The rest of this page is the direction. This is what is built:

- **Root file**: a schema, and a loader that checks what refers to what.
- **`diffra record` and `diffra merge`**: record a value, or the files a tool wrote, and merge what every job
  recorded, naming every disagreement and every planned dataset that is missing.
- **Converters**: a registry of every type and format,
  for every dataset type, from test results to flame graphs. Parquet is a separate program.
  What a limit leaves out is counted and said.
- **`diffra compare`**: what changed, what a rule says of it, and whether a noisy value moved
  more than its history does.
- **History**: a small record of each commit, in a branch of the repository or in a folder, read by `diffra history`
  and `diffra trend`.
- **Setting up**: `diffra init` writes a first root file, and `diffra check` says whether one fits together.
- **Reports**: one result as a pull request comment, a summary, a page, text for an agent, and the exchange formats
  CI hosts read.
- **GitHub**: an Action that records, compares, comments, adds a check and stores the history.
- **Other CI hosts and code hosts**, through `diffra-connect`, with a working example for each kind.
- **Sinks**: `diffra-connect send` tells chat, alerting, issue, metric and storage services, only when a workflow asks.
- **Agents and editors**: `diffra mcp` answers an agent on the same machine; editors complete the root file.
- **A server**, optional, that keeps the records of many repositories on Cloudflare Workers. It has not been
  deployed yet.
- **Pages** in Blazor WebAssembly, served by that server. They also open a result, try rules and convert files in
  the browser, where nothing is uploaded.

The earlier commands `collect`, `diff`, `eval`, `report`, `bundle` and `present` work on Evidence, Delta and
Assessment documents, names from the first design; the [glossary](glossary.md) has the words that replace them.
`diffra arch` converts, draws and compares module graphs. The [protocol](protocol.md) describes the documents, the
[CLI reference](cli.md) the commands, and [feature status](README.md#feature-status) says for each capability
whether a command runs it.

The root [VISION.md](../VISION.md) is the original design handover. It describes an earlier
design built around a trusted baseline and approval, and is kept as history.
