// Runs BitPerm's own test suite, `runBuildingBlockTests()` of the pinned page, under node (PRD §24 Q0,
// issue #266). The page documents it as a browser-console command; this runs it unmodified on every
// change, in the engine region the exporter loads (same cut, same hoisting of the CPU declarations).
//
//   node tooling/bitperm/run-tests.mjs --page <index.html> [--json <file>] [--expect-total <n>]
//        [--audit <audit.json>] [--no-hoist]
//
// Prints `bitperm tests: <passed> passed, <failed> failed, <total> total`. The exit code is 0 only when
// no test failed, the page defines exactly the expected number of tests (51 unless --expect-total says
// otherwise) and, with --audit, every executed test is classified and every classified test was
// executed. --json writes {total, passed, failed, tests: [{index, section, name, status, error?}]}.
// --no-hoist loads the region as the page writes it, which standard ECMAScript refuses: the page runs
// in the browser only through its Babel transform (docs/bitperm/test-audit.md).

import { readFileSync, writeFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
import { runInContext } from 'node:vm';
import { ExportError, engineScript, extractTests, loadEngine } from './export.mjs';

const DEFAULT_TOTAL = 51;
const AUDIT_CLASSES = new Set(['asserting', 'vacuous', 'misnamed']);

class RunError extends Error {}

const fail = reason => { throw new RunError(reason); };

/** The command line as an object; an unknown or incomplete option is an error. */
export const parseArguments = argv => {
  const options = { expectTotal: DEFAULT_TOTAL, hoist: true };
  const value = index => argv[index + 1] ?? fail(`${argv[index]} needs a value`);
  for (let index = 0; index < argv.length; ++index) {
    switch (argv[index]) {
      case '--page': options.page = value(index++); break;
      case '--json': options.json = value(index++); break;
      case '--audit': options.audit = value(index++); break;
      case '--no-hoist': options.hoist = false; break;
      case '--expect-total': {
        const count = value(index++);
        options.expectTotal = /^\d+$/.test(count) ? Number(count) : fail(`--expect-total needs a count, not '${count}'`);
        break;
      }
      default: fail(`unknown argument '${argv[index]}'`);
    }
  }
  if (options.page === undefined)
    fail('usage: run-tests.mjs --page <index.html> [--json <file>] [--expect-total <n>] [--audit <audit.json>] [--no-hoist]');
  return options;
};

const readText = path => {
  try {
    return readFileSync(path, 'utf8');
  } catch {
    return fail(`cannot read ${path}`);
  }
};

/**
 * Runs the suite of a page and returns its results in execution order. The section of a test is the
 * heading the suite prints before it, read from the source by the exporter's extractTests; the suite
 * runs its tests in source order, so the n-th result is the n-th test of the source.
 */
export const runSuite = (pageText, { hoist = true } = {}) => {
  const lines = pageText.split(/\r?\n/);
  const script = engineScript(lines, { hoist });
  let context;
  try {
    context = loadEngine(lines, script);
  } catch (error) {
    return fail(`the page cannot be loaded: ${error?.name ?? 'Error'}: ${error?.message ?? error}`);
  }
  let results;
  try {
    results = runInContext('runBuildingBlockTests()', context);
  } catch (error) {
    return fail(`the suite stopped outside a test: ${error?.name ?? 'Error'}: ${error?.message ?? error}`);
  }
  const { tests: declared } = extractTests(lines);
  const tests = Array.from(results.tests, (result, at) => ({
    index: at + 1,
    section: declared[at]?.name === result.name ? declared[at].section : null,
    name: result.name,
    status: result.status,
    ...(result.error === undefined ? {} : { error: result.error })
  }));
  const passed = tests.filter(test => test.status === 'PASS').length;
  return { total: tests.length, passed, failed: tests.length - passed, tests };
};

/** The problems between an audit's classifications and the executed tests; empty when they agree. */
export const auditProblems = (audit, tests) => {
  const problems = [];
  const entries = Array.isArray(audit?.tests) ? audit.tests : fail('the audit has no list "tests"');
  for (const entry of entries)
    if (!AUDIT_CLASSES.has(entry.class))
      problems.push(`test ${entry.index} '${entry.name}' has the unknown class '${entry.class}'`);
  for (const test of tests)
    if (!entries.some(entry => entry.index === test.index && entry.name === test.name))
      problems.push(`test ${test.index} '${test.name}' is not classified`);
  for (const entry of entries)
    if (!tests.some(test => test.index === entry.index && test.name === entry.name))
      problems.push(`classified test '${entry.name}' no longer exists`);
  return problems;
};

/** Runs the runner; returns the exit code. */
export const main = (argv, stdout = process.stdout, stderr = process.stderr) => {
  try {
    const options = parseArguments(argv);
    const run = runSuite(readText(options.page), { hoist: options.hoist });
    stdout.write(`bitperm tests: ${run.passed} passed, ${run.failed} failed, ${run.total} total\n`);
    if (options.json !== undefined)
      writeFileSync(options.json, `${JSON.stringify(run, null, 2)}\n`);
    let ok = true;
    if (run.failed > 0) {
      stderr.write(`bitperm tests: ${run.failed} failed\n`);
      for (const test of run.tests.filter(candidate => candidate.status !== 'PASS'))
        stderr.write(`  ✗ ${test.name}: ${test.error}\n`);
      ok = false;
    }
    if (run.total !== options.expectTotal) {
      stderr.write(`bitperm tests: expected ${options.expectTotal} tests, the page defines ${run.total}\n`);
      ok = false;
    }
    if (options.audit !== undefined) {
      let audit;
      try {
        audit = JSON.parse(readText(options.audit));
      } catch (error) {
        if (error instanceof RunError)
          throw error;
        return fail(`${options.audit} is not JSON: ${error.message}`);
      }
      const problems = auditProblems(audit, run.tests);
      for (const problem of problems)
        stderr.write(`bitperm audit: ${problem}\n`);
      ok &&= problems.length === 0;
    }
    return ok ? 0 : 1;
  } catch (error) {
    if (!(error instanceof RunError || error instanceof ExportError))
      throw error;
    stderr.write(`bitperm tests: ${error.message}\n`);
    return 1;
  }
};

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href)
  process.exitCode = main(process.argv.slice(2));
