// The source harness of the full cross-corpus layer (#30) for Cipher algorithm files: runs the vectors an
// algorithm file embeds, on the file exactly as the corpus pins it, before anything is translated.
//
//   node run-cipher-vectors.mjs <path of the algorithm file>
//
// The file is required as it is; it registers its algorithms with Cipher's own AlgorithmFramework.js,
// found in the nearest folder above the file that holds it, and loads OpCodes.js the same way. For every
// registered algorithm and each of its `tests`, a fresh instance is created, the input fed and Result()
// compared with the expected bytes. One line per vector:
//
//   <algorithm name>\t<vector index>\t<pass|fail>\t<expected hex>\t<actual hex>
//
// and last '<n> vectors, <m> failed'. The exit code is 0 only when m is 0 and n is at least 1; 2 when the
// file or the framework cannot be loaded. Nothing upstream is copied or patched.

import { existsSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join, resolve } from 'node:path';

const require = createRequire(import.meta.url);

const hex = bytes => Buffer.from(bytes ?? []).toString('hex');

/** The nearest folder at or above a file's folder that holds AlgorithmFramework.js. */
const frameworkOf = file => {
  for (let folder = dirname(file); ; folder = dirname(folder)) {
    const candidate = join(folder, 'AlgorithmFramework.js');
    if (existsSync(candidate))
      return candidate;
    if (dirname(folder) === folder)
      return null;
  }
};

const main = argv => {
  if (argv.length !== 1) {
    console.error('usage: node run-cipher-vectors.mjs <path of the algorithm file>');
    return 2;
  }

  const file = resolve(argv[0]);
  const frameworkFile = frameworkOf(file);
  if (frameworkFile === null) {
    console.error(`no AlgorithmFramework.js in a folder above ${file}`);
    return 2;
  }

  let framework;
  try {
    framework = require(frameworkFile);
    require(file);
  } catch (error) {
    console.error(`cannot load ${file}: ${error.message}`);
    return 2;
  }

  let count = 0;
  let failed = 0;
  for (const algorithm of framework.Algorithms) {
    for (const [index, test] of (algorithm.tests ?? []).entries()) {
      let actual;
      try {
        const instance = algorithm.CreateInstance(false);
        instance.Feed(test.input);
        actual = hex(instance.Result());
      } catch (error) {
        actual = `error: ${error.message}`;
      }
      const expected = hex(test.expected);
      const pass = actual === expected;
      ++count;
      if (!pass)
        ++failed;
      console.log([algorithm.name, index, pass ? 'pass' : 'fail', expected, actual].join('\t'));
    }
  }

  console.log(`${count} vectors, ${failed} failed`);
  return failed === 0 && count > 0 ? 0 : 1;
};

process.exitCode = main(process.argv.slice(2));
