// The cost harness of the JavaScript profile es2022 (#2201), written in ECMAScript 2022 and run on the pinned node. The
// workflow cost-bench.yml runs it; `polypiler-tooling cost derive` turns its report into
// spec/targets/javascript/es2022/cost.yaml.
//
// Every form of an operation runs as a dependent chain: a loop of n iterations, each applying the form eight times
// to the result of the one before. The time of one application, less that of the same loop with nothing in it, is
// set against Add.u32 measured in the same process. A form whose operation returns a count or swaps bytes has its
// result fed back with an Xor.u32 (x = ((form) ^ k) >>> 0); that xor's time above the empty loop is taken off.
// Each chain is compiled on its own (new Function), so that no two forms share a call site.
//
// A launch measures every form over a number of rounds and writes the median of each; the report collects the
// launches, which `cost derive` turns into one ratio each by their median. The size of a form is the number of UTF-8
// bytes of its text as the backend prints it, each line without its indentation: for a helper, `call` is the call
// and `body` the helper's functions. The allocations are counted from the text: one per object or BigInt it
// creates per operation.
//
// The helpers are the backend's text of the library functions, as `polypiler translate` emits them for the profile
// (CostHarnessTests compares them). The sequences are the same functions as the inliner writes them in place.
//
// usage: node cost-es2022.js <report.json> --machine <text> --runtime <text> --run <url> [--launches 5] [--rounds 15] [--target-ms 10]
//        node cost-es2022.js --launch [--rounds 15] [--target-ms 10]
"use strict";

// ---------------------------------------------------------------- the helpers, as the backend emits them

function RotateLeft32(value, count) {
  return (((value << count) >>> 0) | (value >>> ((-count | 0) & 31))) >>> 0;
}

function RotateRight32(value, count) {
  return ((value >>> count) | ((value << ((-count | 0) & 31)) >>> 0)) >>> 0;
}

function PopCount32(value) {
  value = (value - (((value >>> 1) & 1431655765) >>> 0)) >>> 0;
  value = (((value & 858993459) >>> 0) + (((value >>> 2) & 858993459) >>> 0)) >>> 0;
  value = (((value + (value >>> 4)) >>> 0) & 252645135) >>> 0;
  return ((Math.imul(value, 16843009) >>> 0) >>> 24) | 0;
}

function LeadingZeroCount32(value) {
  if (value === 0) {
    return 32;
  }
  let count = 0;
  if (value <= 65535) {
    count = (count + 16) | 0;
    value = (value << 16) >>> 0;
  }
  if (value <= 16777215) {
    count = (count + 8) | 0;
    value = (value << 8) >>> 0;
  }
  if (value <= 268435455) {
    count = (count + 4) | 0;
    value = (value << 4) >>> 0;
  }
  if (value <= 1073741823) {
    count = (count + 2) | 0;
    value = (value << 2) >>> 0;
  }
  return (value <= 2147483647) ? ((count + 1) | 0) : count;
}

function TrailingZeroCount32(value) {
  if (value === 0) {
    return 32;
  }
  let count = 0;
  if (((value & 65535) >>> 0) === 0) {
    count = (count + 16) | 0;
    value = value >>> 16;
  }
  if (((value & 255) >>> 0) === 0) {
    count = (count + 8) | 0;
    value = value >>> 8;
  }
  if (((value & 15) >>> 0) === 0) {
    count = (count + 4) | 0;
    value = value >>> 4;
  }
  if (((value & 3) >>> 0) === 0) {
    count = (count + 2) | 0;
    value = value >>> 2;
  }
  return (((value & 1) >>> 0) === 0) ? ((count + 1) | 0) : count;
}

function ByteSwap32(value) {
  return (((((((value << 24) >>> 0) | ((((value & 65280) >>> 0) << 8) >>> 0)) >>> 0) | (((value >>> 8) & 65280) >>> 0)) >>> 0) | (value >>> 24)) >>> 0;
}

const HELPERS = [RotateLeft32, RotateRight32, PopCount32, LeadingZeroCount32, TrailingZeroCount32, ByteSwap32];

// ---------------------------------------------------------------- the forms

