using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Integer;

/// <summary>
/// A JSDoc integer type is a hint, never a trap JavaScript does not have (#2569): a whole number past 255 stored into a copy
/// of a parameter stated <c>uint8[]</c>, or into a local stated <c>uint8</c>, widens the place to the number. Only under
/// <c>--jsdoc-contracts</c> is the stated type a contract, and the store checked into it (#1416). The expected values are
/// node's on the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptStatedHintTests {

  private const string Source = """
    /**
     * @param {uint8[]} key
     * @param {number} add
     * @returns {number}
     */
    function copied(key, add) { const k = Array.from(key); k[0] = k[0] + add; return k[0] * 1000 + k.length; }
    /**
     * @param {uint8[]} key
     * @param {number} add
     * @returns {number}
     */
    function sliced(key, add) { const k = key.slice(); k[1] = (k[0] + add) | 0; let s = 0; for (const v of k) s += v; return s; }
    /** @param {number} add @returns {number} */
    function local(add) {
      /** @type {uint8} */
      let b = 200;
      b = (b + add) >>> 0;
      return b;
    }
    /** @param {number} x @param {number} add */
    export function viaFrom(x, add) { return copied([x & 255, 1], add); }
    /** @param {number} x @param {number} add */
    export function viaSlice(x, add) { return sliced([x & 255, 1], add); }
    /** @param {number} add */
    export function viaLocal(add) { return local(add); }
    /** @param {number} start @param {number} steps */
    export function stepped(start, steps) {
      /** @type {uint8} */
      let b = start & 255;
      for (let k = 0; k < steps; k++) b++;
      return b;
    }
    """;

  private static ImportResult _hinted = null!;
  private static GeneratedCSharp _compiled = null!;
  private static ImportResult _contracted = null!;
  private static GeneratedCSharp _checked = null!;

  [OneTimeSetUp]
  public static void Import() {
    _hinted = JavaScriptFrontend.Import("hinted.mjs", Source);
    Assert.That(_hinted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _hinted.Diagnostics));
    Assert.That(IrVerifier.Verify(_hinted.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_hinted.Module!, CSharpProfile.Default)[0].Content, false);
    _contracted = JavaScriptFrontend.Import("hinted.mjs", Source, contracts: true);
    Assert.That(_contracted.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _contracted.Diagnostics));
    _checked = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_contracted.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries (255 just inside, 256 just outside, far outside) and equivalence classes (a copy by
  /// <c>Array.from</c>, by <c>slice</c>, a stated local; nothing added): node's numbers, a byte or not.
  /// </summary>
  [TestCase("viaFrom", 100.0, 200.0, 300002.0)]
  [TestCase("viaFrom", 55.0, 200.0, 255002.0)]
  [TestCase("viaFrom", 56.0, 200.0, 256002.0)]
  [TestCase("viaFrom", 0.0, 0.0, 2.0)]
  [TestCase("viaFrom", 255.0, 1.0, 256002.0)]
  [TestCase("viaSlice", 100.0, 200.0, 400.0)]
  [TestCase("viaSlice", 55.0, 200.0, 310.0)]
  [TestCase("viaSlice", 56.0, 200.0, 312.0)]
  [TestCase("viaSlice", 255.0, 0.0, 510.0)]
  [TestCase("viaSlice", 255.0, 1.0, 511.0)]
  public void PastTheStatedByte_WidensTheCopy(string function, double x, double add, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_hinted.Module!, function, [x, add])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method(function).Invoke(null, [x, add])), Is.EqualTo(expected));
  }

  /// <summary>Boundaries of a local stated <c>uint8</c>: 255 just inside, 256 just outside and 1200 far outside are node's.</summary>
  [TestCase(0.0, 200.0)]
  [TestCase(55.0, 255.0)]
  [TestCase(56.0, 256.0)]
  [TestCase(1000.0, 1200.0)]
  public void PastTheStatedLocal_WidensIt(double add, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_hinted.Module!, "viaLocal", [add])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method("viaLocal").Invoke(null, [add])), Is.EqualTo(expected));
  }

  /// <summary>
  /// Boundaries of a stated <c>uint8</c> local that a loop steps (#2569): 255 just inside, 256 just outside, far past it; the
  /// import ends, as the range a step reaches goes on to 2^53 at once rather than one integer a round of the inference.
  /// </summary>
  [TestCase(250.0, 5.0, 255.0)]
  [TestCase(250.0, 6.0, 256.0)]
  [TestCase(0.0, 1000.0, 1000.0)]
  [TestCase(7.0, 0.0, 7.0)]
  public void StatedLocalSteppedPastItsRange_IsNodes(double start, double steps, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_hinted.Module!, "stepped", [start, steps])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_compiled.Method("stepped").Invoke(null, [start, steps])), Is.EqualTo(expected));
  }

  /// <summary>A hint announces no checked store: the module has no js-stated-integer caveat.</summary>
  [Test]
  public void Hint_HasNoStatedIntegerCaveat()
    => Assert.That(_hinted.Caveats.Select(caveat => caveat.Id), Has.No.Member(JavaScriptFrontend.StatedInteger));

  /// <summary>
  /// Under <c>--jsdoc-contracts</c> a value the stated byte holds is node's (255 just inside), and so is one past it in the
  /// copy <c>Array.from</c> makes, a place no JSDoc states.
  /// </summary>
  [TestCase("viaFrom", 55.0, 200.0, 255002.0)]
  [TestCase("viaFrom", 56.0, 200.0, 256002.0)]
  [TestCase("viaSlice", 55.0, 200.0, 310.0)]
  public void InsideTheContract_IsTheValue(string function, double x, double add, double expected) {
    Assert.That(Convert.ToDouble(IrInterpreter.Call(_contracted.Module!, function, [x, add])), Is.EqualTo(expected));
    Assert.That(Convert.ToDouble(_checked.Method(function).Invoke(null, [x, add])), Is.EqualTo(expected));
  }

  /// <summary>Error path: under <c>--jsdoc-contracts</c> the store past the stated byte traps, the deviation js-stated-integer names.</summary>
  [TestCase("viaSlice", 56.0, 200.0)]
  [TestCase("viaSlice", 255.0, 1.0)]
  public void PastTheContract_Traps(string function, double x, double add) {
    Assert.That(_contracted.Caveats.Select(caveat => caveat.Id), Has.Member(JavaScriptFrontend.StatedInteger));
    Assert.That(() => IrInterpreter.Call(_contracted.Module!, function, [x, add]), Throws.TypeOf<IrTrapException>().With.Message.Contains("integer overflow"));
    Assert.That(() => _checked.Method(function).Invoke(null, [x, add]), Throws.InstanceOf<System.Reflection.TargetInvocationException>());
  }

}
