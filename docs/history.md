# History

Diffra compares a commit with those before it, so it keeps a small record of each. This page
describes that record.

## Records

A commit record is one JSON file in the form of `schemas/record-v1.schema.json`. The collecting job of
one workflow writes it, so a commit has one record for each workflow that measures it.

| Member | Holds |
| --- | --- |
| `commit`, `parents`, `time`, `subject`, `branch` | The commit, and enough to follow ancestry without a clone |
| `workflow` | The workflow file, or `default` |
| `rootFile` | The SHA-256 of the root file the values were collected under |
| `tool` | The version of Diffra that wrote it |
| `run` | The CI provider, run, attempt and link |
| `findings` | What the merge of the jobs' entries found |
| `entries` | The merged [entries](record.md), exactly as the jobs recorded them |

The schema's name is the format version. A record in a form this version does not know is skipped and
counted, and the output says how many were. From 1.0, every
version reads the forms earlier ones wrote ([Compatibility](compatibility.md)).

A record holds measured values and never verdicts. Changing a rule and evaluating again gives the new
answer from the old records.

## Stores

`diffra compare --store` adds the record to a store, and `diffra history` looks after it. A store is a
tree of files laid out the same way wherever it is:

```text
index.json                                    commits, newest first, up to 5,000
records/14/14c2…/ci.yml.json                  one commit, one workflow
```

| Store | Chosen by | Holds |
| --- | --- | --- |
| A branch | The default, `diffra-history`, or `settings.history.branch`, or `--history-branch` | Commits that share none with the code |
| A folder | `--history-dir`, `DIFFRA_HISTORY_DIR` | The same files, for a cache, an artifact or a static site |

The branch is written with git's plumbing. The working tree, the checked-out branch and staged files are
not touched. `diffra` only uses the clone: fetching the branch before a comparison and pushing it after
is a separate step that needs the network. When two jobs push at once, the one refused takes the other's
record in and tries again, so neither is lost and the branch is never forced.

`index.json` repeats what the records say, so that a page can list commits without reading each one.
`diffra history rebuild` writes it again.

## The commit compared with

Ancestry alone decides, and no branch name has a meaning.

| Situation | Compared with |
| --- | --- |
| `--target` names a commit that is a parent of a merge commit under test | The target's tip: CI tested the merged result |
| `--target` names another commit | The commit where the two part |
| No `--target`, or the commit is the target's tip | The first parent |
| `--base` names a commit | That commit |

When that commit has no record, the nearest recorded one before it is used, within the window of
`settings.history.commits`, and the result says how far back it is. When none has a record the result
says that no change can be attributed. A shallow clone that ends inside the window is reported.

## Commands

| Command | Does |
| --- | --- |
| `diffra history list` | Lists the newest commits |
| `diffra history show <commit>` | Prints a commit's records |
| `diffra history add <record.json>...` | Adds records made elsewhere. A `.ndjson` file has one on each line, as a [server's](server.md#leaving) export does |
| `diffra history export <dir>` | Copies the store to a folder |
| `diffra history prune --keep <n>` | Deletes the records of all but the newest commits |
| `diffra history rebuild` | Writes the index again |
| `diffra trend [<dataset>]` | Shows how values moved, as text, JSON or CSV |

Pruning a branch leaves the old commits in git until the branch is replaced.
