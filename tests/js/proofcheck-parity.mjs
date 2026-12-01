// The check of the browser (wwwroot/js/proofcheck.js) for a list of cases, as lines that the check of the desktop app (Core/Writing/ProofCheck.cs) writes the same
// way: ProofCheckParityTests makes the cases, asks both and compares the answers. Usage: node proofcheck-parity.mjs cases.json   (prints one JSON list of lists of strings)
import { createRequire } from 'node:module';
import fs from 'node:fs';
const require = createRequire(import.meta.url);
const P = require('../../src/KommasKorrektus/wwwroot/js/proofcheck.js');
// a text as its UTF-16 code units (no question of how JSON escapes a character)
const codes = s => "[" + Array.from({ length: s.length }, (_, i) => s.charCodeAt(i)).join(",") + "]";
const cases = JSON.parse(fs.readFileSync(process.argv[2], 'utf8'));
const answer = cases.map(c => P.check(c.paragraphs, { terms: c.terms })
  .map(f => `${f.rule}:${f.n}:${f.from}-${f.to}:${codes(f.found)}>${f.fix === null ? "null" : codes(f.fix)}:${f.remove}`));
console.log(JSON.stringify(answer));
