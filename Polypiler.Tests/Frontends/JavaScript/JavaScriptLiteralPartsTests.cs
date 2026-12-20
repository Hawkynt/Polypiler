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
/// Object literals of different keys at a place that keeps objects of a class (#2406), as an algorithm of
/// the Cipher framework lists test vectors where a few carry <c>rounds</c> or <c>seed</c>: each literal is an
/// object of the class made for its own keys (#1388), the framework's copy of the keys the class lacks
/// works on it, and the place holds objects of the class. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptLiteralPartsTests {

  private const string Source = """
    class TestCase {
      /** @param {uint8[]} input @param {uint8[]} expected */
      constructor(input, expected) { this.input = input; this.expected = expected; }
    }
    class Algorithm {
      constructor() {
        /** @type {TestCase[]} */
        this.tests = [];
      }
    }
    class Sample extends Algorithm {
      constructor() {
        super();
        this.tests = [
          { text: "plain", input: [1, 2], expected: [3] },
          { text: "rounds", input: [4], expected: [5, 6], rounds: 32 },
          { text: "seeded", input: [7], expected: [8], seed: [9, 10] },
          { input: [2], text: "order", expected: [1] },
          { text: "named", input: [3], expected: [4], seed: [5], note: "n" }
        ];
      }
    }
    function convert(test) {
      if (test instanceof TestCase)
        return test;
      const result = new TestCase(test.input, test.expected);
      Object.keys(test).forEach(key => {
        if (!['input', 'expected'].includes(key))
          result[key] = test[key];
      });
      return result;
    }
    export function vector(i) {
      const algorithm = new Sample();
      const tests = algorithm.tests.map(test => convert(test));
      const test = tests[i];
      return test.input[0] * 100 + test.expected[test.expected.length - 1];
    }
    export function count() { return new Sample().tests.length; }
    export function seeded(i) {
      const test = new Sample().tests.map(test => convert(test))[i];
      return test.input.length * 10 + test.expected.length;
    }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("vectors.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  private static double Call(string function, params object[] arguments) {
    var interpreted = Convert.ToDouble(IrInterpreter.Call(_imported.Module!, function, arguments));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, arguments)), Is.EqualTo(interpreted), "C#");
    return interpreted;
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: the vector of the keys most share, one with a number
  /// more, one with bytes more, one of the same keys in another order and one with bytes and a string more,
  /// each converted and read back.
  /// </summary>
  [TestCase(0, 103.0)]
  [TestCase(1, 406.0)]
  [TestCase(2, 708.0)]
  [TestCase(3, 201.0)]
  [TestCase(4, 304.0)]
  public void AVectorOfItsOwnKeys_IsATestCase(double index, double expected) => Assert.That(Call("vector", index), Is.EqualTo(expected));

  /// <summary>Happy path: the place holds every vector, and the keys a vector lacks are no part of its object.</summary>
  [Test]
  public void ThePlace_HoldsEveryVector() {
    Assert.That(Call("count"), Is.EqualTo(5.0));
    Assert.That(Call("seeded", 0.0), Is.EqualTo(21.0));
    Assert.That(Call("seeded", 4.0), Is.EqualTo(11.0));
  }

  /// <summary>Equivalence: literals of different keys that meet no class stay one record whose missing keys read undefined (#2385).</summary>
  [TestCase(0.0, 9.0)]
  [TestCase(1.0, 10.0)]
  public void LiteralsThatMeetNoClass_StayOneRecord(double n, double expected) {
    var result = JavaScriptFrontend.Import("records.mjs", "export function g(n) { const rs = [{ a: 1, b: 2 }, { a: 3 }, { b: 4, a: 5 }]; let s = 0; for (const r of rs) s += r.a; return s + n; }");
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(result.Module!, "g", [n])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Error path: a literal whose keys already met objects of another class cannot be an object of this
  /// one too, and the place that holds both is refused.
  /// </summary>
  [Test]
  public void APartThatMetAnotherClass_IsRefused() {
    var result = JavaScriptFrontend.Import("classes.mjs", """
      class A { constructor() { this.a = 1; } }
      class B { constructor() { this.b = 2; } }
      export function f(n) { const xs = [new A(), { a: 5 }]; const ys = [new B(), { a: 6 }, { a: 7, c: 8 }]; return xs.length + ys.length + n; }
      """);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("hold both B and { a }"));
  }

}
