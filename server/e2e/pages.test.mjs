// The whole of it in a real browser: a run sends its documents to the server, and a reader looks at the pages.
// It needs `npm run pages` first. BROWSER names a Chromium; without it, the Chrome that is installed is used.
import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { generateKeyPairSync, sign } from "node:crypto";
import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { after, before, describe, test } from "node:test";
import { fileURLToPath } from "node:url";
import { chromium } from "playwright-core";

const root = fileURLToPath(new URL("..", import.meta.url));
const example = (name) => JSON.parse(readFileSync(join(root, "../examples/result", name), "utf8"));
const port = Number(process.env.PORT ?? 8791);
const site = `http://127.0.0.1:${port}`;
const state = mkdtempSync(join(tmpdir(), "diffra-"));
const { publicKey, privateKey } = generateKeyPairSync("rsa", { modulusLength: 2048 });
let [issuer, server, browser] = [];
const problems = [];

const run = (...args) => spawn(process.execPath, [join(root, "node_modules/wrangler/bin/wrangler.js"), ...args], { cwd: root, env: { ...process.env, WRANGLER_SEND_METRICS: "false", CI: "true" }, stdio: ["ignore", "pipe", "pipe"], detached: true });

describe("pages", { concurrency: 3 }, () => {
  before(async () => {
    issuer = createServer((request, answer) => {
      const address = `http://127.0.0.1:${issuer.address().port}`;
      answer.setHeader("content-type", "application/json");
      answer.end(JSON.stringify(request.url === "/keys" ? { keys: [{ ...publicKey.export({ format: "jwk" }), kid: "one" }] } : { jwks_uri: `${address}/keys` }));
    });
    await new Promise((done) => issuer.listen(0, "127.0.0.1", done));

    const migrate = run("d1", "migrations", "apply", "diffra", "--local", "--persist-to", state);
    assert.equal(await new Promise((done) => migrate.on("close", done)), 0, "the migrations apply");
    let log = "";
    server = run("dev", "--port", `${port}`, "--ip", "127.0.0.1", "--persist-to", state, "--inspector-port", "0", "--var", "OWNERS:*", "--var", `ISSUERS:github=http://127.0.0.1:${issuer.address().port}`);
    server.stdout.on("data", (text) => (log += text));
    server.stderr.on("data", (text) => (log += text));
    for (let tries = 0; ; tries++) {
      if ((await fetch(`${site}/healthz`).catch(() => null))?.ok) break;
      assert.ok(tries < 120, `the server starts:\n${log}`);
      await new Promise((done) => setTimeout(done, 250));
    }
    browser = await chromium.launch(process.env.BROWSER ? { executablePath: process.env.BROWSER } : { channel: "chrome" });
  });

  after(async () => {
    await browser?.close();
    // Among these would be anything that the security policy refused. A 404 is asked for above.
    const real = problems.filter((problem) => !problem.includes("404"));
    if (server) process.kill(-server.pid);
    issuer?.close();
    rmSync(state, { recursive: true, force: true });
    assert.deepEqual(real, []);
  });

  async function open(path, options = {}) {
    const page = await browser.newPage(options);
    page.setDefaultTimeout(+(process.env.WAIT ?? 20_000));
    page.on("console", (message) => message.type() === "error" && problems.push(`${path}: ${message.text()}`));
    page.on("pageerror", (error) => problems.push(`${path}: ${error}`));
    await page.goto(site + path);
    await page.locator("h1").waitFor();
    return page;
  }

  async function send(kind, document) {
    const now = Math.floor(Date.now() / 1000);
    const encode = (value) => Buffer.from(JSON.stringify(value)).toString("base64url");
    const text = `${encode({ alg: "RS256", kid: "one" })}.${encode({
      iss: `http://127.0.0.1:${issuer.address().port}`, aud: site, exp: now + 300, sha: document.commit, ref: "refs/heads/main", event_name: "push",
      repository: "acme/app", repository_id: "1", repository_owner_id: "2", repository_visibility: "public", workflow_ref: `acme/app/.github/workflows/${document.workflow ?? "ci.yml"}@refs/heads/main`,
    })}`;
    const token = `${text}.${sign("sha256", Buffer.from(text), privateKey).toString("base64url")}`;
    const answer = await fetch(`${site}/api/v1/ingest/${kind}`, { method: "POST", body: JSON.stringify(document), headers: { authorization: `Bearer ${token}` } });
    assert.equal(answer.status, 201, await answer.text());
  }

  test("a sent result is on the pages, with its data", async () => {
    await send("records", example("record.json"));
    const result = example("result.json");
    result.datasets[0].totals = [{ field: "total", before: "100", after: "90001", summary: "100 B → 87.9 KiB" }];
    await send("results", result);
    const page = await open("/");
    await page.getByRole("link", { name: "acme/app" }).click();
    await page.locator(".verdict").waitFor();
    assert.match(await page.locator("h1").innerText(), /Worth reviewing/);
    // A result with one dataset shows it at once.
    await page.getByRole("button", { name: "Show the data" }).first().click();
    await page.locator("h3", { hasText: "files" }).waitFor();
    await page.goto(`${site}/p/github/acme/app/-/trends`);
    await page.locator(".trend").first().waitFor();
    await page.goto(`${site}/p/github/acme/none`);
    await page.getByText("you may not see it").waitFor();
  });

  test("the example project shows every kind of picture", async () => {
    const page = await open("/demo");
    await page.locator(".verdict").waitFor();
    for (const [dataset, picture] of [["profile", ".flame .frame"], ["architecture", ".map .module"], ["size", "td.bar"], ["ci", "td.bar"]]) {
      const section = page.locator("details.dataset", { has: page.locator(".name", { hasText: new RegExp(`^${dataset}$`) }) });
      await section.locator("summary").first().click();
      await section.getByRole("button", { name: "Show the data" }).click();
      await section.locator(picture).first().waitFor();
    }
    await page.locator(".frame", { hasText: "render" }).first().press("Enter");
    await page.getByRole("button", { name: "Show all" }).click();
    await page.getByRole("link", { name: "Trends" }).click();
    await page.locator(".trend path").first().waitFor();
  });

  test("a changed rule changes the result", async () => {
    const page = await open("/rules");
    const heading = page.locator(".verdict h2");
    await heading.waitFor();
    await page.locator("tr", { hasText: "size total" }).filter({ hasText: "fail" }).first().waitFor();
    const text = await page.locator("#root").inputValue();
    await page.locator("#root").fill(text.replace("above: 20KiB", "above: 20MiB"));
    await page.locator("tr", { hasText: "size total" }).filter({ hasText: "warn" }).first().waitFor();
    await page.locator("#root").fill(text.replace("above: 20KiB", "above: nonsense"));
    await page.locator(".notice").waitFor();
  });

  test("files are opened and converted in the browser", async () => {
    const page = await open("/open");
    await page.locator("#files").setInputFiles(join(root, "../examples/result/result.json"));
    await page.locator(".verdict").waitFor();
    const saved = page.waitForEvent("download");
    await page.getByRole("button", { name: "diffra.sarif" }).click();
    assert.equal((await saved).suggestedFilename(), "diffra.sarif");
    await page.goto(`${site}/convert`);
    await page.locator("#text").fill('<testsuites><testsuite name="s"><testcase classname="A" name="one" time="0.1"/></testsuite></testsuites>');
    await page.locator("th", { hasText: "one" }).waitFor();
  });

  test("the pages fit a phone", async () => {
    const page = await open("/demo", { viewport: { width: 375, height: 800 } });
    await page.locator(".verdict").waitFor();
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth), 375);
  });
});
