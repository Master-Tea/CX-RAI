import { build } from 'esbuild';
import { transformAsync } from '@babel/core';
import { createHash } from 'node:crypto';
import fs from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.dirname(fileURLToPath(import.meta.url));
const output = path.resolve(root, '../../CX RAI/Assets/Mermaid');
await fs.mkdir(output, { recursive: true });
const bundled = await build({
  stdin: { contents: "import 'core-js/stable'; import mermaid from 'mermaid'; window.cxMermaid = mermaid;", resolveDir: root },
  bundle: true, format: 'iife', platform: 'browser', target: 'es2017', minify: true,
  legalComments: 'inline', write: false, loader: { '.css': 'empty' },
});
const legacy = await transformAsync(bundled.outputFiles[0].text, {
  babelrc: false, configFile: false, comments: true, compact: true,
  presets: [['@babel/preset-env', { targets: { edge: '14' }, modules: false }]],
});
const bytes = Buffer.from(legacy.code + '\n');
await fs.writeFile(path.join(output, 'mermaid.bundle.js'), bytes);
const lock = JSON.parse(await fs.readFile(path.join(root, 'package-lock.json'), 'utf8'));
const notices = [];
for (const [location, info] of Object.entries(lock.packages)) {
  if (!location || info.dev) continue;
  const licenseFiles = (await fs.readdir(path.join(root, location))).filter(name => /^(licen[sc]e|copying)(\.|$)/i.test(name));
  let license = '';
  for (const name of licenseFiles) license += await fs.readFile(path.join(root, location, name), 'utf8') + '\n';
  notices.push(`${location} ${info.version}\n${info.resolved || ''}\n${license || `License: ${info.license || 'see upstream package'}`}\n`);
}
await fs.writeFile(path.join(output, 'THIRD-PARTY-NOTICES.txt'), notices.join('\n'));
await fs.writeFile(path.join(output, 'vendor.json'), JSON.stringify({
  mermaid: '12.2.0', target: 'EdgeHTML 14 with ES polyfills',
  source: 'https://www.npmjs.com/package/mermaid/v/12.2.0',
  sha256: createHash('sha256').update(bytes).digest('hex'), bytes: bytes.length,
}, null, 2) + '\n');
console.log(`Built offline Mermaid 12.2.0 (${bytes.length} bytes).`);
