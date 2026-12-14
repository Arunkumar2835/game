// Copies the browser client (../src/main/resources/static) into www/ at build time.
// Source files are never modified. If RUMMY_SERVER is set (e.g. http://192.168.1.20:8080),
// a tiny inline script is injected into the COPIED index.html to pre-fill the server
// override on first launch (the in-app "+ Coins > Server" setting still wins afterwards).
import { cpSync, rmSync, readFileSync, writeFileSync, mkdirSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const src = resolve(root, '../src/main/resources/static');
const out = resolve(root, 'www');

rmSync(out, { recursive: true, force: true });
mkdirSync(out, { recursive: true });
cpSync(src, out, { recursive: true });

const server = (process.env.RUMMY_SERVER || '').trim().replace(/\/+$/, '');
if (server) {
  if (!/^https?:\/\/[^\s"'<>]+$/.test(server)) throw new Error('RUMMY_SERVER must look like http://192.168.1.20:8080');
  const idx = resolve(out, 'index.html');
  const html = readFileSync(idx, 'utf8');
  // Replace the saved server if it is empty or still the default baked into an older build,
  // so reinstalling after the laptop's IP changes picks up the new address. A server the
  // player typed in by hand is kept.
  const v = JSON.stringify(JSON.stringify(server));
  const inject = `<script>try{var L=localStorage,c=L.getItem('rummy.server'),b=L.getItem('rummy.bakedServer');if(!c||c===b||(!b&&/^"http:\\/\\/192\\.168\\.31\\.239:8080"$/.test(c)))L.setItem('rummy.server',${v});L.setItem('rummy.bakedServer',${v});}catch(e){}</script>`;
  writeFileSync(idx, html.replace(/<head>/i, `<head>\n  ${inject}`));
  console.log('default server ->', server);
}
console.log('copied', src, '->', out);