// operation, form, kind, statements, result, helpers (body), allocations, key (hex)
const FORMS = [
  { operation: "loop", form: "loop", kind: "loop", statements: "", result: "", helpers: [], allocations: 0, key: "0" },
  { operation: "Add.u32", form: "native", kind: "u32", statements: "", result: "(x + k) >>> 0", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "Subtract.u32", form: "native", kind: "u32", statements: "", result: "(x - k) >>> 0", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "And.u32", form: "native", kind: "u32", statements: "", result: "(x & k) >>> 0", helpers: [], allocations: 0, key: "fffffffe" },
  { operation: "Or.u32", form: "native", kind: "u32", statements: "", result: "(x | k) >>> 0", helpers: [], allocations: 0, key: "80000001" },
  { operation: "Xor.u32", form: "native", kind: "u32", statements: "", result: "(x ^ k) >>> 0", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "ShiftLeft.u32", form: "native", kind: "s32", statements: "", result: "(x << k) >>> 0", helpers: [], allocations: 0, key: "1" },
  { operation: "ShiftRightLogical.u32", form: "native", kind: "s32", statements: "", result: "x >>> k", helpers: [], allocations: 0, key: "1" },
  { operation: "Multiply.u32", form: "native", kind: "u32", statements: "", result: "Math.imul(x, k) >>> 0", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "Add.u64", form: "native", kind: "u64", statements: "", result: "BigInt.asUintN(64, x + k)", helpers: [], allocations: 2, key: "9e3779b97f4a7c15" },
  { operation: "Subtract.u64", form: "native", kind: "u64", statements: "", result: "BigInt.asUintN(64, x - k)", helpers: [], allocations: 2, key: "9e3779b97f4a7c15" },
  { operation: "And.u64", form: "native", kind: "u64", statements: "", result: "x & k", helpers: [], allocations: 1, key: "fffffffffffffffe" },
  { operation: "Or.u64", form: "native", kind: "u64", statements: "", result: "x | k", helpers: [], allocations: 1, key: "8000000000000001" },
  { operation: "Xor.u64", form: "native", kind: "u64", statements: "", result: "x ^ k", helpers: [], allocations: 1, key: "9e3779b97f4a7c15" },
  { operation: "ShiftLeft.u64", form: "native", kind: "s64", statements: "", result: "BigInt.asUintN(64, x << BigInt(k & 63))", helpers: [], allocations: 3, key: "1" },
  { operation: "ShiftRightLogical.u64", form: "native", kind: "s64", statements: "", result: "x >> BigInt(k & 63)", helpers: [], allocations: 2, key: "1" },
  { operation: "Multiply.u64", form: "native", kind: "u64", statements: "", result: "BigInt.asUintN(64, x * k)", helpers: [], allocations: 2, key: "9e3779b97f4a7c15" },
  { operation: "RotateLeft.u32", form: "sequence", kind: "rot", statements: "", result: "(((x << k) >>> 0) | (x >>> ((-k | 0) & 31))) >>> 0", helpers: [], allocations: 0, key: "d" },
  { operation: "RotateLeft.u32", form: "helper", kind: "rot", statements: "", result: "RotateLeft32(x, k)", helpers: [RotateLeft32], allocations: 0, key: "d" },
  { operation: "RotateRight.u32", form: "sequence", kind: "rot", statements: "", result: "((x >>> k) | ((x << ((-k | 0) & 31)) >>> 0)) >>> 0", helpers: [], allocations: 0, key: "d" },
  { operation: "RotateRight.u32", form: "helper", kind: "rot", statements: "", result: "RotateRight32(x, k)", helpers: [RotateRight32], allocations: 0, key: "d" },
  { operation: "PopCount.u32", form: "sequence", kind: "glue", statements: "let value = x;\nvalue = (value - (((value >>> 1) & 1431655765) >>> 0)) >>> 0;\nvalue = (((value & 858993459) >>> 0) + (((value >>> 2) & 858993459) >>> 0)) >>> 0;\nvalue = (((value + (value >>> 4)) >>> 0) & 252645135) >>> 0;", result: "((Math.imul(value, 16843009) >>> 0) >>> 24) | 0", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "PopCount.u32", form: "helper", kind: "glue", statements: "", result: "PopCount32(x)", helpers: [PopCount32], allocations: 0, key: "9e3779b9" },
  { operation: "LeadingZeroCount.u32", form: "native", kind: "glue", statements: "", result: "Math.clz32(x)", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "LeadingZeroCount.u32", form: "sequence", kind: "glue", statements: "let leadingZeroCount32;\nlet value = x;\nif (value === 0) {\n  leadingZeroCount32 = 32;\n} else {\n  let count = 0;\n  if (value <= 65535) {\n    count = 16;\n    value = (value << 16) >>> 0;\n  }\n  if (value <= 16777215) {\n    count = (count + 8) | 0;\n    value = (value << 8) >>> 0;\n  }\n  if (value <= 268435455) {\n    count = (count + 4) | 0;\n    value = (value << 4) >>> 0;\n  }\n  if (value <= 1073741823) {\n    count = (count + 2) | 0;\n    value = (value << 2) >>> 0;\n  }\n  leadingZeroCount32 = (value <= 2147483647) ? ((count + 1) | 0) : count;\n}", result: "leadingZeroCount32", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "LeadingZeroCount.u32", form: "helper", kind: "glue", statements: "", result: "LeadingZeroCount32(x)", helpers: [LeadingZeroCount32], allocations: 0, key: "9e3779b9" },
  { operation: "TrailingZeroCount.u32", form: "sequence", kind: "glue", statements: "let trailingZeroCount32;\nlet value = x;\nif (value === 0) {\n  trailingZeroCount32 = 32;\n} else {\n  let count = 0;\n  if (((value & 65535) >>> 0) === 0) {\n    count = 16;\n    value = value >>> 16;\n  }\n  if (((value & 255) >>> 0) === 0) {\n    count = (count + 8) | 0;\n    value = value >>> 8;\n  }\n  if (((value & 15) >>> 0) === 0) {\n    count = (count + 4) | 0;\n    value = value >>> 4;\n  }\n  if (((value & 3) >>> 0) === 0) {\n    count = (count + 2) | 0;\n    value = value >>> 2;\n  }\n  trailingZeroCount32 = (((value & 1) >>> 0) === 0) ? ((count + 1) | 0) : count;\n}", result: "trailingZeroCount32", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "TrailingZeroCount.u32", form: "helper", kind: "glue", statements: "", result: "TrailingZeroCount32(x)", helpers: [TrailingZeroCount32], allocations: 0, key: "9e3779b9" },
  { operation: "ByteSwap.u32", form: "sequence", kind: "glue", statements: "", result: "(((((((x << 24) >>> 0) | ((((x & 65280) >>> 0) << 8) >>> 0)) >>> 0) | (((x >>> 8) & 65280) >>> 0)) >>> 0) | (x >>> 24)) >>> 0", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "ByteSwap.u32", form: "helper", kind: "glue", statements: "", result: "ByteSwap32(x)", helpers: [ByteSwap32], allocations: 0, key: "9e3779b9" }
];

