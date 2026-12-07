// The "translation" of the fake pair (#30): exercises the pair mechanics of the corpus layer without a
// real target. It writes a generated package into <output> for the case it is given and exits as that
// case asks:
//
//   node translate.mjs <case> <output> <repository root>
//
//   ok           a module and a verified manifest; exit 0
//   timestamped  the same, but the module carries the time, so no two runs agree; exit 0
//   executed     the same with a manifest that reached only 'executed'; exit 0
//   exit4        nothing written; exit 4
//   exit5        a verified package and exit 5
//
// The package's input is the pinned Adler fixture and its licence LGPL-3.0-or-later, as the fixture's;
// licences.yaml and LICENSE come from tests/fixtures/infra/license-effect/pkg-lgpl.

import { copyFileSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { join } from 'node:path';

const [kind, output, root] = process.argv.slice(2);
if (!kind || !output || !root) {
  console.error('usage: node translate.mjs <case> <output> <repository root>');
  process.exit(2);
}

if (kind === 'exit4') {
  console.error('error PLY0000: the fake translation fails');
  process.exit(4);
}

mkdirSync(output, { recursive: true });
const module = `// SPDX-License-Identifier: LGPL-3.0-or-later\nexport const adler32 = 'fake';\n${kind === 'timestamped' ? `export const at = ${Date.now()} + ${Math.random()};\n` : ''}`;
writeFileSync(join(output, 'adler.mjs'), module);
for (const name of ['licences.yaml', 'LICENSE'])
  copyFileSync(join(root, 'tests', 'fixtures', 'infra', 'license-effect', 'pkg-lgpl', name), join(output, name));

const manifest = JSON.parse(readFileSync(join(root, 'tests', 'fixtures', 'infra', 'manifest', 'verified.json'), 'utf8'));
const lock = JSON.parse(readFileSync(join(root, 'tooling', 'corpus', 'corpus.lock.json'), 'utf8'));
const pinned = { repository: 'Hawkynt/Hawkynt.github.io', commit: 'b3a8a8e92cbca83475986391c3cac56f0b185d29', path: 'Cipher/algorithms/checksum/adler.js' };
const locked = lock.files.find(file => file.repository === pinned.repository && file.commit === pinned.commit && file.path === pinned.path);
manifest.inputs = [{ path: '../adler.js', sha256: locked.sha256, provenance: pinned }];
manifest.outputs = [{ path: 'adler.mjs', sha256: createHash('sha256').update(module).digest('hex'), role: 'source' }];
manifest.licensing = { outputLicence: 'LGPL-3.0-or-later', obligations: [], modelRestrictions: [] };
if (kind === 'executed') {
  delete manifest.verification;
  manifest.state = 'executed';
}
writeFileSync(join(output, 'polypiler.manifest.json'), JSON.stringify(manifest, null, 2) + '\n');
process.exit(kind === 'exit5' ? 5 : 0);
