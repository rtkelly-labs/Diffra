# Outputs

`diffra compare` writes one result, `result.json`, and then the same result in every form below.
`diffra show` writes any of them again from a result somebody downloaded, with no network. The code is
`src/Reports/`.

```sh
diffra show diffra-result --format agent
diffra show --formats
```

| Format | File | For |
| --- | --- | --- |
| `json` | `result.json` | The result, in the form of `schemas/result-v1.schema.json` |
| `comment` | `comment.md` | A pull request comment; an empty file when the result is quiet |
| `summary` | `summary.md` | A job's summary page: every finding and dataset |
| `agent` | `agent.md` | A coding agent, in about 500 tokens |
| `html` | `report.html` | A person, as one page with no script that loads nothing |
| `text` | `result.txt` | A terminal or a log |
| `sarif` | `diffra.sarif` | GitHub code scanning and other SARIF readers |
| `junit` | `junit.xml` | CI hosts that show test results; one test for each dataset |
| `codequality` | `codequality.json` | GitLab's merge request widget |
| `openmetrics` | `metrics.txt` | Prometheus, and GitLab's metrics report |
| `cloudevent` | `event.json` | An event receiver; only on request |
| `otlp` | `otlp.json` | An OpenTelemetry collector; only on request |
| `badge`, `shields` | `badge.svg`, `shields.json` | A README |

## Limits

The comment is one screen, by the root file's `settings.output`: 25 lines outside folded sections, 5
findings, 4 columns, and 500 tokens for the agent form, which counts three characters as a token.

- Findings that say the same about different keys of one field become one line, such as
  `tests t0 and 29 others`.
- The first line of every dataset that needs action comes before any other line, so one noisy dataset
  cannot hide another.
- What is left out is counted, and listed in the folded section.

## Text from the change

A test's name, a message or a package's version can come from the change under review. Every report
writes them as plain text on one line. They cannot make a link, an image, a mention, HTML, a table cell
or a direction override, and only `https` and `http` addresses given by the workflow become links.
