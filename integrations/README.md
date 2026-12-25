# Integrations

Files to copy into a repository or an editor. Each is small and holds no logic of its own: all of them run
`diffra`.

| Folder | For |
| --- | --- |
| [`claude-code/`](claude-code/) | A Claude Code plugin: the MCP server and a skill |
| [`cursor/`](cursor/) | A Cursor rule and MCP configuration |
| [`vscode/`](vscode/) | A Visual Studio Code extension: the root file's schema, tasks and commands |
| [`docker/`](docker/) | A container image with `diffra` and `diffra-connect` |

`.pre-commit-hooks.yaml` in the repository's root serves [pre-commit](https://pre-commit.com/). How to use
each is in [Agents](../docs/agents.md) and [Editors and local tools](../docs/editors.md).
