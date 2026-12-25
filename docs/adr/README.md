# Decision records

These records describe the design Diffra is moving to. They were written afresh on
2026-11-11 and replace the earlier records 0001 to 0010, which git history keeps. A
record says what is decided, what is still open, and how far the current code is from
the decision. A record marked proposed is not yet accepted by the owner; its code is built so that it can be
judged. Number 0010 belongs to an open pull request. The [feature status](../README.md#feature-status)
table says what exists today.

| Record | Subject |
| --- | --- |
| [0001](0001-mission-and-scope.md) | Mission and scope |
| [0002](0002-project-file-and-datasets.md) | The project file and datasets |
| [0003](0003-comparison-history-and-noise.md) | Comparison point, history window and noise |
| [0004](0004-records-integrity-and-storage.md) | Records, integrity and storage |
| [0005](0005-surface-do-not-enforce.md) | Surface, do not enforce |
| [0006](0006-pr-output-and-attention-levels.md) | Pull request output and attention levels |
| [0007](0007-packaging-providers-and-the-action.md) | Packaging, providers and the Action |
| [0008](0008-optional-events-and-telemetry.md) | Optional event and telemetry output |
| [0009](0009-dependencies-and-extensions.md) | Dependencies and extensions |
| [0011](0011-inventories-and-contracts.md) | Inventories and contracts as dataset types (proposed) |
| [0012](0012-one-companion-for-every-host.md) | One companion program for every host (proposed) |
| [0013](0013-an-optional-server-and-pages.md) | An optional server and its pages (proposed) |
| [0014](0014-what-1-0-promises.md) | What 1.0 promises (proposed) |
| [0015](0015-a-native-cli.md) | A native CLI, and separate programs in place of loaded modules (proposed) |

The terms used here (dataset, project, record, bundle, history, comparison, rule, finding,
attention level) are defined in the [glossary](../glossary.md).

A new record takes the next number. A record that is replaced is deleted in the same
change that adds its replacement, and every link to it is updated.
