using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// BigInts that nothing bounds are integers of any magnitude, the IR's <c>bigint</c> (#2383): the
/// helpers of the Cipher corpus that state <c>@param {BigInt}</c>, constants past 64 bits, arrays of
/// them and their copies, a BigInt handed to a stated integer the function only gives to
/// <c>BigInt(…)</c>, and one cut where JSDoc states <c>uint64</c>. The expected values are node's on
/// the same source.
/// </summary>
[TestFixture]
public sealed class JavaScriptArbitraryBigIntTests {

  private const string Source = """
    /**
     * @param {BigInt} value
     * @param {int32} positions
     * @returns {BigInt}
     */
    function ShiftLn(value, positions) { return value << BigInt(positions); }
    /** @param {BigInt} a @param {BigInt} b @returns {BigInt} */
    function XorN(a, b) { return a ^ b; }
    /** @param {uint64} v @returns {uint64} */
    function low(v) { return BigInt.asUintN(64, v + 1n); }
    const P = (1n << 255n) - 19n;
    const D = 37095705934669439343138083508754565189542113879843219016388785533085940283555n;
    /** @type {bigint[]} */
    const H = [1n, 2n, 3n, 36893488147419103232n];
    export function shifted(n) { return Number(ShiftLn(BigInt(n | 0), 70) >> 68n); }
    export function wide(n) { return Number(ShiftLn(1n, 8n) + BigInt(n | 0)); }
    export function prime(n) { return Number((D * BigInt(n | 0)) % P % 1000000n); }
    export function copied(n) { const c = H.slice(); c[0] = XorN(c[0], BigInt(n | 0)); return Number(c[0] * 100n + H[0] * 10n + c[2]); }
    export function filled(n) { const c = H.slice(); c.fill(BigInt(n | 0)); return Number(c[0] + c[3] + H[3] % 1000n); }
    export function cut(n) { return Number(low(ShiftLn(BigInt(n | 0), 3)) & 0xFFFFn); }
    export function half(x) { return Number(BigInt(x / 2)); }
    export function counted(n) { let s = 0n; for (let i = 0n; i < BigInt(n | 0); i++) s += i * i; return Number(s); }
    export function over() { return Number(low(ShiftLn(1n, 64))); }
    class G { constructor(s) { this._state = BigInt(s) << 64n; } next() { this._state = (this._state * 6364136223846793005n + 1442695040888963407n) & ((1n << 128n) - 1n); return Number(this._state >> 120n); } }
    export function stepped(n) { const g = new G(n | 0); g.next(); return g.next(); }
    """;

  private static ImportResult _imported = null!;
  private static IrModule _module = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("big.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == Polypiler.Core.DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    _module = _imported.Module!;
    Assert.That(IrVerifier.Verify(_module), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_module, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: a shift past 64 bits and back, a BigInt count handed to
  /// a stated int32, a product modulo a prime of 255 bits, a copy of an array of BigInts, a copy filled with one, a value cut to 64
  /// bits, a step of a BigInt, the 128-bit state a field of a class keeps, at zero, positive and negative arguments.
  /// </summary>
  [TestCase("shifted", 0, 0.0)]
  [TestCase("shifted", 5, 20.0)]
  [TestCase("shifted", -3, -12.0)]
  [TestCase("wide", 0, 256.0)]
  [TestCase("wide", 5, 261.0)]
  [TestCase("prime", 1, 283555.0)]
  [TestCase("prime", 7, 705089.0)]
  [TestCase("copied", 0, 113.0)]
  [TestCase("copied", 6, 713.0)]
  [TestCase("filled", 0, 232.0)]
  [TestCase("filled", 5, 242.0)]
  [TestCase("cut", 5, 41.0)]
  [TestCase("half", 4.0, 2.0)]
  [TestCase("counted", 0, 0.0)]
  [TestCase("counted", 4, 14.0)]
  [TestCase("stepped", 0, 6.0)]
  [TestCase("stepped", 1, 111.0)]
  [TestCase("stepped", 7, 225.0)]
  public void ABigIntWithoutABound_ComputesWhatNodeComputes(string function, object argument, double expected) {
    Assert.That(IrInterpreter.Call(_module, function, [argument]), Is.EqualTo(expected));
    Assert.That(_compiled.Method(function).Invoke(null, [argument]), Is.EqualTo(expected));
  }

  /// <summary>Error path: BigInt of a fraction is the RangeError node throws.</summary>
  [Test]
  public void BigIntOfAFraction_Throws() {
    Assert.That(() => IrInterpreter.Call(_module, "half", [3.0]), Throws.Exception);
    Assert.That(() => _compiled.Method("half").Invoke(null, [3.0]), Throws.Exception);
  }

  /// <summary>
  /// Boundary just outside: a BigInt past 64 bits where JSDoc states uint64 traps where node computes 1, the
  /// deviation the caveat js-stated-integer names.
  /// </summary>
  [Test]
  public void ABigIntPastAStatedUint64_Traps() {
    Assert.That(() => IrInterpreter.Call(_module, "over", []), Throws.InstanceOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.IntegerOverflow));
    Assert.That(_imported.Caveats.Select(caveat => caveat.Id), Does.Contain(JavaScriptFrontend.StatedInteger));
  }

  /// <summary>
  /// Error paths: a BigInt mixed with a Number, a view of an array of BigInts, an absent BigInt in arithmetic and fill of a part of
  /// an array of BigInts stay refused.
  /// </summary>
  [TestCase("let t = 1; export function f() { const x = 1n + t; return 0; }", "'+ on bigint and number' is not supported yet")]
  [TestCase("/** @type {bigint[]} */ const H = [1n]; export function f() { return H.subarray(0).length; }", "'subarray on a plain Array' is not supported yet")]
  [TestCase("export function f(n) { let x = 1n; if (n > 0) x = null; return Number(x + 1n); }", "as a bigint' is not supported yet")]
  [TestCase("export function f(n) { const c = [1n, 2n, BigInt(n)]; c.fill(3n, 1); return Number(c[1] + c[0]); }", "'fill on bigint[]' is not supported yet")]
  public void ABigIntOutsideTheSubset_IsRefused(string source, string message)
    => Assert.That(JavaScriptFrontend.Import("m.mjs", source).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EndsWith(message));

}
