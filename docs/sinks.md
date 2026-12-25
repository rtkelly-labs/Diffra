# Sinks

`diffra-connect send` tells another service about a result. Nothing is sent unless a workflow asks for it.

```bash
diffra-connect send diffra-result --to slack --to s3
diffra-connect sinks                                  # every sink and the variables it needs
```

With the [Action](github-action.md), name them in `send` and give the variables in `env`:

```yaml
- uses: rtkelly-labs/Diffra@<commit>
  with: { send: slack s3 }
  env:
    SLACK_WEBHOOK_URL: ${{ secrets.SLACK_WEBHOOK_URL }}
```

- **A failed send never fails the job.** It is written to the log. `--strict` makes it exit 1.
- **Each sink has a level.** *Review* means that something is worth a look, and *act* that something needs
  action. `--when always|review|act` changes it.
- **Default branch only** means that a pull request sends nothing, so that a series, an alert or an issue is
  about what was merged. `--any-branch` changes it.
- Variables in the tables that say *optional* may be left out.

## Chat

All of these are sent at *review*, on every branch.

| Sink | Variables |
| --- | --- |
| `slack` | `SLACK_WEBHOOK_URL` |
| `teams` | `TEAMS_WEBHOOK_URL`, from the workflow "Post to a channel when a webhook request is received" |
| `discord` | `DISCORD_WEBHOOK_URL` |
| `google-chat` | `GOOGLE_CHAT_WEBHOOK_URL` |
| `mattermost` | `MATTERMOST_WEBHOOK_URL` |
| `rocket-chat` | `ROCKET_CHAT_WEBHOOK_URL` |
| `zulip` | `ZULIP_URL`, `ZULIP_EMAIL`, `ZULIP_API_KEY`, `ZULIP_STREAM` |
| `telegram` | `TELEGRAM_BOT_TOKEN`, `TELEGRAM_CHAT_ID` |
| `matrix` | `MATRIX_URL`, `MATRIX_TOKEN`, `MATRIX_ROOM` |
| `webex` | `WEBEX_TOKEN`, `WEBEX_ROOM` |
| `ntfy` | `NTFY_TOPIC`; optional `NTFY_URL`, `NTFY_TOKEN` |
| `email` | `SMTP_HOST`, `SMTP_FROM`, `SMTP_TO`; optional `SMTP_PORT` (587), `SMTP_USER`, `SMTP_PASSWORD`. The server must offer STARTTLS |

## Alerts and issues

All of these are sent at *act*, from the default branch only.

| Sink | Variables |
| --- | --- |
| `pagerduty` | `PAGERDUTY_ROUTING_KEY` |
| `opsgenie` | `OPSGENIE_API_KEY`; optional `OPSGENIE_URL` |
| `incident-io` | `INCIDENT_IO_SOURCE`, `INCIDENT_IO_TOKEN` |
| `alertmanager` | `ALERTMANAGER_URL`; optional `ALERTMANAGER_TOKEN` |
| `github-issues` | `GITHUB_TOKEN` with `issues: write` |
| `gitlab-issues` | `GITLAB_TOKEN` |
| `jira` | `JIRA_URL`, `JIRA_EMAIL`, `JIRA_TOKEN`, `JIRA_PROJECT`; optional `JIRA_ISSUE_TYPE` (Task). Jira Cloud |
| `linear` | `LINEAR_API_KEY`, `LINEAR_TEAM_ID` |
| `asana` | `ASANA_TOKEN`, `ASANA_PROJECT` |
| `youtrack` | `YOUTRACK_URL`, `YOUTRACK_TOKEN`, `YOUTRACK_PROJECT` |

An alert has one key for each repository and workflow, so the same trouble is one alert. A tracker has one
open issue for each, and later trouble becomes a comment on it. Diffra never closes either.

## Monitoring

Sent every time, from the default branch only. The points are the attention level, the findings by status
and each dataset's totals, as in [`metrics.txt`](outputs.md).

| Sink | Variables |
| --- | --- |
| `pushgateway` | `PUSHGATEWAY_URL`; optional `PUSHGATEWAY_USER`, `PUSHGATEWAY_PASSWORD` |
| `otlp` | `OTEL_EXPORTER_OTLP_ENDPOINT`; optional `OTEL_EXPORTER_OTLP_HEADERS`. Metrics, as JSON over HTTP |
| `otlp-traces` | The same. The run as a trace with a span for each job, on every branch |
| `datadog` | `DD_API_KEY`; optional `DD_SITE` |
| `influxdb` | `INFLUX_HOST`, `INFLUX_TOKEN`, `INFLUX_ORG`, `INFLUX_BUCKET` |
| `new-relic` | `NEW_RELIC_LICENSE_KEY`; optional `NEW_RELIC_METRIC_URL` |
| `grafana` | `GRAFANA_URL`, `GRAFANA_TOKEN`. An annotation, at *review* |
| `elasticsearch` | `ELASTIC_URL`, `ELASTIC_API_KEY`; optional `ELASTIC_INDEX` |
| `splunk` | `SPLUNK_URL`, `SPLUNK_TOKEN` |
| `loki` | `LOKI_URL`; optional `LOKI_USER`, `LOKI_TOKEN` |

## Events and storage

Sent every time, on every branch, apart from what the table says.

| Sink | Variables |
| --- | --- |
| `webhook` | `DIFFRA_WEBHOOK_URL`; optional `DIFFRA_WEBHOOK_SECRET`. The whole result |
| `cloudevents` | `CLOUDEVENTS_URL`; optional `CLOUDEVENTS_TOKEN`. The result in a CloudEvents envelope |
| `eventbridge` | `AWS_REGION`, `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`; optional `AWS_SESSION_TOKEN`, `EVENTBRIDGE_BUS` |
| `sns` | The same credentials and `SNS_TOPIC_ARN`, at *review* |
| `pubsub` | `GOOGLE_ACCESS_TOKEN`, `PUBSUB_TOPIC` as `projects/…/topics/…` |
| `repository-dispatch` | `DISPATCH_TOKEN`, `DISPATCH_REPOSITORY`, at *review* |
| `code-scanning` | `GITHUB_TOKEN` with `security-events: write` |
| `gist-badge` | `GIST_TOKEN`, `GIST_ID`, from the default branch only |
| `s3` | `S3_BUCKET` and the credentials of `eventbridge`; optional `S3_ENDPOINT` for R2 or MinIO, `S3_PREFIX` |
| `gcs` | `GCS_BUCKET`, `GOOGLE_ACCESS_TOKEN`; optional `GCS_PREFIX` |
| `azure-blob` | `AZURE_BLOB_CONTAINER_URL`, `AZURE_ACCESS_TOKEN`; optional `AZURE_BLOB_PREFIX` |
| `diffra-server` | `DIFFRA_SERVER_URL`, for your own [server](server.md); optional `DIFFRA_SERVER_AUDIENCE`, and `DIFFRA_ID_TOKEN` on GitLab |

Use the short-lived credentials that the cloud's own sign-in action gives from the CI identity token,
rather than a stored key.

The webhook is signed in the [Standard Webhooks](https://www.standardwebhooks.com/) form. A receiver should
check the signature and refuse an old `webhook-timestamp`. The receiver is told what a run measured, which
does not prove that the measurement is right.

## Text from the change

Names in a result can come from the change under review. Each sink escapes what its service reads as
formatting or as a mention, and a message is a few lines with a link and not the whole result.

## How far this is tested

Each is tested against a stand-in, with requests written from the service's public documentation. None has
been sent to the live service from here. The first send with `--strict` shows whether yours accepts it.
