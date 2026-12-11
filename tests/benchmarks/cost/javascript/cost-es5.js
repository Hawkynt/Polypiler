// The cost harness of the JavaScript profile es5 (#2201), written in ECMAScript 5.1 and run on the pinned node. The
// workflow cost-bench.yml runs it; `polypiler-tooling cost derive` turns its report into
// spec/targets/javascript/es5/cost.yaml.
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
// and `body` the helper's functions. The allocations are counted from the text: one per object it
// creates per operation.
//
// The helpers are the backend's text of the library functions, as `polypiler translate` emits them for the profile
// (CostHarnessTests compares them). The sequences are the same functions as the inliner writes them in place.
//
// usage: node cost-es5.js <report.json> --machine <text> --runtime <text> --run <url> [--launches 5] [--rounds 15] [--target-ms 10]
//        node cost-es5.js --launch [--rounds 15] [--target-ms 10]
"use strict";

// ---------------------------------------------------------------- the helpers, as the backend emits them

function $imul(a, b) {
  var high = (a >>> 16) & 0xFFFF;
  var low = a & 0xFFFF;
  return (low * (b & 0xFFFF) + (((high * (b & 0xFFFF) + low * ((b >>> 16) & 0xFFFF)) << 16) >>> 0)) | 0;
}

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
  return (($imul(value, 16843009) >>> 0) >>> 24) | 0;
}

