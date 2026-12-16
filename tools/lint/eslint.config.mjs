// Regeln für das JavaScript der Oberfläche. `node --check` findet nur Syntaxfehler; diese Regeln finden
// Fehler, die erst beim Klick auffallen würden: Tippfehler in Namen, doppelte Schlüssel, unerreichbarer Code.
import globals from "globals";

export default [
  {
    files: ["src/ReleaseMaster/wwwroot/**/*.js"],
    languageOptions: {
      ecmaVersion: "latest",
      sourceType: "script",
      // public.js und zeitreise.js stellen PUB und timeTravel für die anderen Seiten bereit (siehe die HTML-Dateien).
      globals: { ...globals.browser, PUB: "readonly", timeTravel: "readonly" },
    },
    rules: {
      "no-undef": "error",
      "no-unused-vars": ["error", { args: "none", caughtErrors: "none", varsIgnorePattern: "^(PUB|timeTravel)$" }],
      "no-dupe-keys": "error",
      "no-dupe-else-if": "error",
      "no-duplicate-case": "error",
      "no-unreachable": "error",
      "no-self-assign": "error",
      "no-self-compare": "error",
      "no-redeclare": ["error", { builtinGlobals: false }],
      "no-unsafe-finally": "error",
      "no-unsafe-negation": "error",
      "use-isnan": "error",
      "valid-typeof": "error",
      "no-loss-of-precision": "error",
      "no-const-assign": "error",
      "no-func-assign": "error",
      "no-import-assign": "error",
      "no-invalid-regexp": "error",
    },
  },
];
