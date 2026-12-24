using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// <c>Class.NAME = value</c> at the top level after an ECMAScript 2015 class (#2807): a static field of the class, as a
/// constructor function already took one, or a static method when the value is a function expression. The expected values are
/// node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptClassStaticAssignmentTests {

  private const string Source = """
    const TABLE = [1, 2, 3];
    const SBOX = [7, 9];
    export class Box {
      constructor() { this.n = 0; }
      /** @returns {number} */
      sum() {
        let s = 0;
        for (const v of Box.T) s += v;
        return s + this.n + Box.twice(2) + Box.SIZE;
      }
    }
    Box.T = TABLE;
    Box.SIZE = 16;
    Box.twice = function (x) { return x * 2; };
    Box.UNREAD = SBOX;
    /** @returns {number} */
    export function main() { return new Box().sum(); }
    /** @returns {int32} */
    export function len() { return Box.T.length; }
    /** @returns {boolean} */
    export function shared() { return Box.T === TABLE; }

    """;

  private static readonly Lazy<ImportResult> _imported = new(() => JavaScriptFrontend.Import("m.mjs", Source));

  private static IrModule Module {
    get {
      Assert.That(_imported.Value.Module, Is.Not.Null, string.Join("; ", _imported.Value.Diagnostics));
      Assert.That(IrVerifier.Verify(_imported.Value.Module!), Is.Empty);
      return _imported.Value.Module!;
    }
  }

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.Compile(LegalizedCSharp.Emit(Module, CSharpProfile.Default)[0].Content, false));

  private static void AssertOutcome(string function, string expected) {
    Assert.That(PrototypeFixture.InterpretedOutcome(Module, new PrototypeCall(function, [])), Is.EqualTo(expected), "interpreted");
    Assert.That(PrototypeFixture.InvokedOutcome(_compiled.Value.Method(function), new PrototypeCall(function, [])), Is.EqualTo(expected), "C#");
  }

  /// <summary>Happy path: a table, a number and a function the top level gives the class, read inside a method.</summary>
  [Test]
  public void TheAssignedStatics_AreReadInAMethod() => AssertOutcome("main", "26");

  /// <summary>Equivalence classes: a static read from a module function, and the table it holds is the very Array assigned.</summary>
  [TestCase("len", "3")]
  [TestCase("shared", "true")]
  public void TheAssignedStatic_IsTheModulesValue(string function, string expected) => AssertOutcome(function, expected);

  /// <summary>Error paths: name and length of a class are not writable, which strict code reports as a TypeError.</summary>
  [TestCase("name", "\"x\"")]
  [TestCase("length", "3")]
  public void AnOwnPropertyOfEveryClass_IsRefused(string member, string value) {
    var imported = JavaScriptFrontend.Import("m.mjs", $"export class A {{}}\nA.{member} = {value};\nexport function f() {{ return A.{member}; }}");
    Assert.That(imported.Module, Is.Null);
    Assert.That(imported.Diagnostics, Has.Some.Matches<Diagnostic>(diagnostic => diagnostic.Message.Contains("A")));
  }

  /// <summary>Error path: a static method the class body declares, which the top level replaces with a number, stays refused.</summary>
  [Test]
  public void AStaticMethodReplaced_IsRefused() {
    var imported = JavaScriptFrontend.Import("m.mjs", "export class A { static T() { return 1; } }\nA.T = 2;\nexport function f() { return A.T; }");
    Assert.That(imported.Diagnostics, Has.Some.Matches<Diagnostic>(diagnostic => diagnostic.Message.Contains("A.T")));
  }

  /// <summary>Just outside: a static the class body declares already is not a new field but a store when the module loads.</summary>
  [Test]
  public void AStaticTheBodyDeclares_IsStoredWhenTheModuleLoads() {
    var imported = JavaScriptFrontend.Import("m.mjs", "export class A { static T = 1; }\nA.T = 2;\n/** @returns {int32} */\nexport function f() { return A.T; }");
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    Assert.That(PrototypeFixture.InterpretedOutcome(imported.Module!, new PrototypeCall("f", [])), Is.EqualTo("2"));
  }
}
