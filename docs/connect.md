# The companion program

`diffra` reads and writes files and uses git. It never reaches a CI host or the network. Everything that
does is in `diffra-connect`, a second program in `src/Connect/`, so that a repository can use one without
the other.

| Command | Does |
| --- | --- |
| `env` | Prints the variables `diffra` reads, from what the CI host knows |
| `fetch` | Brings the history branch, the target and enough commits into a shallow clone |
| `run-file` | Writes the run's jobs and their times, which the `ci-run` converter reads |
| `publish` | Adds records to the history branch and pushes it |
| `comment` | Writes the pull request comment, or brings an earlier one up to date |
| `check` | Adds one line to the commit's checks |
| `send` | Sends the result to one of the [sinks](sinks.md) |
| `sinks` | Lists the sinks |
| `hosts` | Lists the [CI hosts and code hosts](ci-hosts.md) |

`diffra-connect --help` prints every option. The CI host is recognised by its variables, or named with
`--host`. The code host is the CI host's own, or the one the repository's address belongs to, or is named
with `--code-host`.

## What the workflow can state

| Variable | Used in place of |
| --- | --- |
| `DIFFRA_COMMIT`, `DIFFRA_REPOSITORY`, `DIFFRA_PULL_REQUEST` | What the CI host says |
| `DIFFRA_DEFAULT_BRANCH` | The branch whose commits are stored |
| `DIFFRA_HISTORY_BRANCH` | `settings.history.branch` |
| `DIFFRA_REPORT_URL`, `DIFFRA_DOWNLOAD` | `--link`, `--download` |

## Credentials

- They are read from variables, never from arguments, and no message or file holds one.
- They go to the address they are for and nowhere else. A redirect is an error, and so is an address that
  is not HTTPS, apart from this machine.
- git gets the job's credential through its environment for one command, so the checkout need not keep one.
- A service that refuses to write, as for a pull request from a fork, does not fail the job.

## Failures

A busy service is asked again up to four times, waiting as long as it asks for, up to a minute. After that
the command exits 1. Wrong arguments exit 2. No command changes what `diffra compare` decided.
