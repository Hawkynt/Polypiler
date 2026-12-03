// Records what node computes for every operator of JavaScript's semantics table (#1639) on every
// pair of the sample values, in the format of golden/operators.golden:
//   <operator> TAB <left label> TAB <right label, "-" for a unary operator> TAB <outcome>
// An outcome is n:<Number as String() writes it, -0 for negative zero>, s:<JSON string>, b:<Boolean>,
// i:<BigInt> or E:<the constructor of the error thrown>.
//
//   node tests/fixtures/javascript/semantics/record.mjs > tests/fixtures/javascript/semantics/golden/operators.golden
//
// Each sample is made anew for each operand, so two objects are never the same one. The labels and
// their order are the samples of Polypiler.Tests/Frontends/JavaScript/JsSemanticsTests.cs.

const samples = [
  ["undefined", () => undefined],
  ["null", () => null],
  ["true", () => true],
  ["false", () => false],
  ["0", () => 0],
  ["-0", () => -0],
  ["1", () => 1],
  ["-1.5", () => -1.5],
  ["2**31", () => 2 ** 31],
  ["2**32+1", () => 2 ** 32 + 1],
  ["NaN", () => NaN],
  ["Infinity", () => Infinity],
  ["-Infinity", () => -Infinity],
  ["i32:7", () => 7],
  ["''", () => ""],
  ["'a'", () => "a"],
  ["'b'", () => "b"],
  ["' 12 '", () => " 12 "],
  ["'0x10'", () => "0x10"],
  ["'1e3'", () => "1e3"],
  ["'-0'", () => "-0"],
  ["[]", () => []],
  ["[1,2]", () => [1, 2]],
  ["[null]", () => [null]],
  ["[[1,2],3]", () => [[1, 2], 3]],
  ["{}", () => ({})],
  ["new Box", () => new (class Box {})()],
  ["function", () => function f() { return 1; }],
  ["10n", () => 10n]
];

const binary = [
  ["+", (a, b) => a + b],
  ["-", (a, b) => a - b],
  ["*", (a, b) => a * b],
  ["/", (a, b) => a / b],
  ["%", (a, b) => a % b],
  ["**", (a, b) => a ** b],
  ["&", (a, b) => a & b],
  ["|", (a, b) => a | b],
  ["^", (a, b) => a ^ b],
  ["<<", (a, b) => a << b],
  [">>", (a, b) => a >> b],
  [">>>", (a, b) => a >>> b],
  ["<", (a, b) => a < b],
  ["<=", (a, b) => a <= b],
  [">", (a, b) => a > b],
  [">=", (a, b) => a >= b],
  ["==", (a, b) => a == b],
  ["!=", (a, b) => a != b],
  ["===", (a, b) => a === b],
  ["!==", (a, b) => a !== b]
];

const unary = [
  ["neg", a => -a],
  ["~", a => ~a],
  ["truthy", a => !!a],
  ["ToNumber", a => +a],
  ["ToString", a => `${a}`],
  ["typeof", a => typeof a]
];

function outcome(run) {
  let value;
  try {
    value = run();
  } catch (error) {
    return "E:" + error.constructor.name;
  }
  switch (typeof value) {
    case "number": return Object.is(value, -0) ? "n:-0" : "n:" + String(value);
    case "string": return "s:" + JSON.stringify(value);
    case "boolean": return "b:" + value;
    case "bigint": return "i:" + value;
    default: throw new Error("an outcome of no kind the table knows: " + typeof value);
  }
}

const lines = [];
for (const [op, run] of binary)
  for (const [left, a] of samples)
    for (const [right, b] of samples)
      lines.push(`${op}\t${left}\t${right}\t${outcome(() => run(a(), b()))}`);
for (const [op, run] of unary)
  for (const [label, a] of samples)
    lines.push(`${op}\t${label}\t-\t${outcome(() => run(a()))}`);
process.stdout.write(lines.join("\n") + "\n");
