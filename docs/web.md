# The pages

`web/` shows results, the data behind them and their trends in a browser. It is .NET compiled to WebAssembly
with Blazor (`Microsoft.AspNetCore.Components.WebAssembly`), so it compares records with the same engine as the
CLI, and there is no second implementation to keep in step.

The pages are static files. [The server](server.md) serves them on Cloudflare, and any other static host can.

## What they show

| Address | Shows | Reads from |
| --- | --- | --- |
| `/` | The projects you may see, and a box for a public repository | The server, where there is one |
| `/p/github/<owner>/<name>` | The latest result and the commits before it | The server |
| `/p/…/<commit>` | One commit's result | The server |
| `/p/…/-/trends` | Every value over time, one chart each | The server |
| `/h/github/<owner>/<name>` and below | The same three, without a server | The [history branch](history.md) of a public repository, from `raw.githubusercontent.com` |
| `/demo` and below | The same three, for a made-up project | Nothing |
| `/open` | Files of a CI run: `result.json`, records, `diffra.yml`, or the artifact's zip | Your files, which stay in the browser |
| `/rules` | What a root file says about records, while you edit it | Your files or an example |
| `/convert` | What a [converter](datasets.md) reads from a tool's output | Your text or an example |

`?branch=` on an `/h/` address names a history branch other than `diffra-history`.

"Show the data" under a dataset loads the records on both sides. A profile is a flame graph coloured by the
change in share, an architecture graph is a module map by layer, a trend is a line with its range, and anything
else is a table with bars. Each picture has the same data as a table.

## Run them

```bash
dotnet run --project web            # the pages alone, without a server
```

With the server, from `server/`:

```bash
npm ci
npm run pages                       # publishes web/ to server/pages/
npm run dev
npm run test:pages                  # the same in Chrome, or in the browser that BROWSER names
```

On a static host, publish with `dotnet publish web -c Release` and serve `wwwroot`. The host has to answer an
address it does not know with `index.html`. `/p/` addresses need the server on the same origin.

## Security

- The policy in `wwwroot/_headers` allows scripts and styles from the site itself only, and requests to the site
  and `raw.githubusercontent.com`. There is no inline script or style.
- Names, messages and links in a record are untrusted. They are written as text, and a link is followed only
  when it is `https`.
- The pages hold no secrets. Signing in happens on the server, with a cookie that scripts cannot read.

## Limits

- The first visit loads about 3 MB, compressed. Later visits load it from the browser's cache.
- An opened file may have 64 MiB, and so may the contents of a zip.
- A GitHub history branch is compared in the browser, with up to 20 commits before the one shown. Private
  repositories need the server.
