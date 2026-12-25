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
/// A local list of a derived class the function fills and then hands over where a list of the base class is expected (#3130), as
/// asymmetric/cross.js's constructor fills <c>tests</c> with <c>CrossTestCase</c>s and stores it in <c>this.tests</c> of
/// <c>TestCase[]</c>: the local is used no more, so the copy typed as the base class is the one list left. A list another place
/// may hold stays refused by name. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptMovedDerivedListTests {

  private const string Source = """
    class TestCase {
      /** @param {uint8[]} input */
      constructor(input) { this.input = input; }
      /** @returns {int32} */
      size() { return this.input.length; }
    }
    class Algorithm { constructor() { /** @type {TestCase[]} */ this.tests = []; } }
    class Signed extends TestCase {
      /** @param {uint8[]} input @param {boolean} ok */
      constructor(input, ok) { super(input); this.ok = ok; }
    }
    class Filled extends Algorithm {
      /** @param {int32} n */
      constructor(n) {
        super();
        /** @type {Signed[]} */
        const tests = [];
        for (let i = 0; i < n; ++i) {
          tests.push(new Signed([i, i + 1], true));
          if (tests.length > 2) tests.push(new Signed([i], false));
        }
        if (n > 0 && tests[0].ok) tests[0] = new Signed([1, 2, 3], false);
        this.tests = tests;
      }
    }
    class Looped extends Algorithm {
      /** @param {int32} n */
      constructor(n) {
        super();
        for (let k = 0; k < n; ++k) {
          /** @type {Signed[]} */
          const tests = [];
          for (let j = 0; j <= k; ++j) tests.push(new Signed([j], true));
          this.tests = tests;
        }
      }
    }
    /** @param {TestCase[]} tests @returns {int32} */
    function total(tests) { let s = 0; for (const t of tests) s = s * 10 + t.size(); return s; }
    /** @param {int32} n @returns {TestCase[]} */
    function made(n) {
      /** @type {Signed[]} */
      const list = [];
      for (let i = 0; i < n; ++i) list.push(new Signed([i, i], true));
      return list;
    }
    /** @param {int32} n @returns {int32} */
    export function filled(n) { const a = new Filled(n); return total(a.tests) * 10 + a.tests.length; }
    /** @param {int32} n @returns {int32} */
    export function handed(n) {
      /** @type {Signed[]} */
      const list = [];
      for (let i = 0; i < n; ++i) list.push(new Signed([i], true));
      return total(list);
    }
    /** @param {int32} n @returns {int32} */
    export function returned(n) { return total(made(n)) * 10 + made(n).length; }
    /** @param {int32} n @returns {int32} */
    export function looped(n) { return new Looped(n).tests.length; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("moved.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static double Call(string function, int n) {
    var interpreted = Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, [n]));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [n])), Is.EqualTo(interpreted), "C#");
    return interpreted;
  }

  /// <summary>
  /// Happy path and boundaries: a field of the base class's list takes the local the constructor fills by pushes, also under a
  /// test of its length, and an element replaced before the hand-over; empty, one, two and four rounds.
  /// </summary>
  [TestCase(0, 0)]
  [TestCase(1, 31)]
  [TestCase(2, 322)]
  [TestCase(4, 3221216)]
  public void AFilledLocal_StoredInAFieldOfTheBaseClass(int n, int node) => Assert.That(Call("filled", n), Is.EqualTo(node));

  /// <summary>Equivalence: the local handed as an argument of the base class's list, and returned as one.</summary>
  [TestCase("handed", 0, 0)]
  [TestCase("handed", 2, 11)]
  [TestCase("handed", 4, 1111)]
  [TestCase("returned", 0, 0)]
  [TestCase("returned", 2, 222)]
  [TestCase("returned", 4, 22224)]
  public void AFilledLocal_HandedOrReturned(string function, int n, int node) => Assert.That(Call(function, n), Is.EqualTo(node));

  /// <summary>Boundary: a local declared inside the loop that hands it over is a new list every round.</summary>
  [TestCase(0, 0)]
  [TestCase(1, 1)]
  [TestCase(4, 4)]
  public void ALocalMadeInTheLoopThatHandsItOver(int n, int node) => Assert.That(Call("looped", n), Is.EqualTo(node));

  private const string Classes = """
    class TestCase { /** @param {uint8[]} input */ constructor(input) { this.input = input; } }
    class Signed extends TestCase { constructor() { super([1]); } }
    class Algorithm { constructor() { /** @type {TestCase[]} */ this.tests = []; } }

    """;

  /// <summary>
  /// Error paths: a list a push or an element store after the hand-over, a caller, a loop around the hand-over or another field
  /// still holds would part from the copy, so it is refused naming the place it is in. (A function inside that pushes onto it is
  /// inlined, and the local then is the base class's list itself, #1360.)
  /// </summary>
  [TestCase("/** @type {Signed[]} */ const tests = []; tests.push(new Signed()); this.tests = tests; tests.push(new Signed());", "tests")]
  [TestCase("/** @type {Signed[]} */ const tests = []; tests.push(new Signed()); this.tests = tests; tests[0] = new Signed();", "tests")]
  [TestCase("/** @type {Signed[]} */ const tests = []; for (let k = 0; k < 2; ++k) { tests.push(new Signed()); this.tests = tests; }", "tests")]
  [TestCase("/** @type {Signed[]} */ this.signed = [new Signed()]; this.tests = this.signed;", "signed")]
  public void AListAnotherPlaceMayHold_IsRefusedByName(string body, string name) {
    var source = Classes + "class Kept extends Algorithm { constructor() { super(); " + body + " } }\nexport function count() { return new Kept().tests.length; }";
    Assert.That(JavaScriptFrontend.Import("kept.mjs", source).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.EqualTo($"'{name}, a Signed list another place may hold, where TestCase list is expected' is not supported yet"));
  }

  /// <summary>Error path: a parameter is the caller's list.</summary>
  [Test]
  public void AParameter_IsRefusedByName() {
    var source = Classes + "class Kept extends Algorithm { /** @param {Signed[]} given */ constructor(given) { super(); this.tests = given; } }\nexport function count() { return new Kept([new Signed()]).tests.length; }";
    Assert.That(JavaScriptFrontend.Import("kept.mjs", source).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.EqualTo("'given, a Signed list another place may hold, where TestCase list is expected' is not supported yet"));
  }

}
