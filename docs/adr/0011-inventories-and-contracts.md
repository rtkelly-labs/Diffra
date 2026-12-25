# 0011: Inventories and contracts as dataset types

- Status: proposed
- Date: 2026-12-25

## Context

[0002](0002-project-file-and-datasets.md) decides the standard dataset types. Two things a pull request often
changes fit none of them: which packages a project depends on, and what it promises to others, such as an HTTP API,
a database schema or a set of settings. As a table, a package's version is only text, and a removed operation looks
like a removed row.

## Proposal

1. **`diffra/inventory@1`** is keyed by ecosystem and package, with version, licence and whether it is direct. It
   reads lock files and SBOMs, not registries: Diffra says what changed, not what is vulnerable.
2. **`diffra/contract@1`** is keyed by element, such as one operation or one column, with its shape. A removed or
   narrowed element is a break and an added one is not.
3. **Both are deterministic**, so rules judge them from the first pull request.
4. **What counts as a break is a rule.** The recommended rules say `needs-review`, because only the people who
   own a contract know who uses it.

## Consequences

The two types widen the mission from what CI measures to what a change declares. If that is not wanted, they can be
removed without touching the others: nothing depends on them.

## Current code

`src/Converters/`, described in [Inventories and contracts](../inventory-and-contracts.md).
