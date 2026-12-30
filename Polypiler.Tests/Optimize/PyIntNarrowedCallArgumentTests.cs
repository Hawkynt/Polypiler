using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// A call whose result O0062 narrows is widened back where it stands (#2629). Where a narrowed local takes it, the call is
/// lowered to the local's width with its arguments rewritten too (#2640): <c>val = q(val)</c> reads the narrowed
/// <c>val</c>, not the one the pass replaced, as the T-table builder of <c>block/kalyna.js</c> does. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class PyIntNarrowedCallArgumentTests {

  private const string Source = """
    function q(v) { return v & 0xFFFFFFFFFFFFFFFFn; }
    function r(v) { return v * 3n + 1n; }
    /** @param {number} n @returns {number} */
    export function f(n) {
      const tab = [];
      for (let b = 0; b < n; b++) { let val = 0n; val = q(val | (BigInt(b) << 61n) | BigInt(b)); tab.push(val); }
      let s = 0n; for (let i = 0; i < tab.length; i++) s = s ^ tab[i]; return Number(s >> 32n) + Number(s & 0xFFn);
    }
    /** @param {number} n @returns {number} */
    export function g(n) { let val = 0n; val = q(val - BigInt(n)); return Number(val >> 32n) + Number(val & 0xFFn); }
    /** @param {number} n @returns {number} */
    export function h(n) { let val = q(BigInt(n)); for (let i = 0; i < 2; i++) val = (q(val << 12n) + 1n) & 0xFFFFFFFFn; return Number(val); }
    /** @param {number} n @returns {number} */
    export function k(n) { let val = BigInt(n); for (let i = 0; i < 50; i++) val = r(val); return Number(val % 1000003n); }
    """;

  private static IrModule Specialized() {
    var imported = JavaScriptFrontend.Import("narrowed.mjs", Source);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", imported.Diagnostics));
    var specialized = PyIntSpecialization.Run(imported.Module!).Module;
    Assert.That(IrVerifier.Verify(specialized), Is.Empty);
    return specialized;
  }

  private static IrType TypeOf(IrModule module, string function, string local)
    => module.Functions.Single(each => each.Name == function).Locals.Single(each => each.Name == local).Type;

  /// <summary>Happy path and boundaries: no element, one, and seven pushed; the narrowed local is the call's argument.</summary>
  [TestCase(0, 0.0)]
  [TestCase(1, 0.0)]
  [TestCase(2, 536870913.0)]
  [TestCase(7, 3758096391.0)]
  public void ACallTheNarrowedLocalTakes_ReadsTheNarrowedLocal(int n, double node) {
    var module = Specialized();
    Assert.That(TypeOf(module, "f", "val"), Is.EqualTo(IrType.U64));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "f", [(double)n])), Is.EqualTo(node));
  }

  /// <summary>Boundaries: 0 - 1 masked is 2^64 - 1, the largest value of the width; 0 - 0 is 0; the local inside an operator of the argument.</summary>
  [TestCase(1, 4294967550.0)]
  [TestCase(0, 0.0)]
  [TestCase(256, 4294967295.0)]
  public void ANarrowedLocalInsideTheArgument_IsRewritten(int n, double node) {
    var module = Specialized();
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "g", [(double)n])), Is.EqualTo(node));
  }

  /// <summary>Equivalence class: the call inside a mask, which the low-bit form lowers.</summary>
  [TestCase(0, 4097.0)]
  [TestCase(1, 16781313.0)]
  [TestCase(3, 50335745.0)]
  public void ACallInsideAMask_IsRewritten(int n, double node) {
    var module = Specialized();
    Assert.That(TypeOf(module, "h", "val"), Is.Not.EqualTo(IrType.BigInt));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "h", [(double)n])), Is.EqualTo(node));
  }

  /// <summary>Error path: a helper whose result nothing bounds leaves the local arbitrary precision, and the value exact.</summary>
  [TestCase(0, 859263.0)]
  [TestCase(2, 296305.0)]
  public void AnUnboundedHelper_KeepsTheLocalExact(int n, double node) {
    var module = Specialized();
    Assert.That(TypeOf(module, "k", "val"), Is.EqualTo(IrType.BigInt));
    Assert.That(System.Convert.ToDouble(IrInterpreter.Call(module, "k", [(double)n])), Is.EqualTo(node));
  }
}
