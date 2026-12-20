import { defineConfig } from "@playwright/test";

// client/ holds the bun unit tests, tests/Lgtm.Tests the .NET ones; tests/e2e is for the browser.
export default defineConfig({ testDir: "tests/e2e" });
