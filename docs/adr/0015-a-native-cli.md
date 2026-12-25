# 0015: A native CLI, and separate programs in place of loaded modules

- Status: proposed
- Date: 2026-12-25

## Context

`diffra` starts many times in a CI run, once for each dataset, and most of each run was the .NET runtime starting.
It also needed the ASP.NET Core runtime, for one local command. [0007](0007-packaging-providers-and-the-action.md)
decided on a build without the web server and left open whether to compile it ahead of time.

Measured on one Linux machine, as means:

| | .NET runtime | Native |
| --- | --- | --- |
| `diffra check` | 153 ms | 11 ms |
| Recording ten datasets | 5.1 s | 0.5 s |
| `diffra compare` | 664 ms | 70 ms |

## Proposal

1. **Release archives of `diffra` are native builds**, 16.5 MB on Linux. The .NET tool package stays, for
   people who have .NET, without debug symbols, which were a third of it.
2. **What is heavy or cannot be compiled is a program of its own**, which `diffra` starts: `diffra-parquet` and
   `diffra-serve`. It is found on `PATH` or by a variable, and says how to install it when it is missing.
3. **No assembly is loaded while running.** A native build cannot load one. A native library could be, but would
   bring a second runtime and pass only plain memory. This keeps to decision 5 of
   [0009](0009-dependencies-and-extensions.md): a plugin is an executable.
4. **The converters stay inside.** Together they are 400 KB. A process for each would cost more than it saves.
5. **There is one build of `diffra`, not two.** With the web server gone from it, 0007's local build has no use.
6. **`diffra-connect` is not native.** It runs a few times in a job and mostly waits for a network, and its messages
   to other services are written by reflection.

## Consequences

- A native build is made on the system it is for, so a release needs a machine of each. The deep tier already has
  them; it builds each archive, tries it, and the release ships that file.
- On Linux it needs glibc 2.34: Ubuntu 22.04, Debian 12, RHEL 9 or later. Older systems use the .NET tool.
- Every type written as JSON is named in a `JsonSerializerContext`. The compiler's analyzers fail the build for most
  mistakes, and reflection is off in the ordinary build as well, so the tests find the rest.
- `diffra present serve` needs `diffra-serve` installed. `present bundle` does not.

## Not yet decided

- Whether the Action should use a released build by default. From source it still runs on the .NET runtime.
- Whether to write `diffra-connect`'s messages without reflection, once it is known which services stay.

## Current code

`src/Cli/OtherProgram.cs` starts the other programs, and `src/Serve/` is the server. The `native` job of `ci.yml` runs
the CLI's tests on a native build. The other four platforms are built nightly and before a release by `deep.yml`,
which has not run with this change yet.