const UNROLL = 8;
const SEED32 = "12345678";
const SEED64 = "0123456789abcdef";

const u32 = hex => parseInt(hex, 16) >>> 0;
const u64 = hex => BigInt("0x" + hex);

function operands(form) {
  if (form.kind === "u64")
    return [u64(SEED64), u64(form.key)];
  if (form.kind === "s64")
    return [u64(SEED64), u32(form.key)];
  return [u32(SEED32), u32(form.key)];
}

const indent = (text, pad) => text.split("\n").map(line => line.length > 0 ? pad + line : line).join("\n");

function step(form) {
  const feed = form.kind === "glue" ? `x = ((${form.result}) ^ k) >>> 0;` : `x = ${form.result};`;
  return form.statements.length > 0 ? form.statements + "\n" + feed : feed;
}

function kernel(form) {
  let body = "";
  if (form.kind !== "loop")
    for (let u = 0; u < UNROLL; u++)
      body += "    {\n" + indent(step(form), "      ") + "\n    }\n";
  const source = "\"use strict\";\n" + HELPERS.map(helper => helper.toString()).join("\n") + "\n"
    + "return function kernel(n, x, k) {\n  for (let i = 0; i < n; i++) {\n" + body + "  }\n  return x;\n};";
  return new Function(source)();
}

const bytes = text => Buffer.byteLength(text.split("\n").map(line => line.replace(/^\s+/, "")).join("\n"), "utf8");

const now = () => Number(process.hrtime.bigint()) / 1e6;

let sink = 0n;

function time(entry, n) {
  const start = now();
  const result = entry.run(n, entry.x, entry.k);
  const elapsed = now() - start;
  sink ^= BigInt(result);
  return elapsed;
}

function calibrate(entry, targetMs) {
  for (let n = 64; ; n *= 2) {
    const elapsed = time(entry, n);
    if (elapsed >= targetMs / 2 || n >= 268435456) {
      entry.count = Math.max(1, Math.min(268435456, Math.floor(n * targetMs / Math.max(elapsed, 0.001))));
      return;
    }
  }
}

function median(values) {
  const sorted = [...values].sort((a, b) => a - b);
  const middle = sorted.length >> 1;
  return sorted.length % 2 === 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
}

const round4 = value => Math.round(value * 1e4) / 1e4;

const find = (entries, operation, form) => entries.find(entry => entry.form.operation === operation && entry.form.form === form);

// Every form of an operation computes the same chain; a form that does not is a wrong copy.
function agree(entries) {
  const first = new Map();
  for (const entry of entries) {
    const text = String(entry.run(1000, entry.x, entry.k));
    const operation = entry.form.operation;
    if (!first.has(operation))
      first.set(operation, text);
    else if (first.get(operation) !== text)
      throw new Error(`${operation} ${entry.form.form} computes ${text}, another form ${first.get(operation)}`);
  }
}

