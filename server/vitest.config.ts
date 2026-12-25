import { cloudflareTest, readD1Migrations } from "@cloudflare/vitest-plugin";
import { defineConfig } from "vitest/config";

export default defineConfig(async () => ({
  plugins: [
    cloudflareTest({
      wrangler: { configPath: "./wrangler.jsonc" },
      miniflare: {
        bindings: {
          MIGRATIONS: await readD1Migrations("./migrations"),
          OWNERS: "github:100 gitlab:300",
          KEEP_COMMITS: "2",
          GITHUB_CLIENT_ID: "client",
          GITHUB_CLIENT_SECRET: "client-secret",
          SESSION_KEY: "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=",
          GITHUB_WEBHOOK_SECRET: "hook-secret",
        },
      },
    }),
  ],
  // e2e/ has tests for a browser, which Node runs.
  test: { include: ["test/**/*.test.ts"], setupFiles: ["./test/setup.ts"] },
}));
