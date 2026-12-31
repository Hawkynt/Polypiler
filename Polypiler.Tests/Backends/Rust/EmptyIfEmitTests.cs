using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// An empty <c>if</c> over type tests (#4265, compression/bcm.js's <c>if !test.is_test_case_literal() &amp;&amp; test.is_test_case_literal2() {}</c>,
/// clippy's <c>needless_ifs</c>): a type test, a test for null or none and a reference comparison have a result for every operand, so
/// the emitter writes no <c>if</c> for an empty choice on them. A condition that may trap stays.
/// </summary>
[TestFixture]
public sealed class EmptyIfEmitTests {

  private static string Emitted(string body) {
    var module = JavaScriptFrontend.Import("empty.mjs", $$"""
      class A {
        constructor() { /** @type {int32} */ this.v = 1; }
        /** @returns {int32} */
        get g() { if (this.v > 5) throw new Error("big"); return this.v; }
      }
      class B extends A { }
      /** @param {int32} a @param {int32[]} b @returns {int32} */
      export function f(a, b) { /** @type {A} */ let o = new A(); if (a > 0) o = new B(); {{body}} return o.v; }
      """).Module!;
    var optimized = Optimizer.Run(module, new OptimizerOptions()).Module;
    Assert.That(RustCrates.Check(optimized), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(optimized));
  }

  /// <summary>Happy path and equivalence: type tests, a test for null and a reference comparison leave no if.</summary>
  [TestCase("if (!(o instanceof B) && o instanceof A) {}", TestName = "AnEmptyIfOfTypeTests_Goes")]
  [TestCase("if (o === null) {}", TestName = "AnEmptyIfOfANullTest_Goes")]
  [TestCase("if (o === o) {} else {}", TestName = "AnEmptyIfOfAReferenceComparison_Goes")]
  [TestCase("if (!(o instanceof B)) { {} { {} } }", TestName = "AnIfOfEmptyBlocks_Goes")]
  public void AnEmptyIfOfTotalTests_Goes(string body)
    => Assert.That(Emitted(body), Does.Not.Match(@"if [^\n]*\{\}").And.Not.Contain("o.is_b()"));

  /// <summary>Error path: a condition that may trap, an index past the end, stays evaluated.</summary>
  [Test]
  public void AnEmptyIfOfAnIndex_Stays() => Assert.That(Emitted("if (b[a] > 2) {}"), Does.Contain("b[a as usize] > 2"));

  /// <summary>
  /// Error path: a getter, which may throw, stays called, alone and under a type test; a type test counts as trap-free only for
  /// its own node, never for the member read it tests.
  /// </summary>
  [TestCase("if (o.g > 0) {}", TestName = "AnEmptyIfOfAGetter_KeepsTheCall")]
  [TestCase("if (o.g > 0 && o instanceof B) {}", TestName = "AnEmptyIfOfAGetterAndATypeTest_KeepsTheCall")]
  public void AnEmptyIfOfAGetter_KeepsTheCall(string body) => Assert.That(Emitted(body), Does.Contain("a_get_g(&*o) > 0"));

  /// <summary>Equivalence: each of the four tests is a node that never traps; a checked cast is none.</summary>
  [Test]
  public void TheTotalTests_AreTrapFree() {
    var type = new IrClassType("C");
    var reference = new IrLocalRef(new IrLocal("c", IrType.Object(type)));
    var optional = new IrLocalRef(new IrLocal("n", IrType.Optional(IrType.I32)));
    Assert.That(IrPurity.IsTrapFreeNode(new IrTypeTest(reference, IrType.Object(type))), Is.True);
    Assert.That(IrPurity.IsTrapFreeNode(new IrIsNull(reference)), Is.True);
    Assert.That(IrPurity.IsTrapFreeNode(new IrIsNone(optional)), Is.True);
    Assert.That(IrPurity.IsTrapFreeNode(new IrReferenceEquals(reference, reference)), Is.True);
    Assert.That(IrPurity.IsTrapFreeNode(new IrCast(IrType.Object(type), reference)), Is.False);
  }

}
