using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A field of both Arrays and typed arrays that <c>Array.isArray</c> tells apart carries the kind of its value (#2792), as the
/// Cipher framework's <c>_processTestVector</c> asks of <c>TestCase.input</c>, which vectors fill with both: the field is a list,
/// and <c>F$isArray</c> beside it says which kind was stored. Every store sets it, every <c>new</c> of a constructor that stores
/// a parameter into the field sets it from the argument. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptKindTagTests {

  private const string Vectors = """
    class TestCase {
      /** @param {uint8[]} input @param {uint8[]} expected */
      constructor(input, expected) { this.input = input; this.expected = expected; }
    }
    class Algorithm { constructor() { /** @type {TestCase[]} */ this.tests = []; } }
    class Sample extends Algorithm {
      constructor() {
        super();
        this.tests = [
          { text: "typed", input: new Uint8Array([1, 2]), expected: [3] },
          { text: "plain", input: [4], expected: [5] },
          new TestCase([6, 7, 8], [9])
        ];
      }
    }
    function process(test) {
      if (!(test instanceof TestCase)) {
        const result = new TestCase(test.input, test.expected);
        return Array.isArray(result.input) ? 1000 + result.input.length : 2000 + result.input.length;
      }
      if (!Array.isArray(test.input)) return -1;
      return test.input.length;
    }
    /** @returns {number} */
    export function run() { let s = 0; for (const t of new Sample().tests) s = s * 10000 + process(t); return s; }
    """;

  private const string Stores = """
    class Box {
      /** @param {uint8[]} data */
      constructor(data) { this.data = data; }
    }
    class Labelled extends Box {
      constructor(name, data) { super(data); this.name = name; }
    }
    class Pair { constructor() { this.left = [0]; } }
    function kind(box) { return Array.isArray(box.data) ? 1 : 2; }
    /** @returns {number} */
    export function run() {
      const a = new Box([1, 2]);
      const b = new Labelled("x", [7, 8, 9]);
      const c = new Box([5]);
      c.data = new Uint8Array(2);
      const d = new Box(new Uint8Array(1));
      d.data = b.data;
      const p = new Pair();
      p.left = a.data;
      const e = new Box(p.left);
      return kind(a) * 10000 + kind(b) * 1000 + kind(c) * 100 + kind(d) * 10 + kind(e) + a.data.length * 100000;
    }
    """;

  private const string Chosen = """
    class TestCase {
      /** @param {uint8[]} input @param {uint8[]} expected */
      constructor(input, expected) { this.input = input; this.expected = expected; }
    }
    class Algorithm { constructor() { /** @type {TestCase[]} */ this.tests = []; } }
    class Sample extends Algorithm {
      constructor() {
        super();
        this.tests = [
          { text: "typed", input: [1], expected: new Uint8Array([3, 4]) },
          { text: "plain", input: [4], expected: [5] },
          { text: "none", input: [6] },
          new TestCase([6, 7, 8], [9])
        ];
      }
    }
    function process(test) {
      if (!(test instanceof TestCase)) {
        const first = test.input;
        const expected = test.expected !== undefined ? test.expected : [];
        const result = new TestCase(first, expected);
        return Array.isArray(result.expected) ? 1000 + result.expected.length : 2000 + result.expected.length;
      }
      if (!Array.isArray(test.expected)) return -1;
      return test.expected.length;
    }
    /** @returns {number} */
    export function run() { let s = 0; for (const t of new Sample().tests) s = s * 10000 + process(t); return s; }
    """;

  /// <summary>
  /// Happy path, boundaries and equivalence: literal vectors of a typed array and of an Array and a TestCase of an Array, each
  /// told apart after the copy into a new TestCase (node gives 200210010003); a constructor of its own and one of a derived
  /// class, a plain store of a typed array, a copy from another object's field and through a field of another class (node
  /// gives 211211); a constant that chooses between a vector's field and an empty Array, as <c>_processTestVector</c> does
  /// for a vector without <c>expected</c>, of the side it takes (#2850, node gives 2002100110000001). The field and its kind are
  /// fields of the class in C#.
  /// </summary>
  [TestCase(Vectors, 200210010003.0)]
  [TestCase(Stores, 211211.0)]
  [TestCase(Chosen, 2002100110000001.0)]
  public void AFieldArrayIsArrayTests_CarriesItsKind(string source, double node) {
    var imported = JavaScriptFrontend.Import("kinds.mjs", source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var module = imported.Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "run", [])), Is.EqualTo(node));
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    Assert.That(text, Does.Contain("public bool ").And.Contain("_isArray;"), text);
    var compiled = GeneratedCSharp.Compile(text, false);
    Assert.That(Convert.ToDouble(compiled.Method("run").Invoke(null, [])), Is.EqualTo(node));
  }

  /// <summary>
  /// The kind of a choice is the one of the side JavaScript took (#2850), whatever happens after the test: a constructor that
  /// changes what the test reads, before or after its store, a store into the field the test reads, a side that is a call which
  /// changes it, and a use inside a block. The values are node's.
  /// </summary>
  [TestCase("const result = new TestCase(first, count < 1 && test.expected !== undefined ? test.expected : []);", 2002100010000001.0)]
  [TestCase("const expected = count < 1 && test.expected !== undefined ? test.expected : []; const result = new TestCase(first, expected);", 2002100010000001.0)]
  [TestCase("const result = new TestCase(first, [1, 2, 3]); result.expected = result.expected.length > 2 && test.expected !== undefined ? test.expected : [];", 2002100110000001.0)]
  [TestCase("const result = new TestCase(first, [1]); result.expected = side < 1 && test.expected !== undefined ? test.expected : bump();", 2002100110020001.0)]
  [TestCase("const result = new TestCase(first, [1]); result.expected = side > 0 && test.expected !== undefined ? test.expected : bump();", 1002100110020001.0)]
  [TestCase("const expected = test.expected !== undefined ? test.expected : []; if (count < 9) { const result = new TestCase(first, expected); return Array.isArray(result.expected) ? 1000 + result.expected.length : 2000 + result.expected.length; } const result = test;", 2002100110000001.0)]
  [TestCase("const expected = test.expected !== undefined ? test.expected : [], more = 1; let other = more; const result = new TestCase(first, expected);", 2002100110000001.0)]
  public void AChoice_StoresTheKindOfTheSideItTook(string body, double node) {
    var imported = JavaScriptFrontend.Import("kinds.mjs", Choosing(body));
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(imported.Module!, "run", [])), Is.EqualTo(node));
  }

  /// <summary>
  /// Error paths (#2850): where something between the choice and its use, or evaluated before the choice in its statement, may
  /// change what the test reads, the store is refused by name rather than given the kind of the other side.
  /// </summary>
  [TestCase("let i = 0; const result = new TestCase(first, i++ < 1 && test.expected !== undefined ? test.expected : []);")]
  [TestCase("let i = 0; const result = new TestCase([i++], i < 2 && test.expected !== undefined ? test.expected : []);")]
  [TestCase("let i = 0; const expected = i < 1 && test.expected !== undefined ? test.expected : []; const result = new TestCase([i++], expected);")]
  [TestCase("let i = 0; const expected = i < 1 && test.expected !== undefined ? test.expected : [], k = i++; const result = new TestCase(first, expected);")]
  [TestCase("let i = 0; const expected = i < 1 && test.expected !== undefined ? test.expected : []; if (i < 1) { i = 1; const result = new TestCase(first, expected); return Array.isArray(result.expected) ? 1 : 2; } const result = test;")]
  [TestCase("let i = 0; const expected = i < 1 && test.expected !== undefined ? test.expected : []; while (i < 2) { const result = new TestCase(first, expected); i++; } const result = test;")]
  [TestCase("const expected = Meter.next < 2 && test.expected !== undefined ? test.expected : []; const result = new TestCase(first, expected);")]
  [TestCase("const meter = new Gauge(); const result = new TestCase(first, meter.next < 2 && test.expected !== undefined ? test.expected : []);")]
  public void AChoiceSomethingMayChangeBeforeItsUse_IsRefusedByName(string body)
    => Assert.That(JavaScriptFrontend.Import("kinds.mjs", Choosing(body)).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.EqualTo("'a value stored into expected, which Array.isArray tests, that may be an Array or a typed array or absent' is not supported yet"));

  /// <summary>The vectors of <see cref="Chosen"/> with another copy into the new TestCase, whose constructor counts its calls.</summary>
  private static string Choosing(string body) {
    const string from = """
          const expected = test.expected !== undefined ? test.expected : [];
          const result = new TestCase(first, expected);
      """;
    var changed = Chosen.ReplaceLineEndings("\n").Replace(from.ReplaceLineEndings("\n"), body, StringComparison.Ordinal)
      .Replace("{ this.input = input; this.expected = expected; }", "{ count++; this.input = input; this.expected = expected; count++; }", StringComparison.Ordinal);
    Assert.That(changed, Does.Contain(body).And.Contain("count++"));
    return "let count = -2;\nlet side = 0;\nfunction bump() { side++; return [1, 2]; }\n"
      + (body.Contains("Meter", StringComparison.Ordinal) ? "class Meter { static calls = 0; static get next() { Meter.calls++; return Meter.calls; } }\n" : "")
      + (body.Contains("Gauge", StringComparison.Ordinal) ? "class Gauge { constructor() { this.calls = 0; } get next() { this.calls++; return this.calls; } }\n" : "")
      + changed;
  }

  /// <summary>
  /// Error paths (#2850): a choice whose kind the test cannot tell again - kept in a variable, followed by a store before the
  /// use, or chosen by a call - stays refused by name.
  /// </summary>
  [TestCase("const expected = ", "let expected = ")]
  [TestCase("    const result = new TestCase(first, expected);", "    test.expected = [1];\n    const result = new TestCase(first, expected);")]
  [TestCase("test.expected !== undefined ? test.expected : []", "Array.isArray(test.input) ? test.expected : []")]
  public void AChoiceItsKindCannotBeToldAgain_IsRefusedByName(string from, string to) {
    var changed = Chosen.Replace(from, to, StringComparison.Ordinal);
    Assert.That(changed, Is.Not.EqualTo(Chosen));
    Assert.That(JavaScriptFrontend.Import("kinds.mjs", changed).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.EqualTo("'a value stored into expected, which Array.isArray tests, that may be an Array or a typed array or absent' is not supported yet"));
  }

  private const string Prelude = """
    class Box { /** @param {uint8[]} data */ constructor(data) { this.data = data; } }
    function kind(box) { return Array.isArray(box.data) ? 1 : 2; }
    """;

  /// <summary>Error paths: what says no kind of the value it tests or stores stays refused by name.</summary>
  [TestCase("export function run() { const b = new Box(new Uint8Array(1)); const c = new Box([1]); const x = b.data; return Array.isArray(x) ? 1 : kind(b) + kind(c); }",
    "'Array.isArray of a value that is an Array or a typed array' is not supported yet")]
  [TestCase("class Sub extends Box { constructor() { super(new Uint8Array(2)); } } export function run() { const b = new Box([1]); return kind(new Sub()) + kind(b); }",
    "'a call of the constructor of the base class that passes data, which Array.isArray tests, other than a parameter' is not supported yet")]
  [TestCase("export function run(n) { const b = new Box([1]); const x = n > 0 ? new Uint8Array(1) : [2]; b.data = x; return kind(b); }",
    "'a value stored into data, which Array.isArray tests, that may be an Array or a typed array or absent' is not supported yet")]
  [TestCase("class Probe { constructor(d) { this.d = d; this.k = Array.isArray(this.d) ? 1 : 2; } } export function run() { const p = new Probe([1]); return p.k + new Probe(new Uint8Array(1)).k + kind(new Box([1])); }",
    "'Array.isArray of a field of an Array or a typed array in a constructor' is not supported yet")]
  public void AKindNothingSays_IsRefusedByName(string body, string message)
    => Assert.That(JavaScriptFrontend.Import("kinds.mjs", Prelude + body).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo(message));

}
