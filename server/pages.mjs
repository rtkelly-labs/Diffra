// Copies the published pages to where the Worker serves them from, and nothing left over from an earlier build.
import { cpSync, readdirSync, rmSync } from "node:fs";

const [from, to] = [new URL("../web/bin/publish/wwwroot/", import.meta.url), new URL("pages/", import.meta.url)];
for (const name of readdirSync(to).filter((name) => name !== ".assetsignore")) {
  rmSync(new URL(name, to), { recursive: true });
}
cpSync(from, to, { recursive: true, filter: (path) => !/\.(br|gz)$/.test(path) });
