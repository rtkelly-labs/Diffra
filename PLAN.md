# Diffra plan

This file is the active implementation sequence. Read [docs/vision.md](docs/vision.md) for the
goal, the [decision records](docs/adr/) for the design, and the [glossary](docs/glossary.md) for
the words. Do not create GitHub issues or publish packages until the repository owner authorizes
those external actions.

## Goal

Find out whether Diffra is worth using across the owner's repositories by adopting it in them one
at a time. Each adoption must be cheap to wire, fast in CI, and show findings that someone acts
on. The work below is ordered to make the first adoption possible as early as possible.

## Rollout

Diffra is adopted by these public repositories, in this order:

1. [rtkelly-labs/github-actions](https://github.com/rtkelly-labs/github-actions) (Python): one CI
   workflow running Ruff, mypy and pytest. It proves the simple path.
2. [rtkelly-labs/Parquet.SourceGenerator](https://github.com/rtkelly-labs/Parquet.SourceGenerator)
   (C#): many workflow files, including benchmarks, mutation testing and fuzzing. It needs
   collection across workflow files.
3. [rtkelly-labs/mermaid-toolkit](https://github.com/rtkelly-labs/mermaid-toolkit) (TypeScript):
   Vitest with coverage and benchmarks, and Biome for linting. Check what Biome can emit first.

After those three, one installation in a repository the owner does not own, judged by that team,
tests whether the setup works for someone else. Diffra keeps running on itself throughout, but
that does not count as rollout evidence.

### Review triggers

For each adopting repository:

| Condition | Limit |
| --- | --- |
| Wiring | At most 60 lines: one root file, one step per job that produces data, one collecting job. No scripts and no test changes. |
| CI overhead | At most 60 seconds added per pull request, and 15 seconds in any one job. |
| Usefulness, over the first 10 pull requests | At least 1 finding acted on, at most 2 comments judged noise, and no regression found another way that Diffra held the data for. |

These numbers trigger a review; they are not gates. The owner judges repositories 1 to 3. A
failed condition pauses the rollout at that repository until the cause is fixed.

## Built, in review

The root file, `record`, every converter, comparison, history, the reports, the Action, other hosts, sinks, agents,
editors, the server and the pages are built. The [feature status](docs/README.md#feature-status) table lists each one
and how far it has been tried. Records 0011 to 0015 propose what goes beyond the accepted decisions; the owner accepts,
changes or drops each.

## Before 1.0.0

In this order, because each step can change what the next one relies on.

1. **Cut.** Decide what 1.0 leaves out. The parts that nothing else depends on, and so can go alone, are the server
   and pages, the sinks, the other CI hosts, the VS Code extension, and the inventory and contract types.
2. **See it run here.** Merge the stack, let `main` record at least ten commits, and read the reports. Then lower the
   package size budget in `baselines/dogfood/rules.json` to 50,000 bytes again; it was raised once for the stack.
3. **Adopt** the three repositories in order, applying the review triggers to each.
4. **Run the deep tier by hand** once, since it builds the native archives of every platform
   ([0015](docs/adr/0015-a-native-cli.md)) and only the Linux x64 build is tried on a pull request.
5. **Try for real what has only met stand-ins**, or mark it experimental: each CI host, each sink, the server on
   Cloudflare with real CI tokens and sign-in, the container image, and the extension in VS Code.
6. **Release the candidate.** Tag `v1.0.0-rc.1`, and use the Action's `version` input with it, which downloads a
   release and has not run yet. Freeze its regression corpus as
   [Releasing Diffra](docs/artifact-delivery-and-ci.md#releasing-diffra) says.
7. **Promise.** Accept [0014](docs/adr/0014-what-1-0-promises.md), write the list of names again, and release 1.0.0.

## After 1.0

- Visual comparison of images.
- Removal of the earlier commands and the scripts of the package size gate.
- The Marketplace and NuGet.org.

## Rules for each change

- Zero warnings. Every change has tests.
- The frozen regression corpus under `tests/regression/` is not edited. A change that breaks it is
  a release decision for the owner.
- Keep record formats, schemas and comparison generic, tied to no adopter or CI vendor.
- Update the feature status table in [docs/README.md](docs/README.md), the matching decision
  record and [docs/vision.md](docs/vision.md) when a change lands.
