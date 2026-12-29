// The cipher-node vector extractor of `polypiler-tooling catalog import` (#600).
//
//   node tooling/catalog/extractors/cipher-node.mjs <algorithm file> <algorithm name>
//
// Loads one algorithm file of the Cipher corpus (Hawkynt/Hawkynt.github.io, Cipher/algorithms/...) with
// the framework found above it (AlgorithmFramework.js and OpCodes.js), lets the file register its
// algorithms and prints, for the algorithm of that name the file itself registers, one JSON line per
// embedded test case: {"index":<n>,"input":"<hex>","expected":"<hex>"}. Only the input and expected
// bytes are read: neither the descriptive strings of the test cases nor the algorithm's own code are
// run. Exit codes: 0 with the lines; 2 for a usage error; 3 when the file registers no algorithm of that
// name; 4 when a test case is not bytes in and bytes out; 5 when the file or its framework cannot be
// loaded. The reason of a non-zero exit is the last line of standard error.

import { existsSync, realpathSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join, resolve } from 'node:path';

const exit = (code, reason) => {
  process.stderr.write(reason + '\n');
  process.exit(code);
};

const isByte = value => Number.isInteger(value) && value >= 0 && value <= 255;

/** Bytes as upper-case hexadecimal, or null when the value is not a byte array or a Uint8Array. */
export const hex = value => {
  if (!(value instanceof Uint8Array) && !(Array.isArray(value) && value.every(isByte)))
    return null;
  return Array.from(value, byte => byte.toString(16).toUpperCase().padStart(2, '0')).join('');
};

/** The folder above a file that holds AlgorithmFramework.js, or null. */
export const frameworkFolder = file => {
  for (let folder = dirname(file); ; folder = dirname(folder)) {
    if (existsSync(join(folder, 'AlgorithmFramework.js')))
      return folder;
    if (dirname(folder) === folder)
      return null;
  }
};

const [file, name] = process.argv.slice(2);
if (file === undefined || name === undefined || process.argv.length !== 4)
  exit(2, 'usage: cipher-node.mjs <algorithm file> <algorithm name>');

const target = realpathSync(resolve(file));
const root = frameworkFolder(target);
if (root === null)
  exit(5, `no AlgorithmFramework.js above ${file}`);

const require = createRequire(target);
const registered = [];
try {
  const framework = require(join(root, 'AlgorithmFramework.js'));
  const original = framework.RegisterAlgorithm;
  framework.RegisterAlgorithm = function (algorithm) {
    registered.push({ algorithm, own: new Error().stack.includes(target) });
    return original.apply(this, arguments);
  };
  globalThis.AlgorithmFramework = framework;
  if (existsSync(join(root, 'OpCodes.js')))
    globalThis.OpCodes = require(join(root, 'OpCodes.js'));
  require(target);
} catch (error) {
  exit(5, `${file} cannot be loaded: ${error && error.message !== undefined ? error.message : error}`);
}

const found = registered.find(entry => entry.own && String(entry.algorithm.name) === name);
if (found === undefined)
  exit(3, `algorithm '${name}' is not registered by ${file}`);

const tests = Array.isArray(found.algorithm.tests) ? found.algorithm.tests : [];
const lines = [];
for (let index = 0; index < tests.length; ++index) {
  const input = hex(tests[index].input);
  const expected = hex(tests[index].expected);
  if (input === null || expected === null)
    exit(4, `test case ${index} of '${name}' is not bytes in and bytes out`);
  lines.push(JSON.stringify({ index, input, expected }));
}
process.stdout.write(lines.map(line => line + '\n').join(''));