function LeadingZeroCount32(value) {
  if (value === 0) {
    return 32;
  }
  var count = 0;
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
  var count = 0;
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

function Add64_(left, right) {
  var low = (left.lo + right.lo) >>> 0;
  var carry = (low < left.lo) ? 1 : 0;
  return { hi: (((left.hi + right.hi) >>> 0) + carry) >>> 0, lo: low };
}

function Subtract64(left, right) {
  var borrow = (left.lo < right.lo) ? 1 : 0;
  return { hi: (((left.hi - right.hi) >>> 0) - borrow) >>> 0, lo: (left.lo - right.lo) >>> 0 };
}

function And64_(left, right) {
  return { hi: (left.hi & right.hi) >>> 0, lo: (left.lo & right.lo) >>> 0 };
}

function Or64_(left, right) {
  return { hi: (left.hi | right.hi) >>> 0, lo: (left.lo | right.lo) >>> 0 };
}

function Xor64_(left, right) {
  return { hi: (left.hi ^ right.hi) >>> 0, lo: (left.lo ^ right.lo) >>> 0 };
}

function ShiftLeft64(value, count) {
  count = count & 63;
  if (count === 0) {
    return value;
  }
  var low = value.lo;
  if (count >= 32) {
    return { hi: (low << ((count - 32) | 0)) >>> 0, lo: 0 };
  }
  return { hi: (((value.hi << count) >>> 0) | (low >>> ((32 - count) | 0))) >>> 0, lo: (low << count) >>> 0 };
}

function ShiftRightLogical64(value, count) {
  count = count & 63;
  if (count === 0) {
    return value;
  }
  var high = value.hi;
  if (count >= 32) {
    return { hi: 0, lo: high >>> ((count - 32) | 0) };
  }
  return { hi: high >>> count, lo: ((value.lo >>> count) | ((high << ((32 - count) | 0)) >>> 0)) >>> 0 };
}

function Multiply64(left, right) {
  var leftLow = left.lo;
  var rightLow = right.lo;
  var high = (((MulHighUnsigned32(leftLow, rightLow) + ($imul(left.hi, rightLow) >>> 0)) >>> 0) + ($imul(leftLow, right.hi) >>> 0)) >>> 0;
  return { hi: high, lo: $imul(leftLow, rightLow) >>> 0 };
}

function MulHighUnsigned32(left, right) {
  var leftLow = (left & 65535) >>> 0;
  var leftHigh = left >>> 16;
  var rightLow = (right & 65535) >>> 0;
  var rightHigh = right >>> 16;
  var middle = (($imul(leftHigh, rightLow) >>> 0) + (($imul(leftLow, rightLow) >>> 0) >>> 16)) >>> 0;
  var cross = (($imul(leftLow, rightHigh) >>> 0) + ((middle & 65535) >>> 0)) >>> 0;
  return (((($imul(leftHigh, rightHigh) >>> 0) + (middle >>> 16)) >>> 0) + (cross >>> 16)) >>> 0;
}

var HELPERS = [$imul, RotateLeft32, RotateRight32, PopCount32, LeadingZeroCount32, TrailingZeroCount32, ByteSwap32, Add64_, Subtract64, And64_, Or64_, Xor64_, ShiftLeft64, ShiftRightLogical64, Multiply64, MulHighUnsigned32];

// ---------------------------------------------------------------- the forms

// operation, form, kind, statements, result, helpers (body), allocations, key (hex)
var FORMS = [
  { operation: "loop", form: "loop", kind: "loop", statements: "", result: "", helpers: [], allocations: 0, key: "0" },
  { operation: "Add.u32", form: "native", kind: "u32", statements: "", result: "(x + k) >>> 0", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "Subtract.u32", form: "native", kind: "u32", statements: "", result: "(x - k) >>> 0", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "And.u32", form: "native", kind: "u32", statements: "", result: "(x & k) >>> 0", helpers: [], allocations: 0, key: "fffffffe" },
  { operation: "Or.u32", form: "native", kind: "u32", statements: "", result: "(x | k) >>> 0", helpers: [], allocations: 0, key: "80000001" },
  { operation: "Xor.u32", form: "native", kind: "u32", statements: "", result: "(x ^ k) >>> 0", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "ShiftLeft.u32", form: "native", kind: "s32", statements: "", result: "(x << k) >>> 0", helpers: [], allocations: 0, key: "1" },
  { operation: "ShiftRightLogical.u32", form: "native", kind: "s32", statements: "", result: "x >>> k", helpers: [], allocations: 0, key: "1" },
  { operation: "Multiply.u32", form: "native", kind: "u32", statements: "", result: "$imul(x, k) >>> 0", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "Add.u64", form: "sequence", kind: "u64", statements: "var left = x;\nvar right = k;\nvar low = (left.lo + right.lo) >>> 0;\nvar add64_ = { hi: (((left.hi + right.hi) >>> 0) + ((low < left.lo) ? 1 : 0)) >>> 0, lo: low };", result: "add64_", helpers: [], allocations: 1, key: "9e3779b97f4a7c15" },
  { operation: "Add.u64", form: "helper", kind: "u64", statements: "", result: "Add64_(x, k)", helpers: [Add64_], allocations: 1, key: "9e3779b97f4a7c15" },
  { operation: "Subtract.u64", form: "sequence", kind: "u64", statements: "var left = x;\nvar right = k;\nvar subtract64 = { hi: (((left.hi - right.hi) >>> 0) - ((left.lo < right.lo) ? 1 : 0)) >>> 0, lo: (left.lo - right.lo) >>> 0 };", result: "subtract64", helpers: [], allocations: 1, key: "9e3779b97f4a7c15" },
  { operation: "Subtract.u64", form: "helper", kind: "u64", statements: "", result: "Subtract64(x, k)", helpers: [Subtract64], allocations: 1, key: "9e3779b97f4a7c15" },
  { operation: "And.u64", form: "sequence", kind: "u64", statements: "var left = x;\nvar right = k;\nvar and64_ = { hi: (left.hi & right.hi) >>> 0, lo: (left.lo & right.lo) >>> 0 };", result: "and64_", helpers: [], allocations: 1, key: "fffffffffffffffe" },
  { operation: "And.u64", form: "helper", kind: "u64", statements: "", result: "And64_(x, k)", helpers: [And64_], allocations: 1, key: "fffffffffffffffe" },
  { operation: "Or.u64", form: "sequence", kind: "u64", statements: "var left = x;\nvar right = k;\nvar or64_ = { hi: (left.hi | right.hi) >>> 0, lo: (left.lo | right.lo) >>> 0 };", result: "or64_", helpers: [], allocations: 1, key: "8000000000000001" },
  { operation: "Or.u64", form: "helper", kind: "u64", statements: "", result: "Or64_(x, k)", helpers: [Or64_], allocations: 1, key: "8000000000000001" },
  { operation: "Xor.u64", form: "sequence", kind: "u64", statements: "var left = x;\nvar right = k;\nvar xor64_ = { hi: (left.hi ^ right.hi) >>> 0, lo: (left.lo ^ right.lo) >>> 0 };", result: "xor64_", helpers: [], allocations: 1, key: "9e3779b97f4a7c15" },
  { operation: "Xor.u64", form: "helper", kind: "u64", statements: "", result: "Xor64_(x, k)", helpers: [Xor64_], allocations: 1, key: "9e3779b97f4a7c15" },
  { operation: "ShiftLeft.u64", form: "sequence", kind: "s64", statements: "var shiftLeft64;\nvar value = x;\nvar count = k & 63;\nif (count === 0) {\n  shiftLeft64 = value;\n} else {\n  var low = value.lo;\n  if (count >= 32) {\n    shiftLeft64 = { hi: (low << ((count - 32) | 0)) >>> 0, lo: 0 };\n  } else {\n    shiftLeft64 = { hi: (((value.hi << count) >>> 0) | (low >>> ((32 - count) | 0))) >>> 0, lo: (low << count) >>> 0 };\n  }\n}", result: "shiftLeft64", helpers: [], allocations: 1, key: "1" },
  { operation: "ShiftLeft.u64", form: "helper", kind: "s64", statements: "", result: "ShiftLeft64(x, k)", helpers: [ShiftLeft64], allocations: 1, key: "1" },
  { operation: "ShiftRightLogical.u64", form: "sequence", kind: "s64", statements: "var shiftRightLogical64;\nvar value = x;\nvar count = k & 63;\nif (count === 0) {\n  shiftRightLogical64 = value;\n} else {\n  var high = value.hi;\n  if (count >= 32) {\n    shiftRightLogical64 = { hi: 0, lo: high >>> ((count - 32) | 0) };\n  } else {\n    shiftRightLogical64 = { hi: high >>> count, lo: ((value.lo >>> count) | ((high << ((32 - count) | 0)) >>> 0)) >>> 0 };\n  }\n}", result: "shiftRightLogical64", helpers: [], allocations: 1, key: "1" },
  { operation: "ShiftRightLogical.u64", form: "helper", kind: "s64", statements: "", result: "ShiftRightLogical64(x, k)", helpers: [ShiftRightLogical64], allocations: 1, key: "1" },
  { operation: "Multiply.u64", form: "sequence", kind: "u64", statements: "var left = x;\nvar right = k;\nvar leftLow = left.lo;\nvar rightLow = right.lo;\nvar leftLow2 = (leftLow & 65535) >>> 0;\nvar leftHigh = leftLow >>> 16;\nvar rightLow2 = (rightLow & 65535) >>> 0;\nvar rightHigh = rightLow >>> 16;\nvar middle = (($imul(leftHigh, rightLow2) >>> 0) + (($imul(leftLow2, rightLow2) >>> 0) >>> 16)) >>> 0;\nvar high = (((((((($imul(leftHigh, rightHigh) >>> 0) + (middle >>> 16)) >>> 0) + (((($imul(leftLow2, rightHigh) >>> 0) + ((middle & 65535) >>> 0)) >>> 0) >>> 16)) >>> 0) + ($imul(left.hi, rightLow) >>> 0)) >>> 0) + ($imul(leftLow, right.hi) >>> 0)) >>> 0;\nvar multiply64 = { hi: high, lo: $imul(leftLow, rightLow) >>> 0 };", result: "multiply64", helpers: [], allocations: 1, key: "9e3779b97f4a7c15" },
  { operation: "Multiply.u64", form: "helper", kind: "u64", statements: "", result: "Multiply64(x, k)", helpers: [Multiply64, MulHighUnsigned32], allocations: 1, key: "9e3779b97f4a7c15" },
  { operation: "RotateLeft.u32", form: "sequence", kind: "rot", statements: "", result: "(((x << k) >>> 0) | (x >>> ((-k | 0) & 31))) >>> 0", helpers: [], allocations: 0, key: "d" },
  { operation: "RotateLeft.u32", form: "helper", kind: "rot", statements: "", result: "RotateLeft32(x, k)", helpers: [RotateLeft32], allocations: 0, key: "d" },
  { operation: "RotateRight.u32", form: "sequence", kind: "rot", statements: "", result: "((x >>> k) | ((x << ((-k | 0) & 31)) >>> 0)) >>> 0", helpers: [], allocations: 0, key: "d" },
  { operation: "RotateRight.u32", form: "helper", kind: "rot", statements: "", result: "RotateRight32(x, k)", helpers: [RotateRight32], allocations: 0, key: "d" },
  { operation: "PopCount.u32", form: "sequence", kind: "glue", statements: "var value = x;\nvalue = (value - (((value >>> 1) & 1431655765) >>> 0)) >>> 0;\nvalue = (((value & 858993459) >>> 0) + (((value >>> 2) & 858993459) >>> 0)) >>> 0;\nvalue = (((value + (value >>> 4)) >>> 0) & 252645135) >>> 0;", result: "(($imul(value, 16843009) >>> 0) >>> 24) | 0", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "PopCount.u32", form: "helper", kind: "glue", statements: "", result: "PopCount32(x)", helpers: [PopCount32], allocations: 0, key: "9e3779b9" },
  { operation: "LeadingZeroCount.u32", form: "sequence", kind: "glue", statements: "var leadingZeroCount32;\nvar value = x;\nif (value === 0) {\n  leadingZeroCount32 = 32;\n} else {\n  var count = 0;\n  if (value <= 65535) {\n    count = 16;\n    value = (value << 16) >>> 0;\n  }\n  if (value <= 16777215) {\n    count = (count + 8) | 0;\n    value = (value << 8) >>> 0;\n  }\n  if (value <= 268435455) {\n    count = (count + 4) | 0;\n    value = (value << 4) >>> 0;\n  }\n  if (value <= 1073741823) {\n    count = (count + 2) | 0;\n    value = (value << 2) >>> 0;\n  }\n  leadingZeroCount32 = (value <= 2147483647) ? ((count + 1) | 0) : count;\n}", result: "leadingZeroCount32", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "LeadingZeroCount.u32", form: "helper", kind: "glue", statements: "", result: "LeadingZeroCount32(x)", helpers: [LeadingZeroCount32], allocations: 0, key: "9e3779b9" },
  { operation: "TrailingZeroCount.u32", form: "sequence", kind: "glue", statements: "var trailingZeroCount32;\nvar value = x;\nif (value === 0) {\n  trailingZeroCount32 = 32;\n} else {\n  var count = 0;\n  if (((value & 65535) >>> 0) === 0) {\n    count = 16;\n    value = value >>> 16;\n  }\n  if (((value & 255) >>> 0) === 0) {\n    count = (count + 8) | 0;\n    value = value >>> 8;\n  }\n  if (((value & 15) >>> 0) === 0) {\n    count = (count + 4) | 0;\n    value = value >>> 4;\n  }\n  if (((value & 3) >>> 0) === 0) {\n    count = (count + 2) | 0;\n    value = value >>> 2;\n  }\n  trailingZeroCount32 = (((value & 1) >>> 0) === 0) ? ((count + 1) | 0) : count;\n}", result: "trailingZeroCount32", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "TrailingZeroCount.u32", form: "helper", kind: "glue", statements: "", result: "TrailingZeroCount32(x)", helpers: [TrailingZeroCount32], allocations: 0, key: "9e3779b9" },
  { operation: "ByteSwap.u32", form: "sequence", kind: "glue", statements: "", result: "(((((((x << 24) >>> 0) | ((((x & 65280) >>> 0) << 8) >>> 0)) >>> 0) | (((x >>> 8) & 65280) >>> 0)) >>> 0) | (x >>> 24)) >>> 0", helpers: [], allocations: 0, key: "9e3779b9" },
  { operation: "ByteSwap.u32", form: "helper", kind: "glue", statements: "", result: "ByteSwap32(x)", helpers: [ByteSwap32], allocations: 0, key: "9e3779b9" }
];

var UNROLL = 8;
var SEED32 = "12345678";
var SEED64 = "0123456789abcdef";

function u32(hex) {
  return parseInt(hex, 16) >>> 0;
}

function u64(hex) {
  while (hex.length < 16)
    hex = "0" + hex;
  return { hi: parseInt(hex.substring(0, 8), 16) >>> 0, lo: parseInt(hex.substring(8), 16) >>> 0 };
}

function operands(form) {
  if (form.kind === "u64")
    return [u64(SEED64), u64(form.key)];
  if (form.kind === "s64")
    return [u64(SEED64), u32(form.key)];
  return [u32(SEED32), u32(form.key)];
}

function indent(text, pad) {
  return text.split("\n").map(function (line) { return line.length > 0 ? pad + line : line; }).join("\n");
}

function step(form) {
  var feed = form.kind === "glue" ? "x = ((" + form.result + ") ^ k) >>> 0;" : "x = " + form.result + ";";
  return form.statements.length > 0 ? form.statements + "\n" + feed : feed;
}

function kernel(form) {
  var body = "";
  if (form.kind !== "loop")
    for (var u = 0; u < UNROLL; u++)
      body += "    {\n" + indent(step(form), "      ") + "\n    }\n";
  var source = "\"use strict\";\n" + HELPERS.map(function (helper) { return helper.toString(); }).join("\n") + "\n"
    + "return function kernel(n, x, k) {\n  for (var i = 0; i < n; i++) {\n" + body + "  }\n  return x;\n};";
  return new Function(source)();
}

function bytes(text) {
  return Buffer.byteLength(text.split("\n").map(function (line) { return line.replace(/^\s+/, ""); }).join("\n"), "utf8");
}

function now() {
  var time = process.hrtime();
  return time[0] * 1e3 + time[1] / 1e6;
}

var sink = 0;

function time(entry, n) {
  var start = now();
  var result = entry.run(n, entry.x, entry.k);
  var elapsed = now() - start;
  sink ^= typeof result === "object" ? result.lo : result;
  return elapsed;
}

function calibrate(entry, targetMs) {
  var n = 64;
  for (;;) {
    var elapsed = time(entry, n);
    if (elapsed >= targetMs / 2 || n >= 268435456) {
      entry.count = Math.max(1, Math.min(268435456, Math.floor(n * targetMs / Math.max(elapsed, 0.001))));
      return;
    }
    n *= 2;
  }
}

function median(values) {
  var sorted = values.slice().sort(function (a, b) { return a - b; });
  var middle = sorted.length >> 1;
  return sorted.length % 2 === 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
}

function round4(value) {
  return Math.round(value * 1e4) / 1e4;
}

function find(entries, operation, form) {
  for (var i = 0; i < entries.length; i++)
    if (entries[i].form.operation === operation && entries[i].form.form === form)
      return entries[i];
  throw new Error(operation + " " + form);
}

// Every form of an operation computes the same chain; a form that does not is a wrong copy.
function agree(entries) {
  var first = {};
  entries.forEach(function (entry) {
    var result = entry.run(1000, entry.x, entry.k);
    var text = typeof result === "object" ? result.hi + ":" + result.lo : String(result);
    var operation = entry.form.operation;
    if (!(operation in first))
      first[operation] = text;
    else if (first[operation] !== text)
      throw new Error(operation + " " + entry.form.form + " computes " + text + ", another form " + first[operation]);
  });
}

function measure(rounds, targetMs) {
  var entries = FORMS.map(function (form) {
    var values = operands(form);
    return { form: form, run: kernel(form), x: values[0], k: values[1], count: 0, times: [] };
  });
  agree(entries);
  entries.forEach(function (entry) { calibrate(entry, targetMs); });
  for (var pass = 0; pass < 3; pass++)
    entries.forEach(function (entry) { time(entry, entry.count); });
  var loop = find(entries, "loop", "loop");
  var xor = find(entries, "Xor.u32", "native");
  for (var round = 0; round < rounds; round++) {
    var ns = entries.map(function (entry) { return time(entry, entry.count) * 1e6 / (entry.count * UNROLL); });
    var glue = ns[entries.indexOf(xor)] - ns[entries.indexOf(loop)];
    entries.forEach(function (entry, index) { entry.times.push(entry.form.kind === "glue" ? ns[index] - glue : ns[index]); });
  }
  var lines = entries.map(function (entry) { return entry.form.operation + "\t" + entry.form.form + "\t" + round4(median(entry.times)); });
  lines.push("sink\t" + sink);
  process.stdout.write(lines.join("\n") + "\n");
}

function launch(rounds, targetMs) {
  var output = require("child_process").execFileSync(process.execPath, [__filename, "--launch", "--rounds", String(rounds), "--target-ms", String(targetMs)],
    { encoding: "utf8", maxBuffer: 1 << 24 });
  var result = {};
  output.split("\n").forEach(function (line) {
    var fields = line.trim().split("\t");
    if (fields.length === 3)
      result[fields[0] + " " + fields[1]] = parseFloat(fields[2]);
  });
  return result;
}

function size(form) {
  if (form.form !== "helper")
    return { size: bytes(form.statements.length > 0 ? form.statements + "\n" + form.result : form.result), allocations: form.allocations };
  return {
    call: { size: bytes(form.result), allocations: form.allocations },
    body: { size: form.helpers.map(function (helper) { return bytes(helper.toString()); }).reduce(function (a, b) { return a + b; }, 0), allocations: 0 }
  };
}

function spread(results, form) {
  var ratios = results.map(function (result) {
    var loop = result["loop loop"];
    return (result[form.operation + " " + form.form] - loop) / (result["Add.u32 native"] - loop);
  }).sort(function (a, b) { return a - b; });
  var middle = median(ratios);
  return middle === 0 ? 0 : round4((ratios[ratios.length - 1] - ratios[0]) / Math.abs(middle));
}

function report(path, launches, rounds, targetMs, machine, runtime, run) {
  var results = [];
  for (var i = 0; i < launches; i++)
    results.push(launch(rounds, targetMs));
  var forms = {};
  FORMS.forEach(function (form) {
    if (form.operation === "loop")
      return;
    var entry = size(form);
    entry.spread = spread(results, form);
    if (form.kind === "glue")
      entry.glue = "Xor.u32";
    (forms[form.operation] = forms[form.operation] || {})[form.form] = entry;
  });
  var document = {
    format: 1, language: "javascript", profile: "es5", machine: machine, runtime: runtime, engine: "V8 " + process.versions.v8, run: run,
    method: { launches: launches, rounds: rounds, targetMs: targetMs, unroll: UNROLL, baseline: "Add.u32", size: "UTF-8 bytes" },
    launches: results.map(function (result) {
      var launchForms = {};
      FORMS.forEach(function (form) {
        if (form.operation !== "loop")
          (launchForms[form.operation] = launchForms[form.operation] || {})[form.form] = result[form.operation + " " + form.form];
      });
      return { loop: result["loop loop"], forms: launchForms };
    }),
    forms: forms
  };
  require("fs").writeFileSync(path, JSON.stringify(document, null, 2) + "\n");
}

function main(args) {
  var options = {}, path = null, isLaunch = false;
  for (var i = 0; i < args.length; i++) {
    if (args[i] === "--launch")
      isLaunch = true;
    else if (args[i].indexOf("--") === 0 && i + 1 < args.length)
      options[args[i].substring(2)] = args[++i];
    else
      path = args[i];
  }
  var rounds = parseInt(options.rounds || "15", 10), targetMs = parseInt(options["target-ms"] || "10", 10);
  if (isLaunch)
    return measure(rounds, targetMs);
  if (path === null) {
    process.stderr.write("usage: node cost-es5.js <report.json> --machine <text> --runtime <text> --run <url> [--launches 5] [--rounds 15] [--target-ms 10]\n");
    process.exitCode = 2;
    return;
  }
  report(path, parseInt(options.launches || "5", 10), rounds, targetMs, options.machine || "", options.runtime || "", options.run || "");
}

main(process.argv.slice(2));
