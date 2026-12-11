import { registerHooks } from "node:module";

// Every test file runs in a zone off UTC, on any machine, so a local-date bug fails everywhere.
// Set here, not as a TZ= prefix on the npm script, because that prefix does not work on Windows.
process.env["TZ"] = "America/Los_Angeles";

const ROOT = new URL("../", import.meta.url);
const NEXT_ENTRY_POINT = /^next\/[a-z]+$/;

// Resolves what Next's bundler resolves for the app and plain Node ESM does not:
// the tsconfig "@/*" paths, and next's extensionless entry points ("next/server").
registerHooks({
  resolve(specifier, context, nextResolve) {
    if (specifier.startsWith("@/")) {
      return nextResolve(new URL(`${specifier.slice(2)}.ts`, ROOT).href, context);
    }
    if (NEXT_ENTRY_POINT.test(specifier)) {
      return nextResolve(`${specifier}.js`, context);
    }
    return nextResolve(specifier, context);
  },
});
