using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Objects;

/// <summary>
/// A step of a field used as a value is a function of the module per class that declares the field, field, direction and form
/// (#2643): <c>this.buf[this.pos++]</c> in two classes whose fields <c>pos</c> are equal records - the buffers of the variants of
/// <c>hash/skinny-hash.js</c> - gets a function each, and a derived class shares the one of the class it inherits the field
/// from. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptFieldStepClassTests {

  private const string Source = """
    class A {
      constructor() { this.pos = 0; this.buf = [5, 6, 7, 8]; }
      /** @returns {number} */
      next() { return this.buf[this.pos++]; }
    }
    class B {
      constructor() { this.pos = 4; this.buf = [10, 20, 30, 40, 50]; }
      /** @returns {number} */
      back() { return this.buf[--this.pos]; }
      /** @returns {number} */
      next() { return this.buf[this.pos++]; }
      /** @returns {number} */
      skip() { return ++this.pos; }
      /** @returns {number} */
      drop() { return this.pos--; }
    }
    class C extends A {
      /** @returns {number} */
      twice() { this.pos++; return this.next(); }
    }
    /** @param {number} n @returns {number} */
    export function f(n) {
      const a = new A(), b = new B(), c = new C();
      let s = 0;
      for (let i = 0; i < n; i++) s = s * 10 + a.next() + b.back() * 100;
      const t = b.next();
      return s + t * 1000000000 + c.twice() * 1000000 + b.skip() * 10000000 + b.drop() * 100000000;
    }
    """;

  private static IrModule Imported() {
    var imported = JavaScriptFrontend.Import("steps.mjs", Source, null);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: postfix and prefix, increment and decrement, in two classes and a derived
  /// one; no step in the loop, one and three.
  /// </summary>
  [TestCase(0.0, 50666000000.0)]
  [TestCase(1.0, 40556004005.0)]
  [TestCase(3.0, 20336432567.0)]
  public void StepsOfAlikeFieldsOfTwoClasses_RunOnTheirOwnObjects(double n, double node) {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [n])), Is.EqualTo(node));
    Assert.That(System.Convert.ToDouble(compiled.Method("f").Invoke(null, [n])), Is.EqualTo(node));
  }

  /// <summary>Boundary: A has one step function, B one per form it uses, four, and the class derived from A none of its own.</summary>
  [Test]
  public void EachDeclaringClass_HasStepFunctionsOfItsOwn() {
    var steps = Imported().Functions.Where(function => function.Name.StartsWith("$step", System.StringComparison.Ordinal)).ToList();
    Assert.That(steps.Select(step => step.Parameters[0].Type.ToString()), Is.EquivalentTo(new[] { "A", "B", "B", "B", "B" }));
  }

  /// <summary>Error path: a stepped field that is no double stays refused by name.</summary>
  [Test]
  public void AStepOfAFieldThatIsNoDouble_IsRefused()
    => Assert.That(JavaScriptFrontend.Import("steps.mjs", "class A { constructor() { this.s = 'x'; } /** @returns {string} */ next() { return this.s++; } }\n/** @returns {string} */\nexport function f() { return new A().next(); }\n", null)
      .Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Not.Empty);
}
