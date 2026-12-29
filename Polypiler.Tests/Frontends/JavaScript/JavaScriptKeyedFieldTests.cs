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
/// <c>o[key]</c> of an object of a class and a string key parameter (#2955; ADR 0300): the calls of the file that pass a literal key
/// call a copy named after the key, in which the read is the plain field; a key from outside reads by a dispatch over the object's own
/// fields, <c>undefined</c> for a key that names none, the variant where the fields' kinds differ and their common type, optional,
/// where they agree. A key of the prototype is a TypeError, as a read of a table of strings has it (#2825). The expected values are node's.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class JavaScriptKeyedFieldTests {

  private const string Source = """
    class P {
      constructor(name, a, b) { this.name = name; this.a = a; this.b = b; }
      /** @returns {number} */
      sum() { return this.a + this.b; }
    }
    class Q { constructor(a, b) { this.a = a; this.b = b; } }
    const SETS = [new P('x', 1, 2), new P('y', 3, 4)];
    const PAIRS = [new Q(5, 6), new Q(7, 8)];
    /** @param {int32} n @param {string} field @returns {P|null} */
    function byField(n, field) {
      for (let i = 0; i < SETS.length; i++) {
        const set = SETS[i];
        if (set[field] === n) return set;
      }
      return null;
    }
    /** @returns {number} */
    export function literal() { const f = byField(3, 'a'); const g = byField(4, 'b'); const h = byField(4, 'a'); return (f === null ? -1 : f.sum()) * 100 + (g === null ? -1 : g.sum()) * 10 + (h === null ? -1 : 1); }
    /** @param {int32} n @param {string} field @returns {number} */
    export function outside(n, field) { for (let i = 0; i < SETS.length; i++) if (SETS[i][field] === n) return SETS[i].sum(); return -1; }
    /** @param {int32} at @param {string} field @returns {number} */
    export function same(at, field) { const v = PAIRS[at][field]; return v === undefined ? -1 : v; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("keyed.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static void AssertBoth(string function, object[] arguments, double expected) {
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, arguments)), Is.EqualTo(expected), "interpreter");
    Assert.That(System.Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(expected), "C#");
  }

  /// <summary>Happy path and boundary: two literal keys, one of them at two calls, call two copies; the function itself, which nothing else calls, is gone.</summary>
  [Test]
  public void LiteralKeys_CallACopyPerKey() {
    AssertBoth("literal", [], 769.0);
    var names = _imported.Module!.Functions.Select(function => function.Name).ToList();
    Assert.That(names, Does.Contain("byField_a").And.Contain("byField_b").And.Not.Contain("byField"));
    Assert.That(_imported.Module.Functions.First(function => function.Name == "byField_a").ToString(), Does.Not.Contain("$fieldOf"));
  }

  /// <summary>Equivalence classes: a key from outside naming a number field, another, a string field and none, through the variant.</summary>
  [TestCase(3, "a", 7.0)]
  [TestCase(4, "b", 7.0)]
  [TestCase(1, "name", -1.0)]
  [TestCase(1, "zz", -1.0)]
  public void AKeyFromOutside_ReadsByTheDispatch(int n, string field, double expected) => AssertBoth("outside", [n, field], expected);

  /// <summary>Boundary: fields of one type read as that type or undefined, no variant.</summary>
  [TestCase(0, "a", 5.0)]
  [TestCase(1, "b", 8.0)]
  [TestCase(1, "c", -1.0)]
  public void FieldsOfOneType_ReadAsThatTypeOrUndefined(int at, string field, double expected) {
    AssertBoth("same", [at, field], expected);
    Assert.That(_imported.Module!.Functions.First(function => function.Name.StartsWith("$fieldOfQ", System.StringComparison.Ordinal)).ReturnType.IsOptional, Is.True);
  }

  /// <summary>Error path: a key of the prototype or of a method is a TypeError, not the function JavaScript finds there.</summary>
  [TestCase("toString")]
  [TestCase("__proto__")]
  [TestCase("sum")]
  public void APrototypeKey_Throws(string field)
    => Assert.That(() => _compiled.Method("outside").Invoke(null, [1, field]), Throws.InnerException.TypeOf<System.NullReferenceException>());

  /// <summary>
  /// Boundaries: no copy for a function of two key parameters, one that assigns its key, one whose name a copy would take and one
  /// that reads the key in a function within; a function that a call passes a key that is no literal stays beside its copy.
  /// </summary>
  [TestCase("a", 211313.0)]
  [TestCase("q", 210313.0)]
  public void FunctionsWithoutCopies_ReadByTheDispatch(string other, double expected) {
    var result = JavaScriptFrontend.Import("m.mjs", """
      class P { constructor(a, b) { this.a = a; this.b = b; } }
      const O = new P(1, 2);
      /** @param {string} k @param {string} j @returns {number} */
      function two(k, j) { const x = O[k]; const y = O[j]; return (x === undefined ? 0 : x) + (y === undefined ? 0 : y); }
      /** @param {string} k @returns {number} */
      function moved(k) { k = k + ''; const x = O[k]; return x === undefined ? 0 : x; }
      /** @param {string} k @returns {number} */
      function mixed(k) { const x = O[k]; return x === undefined ? 0 : x; }
      /** @param {string} k @returns {number} */
      function taken(k) { const x = O[k]; return x === undefined ? 0 : x; }
      /** @returns {number} */
      function taken_a() { return 100; }
      /** @param {string} k @returns {number} */
      function nested(k) { const read = () => O[k]; const x = read(); return x === undefined ? 0 : x; }
      /** @param {string} other @returns {number} */
      export function run(other) { return two('a', 'b') + moved('a') * 10 + mixed('b') * 100 + mixed(other) * 1000 + taken('a') * 10000 + taken_a() + nested('b') * 100000; }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(result.Module!.Functions.Select(function => function.Name), Is.SupersetOf(new[] { "two", "moved", "mixed", "mixed_b", "taken", "taken_a", "nested" }));
    Assert.That(result.Module.Functions.Select(function => function.Name), Has.None.EqualTo("two_a").And.None.EqualTo("moved_a").And.None.EqualTo("nested_b"));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module, "run", [other])), Is.EqualTo(expected));
  }

  /// <summary>Equivalence class: a key computed in the function, the first of <c>Object.keys</c>, reads by the dispatch as well.</summary>
  [Test]
  public void AComputedKey_ReadsByTheDispatch() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      class A { constructor() { this.x = 1; } }
      /** @returns {number} */
      export function f() { const a = new A(); const v = a[Object.keys(a)[0]]; return v === undefined ? 0 : v; }
      """);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module!, "f", [])), Is.EqualTo(1.0));
  }

  /// <summary>Error path: fields of kinds no variant holds - an array beside a number - read for their truth are refused by name.</summary>
  [Test]
  public void FieldsNoVariantHolds_AreRefused() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      class R { constructor() { this.a = 1; this.list = [1, 2]; } }
      /** @param {string} field @returns {number} */
      export function f(field) { const r = new R(); return r[field] ? 1 : 0; }
      """);
    Assert.That(result.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Message.Contains("read by a key that is no constant")), Is.True, string.Join("; ", result.Diagnostics));
  }

  private const string Compared = """
    class S {
      constructor(name, size, list) { this.name = name; this.size = size; this.list = list; }
    }
    const ALL = [new S('3', 3, [3]), new S('x', 4, [4])];
    /** @param {int32} n @param {string} field @returns {number} */
    export function viaConst(n, field) {
      for (let i = 0; i < ALL.length; i++) {
        /** @type {int32} */
        const size = ALL[i][field];
        if (size === n) return i;
      }
      return -1;
    }
    /** @param {int32} n @param {string} field @returns {number} */
    export function unequal(n, field) { let c = 0; for (let i = 0; i < ALL.length; i++) if (ALL[i][field] !== n) c++; return c; }
    /** @param {string} n @param {string} field @returns {number} */
    export function byName(n, field) { for (let i = 0; i < ALL.length; i++) if (ALL[i][field] === n) return i; return -1; }
    """;

  /// <summary>
  /// Happy path and equivalence classes (ADR 0300, asymmetric/dilithium.js's <c>const size = set[field]; if (size === length)</c>): a read
  /// that only strict comparisons with values of one kind use, directly or through the const it initialises, reads the fields of that
  /// kind; a field of another kind - the string '3' beside the number 3, an array - equals no such value, as JavaScript has it.
  /// </summary>
  [TestCase("viaConst", 3, "size", 0.0)]
  [TestCase("viaConst", 4, "size", 1.0)]
  [TestCase("viaConst", 3, "name", -1.0)]
  [TestCase("viaConst", 3, "list", -1.0)]
  [TestCase("viaConst", 3, "zz", -1.0)]
  [TestCase("unequal", 3, "size", 1.0)]
  [TestCase("unequal", 3, "name", 2.0)]
  [TestCase("byName", "3", "name", 0.0)]
  [TestCase("byName", "3", "size", -1.0)]
  public void AReadOnlyStrictComparisonsUse_ReadsTheFieldsOfTheComparedKind(string function, object n, string field, double expected) {
    var result = JavaScriptFrontend.Import("m.mjs", Compared);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(result.Module!.Functions.Where(made => made.Name.StartsWith("$fieldOf", System.StringComparison.Ordinal)).Select(made => made.ReturnType.Kind), Has.None.EqualTo(IrTypeKind.Variant));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module, function, [n, field])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Boundaries: a loose comparison, which takes '3' for 3, a const used for more than a comparison, and a comparison with a value
  /// that may be undefined keep the variant.
  /// </summary>
  [TestCase("return ALL[0][field] == n ? 1 : 0;", "name", 1.0)]
  [TestCase("const v = ALL[0][field]; return v === n ? 1 : (v ? 2 : 0);", "name", 2.0)]
  [TestCase("const m = n > 3 ? undefined : n; return ALL[0][field] === m ? 1 : 0;", "size", 1.0)]
  public void AnyOtherUse_KeepsTheVariant(string body, string field, double expected) {
    var result = JavaScriptFrontend.Import("m.mjs", """
      class S { constructor(name, size) { this.name = name; this.size = size; } }
      const ALL = [new S('3', 3)];
      /** @param {int32} n @param {string} field @returns {number} */
      export function f(n, field) { BODY }
      """.Replace("BODY", body, System.StringComparison.Ordinal));
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(result.Module!.Functions.Where(made => made.Name.StartsWith("$fieldOf", System.StringComparison.Ordinal)).Select(made => made.ReturnType.Kind), Has.Some.EqualTo(IrTypeKind.Variant));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(result.Module, "f", [3, field])), Is.EqualTo(expected));
  }

}
