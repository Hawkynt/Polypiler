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
/// A new list of object literals where a list of the class they derive from is expected (#2791), as the Cipher framework's
/// algorithms build <c>this.tests</c>: asymmetric/mayo.js maps its KAT entries to literals, stream/seal.js concatenates a literal
/// vector onto the list. Each literal is an object of the class made for its keys (#1388); the new list is copied into one of
/// the base class, which nothing else holds. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptDerivedListTests {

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
    class Entry {
      /** @param {string} set @param {uint8[]} msg @param {uint8[]} sm */
      constructor(set, msg, sm) { this.set = set; this.msg = msg; this.sm = sm; }
    }
    class Mapped extends Algorithm {
      constructor(set) {
        super();
        const KAT = [new Entry("a", [1, 2], [3]), new Entry("b", [4], [5, 6]), new Entry("a", [7, 8, 9], [1])];
        this.tests = KAT.filter(entry => entry.set === set).map(entry => ({ text: "kat " + entry.set, input: entry.msg, expected: entry.sm }));
      }
    }
    class Joined extends Algorithm {
      constructor(more) {
        super();
        this.tests = [{ text: "first", input: [1], expected: [2] }];
        if (more)
          this.tests = this.tests.concat([{ text: "second", input: [3, 4], expected: [5], iv: [6] }]);
      }
    }
    function sum(tests) { let s = 0; for (const t of tests) s = s * 10 + t.input.length * 3 + t.expected[0]; return s; }
    export function mapped(i) { return sum(new Mapped(i === 0 ? "a" : i === 1 ? "b" : "c").tests) * 10 + new Mapped(i === 0 ? "a" : i === 1 ? "b" : "c").tests.length; }
    export function joined(i) { return sum(new Joined(i === 1).tests) * 10 + new Joined(i === 1).tests.length; }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("shapes.mjs", Source);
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
  /// Happy path and boundaries: the literals a filtered map makes are the vectors, two of them, one, or none when no entry
  /// matches.
  /// </summary>
  [TestCase(0.0, 1002.0)]
  [TestCase(1.0, 81.0)]
  [TestCase(2.0, 0.0)]
  public void AMapOfLiterals_IsAListOfTheBaseClass(double set, double expected) => Assert.That(Call("mapped", set), Is.EqualTo(expected));

  /// <summary>
  /// Equivalence: a literal of more keys concatenated onto the list joins it after the vector already there, and without it
  /// the list keeps the one.
  /// </summary>
  [TestCase(0.0, 51.0)]
  [TestCase(1.0, 612.0)]
  public void AConcatenatedLiteral_JoinsTheList(double more, double expected) => Assert.That(Call("joined", more), Is.EqualTo(expected));

  /// <summary>
  /// Equivalence: a variable the new list is first stored into is a list of the base class, so a vector pushed through it
  /// is one of the place's, as in node.
  /// </summary>
  [Test]
  public void AListAVariableShares_IsOneList() {
    const string shared = """
      class TestCase { /** @param {uint8[]} input */ constructor(input) { this.input = input; } }
      class Algorithm { constructor() { /** @type {TestCase[]} */ this.tests = []; } }
      class Kept extends Algorithm {
        constructor() {
          super();
          const own = [new TestCase([1])].map(test => ({ text: "x", input: test.input }));
          this.tests = own;
          own.push({ text: "y", input: [2] });
        }
      }
      export function count() { return new Kept().tests.length; }
      """;
    var module = JavaScriptFrontend.Import("kept.mjs", shared).Module!;
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "count", [])), Is.EqualTo(2.0));
  }

  /// <summary>
  /// Error path: a list of a derived class a variable states and writes after handing it over is no new list; a copy would part
  /// what the two places share, so it stays refused by name (#3130).
  /// </summary>
  [Test]
  public void AStatedListOfTheDerivedClass_IsRefusedByName() {
    const string stated = """
      class TestCase { /** @param {uint8[]} input */ constructor(input) { this.input = input; } }
      class Sub extends TestCase { constructor() { super([1]); } }
      class Algorithm { constructor() { /** @type {TestCase[]} */ this.tests = []; } }
      class Kept extends Algorithm {
        constructor() {
          super();
          /** @type {Sub[]} */
          const own = [new Sub()];
          this.tests = own;
          own.push(new Sub());
        }
      }
      export function count() { return new Kept().tests.length; }
      """;
    Assert.That(JavaScriptFrontend.Import("kept.mjs", stated).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.EqualTo("'own, a Sub list another place may hold, where TestCase list is expected' is not supported yet"));
  }

}
