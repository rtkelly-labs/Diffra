# Editors and local tools

## The root file's schema

`diffra schema` prints the JSON Schema of the installed version. An editor with a YAML language server reads
it when the first line of `diffra.yml` says where it is:

```yaml
# yaml-language-server: $schema=https://raw.githubusercontent.com/rtkelly-labs/Diffra/main/schemas/root-file-v1.schema.json
```

- **Visual Studio Code**: the extension in [`integrations/vscode`](../integrations/vscode/) does this by
  itself, checks the file when it is saved, and shows a result in a panel.
- **JetBrains**: *Settings, Languages & Frameworks, Schemas and DTDs, JSON Schema Mappings*, with the file
  from `diffra schema -o`.
- **Neovim, Helix, Emacs and others** with `yaml-language-server`: the line above.

## Before a commit

With [pre-commit](https://pre-commit.com/):

```yaml
repos:
  - repo: https://github.com/rtkelly-labs/Diffra
    rev: <commit>
    hooks:
      - id: diffra-check
```

With any other hook runner, run `diffra check`. It exits 2 when something is wrong.

## In a container

[`integrations/docker/Dockerfile`](../integrations/docker/Dockerfile) builds an image with `diffra`,
`diffra-connect` and git:

```bash
docker build -f integrations/docker/Dockerfile -t diffra .
docker run --rm -v "$PWD:/work" diffra check
docker run --rm --entrypoint diffra-connect diffra hosts
```

The files in the mounted folder must be readable by user 1654, the `app` user of the .NET images. No image is
published yet.

## Without a repository

`diffra show`, `diffra convert`, `diffra converters` and `diffra schema` work anywhere. The other commands need
a git repository.