function measure(rounds, targetMs) {
  const entries = FORMS.map(form => {
    const [x, k] = operands(form);
    return { form, run: kernel(form), x, k, count: 0, times: [] };
  });
  agree(entries);
  entries.forEach(entry => calibrate(entry, targetMs));
  for (let pass = 0; pass < 3; pass++)
    entries.forEach(entry => time(entry, entry.count));
  const loop = entries.indexOf(find(entries, "loop", "loop"));
  const xor = entries.indexOf(find(entries, "Xor.u32", "native"));
  for (let round = 0; round < rounds; round++) {
    const ns = entries.map(entry => time(entry, entry.count) * 1e6 / (entry.count * UNROLL));
    const glue = ns[xor] - ns[loop];
    entries.forEach((entry, index) => entry.times.push(entry.form.kind === "glue" ? ns[index] - glue : ns[index]));
  }
  const lines = entries.map(entry => `${entry.form.operation}\t${entry.form.form}\t${round4(median(entry.times))}`);
  lines.push(`sink\t${sink}`);
  process.stdout.write(lines.join("\n") + "\n");
}

function launch(rounds, targetMs) {
  const output = require("child_process").execFileSync(process.execPath, [__filename, "--launch", "--rounds", String(rounds), "--target-ms", String(targetMs)],
    { encoding: "utf8", maxBuffer: 1 << 24 });
  const result = {};
  for (const line of output.split("\n")) {
    const fields = line.trim().split("\t");
    if (fields.length === 3)
      result[`${fields[0]} ${fields[1]}`] = parseFloat(fields[2]);
  }
  return result;
}

function size(form) {
  if (form.form !== "helper")
    return { size: bytes(form.statements.length > 0 ? form.statements + "\n" + form.result : form.result), allocations: form.allocations };
  return {
    call: { size: bytes(form.result), allocations: 0 },
    body: { size: form.helpers.reduce((total, helper) => total + bytes(helper.toString()), 0), allocations: form.allocations }
  };
}

function spread(results, form) {
  const ratios = results.map(result => {
    const loop = result["loop loop"];
    return (result[`${form.operation} ${form.form}`] - loop) / (result["Add.u32 native"] - loop);
  }).sort((a, b) => a - b);
  const middle = median(ratios);
  return middle === 0 ? 0 : round4((ratios.at(-1) - ratios[0]) / Math.abs(middle));
}

function report(path, launches, rounds, targetMs, machine, runtime, run) {
  const results = Array.from({ length: launches }, () => launch(rounds, targetMs));
  const forms = {};
  for (const form of FORMS) {
    if (form.operation === "loop")
      continue;
    const entry = size(form);
    entry.spread = spread(results, form);
    if (form.kind === "glue")
      entry.glue = "Xor.u32";
    (forms[form.operation] ??= {})[form.form] = entry;
  }
  const document = {
    format: 1, language: "javascript", profile: "es2022", machine, runtime, engine: `V8 ${process.versions.v8}`, run,
    method: { launches, rounds, targetMs, unroll: UNROLL, baseline: "Add.u32", size: "UTF-8 bytes" },
    launches: results.map(result => {
      const launchForms = {};
      for (const form of FORMS)
        if (form.operation !== "loop")
          (launchForms[form.operation] ??= {})[form.form] = result[`${form.operation} ${form.form}`];
      return { loop: result["loop loop"], forms: launchForms };
    }),
    forms
  };
  require("fs").writeFileSync(path, JSON.stringify(document, null, 2) + "\n");
}

function main(args) {
  const options = {};
  let path = null, isLaunch = false;
  for (let i = 0; i < args.length; i++) {
    if (args[i] === "--launch")
      isLaunch = true;
    else if (args[i].startsWith("--") && i + 1 < args.length)
      options[args[i].substring(2)] = args[++i];
    else
      path = args[i];
  }
  const rounds = parseInt(options.rounds ?? "15", 10), targetMs = parseInt(options["target-ms"] ?? "10", 10);
  if (isLaunch)
    return measure(rounds, targetMs);
  if (path === null) {
    process.stderr.write("usage: node cost-es2022.js <report.json> --machine <text> --runtime <text> --run <url> [--launches 5] [--rounds 15] [--target-ms 10]\n");
    process.exitCode = 2;
    return;
  }
  report(path, parseInt(options.launches ?? "5", 10), rounds, targetMs, options.machine ?? "", options.runtime ?? "", options.run ?? "");
}

main(process.argv.slice(2));
