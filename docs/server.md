# The server

`server/` keeps the records and results of many repositories, answers questions about them over HTTP and MCP,
and can serve pages beside them. It is optional: `diffra` works without it and never calls it, and one repository
is served as well by its [history branch](history.md).

It runs on Cloudflare Workers, with D1 for what is searched and R2 for the documents. It has no runtime
dependencies.

## Set up

You need a Cloudflare account, and the .NET SDK for the pages. In `server/`:

```bash
npm ci
npm run pages                        # builds web/; leave it out for a server without pages
npx wrangler d1 create diffra        # put the id it prints in wrangler.jsonc
npx wrangler r2 bucket create diffra
npx wrangler d1 migrations apply diffra --remote
npx wrangler deploy --var "OWNERS:github:12345"
```

`OWNERS` says who may send: the numeric ids of users or organisations, as `github:<id>` or `gitlab:<id>`, or `*`
for anybody. It is empty until you set it, so a new server takes nothing. `gh api users/<name> --jq .id` prints
an id.

To deploy from CI, the workflow `deploy-server` needs the variables `CLOUDFLARE_ACCOUNT_ID`, `DIFFRA_D1_ID` and
`DIFFRA_OWNERS`, and the secret `CLOUDFLARE_API_TOKEN` in an environment named `diffra-server`.

| Setting | Default | What it is |
| --- | --- | --- |
| `OWNERS` | nobody | Who may send |
| `AUDIENCE` | the server's address | The audience of a run's token |
| `HISTORY_REFS` | `refs/heads/main refs/heads/master` | Refs whose records are history. `refs/heads/release/*` takes any below it |
| `KEEP_COMMITS` | 2000 | Commits of history kept for each project |
| `KEEP_CANDIDATE_DAYS` | 30 | Days that everything else is kept |
| `ISSUERS` | GitHub and GitLab.com | CI hosts trusted, as `name=address` |
| `GITHUB_API`, `GITLAB_API` | the public ones | Where to ask who may read |

Signing in on the pages needs a GitHub OAuth app, or a GitHub App, with the callback `/auth/callback`. Set the
secrets `GITHUB_CLIENT_ID`, `GITHUB_CLIENT_SECRET` and `SESSION_KEY` (`openssl rand -base64 32`) with
`npx wrangler secret put`. An OAuth app sees only public repositories unless it is given more, so a GitHub App
with read access to metadata is the better choice.

A webhook to `/hooks/github` with the secret `GITHUB_WEBHOOK_SECRET` makes a lost permission count at once
rather than after five minutes. Choose the events *Members*, *Repositories*, *Teams* and *Organizations*.

## Sending

A job proves which run it is with its CI host's identity token, so there is no key to keep. With the
[Action](github-action.md):

```yaml
permissions: { contents: read, id-token: write }
steps:
  - uses: rtkelly-labs/Diffra@<commit>
    with: { send: diffra-server }
    env: { DIFFRA_SERVER_URL: https://diffra.example.com }
```

On GitLab, give the job an [ID token](https://docs.gitlab.com/ci/secrets/id_token_authentication/) named
`DIFFRA_ID_TOKEN` whose `aud` is the server's address, and use `diffra-connect send --to diffra-server`.

The server checks the signature, issuer, audience and time of the token, and that its owner may send. Then:

- The document must be for the commit in the token and, on GitHub, for the workflow in it.
- A push, a schedule or a run by hand on one of `HISTORY_REFS` writes history. Everything else, and always a pull
  request, is a *candidate*: kept for a limited time, and never in place of history or in a trend.
- Sending the same document again changes nothing.
- A project is known by its host's number and not its name. It keeps its data when it is renamed, and a new
  repository with an old name does not get the old one's data.

A pull request from a fork gets no identity token, so it sends nothing and its job does not fail.

What a run sends is what its code measured. The token proves where a number came from and not that it is right.

## Reading

A public project can be read by anybody. For a private one, send a GitHub or GitLab token as a Bearer token, or
sign in. The server asks the code host whether that person may read that repository, keeps the answer for five
minutes, and stores only a digest of the token. A run can read its own project with its identity token.

**A project you may not see and one that does not exist give the same answer**, 404.

| Address, below `/api/v1/projects/{github\|gitlab}/{owner/name}` | What it gives |
| --- | --- |
| `/-/commits` | The latest results. `pull=5` for one pull request |
| `/-/results/latest`, `/-/results/{commit}` | A result, exactly as it was sent |
| `/-/records`, `/-/records/{commit}/{workflow}` | Records, or one of them |
| `/-/series`, `/-/series?dataset=size` | The totals there are, or how one moved |
| `/-/export` | Every record of the history |
| `/-/badge.svg`, `/-/badge.json` | A badge, or the data for one from shields.io |
| `/-/feed.atom` | Commits that needed a look |

`/api/v1/openapi.json` describes all of it, `/healthz` says whether the database answers, and an error is
[problem details](https://www.rfc-editor.org/rfc/rfc9457). A document sent as HTML is never served: the server
takes only JSON.

An agent can use `/mcp`, with the same rights: the tools `projects`, `commits`, `findings` and `series`, which
only read.

## Leaving

```bash
curl -H "Authorization: Bearer $(gh auth token)" -o records.ndjson https://diffra.example.com/api/v1/projects/github/owner/name/-/export
diffra history add records.ndjson --history-branch diffra-history
```

The records are the same documents as in a [history branch](history.md), so the two can be changed for each
other. To delete a project, delete its row from `projects` with `wrangler d1 execute`, which also deletes what
belongs to it; its documents in R2 are below its number.

## Limits

- A document may be 16 MiB when it is unpacked.
- The list of projects asks the code host about at most 40 private projects at a time, the latest first.
- An export makes a request to R2 for each record. A free Workers plan allows fewer requests than a long history
  needs.
- The tests run in Cloudflare's own runtime on this machine. Nobody has deployed it to Cloudflare from here yet.
