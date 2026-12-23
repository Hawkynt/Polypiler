// Collects the multiply routings BitPerm claims on its exported test mappings (issue #531): for every
// 8-bit route map named test-* in the route-map file of #268 (the
// seventeen that BitPerm's tests build with makeRouteMap; the one 64-bit map is left out), `mul.findRoutings` of the
// pinned page with every output that reads an input bit still to route (the solver's `routedMask`).
// Each claim says that the outputs of `routed` read the inputs the route map names, through
// `((x >> shift) * multiplier) & routed` (mul_r) or `((x * multiplier) >> shift) & routed` (mul_l).
// Polypiler.Permutation's MultiplyRoutingProof decides every one by exact arithmetic.
//
//   node tooling/bitperm/mul-claims.mjs --page <index.html> --routemaps <file> [--check <file>]
//
// Without --check the claims are written to standard output; with --check they are compared with the
// file and a difference fails the run.

import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
import { Script, createContext } from 'node:vm';
import { engineScript, serialize } from './export.mjs';

const PAGE_NAME = 'BitPerm/index.html';

// findRoutings reads the costs only to price its results; the claims do not depend on them.
const COSTS = { mul: 1, shift: 1, basic: 1 };

class ClaimsError extends Error {}

const fail = reason => { throw new ClaimsError(reason); };

/** The command line as an object; an unknown or incomplete option is an error. */
export const parseArguments = argv => {
  const options = {};
  const value = index => argv[index + 1] ?? fail(`${argv[index]} needs a value`);
  for (let index = 0; index < argv.length; ++index) {
    switch (argv[index]) {
      case '--page': options.page = value(index++); break;
      case '--routemaps': options.routemaps = value(index++); break;
      case '--check': options.check = value(index++); break;
      default: fail(`unknown argument '${argv[index]}'`);
    }
  }
  if (options.page === undefined || options.routemaps === undefined)
    fail('usage: mul-claims.mjs --page <index.html> --routemaps <file> [--check <file>]');
  return options;
};

const read = path => {
  try {
    return readFileSync(path, 'utf8');
  } catch {
    return fail(`cannot read ${path}`);
  }
};

/** The page's `mul` block, from its engine region run in a fresh context. */
export const loadMultiply = lines => {
  const engine = engineScript(lines);
  const quiet = () => {};
  const context = createContext({ console: { log: quiet, warn: quiet, error: quiet, info: quiet } });
  new Script(`${engine.code}\nthis.__mul = BUILDING_BLOCKS.mul;`, { filename: PAGE_NAME, lineOffset: engine.lineOffset }).runInContext(context);
  return context.__mul;
};

/** Every claim of every 8-bit test route map, in name order and then in the page's order. */
export const claims = (pagePath, routeMapPath) => {
  const mul = loadMultiply(read(pagePath).split(/\r?\n/));
  const maps = JSON.parse(read(routeMapPath)).routeMaps ?? fail(`${routeMapPath} has no routeMaps`);
  const result = [];
  for (const name of Object.keys(maps).filter(key => key.startsWith('test-')).sort()) {
    const map = maps[name];
    if (map.length !== 8)
      continue;
    const remaining = map.reduce((mask, source, output) => source >= 0 ? mask | (1n << BigInt(output)) : mask, 0n);
    for (const found of mul.findRoutings(map, remaining, map.length, COSTS))
      result.push({ map: name, width: map.length, type: found.type, shift: found.shift, multiplier: found.mul, routed: found.mask, sources: map });
  }
  return result;
};

/** The file the claims are kept in: where they come from and the claims themselves. */
export const document = found => serialize({
  producedBy: 'node tooling/bitperm/mul-claims.mjs --page <pinned BitPerm/index.html> --routemaps tests/fixtures/permutation/bitperm-routemaps.json',
  claims: found
});

const main = argv => {
  const options = parseArguments(argv);
  const text = document(claims(options.page, options.routemaps));
  if (options.check === undefined) {
    process.stdout.write(text);
    return 0;
  }
  if (read(options.check).replace(/\r\n/g, '\n') !== text) {
    process.stderr.write(`bitperm mul-claims: ${options.check} differs from the pinned page\n`);
    return 1;
  }
  process.stdout.write(`${JSON.parse(text).claims.length} multiply claims agree with ${options.check}\n`);
  return 0;
};

if (import.meta.url === pathToFileURL(process.argv[1] ?? '').href) {
  try {
    process.exitCode = main(process.argv.slice(2));
  } catch (error) {
    if (!(error instanceof ClaimsError) && !(error?.constructor?.name === 'ExportError'))
      throw error;
    process.stderr.write(`bitperm mul-claims: ${error.message}\n`);
    process.exitCode = 1;
  }
}
