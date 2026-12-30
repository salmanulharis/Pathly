// Every local link, picture and #target of the website has to exist.
import fs from 'node:fs';
import path from 'node:path';

const root = process.argv[2];
const problems = [];
for (const page of fs.readdirSync(root).filter(f => f.endsWith('.html'))) {
  const html = fs.readFileSync(path.join(root, page), 'utf8');
  const ids = [...html.matchAll(/\sid="([^"]+)"/g)].map(m => m[1]);
  for (const id of new Set(ids)) if (ids.filter(i => i === id).length > 1) problems.push(`${page}: id "${id}" is used twice`);
  for (const [, target] of html.matchAll(/\s(?:href|src)="([^"]+)"/g)) {
    if (target.startsWith('#')) { if (!ids.includes(target.slice(1))) problems.push(`${page}: nothing has the id ${target}`); continue; }
    if (/^https:/.test(target)) continue;
    const file = path.join(root, target.replace(/^\/Pathly\//, './').replace(/[?#].*/, ''));
    if (!fs.existsSync(file)) problems.push(`${page}: ${target} doesn't exist`);
  }
  for (const [tag] of html.matchAll(/<img\b[^>]*>/g)) if (!/\salt="/.test(tag)) problems.push(`${page}: no alt text in ${tag}`);
}
if (problems.length) { console.error(problems.join('\n')); process.exit(1); }
console.log('The website is complete.');
