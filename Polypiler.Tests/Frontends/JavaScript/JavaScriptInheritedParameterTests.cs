using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// An override whose parameters JSDoc does not state takes the types the method it overrides states (#2858), as
/// <c>aead/orange.js</c> overrides <c>CreateInstance(isInverse)</c> of the framework, which states <c>{bool}</c>: a call through the
/// base reaches the override, so both have one signature. The expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JavaScriptInheritedParameterTests {

  private const string Source = """
    export class Algo {
      /** @param {boolean} isInverse @returns {int32} */
      make(isInverse = false) { return isInverse ? 1 : 0; }
      /** @param {int32} n @param {int32} m @returns {int32} */
      pair(n, m) { return n + m; }
    }
    export class Z extends Algo {
      make(isInverse) { if (isInverse === false) return 10; if (isInverse === true) return 11; return 12; }
      pair(n, m) { return n * m; }
    }
    export class Y extends Z {
      make(isInverse) { return isInverse ? 21 : 20; }
    }
    /** @param {int32} k @returns {int32} */
    export function e(k) { const a = new Algo(); const z = new Z(); const y = new Y(); return a.make(k > 0) * 1000 + z.make(k > 1) * 100 + y.make(k > 2) + z.pair(k, 3) * 10000; }
    """;

  private static IrModule Imported(string source) {
    var result = JavaScriptFrontend.Import("m.mjs", source);
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static IrType[] Parameters(IrModule module, string function)
    => [.. module.Functions.Single(candidate => candidate.Name == function).Parameters.Skip(1).Select(parameter => parameter.Type)];

  /// <summary>Happy path and boundaries: a truth value and two integers, over one and two levels of overrides, give node's results.</summary>
  [TestCase(0, 1020)]
  [TestCase(1, 32020)]
  [TestCase(2, 62120)]
  [TestCase(3, 92121)]
  public void AnOverrideStatingNothing_TakesTheTypesOfTheBase(int k, int expected) {
    var module = Imported(Source);
    Assert.That(Convert.ToInt32(IrInterpreter.Call(module, "e", [k])), Is.EqualTo(expected));
    Assert.That(Parameters(module, "Z.make"), Is.EqualTo(new[] { IrType.Bool }));
    Assert.That(Parameters(module, "Y.make"), Is.EqualTo(new[] { IrType.Bool }));
    Assert.That(Parameters(module, "Z.pair"), Is.EqualTo(new[] { IrType.I32, IrType.I32 }));
  }

  /// <summary>Error path: a base whose parameter is destructured states nothing an override could take, and is refused.</summary>
  [Test]
  public void ADestructuredParameterOfTheBase_IsRefused() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      export class A {
        /** @returns {int32} */
        f({ n }) { return n; }
      }
      export class B extends A {
        f(n) { return 1; }
      }
      """);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a destructured parameter"));
  }

  /// <summary>Error path: an override that states a type of its own keeps it.</summary>
  [Test]
  public void AnOverrideStatingAnotherType_KeepsIt() {
    var result = JavaScriptFrontend.Import("m.mjs", """
      export class A {
        /** @param {boolean} b @returns {int32} */
        f(b) { return b ? 1 : 0; }
      }
      export class B extends A {
        /** @param {int32} b @returns {int32} */
        f(b) { return b; }
      }
      """);
    Assert.That(result.Module, Is.Not.Null, string.Join("; ", result.Diagnostics));
    Assert.That(Parameters(result.Module!, "A.f"), Is.EqualTo(new[] { IrType.Bool }));
    Assert.That(Parameters(result.Module!, "B.f"), Is.EqualTo(new[] { IrType.I32 }));
  }

  /// <summary>Equivalence class: an override that states a function keeps its statement, which is no type a base could give it.</summary>
  [Test]
  public void AnOverrideStatingAFunction_KeepsIt() {
    var module = Imported("""
      export class A {
        /** @param {function(number): number} g @returns {number} */
        f(g) { return g(1); }
      }
      export class B extends A {
        /** @param {function(number): number} g @returns {number} */
        f(g) { return g(2) * 10; }
      }
      /** @param {int32} k @returns {number} */
      export function e(k) { /** @type {A} */ let a = new A(); if (k > 0) a = new B(); return a.f(x => x + k); }
      """);
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "e", [0])), Is.EqualTo(1));
    Assert.That(Convert.ToDouble(IrInterpreter.Call(module, "e", [3])), Is.EqualTo(50));
  }

}
