# 0012: One companion program for every host

- Status: proposed
- Date: 2026-12-25

## Context

[0007](0007-packaging-providers-and-the-action.md) decision 4 moves provider code into a companion for each
provider, and names the first `diffra-github`. The parts that differ between hosts turned out small: which variables
describe a job, and a few HTTP calls. The parts that are the same are larger: retries, fetching and pushing history,
finding an earlier comment, and never failing a job because reporting failed.

## Proposal

1. **One companion, `diffra-connect`**, for every CI host, code host and service a result is sent to.
2. **The core CLI does not change.** It takes a job's facts as `DIFFRA_*` variables and files, and never uses the
   network.
3. **A host is one class with no dependency.** No vendor's library is used.
4. **CI host and code host are separate**, because one is often used with another's repository.

## Consequences

Everyone downloads code for hosts they do not use. It is small, and there is one program to release and to verify. A
repository that wants less can use `diffra` alone, and carry the files itself.

## Current code

`src/Connect/`, described in [The companion program](../connect.md).
