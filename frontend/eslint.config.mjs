import eslint from "@eslint/js";
import nextVitals from "eslint-config-next/core-web-vitals";
import { defineConfig, globalIgnores } from "eslint/config";
import jsxA11y from "eslint-plugin-jsx-a11y";
import tseslint from "typescript-eslint";

export default defineConfig(
  globalIgnores([".next/**", "out/**", "next-env.d.ts"]),
  eslint.configs.recommended,
  ...nextVitals,
  // next registers the jsx-a11y plugin but enables only a few of its rules.
  { rules: jsxA11y.flatConfigs.recommended.rules },
  tseslint.configs.strictTypeChecked,
  tseslint.configs.stylisticTypeChecked,
  {
    languageOptions: {
      parserOptions: { projectService: true, tsconfigRootDir: import.meta.dirname },
    },
    rules: {
      "@typescript-eslint/explicit-function-return-type": "error",
      "@typescript-eslint/explicit-module-boundary-types": "error",
      // Clarity first: a number prints unambiguously, String() around each one is noise.
      // Objects, nullish and unknown values stay banned from templates.
      "@typescript-eslint/restrict-template-expressions": [
        "error",
        {
          allowNumber: true,
          allowAny: false,
          allowArray: false,
          allowBoolean: false,
          allowNever: false,
          allowNullish: false,
          allowRegExp: false,
        },
      ],
      // Input, Checkbox and Select render native controls: a label wrapping one is associated.
      "jsx-a11y/label-has-associated-control": [
        "error",
        { controlComponents: ["Input", "Checkbox", "Select"] },
      ],
      // node:test's describe/it return promises the runner itself awaits.
      "@typescript-eslint/no-floating-promises": [
        "error",
        {
          allowForKnownSafeCalls: [
            { from: "package", package: "node:test", name: ["describe", "it", "test"] },
          ],
        },
      ],
    },
  },
  {
    // The JS config files sit outside the TypeScript program.
    files: ["**/*.mjs"],
    extends: [tseslint.configs.disableTypeChecked],
  },
  {
    // The service worker is served as is from public/, outside the TypeScript program.
    files: ["public/**/*.js"],
    extends: [tseslint.configs.disableTypeChecked],
    languageOptions: { globals: { self: "readonly" } },
  },
);
