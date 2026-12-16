// Prüft das JavaScript der Oberfläche. Die Oberfläche besteht aus mehreren klassischen Skripten (wwwroot/js), die sich
// den globalen Bereich teilen. Darum zwei Prüfungen:
// 1. ESLint über alle Skripte von index.html zusammen (in der Ladereihenfolge), damit Namen aus anderen Dateien bekannt
//    sind und unbenutzte Funktionen trotzdem auffallen. Meldungen nennen Datei und Zeile. Die übrigen Seiten einzeln.
// 2. Ladereihenfolge: Was beim Laden sofort läuft (nicht erst beim Klick), darf nichts aus einer späteren Datei brauchen,
//    sonst bricht die Seite mit ReferenceError ab. Funktionen, die beim Laden aufgerufen werden, prüft es mit.
import { ESLint } from "eslint";
import * as espree from "espree";
import fs from "node:fs";
import path from "node:path";

const root = path.resolve(import.meta.dirname, "../..");
const www = path.join(root, "src/ReleaseMaster/wwwroot");
const config = path.join(import.meta.dirname, "eslint.config.mjs");
const eslint = new ESLint({ overrideConfigFile: config, cwd: root });
let errors = 0;
const report = (file, line, col, msg) => { errors++; console.log(`${path.relative(root, file)}:${line}:${col}  ${msg}`); };

// --- 1. ESLint ---
const index = fs.readFileSync(path.join(www, "index.html"), "utf8");
const appFiles = [...index.matchAll(/<script src="(js\/[^"]+\.js)"><\/script>/g)].map(m => path.join(www, m[1]));
if (appFiles.length === 0) report(path.join(www, "index.html"), 1, 1, "keine Skripte unter js/ gefunden");
const parts = appFiles.map(f => ({ file: f, text: fs.readFileSync(f, "utf8") }));
let offset = 0;
for (const p of parts) { p.start = offset; offset += p.text.split("\n").length - (p.text.endsWith("\n") ? 1 : 0); }
const joined = parts.map(p => p.text.endsWith("\n") ? p.text.slice(0, -1) : p.text).join("\n") + "\n";
const where = (line) => { const p = parts.findLast(x => x.start < line); return { file: p.file, line: line - p.start }; };
const [res] = await eslint.lintText(joined, { filePath: path.join(www, "js/_alle.js") });
for (const m of res.messages) { const w = where(m.line); report(w.file, w.line, m.column, `${m.message} (${m.ruleId || "syntax"})`); }
const others = fs.readdirSync(www).filter(f => f.endsWith(".js")).map(f => path.join(www, f));
for (const r of await eslint.lintFiles(others))
  for (const m of r.messages) report(r.filePath, m.line, m.column, `${m.message} (${m.ruleId || "syntax"})`);

// --- 2. Ladereihenfolge ---
const declared = new Map(); // Name -> { order, node }
const asts = parts.map((p, i) => {
  const ast = espree.parse(p.text, { ecmaVersion: "latest", sourceType: "script", loc: true });
  for (const s of ast.body) {
    if (s.type === "FunctionDeclaration" || s.type === "ClassDeclaration") declared.set(s.id.name, { order: i, node: s });
    if (s.type === "VariableDeclaration") for (const d of s.declarations) if (d.id.type === "Identifier") declared.set(d.id.name, { order: i, node: d.init });
  }
  return ast;
});
const DEFER = new Set(["addEventListener", "setTimeout", "setInterval", "requestAnimationFrame", "then", "catch", "finally"]);
const isFn = (n) => n && (n.type === "FunctionExpression" || n.type === "ArrowFunctionExpression");
const followed = new Set();
// Sammelt Namen, die beim Auswerten von node sofort gebraucht werden. Funktionsrümpfe zählen nur, wenn sie sofort laufen.
function walk(node, i, file, visit) {
  if (!node || typeof node.type !== "string") return;
  switch (node.type) {
    case "FunctionDeclaration": case "FunctionExpression": case "ArrowFunctionExpression": case "ClassDeclaration": case "ClassExpression": return;
    case "Identifier": visit(node); return;
    case "MemberExpression": walk(node.object, i, file, visit); if (node.computed) walk(node.property, i, file, visit); return;
    case "Property": if (node.computed) walk(node.key, i, file, visit); walk(node.value, i, file, visit); return;
    case "CallExpression": case "NewExpression": {
      walk(node.callee, i, file, visit);
      if (isFn(node.callee)) walk(node.callee.body, i, file, visit);
      const name = node.callee.type === "MemberExpression" && !node.callee.computed ? node.callee.property.name : null;
      for (const a of node.arguments) {
        // Was erst später aufgerufen wird (Ereignis, Zeitgeber), muss beim Laden nur schon existieren.
        if (DEFER.has(name) && a.type === "Identifier") { visit(a, true); continue; }
        walk(a, i, file, visit); if (isFn(a) && !DEFER.has(name)) walk(a.body, i, file, visit);
      }
      return;
    }
    case "VariableDeclarator": walk(node.init, i, file, visit); return;
  }
  for (const k of Object.keys(node)) {
    if (k === "loc" || k === "range" || k === "parent") continue;
    const v = node[k];
    if (Array.isArray(v)) v.forEach(x => walk(x, i, file, visit)); else if (v && typeof v.type === "string") walk(v, i, file, visit);
  }
}
asts.forEach((ast, i) => {
  const file = parts[i].file;
  const visit = (id, later) => {
    const d = declared.get(id.name);
    if (!d) return;
    if (d.order > i) { report(file, id.loc.start.line, id.loc.start.column + 1, `«${id.name}» läuft beim Laden, steht aber erst in ${path.basename(parts[d.order].file)}`); return; }
    // Beim Laden aufgerufene Funktion: ihren Rumpf ebenfalls prüfen.
    const fn = d.node && (d.node.type === "FunctionDeclaration" ? d.node : isFn(d.node) ? d.node : null);
    if (fn && !later && !followed.has(id.name)) { followed.add(id.name); walk(fn.body, i, file, visit); }
  };
  for (const s of ast.body) if (s.type !== "FunctionDeclaration" && s.type !== "ClassDeclaration") walk(s, i, file, visit);
});

if (errors) { console.log(`\n${errors} Befund(e).`); process.exit(1); }
console.log(`JavaScript geprüft: ${appFiles.length} Skripte der Oberfläche, ${others.length} weitere Seiten.`);
