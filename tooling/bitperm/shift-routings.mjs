// Runs BitPerm's own shift blocks on the route maps of its exported test mappings (issue #539): for
// every route map named test-* in the route-map file of #268, `shl.findRoutings` and
// `shr.findRoutings` of the pinned page with every output that reads an input bit still to route (the
// solver's `routedMask`). Polypiler.Permutation's ShiftMaskPrimitive must offer exactly these left and
// right candidates for the same mappings.
//
//   node tooling/bitperm/shift-routings.mjs --page <index.html> --routemaps <file> [--check <file>]
//
// Without --check the routings are written to standard output; with --check they are compared with the
// file and a difference fails the run.

import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
import { Script, createContext } from 'node:vm';
import { engineScript, serialize } from './export.mjs';

const PAGE_NAME = 'BitPerm/index.html';

class RoutingsError extends Error {}

const fail = reason => { throw new RoutingsError(reason); };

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
    fail('usage: shift-routings.mjs --page <index.html> --routemaps <file> [--check <file>]');
  return options;
};

const read = path => {
  try {
    return readFileSync(path, 'utf8');
  } catch {
    return fail(`cannot read ${path}`);
  }
};

/** The page's `shl` and `shr` blocks, from its engine region run in a fresh context. */
export const loadBlocks = lines => {
  const engine = engineScript(lines);
  const quiet = () => {};
  const context = createContext({ console: { log: quiet, warn: quiet, error: quiet, info: quiet } });
  new Script(`${engine.code}\nthis.__blocks = { shl: BUILDING_BLOCKS.shl, shr: BUILDING_BLOCKS.shr };`, { filename: PAGE_NAME, lineOffset: engine.lineOffset }).runInContext(context);
  return context.__blocks;
};

/** The left and right routings of every test route map, by name, in name order. */
export const routings = (pagePath, routeMapPath) => {
  const blocks = loadBlocks(read(pagePath).split(/\r?\n/));
  const maps = JSON.parse(read(routeMapPath)).routeMaps ?? fail(`${routeMapPath} has no routeMaps`);
  const result = {};
  for (const name of Object.keys(maps).filter(key => key.startsWith('test-')).sort()) {
    const map = maps[name];
    const remaining = map.reduce((mask, source, output) => source >= 0 ? mask | (1n << BigInt(output)) : mask, 0n);
    const found = block => block.findRoutings(map, remaining, map.length).map(routing => ({ amount: routing.n, routed: routing.mask }));
    result[name] = { width: map.length, left: found(blocks.shl), right: found(blocks.shr) };
  }
  return result;
};

/** The file the routings are kept in: where they come from and the routings themselves. */
export const document = found => serialize({
  producedBy: 'node tooling/bitperm/shift-routings.mjs --page <pinned BitPerm/index.html> --routemaps tests/fixtures/permutation/bitperm-routemaps.json',
  routings: found
});

const main = argv => {
  const options = parseArguments(argv);
  const text = document(routings(options.page, options.routemaps));
  if (options.check === undefined) {
    process.stdout.write(text);
    return 0;
  }
  if (read(options.check).replace(/\r\n/g, '\n') !== text) {
    process.stderr.write(`bitperm shift-routings: ${options.check} differs from the pinned page\n`);
    return 1;
  }
  process.stdout.write(`${Object.keys(JSON.parse(text).routings).length} shift routings agree with ${options.check}\n`);
  return 0;
};

if (import.meta.url === pathToFileURL(process.argv[1] ?? '').href) {
  try {
    process.exitCode = main(process.argv.slice(2));
  } catch (error) {
    if (!(error instanceof RoutingsError) && !(error?.constructor?.name === 'ExportError'))
      throw error;
    process.stderr.write(`bitperm shift-routings: ${error.message}\n`);
    process.exitCode = 1;
  }
}
