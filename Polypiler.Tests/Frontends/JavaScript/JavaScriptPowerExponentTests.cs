using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A power of 2 to a whole exponent (#3401): <c>Math.pow(2, bitPos % 8)</c> of cross.js's Pack, whose product may pass 2^53, computes
/// the remainder of the double as before and converts only its result, so that the power is <c>ScaleB(1, n)</c> and not the exponential.
/// </summary>
[TestFixture]
public sealed class JavaScriptPowerExponentTests {

  private const string Source = """
    /** @param {int32} i @param {int32} bits */
    export function packed(i, bits) { const bitPos = i * bits; return Math.pow(2, bitPos % 8); }
    /** @param {int32} i @param {int32} bits */
    export function raised(i, bits) { const bitPos = i * bits; return 2 ** (bitPos % 8); }
    /** @param {int32} i @param {int32} m */
    export function modulo(i, m) { const bitPos = i * 3; return Math.pow(2, bitPos % m); }
    /** @param {int32} i @param {int32} bits */
    export function wide(i, bits) { return Math.pow(2, i * bits); }
    /** @param {int32} i */
    export function halved(i) { return Math.pow(2, i / 2); }
    /** @param {int32} i */
    export function inside(i) { return Math.pow(2, (i * 2) % 2147483648); }
    /** @param {int32} i */
    export function outside(i) { return Math.pow(2, (i * 2) % 4294967296); }
    /** @param {int32} i @param {int32} bits */
    export function based(i, bits) { const bitPos = i * bits; return Math.pow(3, bitPos % 8); }
    /** @param {int32} i @param {int32} n */
    export function squared(i, n) { let p = i; for (let k = 0; k < n; ++k) p = p * p; return Math.pow(2, p % 8); }
    /** @param {int32} i @param {int32} n */
    export function difference(i, n) { let p = i; for (let k = 0; k < n; ++k) p = p * p; const d = p - p; return 2 ** Math.max(0, Math.min(7, d)); }
    /** @param {int32} i @param {int32} at */
    export function bytes(i, at) { const t = new Uint8Array([1, 2, 3]); return 2 ** ((t[at] * i) % 8); }
    /** @param {int32} i @param {int32} at */
    export function held(i, at) { const t = new Int32Array([1, 2, 3]); const v = t[at] * i; return Math.pow(2, v % 8); }
    /** @param {int32} i @param {int32} at */
    export function listed(i, at) { const t = [1, 2, 3]; return Math.pow(2, (t[at] * i) % 8); }
    /** @param {int32} i */
    export function chained(i) { const a = i * i; const b = a * a; const c = b * b; const d = c * c; return Math.pow(2, (d - 1) % 8); }
    /** @param {int32} i */
    export function overlong(i) { const a = i * i; const b = a * a; const c = b * b; const d = c * c; const e = d * d; return Math.pow(2, e % 8); }
    /** @param {int32} i */
    export function assigned(i) { let a = i * i; a = a * a; return Math.pow(2, a % 8); }
    /** @param {int32} i */
    export function unproven(i) { const a = i % 0.5; const b = i * Infinity; const c = i % 0; const d = i * 0; return [2 ** a, 2 ** b, 2 ** c, 2 ** d].join(); }
    """;

  private static readonly Lazy<IrModule> _module = new(() => JavaScriptFrontend.Import("power.mjs", Source).Module!);

  private static readonly Lazy<IrModule> _legalized = new(() => PerlEmitter.Legalize(_module.Value, () => PrecomputedImplementations.Module));

  // Perl has none of the three natively: each is a call of its portable implementation.
  private static List<string> Called(string function)
    => [.. IrTree.Nodes(_legalized.Value.Functions.Single(candidate => candidate.Name == function).Body).OfType<IrCall>().Select(call => call.Function)];

  private static bool Scales(string function)
    => Called(function) is var called && called.Exists(name => name.Contains("ScaleB", StringComparison.Ordinal))
      && !called.Exists(name => name.Contains("Exp2", StringComparison.Ordinal) || name.Contains("Pow", StringComparison.Ordinal));

  [TestCase("packed")]
  [TestCase("raised")]
  [TestCase("inside")]
  [TestCase("chained")]
  public void APowerOfTwoToAWholeExponentInsideTheInt32_IsScaleB(string function)
    => Assert.That(Scales(function), Is.True, function);

  // A remainder that may be NaN (a divisor of 0), a range past the int32, by one bit, a fraction, another base: the double.
  [TestCase("modulo")]
  [TestCase("wide")]
  [TestCase("halved")]
  [TestCase("outside")]
  [TestCase("based")]
  [TestCase("squared")]
  [TestCase("difference")]
  [TestCase("bytes")]
  [TestCase("held")]
  [TestCase("listed")]
  [TestCase("overlong")]
  [TestCase("assigned")]
  public void AnyOtherPower_StaysTheDoubles(string function)
    => Assert.That(Scales(function), Is.False, function);

  // As node gives them: (2^31-1)^2 rounds to a multiple of 8, so its remainder is 0, where the exact product's is 1; -8 % 8 and
  // -2^31 * (2^31-1) % 8 are -0; the bounds 7 and -7.
  [TestCase(2147483647, 2147483647, 1.0)]
  [TestCase(-1, 8, 1.0)]
  [TestCase(-2147483648, 2147483647, 1.0)]
  [TestCase(7, 1, 128.0)]
  [TestCase(-7, 1, 0.0078125)]
  [TestCase(3, 5, 128.0)]
  public void ThePower_IsNodes(int i, int bits, double expected) {
    foreach (var function in new[] { "packed", "raised" }) {
      Assert.That(IrInterpreter.Call(_module.Value, function, [i, bits]), Is.EqualTo(expected), function);
      Assert.That(IrInterpreter.Call(_legalized.Value, function, [i, bits]), Is.EqualTo(expected), function);
    }
  }

  // Products of constants are proven finite below 2^1023: 32 factors of 32 bits are not; a variable that is assigned proves nothing.
  [TestCase("chained", 3, 1.0)]
  [TestCase("chained", 2147483647, 1.0)]
  [TestCase("overlong", 3, 2.0)]
  [TestCase("assigned", 3, 2.0)]
  public void ThePowerOfAProductOfConstants_IsNodes(string function, int i, double expected) {
    Assert.That(IrInterpreter.Call(_module.Value, function, [i]), Is.EqualTo(expected));
    Assert.That(IrInterpreter.Call(_legalized.Value, function, [i]), Is.EqualTo(expected));
  }

  [TestCase(3, "1,Infinity,NaN,1")]
  [TestCase(0, "1,NaN,NaN,1")]
  public void ThePowerOfConstantsThatProveNothing_IsNodes(int i, string expected)
    => Assert.That(IrInterpreter.Call(_module.Value, "unproven", [i])?.ToString(), Is.EqualTo(expected));

  // A product a loop grows to infinity has the remainder NaN, infinity less itself is a NaN, and so is a number of the undefined
  // read past the end of an array: the power is a NaN, never the 1 of a NaN made an integer.
  [TestCase("squared", 3, 1, 2.0)]
  [TestCase("squared", 3, 20, double.NaN)]
  [TestCase("difference", 3, 1, 1.0)]
  [TestCase("difference", 3, 20, double.NaN)]
  [TestCase("bytes", 3, 1, 64.0)]
  [TestCase("bytes", 3, 9, double.NaN)]
  [TestCase("held", 3, 1, 64.0)]
  [TestCase("held", 3, 9, double.NaN)]
  [TestCase("listed", 3, 1, 64.0)]
  [TestCase("listed", 3, 9, double.NaN)]
  public void ThePowerOfANaN_IsANaN(string function, int i, int second, double expected) {
    Assert.That(IrInterpreter.Call(_module.Value, function, [i, second]), Is.EqualTo(expected));
    Assert.That(IrInterpreter.Call(_legalized.Value, function, [i, second]), Is.EqualTo(expected));
  }

  // The edges of the int32 inside it: 2^(2^31 - 2) is infinity, 2^-(2^31 - 2) is 0, as ScaleB rounds them; -2^31 % 2^31 is -0.
  [TestCase(1073741823, double.PositiveInfinity)]
  [TestCase(-1073741823, 0.0)]
  [TestCase(-1073741824, 1.0)]
  [TestCase(0, 1.0)]
  public void ThePowerAtTheEdges_IsNodes(int i, double expected) {
    Assert.That(IrInterpreter.Call(_module.Value, "inside", [i]), Is.EqualTo(expected));
    Assert.That(IrInterpreter.Call(_legalized.Value, "inside", [i]), Is.EqualTo(expected));
  }

}
