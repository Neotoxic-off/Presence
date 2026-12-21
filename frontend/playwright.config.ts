import { mkdtempSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

import { defineConfig, devices } from "@playwright/test";

// Above 1024 (unprivileged on Linux runners) and not the app's 1010/1011, so a dev instance does not collide.
const FRONTEND_PORT = 4010;
const BACKEND_PORT = 4011;
const BASE_URL = `http://localhost:${FRONTEND_PORT}`;
const BACKEND_URL = `http://localhost:${BACKEND_PORT}`;
const SERVER_START_TIMEOUT_MS = 300_000;
const DATA_DIR_VARIABLE = "PRESENCE_E2E_DATA";

// Every worker loads this file again: it reuses the runner's fresh folder, inherited through the environment.
const dataDirectory =
  process.env[DATA_DIR_VARIABLE] ?? mkdtempSync(join(tmpdir(), "presence-e2e-"));
process.env[DATA_DIR_VARIABLE] = dataDirectory;

export default defineConfig({
  testDir: "e2e",
  fullyParallel: false,
  workers: 1,
  forbidOnly: process.env["CI"] !== undefined,
  reporter: "list",
  use: {
    baseURL: BASE_URL,
    trace: "retain-on-failure",
  },
  projects: [{ name: "chromium", use: { ...devices["Desktop Chrome"] } }],
  webServer: [
    {
      name: "backend",
      command: "dotnet run --project ../backend/Presence.csproj -c Release",
      // The setup code is logged before Kestrel listens; the group lands in process.env.PRESENCE_SETUP_CODE.
      wait: {
        stdout:
          /setup code[\s\S]*?(?<presence_setup_code>[A-Z0-9]{4}(?:-[A-Z0-9]{4}){5})[\s\S]*?Now listening on/,
      },
      timeout: SERVER_START_TIMEOUT_MS,
      env: {
        ASPNETCORE_URLS: BACKEND_URL,
        TOKEN_DIR: join(dataDirectory, "tokens"),
        ACCOUNTS_PATH: join(dataDirectory, "accounts.json"),
        IMAGES_DIR: join(dataDirectory, "images"),
        STATS_PATH: join(dataDirectory, "stats.json"),
        CATALOG_PATH: join(dataDirectory, "app-catalog.json"),
        FREE_GAMES_PATH: join(dataDirectory, "free-games.json"),
        BACKUP_DIR: join(dataDirectory, "backups"),
        PRESENCE_SECRETS_KEY: "e2e-only-secrets-key-not-used-anywhere-else",
      },
    },
    {
      name: "frontend",
      // A production build, as in the image: `next dev` compiles on demand and behaves differently.
      command: `npm run build && npx next start -p ${FRONTEND_PORT}`,
      url: `${BASE_URL}/login`,
      timeout: SERVER_START_TIMEOUT_MS,
      env: { BACKEND_URL },
    },
  ],
});
