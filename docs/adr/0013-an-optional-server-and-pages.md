# 0013: An optional server and its pages

- Status: proposed
- Date: 2026-12-25

## Context

A history branch serves one repository well. It does not answer a question about many, and a report is a file that
has to be downloaded. The vision says the record formats are the means and not the product, and
[0001](0001-mission-and-scope.md) that Diffra does not manage workflow, so a server must not become where decisions
are made.

## Proposal

1. **Nothing needs it.** The CLI and the Action work without it, and the CLI never calls it.
2. **It holds what is sent and decides nothing.** It keeps records and results, and has no approval or rule of its
   own.
3. **A run proves who it is** with its CI host's identity token, as [0008](0008-optional-events-and-telemetry.md)
   decision 3 says. There is no stored secret to leak.
4. **Only a run on a history branch adds to the history.** Everything else is a candidate, and expires.
5. **It answers who may read by asking the code host**, and a private repository looks like one that does not exist.
6. **It runs on Cloudflare Workers** with D1 and R2, in the owner's own account.
7. **The pages are Blazor WebAssembly**, so that they run the same engine, converters and reports as the CLI and cannot
   disagree with it. A file opened in them stays in the browser.

## Consequences

It is a second language in the repository, with its own tests and packages, and a service somebody has to run. If that
is too much for 1.0, `server/` can move to its own repository: it shares only the schemas, and `web/` the engine.

## Current code

`server/`, described in [The server](../server.md), and `web/`, in [The pages](../web.md).
