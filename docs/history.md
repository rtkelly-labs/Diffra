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
counted, and the output says how many were. There are no migrations before 1.0.

A record holds measured values and never verdicts. Changing a rule and evaluating again gives the new
answer from the old records.
