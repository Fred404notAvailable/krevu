// Generates public/favicon.svg: a dark rounded square with ~150 fine dots in a ring,
// lit from the lower left, and one indigo dot in the centre (the Ring motif).
// Usage: node scripts/gen-favicon.mjs public/favicon.svg
import fs from 'node:fs';

let seed = 7;
const rnd = () => ((seed = (seed * 16807) % 2147483647) / 2147483647);
const gauss = () => { let u = 0; for (let i = 0; i < 4; i++) u += rnd(); return (u - 2) / 0.5774; };

const dots = [];
const R = 33, C = 60;
while (dots.length < 150) {
  const a = rnd() * Math.PI * 2;
  const r = R * Math.max(0.6, Math.min(1.35, 1 + gauss() * 0.1));
  const side = 0.5 + 0.5 * Math.cos(a - 2.356);
  if (rnd() > 0.35 + 0.65 * side) continue;
  const b = 0.25 + 0.75 * side;
  dots.push(`<circle cx="${(C + Math.cos(a) * r).toFixed(1)}" cy="${(C + Math.sin(a) * r).toFixed(1)}" r="${(1.1 + 1.1 * b).toFixed(2)}" fill="#F5F5F5" opacity="${(0.35 + 0.65 * b).toFixed(2)}"/>`);
}
const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 120"><title>Krevu</title><rect width="120" height="120" rx="26" fill="#0A0A0A"/>${dots.join('')}<circle cx="60" cy="60" r="8" fill="#818CF8"/></svg>\n`;
fs.writeFileSync(process.argv[2] ?? 'public/favicon.svg', svg);
console.log(`favicon: ${dots.length} dots, ${svg.length} bytes`);
