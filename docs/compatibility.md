# Compatibility

What a repository that uses Diffra 1.0 can rely on. It is proposed in [0014](adr/0014-what-1-0-promises.md), and
holds from the release of 1.0.0, not before.

## Kept in every 1.x

| Part | Promise |
| --- | --- |
| `diffra.yml` | A root file 1.0 accepts means the same in every 1.x |
| Records, entries and results | Every 1.x reads what 1.0 wrote. History is not lost by upgrading |
| Commands of `diffra` and `diffra-connect` | Names, options and exit codes stay. An option may get a new value |
| The Action | Inputs and outputs stay |
| Converters, output formats, sinks and hosts | None is removed, and what an item is keyed by stays |
| MCP tools | Names and arguments stay |
| The server's HTTP API | `/api/v1` stays as `server/openapi.json` has it; a change that breaks it is `/api/v2` |

A test compares the names with [the list 1.0 had](../tests/compatibility/1.0/surface.txt), and reads files that 1.0
wrote. Diffra's own [report](dogfooding.md) asks for review when a schema or the API loses something.

## Not promised

- **The words and layout of reports for people.** A program reads `result.json` or one of the exchange formats.
- **What the recommended rules say.** A new version may find more. Copy a rule set into `diffra.yml` to fix it.
- **The .NET libraries.** They ship inside the programs and are not packages.
- **The earlier commands** `collect`, `diff`, `eval`, `report`, `bundle` and `present`, and their documents. They
  remain in 1.0 and may go in a later 1.x, with one release that says so first.
- **What other services do.** A sink or a host changes when the service does.

## Upgrading

A record names the version of its form. A record in a form a program does not know is skipped and counted, never
misread, so going back to an earlier Diffra is safe. An earlier 1.x may not know a converter that a later one added,
and says so by name.

The first comparison after an upgrade says that the version of Diffra changed, so a difference it made is not taken
for the change's own.
