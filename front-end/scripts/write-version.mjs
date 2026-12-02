import fs from 'fs';
import path from 'path';
import { fileURLToPath } from 'url';
import { createRequire } from 'module';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const require = createRequire(import.meta.url);
const { injectSwVersion } = require('./inject-sw-version.cjs');

const pkg = JSON.parse(fs.readFileSync(path.resolve(__dirname, '..', 'package.json'), 'utf-8'));
const outDir = path.resolve(__dirname, '..', 'out');

fs.mkdirSync(outDir, { recursive: true });
fs.writeFileSync(
  path.join(outDir, 'version.json'),
  JSON.stringify({ version: pkg.version }) + '\n'
);

// Give the service worker a cache name that follows the release, so a deploy never serves yesterday's shell.
const swPath = path.join(outDir, 'sw.js');
if (!fs.existsSync(swPath)) {
  console.error(`write-version: ${swPath} is missing, so the service worker cache could not be stamped.`);
  process.exit(1);
}
const stamped = injectSwVersion(fs.readFileSync(swPath, 'utf-8'), pkg.version);
fs.writeFileSync(swPath, stamped.source);
console.log(`write-version: version.json ${pkg.version}; service worker cache ${stamped.cacheName}`);
