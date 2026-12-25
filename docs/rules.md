# Rules

A rule says which values and changes matter. Diffra compares first and judges afterwards, so a rule
can change without measuring anything again. This page describes every kind of rule. The engine that
applies them is `src/Engine/`.

A dataset holds named rule sets, and each project picks one by name, or `recommended`, or `null` to
show the dataset without judging it.

```yaml
datasets:
  packageSize:
    type: diffra/size@1
    from: { files: "artifacts/*.nupkg" }
    rules:
      strict:
        fields:
          total:
            versus:
              warn: { increase: { above: 1% } }
              fail: { increase: { above: 5%, and: { above: 10KiB } } }
projects:
  main:
    datasets: { packageSize: strict }
```

## Levels

| Level | The result becomes |
| --- | --- |
| `pass` | Quiet: nothing is said |
| `warn`, `needs-review` | Worth reviewing |
| `fail` | Needs action |

Nothing fails a CI step unless the step sets `fail-on`.

## Kinds of rule

| Rule | Asks | Example |
| --- | --- | --- |
| `check` | Is the value itself acceptable? | `fail: { above: 0 }`, `{ is: [server] }`, `{ tag: [error] }`, `{ age: { above: 30d } }` |
| `versus` | Is the change since the comparison point acceptable? | `{ increase: { above: 5% } }`, `{ transition: [{ from: "*", to: error }] }`, `{ changed: true }` |
| `series` | Is it in line with the commits before it? | `window: { commits: 20, maxAge: 30d }`, `needs-review: { worse: { above: 10% } }` |
| `keys` | May a key appear or go away? | `{ added: pass, removed: needs-review }` |
| `parts` | The same questions, about one part of a record | `version: { versus: { warn: { changed: true } } }` |
| `when` | The same questions, while a variant has one tag | `success: { duration: { series: … } }` |
| `impact` | What does a contract change mean for its users? | `{ breaking: fail, review: needs-review }` |

- A threshold is an amount in the field's unit or a percentage: `10KiB`, `200ms`, `5%`, `0.01`. With
  `and`, the change has to exceed both. A change has to be larger than the threshold, not equal to it.
- A rate is compared in points, so `0.01` on coverage is one percentage point.
- `worse` means an increase or a decrease, whichever is worse for that field.
- In a `transition`, `*` stands for any value, and for none at all: a new test that fails matches
  `{ from: "*", to: error }`.
- In a table, a rule for the field `*` covers every column that has none of its own.

`diffra check` reports a rule that does not fit its field, such as `10KiB` on a count.

## Whose change it is

A `check` rule can be broken by something that was already there. When the comparison point broke the
same rule and this commit made it no worse, the finding is listed under "Already there" in the full
report. It does not count against the commit.

With nothing to compare with, a rule the project wrote still counts, and a recommended one does not.

## Noisy values

Timings and sampled data differ from run to run. Diffra knows which fields those are: every duration,
flame graphs, and custom distributions.

- A noisy value is judged only when the window holds enough records of it, 10 by default
  (`settings.history.minPoints`). Until then it is shown, with a note.
- It has to leave the range of its history as well as exceed the threshold. This applies to `versus`
  rules too.
- One run asks for review at most, even when the rule says `fail`.
- On the target branch, a value that has stayed beyond its earlier range for 3 recorded commits in a
  row needs action. The latest third of the earlier window is left out of that range, so a shift that
  began a few commits ago is still seen.

`suggest: { factor: 2 }` adds the threshold that would be twice the window's spread.

## Recommended rules

`recommended` is a starting point for each standard type. The exact values are in
`src/Engine/RecommendedRules.cs`.

| Type | Fails | Asks for review | Warns |
| --- | --- | --- | --- |
| Test results | A test starts to fail, or a new one fails | Success to skipped, a test removed, the total 25% and 10 s slower | One test twice as slow and by 1 s |
| Findings | A new error | Any other new finding | |
| Coverage | | A rate falls by over 2 points | Over half a point |
| Table | | A column worse by over 10% | A case removed |
| Size | | The total grows by over 5% and 10 KiB | One file by over 10% and 10 KiB |
| Files | | | A file removed |
| CI timing | | The longest path 20% and 30 s slower | One job 30% and 30 s slower |
| Flame graph | | A frame's own share grows by over 5 points | |
| Architecture | A new cycle or layer violation | A new dependency across features | A module in no layer |
| Inventory | | A package or licence added, a licence changed | A version changed |
| Contract | A breaking change | A change to review | |

The recommended rules and the treatment of what was already there are proposals.
