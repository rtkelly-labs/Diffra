# Agents

A coding agent reads the same result as a person, in a shorter form, and can ask for more.

## Without any setup

The pull request comment has a command that downloads the result. After it, `diffra show diffra-result
--format agent` prints about 500 tokens: the attention level, the findings with the most serious first, and
where the rest is. It works offline and needs nothing but the program.

## MCP server

`diffra mcp` is a [Model Context Protocol](https://modelcontextprotocol.io/) server on standard input and
output.

```json
{ "mcpServers": { "diffra": { "command": "diffra", "args": ["mcp"] } } }
```

| Tool | Does |
| --- | --- |
| `show` | A result in the agent form, or any other [format](outputs.md) |
| `findings` | Findings as JSON, by id, status or dataset, with the values and the recent history |
| `changes` | What changed in one dataset, whether or not a rule spoke about it |
| `trend`, `history` | How numbers moved, and which commits have a record |
| `record`, `compare` | Measure the checked-out commit and compare it. These write files |
| `check_root_file`, `converters`, `convert` | Help to write `diffra.yml` |

It also has the root file and its schema as resources, and three prompts: `review-change`, `set-up` and
`find-regression`.

### What it can reach

- It runs as the person who started it, on their machine, with no network.
- A path outside the folder it was started in is refused, also through a link.
- Its tools are the commands. There is nothing an agent can see that a person cannot.

## Clients

| Client | Where |
| --- | --- |
| Claude Code | The plugin in [`integrations/claude-code`](../integrations/claude-code/), or `claude mcp add diffra -- diffra mcp` |
| Cursor | [`integrations/cursor`](../integrations/cursor/): `mcp.json` goes in `.cursor/`, and `diffra.mdc` in `.cursor/rules/` |
| Visual Studio Code | `{ "servers": { "diffra": { "type": "stdio", "command": "diffra", "args": ["mcp"] } } }` in `.vscode/mcp.json` |
| Codex | `[mcp_servers.diffra]` with `command = "diffra"` and `args = ["mcp"]` in `~/.codex/config.toml` |
| Any other | The program `diffra` with the argument `mcp` |

## What an agent should not do

A finding is something to explain or fix. The skill, the rule and the server's instructions all say the same:
do not change the root file to make one go away. Nothing technical stops an agent that may edit files, so
review a change to `diffra.yml` like a change to a test.

Names and messages in a result can come from the change under review. They are written on one line without
formatting, and an agent is told to treat them as data. That lowers the risk of an instruction hidden in a
test's name, and does not remove it.
