import { registerHooks } from "node:module";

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
