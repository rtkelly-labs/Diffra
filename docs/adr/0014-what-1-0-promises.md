# 0014: What 1.0 promises

- Status: proposed
- Date: 2026-12-25

## Context

During alpha anything may change, and a record in an unknown form is skipped
([0004](0004-records-integrity-and-storage.md) decision 3). A repository that adopts Diffra stores months of records
and pins the Action in every workflow, so it needs to know what an upgrade can break.

## Proposal

1. **What people write and what programs read is kept in every 1.x**: the root file, the stored forms, and the names
   of commands, options, inputs, converters, outputs, sinks, hosts and tools. [Compatibility](../compatibility.md) is
   the full list.
2. **What people read is not**: the words and layout of a comment or a page, and the recommended rules.
3. **From 1.0, every version reads what 1.0 wrote.** This ends the exception for alpha in 0004. A new form gets a new
   schema and a reader for the old one.
4. **Tests hold the promise**, on files 1.0 wrote and a list of the names it had. The frozen corpus of the earlier
   commands stays beside them.
5. **The earlier commands are outside it**, so that the design of Evidence, Delta and Assessment can be removed
   without a 2.0.

## Consequences

A name chosen badly before 1.0 stays until 2.0. That is the reason for a release candidate, and for the adoptions the
[plan](../../PLAN.md) puts before 1.0.0.

## Not yet decided

- Whether the server is part of 1.0 or has versions of its own.
- How long a 1.x gets fixes after the next one.

## Current code

`tests/compatibility/1.0/` and `tests/Cli.Tests/PromiseTests.cs`. The list is rewritten for 1.0.0 itself, and only
added to after that.
