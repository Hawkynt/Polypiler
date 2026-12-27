using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// <see cref="IrIntrinsicOp.ToInt32"/> and <see cref="IrIntrinsicOp.ToUint32"/> on the JVM (#3147): one method of the
/// module without a remainder below 2^63. The oracle is the definition of ECMA-262 §7.1.6 in integers of any size.
/// </summary>
[TestFixture]
public sealed class JvmToInt32Tests {

  private const string Helper = "$to_int32(D)I";

  private static readonly IrLocal _x = L("x", IrType.F64);

  private static IrIntrinsic Signed(IrExpr value) => new(IrIntrinsicOp.ToInt32, IrType.I32, [value]);

  private static IrIntrinsic Unsigned(IrExpr value) => new(IrIntrinsicOp.ToUint32, IrType.U32, [value]);

  private static IrModule Words() => new("Words", [
    Function("Signed", IrType.I32, [_x], new IrReturn(Signed(R(_x)))),
    Function("Unsigned", IrType.U32, [_x], new IrReturn(Unsigned(R(_x))))
  ]);

  private static IrModule Legal(IrModule module, JvmProfile? profile = null, FloatMode mode = FloatMode.Accurate)
    => JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, profile, mode);

  /// <summary>The integer part modulo 2^32, 0 for what is no finite number.</summary>
  private static uint Word(double value)
    => double.IsFinite(value) ? (uint)(new BigInteger(Math.Truncate(value)) & uint.MaxValue) : 0;

  /// <summary>Each limit with the doubles next to it, on both sides of 0, the special values and random bit patterns.</summary>
  private static List<double> Values() {
    var random = new Random(3147);
    double[] limits = [2147483648.0, 4294967296.0, 9007199254740992.0, 9223372036854775808.0, 18446744073709551616.0, Math.Pow(2, 84), 0.5, 1];
    return [
      .. limits.SelectMany(limit => new[] { limit, Math.BitDecrement(limit), Math.BitIncrement(limit) }).SelectMany(value => new[] { value, -value }),
      0, -0.0, double.Epsilon, -double.Epsilon, double.MaxValue, double.MinValue, double.NaN, double.PositiveInfinity, double.NegativeInfinity,
      .. Enumerable.Range(0, 1000).Select(_ => BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue))),
      // Random patterns are seldom near the limits: these have an exponent from -4 to 90.
      .. Enumerable.Range(0, 1000).Select(_ => (random.NextDouble() - 0.5) * Math.Pow(2, random.Next(-4, 90)))
    ];
  }

  /// <summary>Test design 1 to 5.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void EveryNumber_HasTheWordOfEcma262(string profile) {
    var target = JvmProfile.Parse(profile);
    var values = Values();
    Assert.That(values.Select(Word), Has.Some.GreaterThan(int.MaxValue).And.Some.InRange(1u, (uint)int.MaxValue));
    Assert.That(Word(65537.0 * 65537.0), Is.EqualTo(131073));
    Assert.That(JvmEmitter.Check(Words(), target), Is.Empty);
    var printed = RunHarness(JvmEmitter.Emit(Words(), target), $$"""
      public class Harness {
        public static void main(String[] args) {
          var out = new StringBuilder();
          for (String bits : "{{string.Join(' ', values.Append(65537.0 * 65537.0).Select(value => BitConverter.DoubleToInt64Bits(value).ToString("x", CultureInfo.InvariantCulture)))}}".split(" ")) {
            double x = Double.longBitsToDouble(Long.parseUnsignedLong(bits, 16));
            out.append(Words.Signed(x)).append(' ').append(Integer.toUnsignedString(Words.Unsigned(x))).append('\n');
          }
          System.out.print(out);
        }
      }
      """).Split('\n');
    Assert.That(printed, Is.EqualTo(values.Append(65537.0 * 65537.0).Select(value => $"{unchecked((int)Word(value))} {Word(value)}")));
  }

  /// <summary>Test design 8: both operations share one method, which is small enough to be inlined, in both float modes.</summary>
  [TestCase(FloatMode.Accurate)]
  [TestCase(FloatMode.Strict)]
  public void BothOperations_CallOneSmallMethod(FloatMode mode) {
    var module = Legal(Words(), mode: mode);
    Assert.That(module.Functions.Select(function => function.Name), Is.EqualTo(new[] { "Signed", "Unsigned" }));
    var methods = JvmMethodLengths.Of(module);
    Assert.That(methods.Keys, Is.EquivalentTo(new[] { "<init>()V", "Signed(D)I", "Unsigned(D)I", Helper }));
    Assert.That(methods[Helper], Is.EqualTo(23));
  }

  /// <summary>Test design 9.</summary>
  [Test]
  public void AModuleWithoutThem_HasNoSuchMethod()
    => Assert.That(JvmMethodLengths.Of(new("Plain", [Function("Same", IrType.F64, [_x], new IrReturn(R(_x)))])).Keys, Is.EquivalentTo(new[] { "<init>()V", "Same(D)D" }));

  /// <summary>Test design 6 and 7: JavaScript that takes words in a function, a method and a closure, and of a call that counts.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void EveryBody_TakesTheWordOnce(string profile) {
    var imported = JavaScriptFrontend.Import("bodies.mjs", """
      let calls = 0;
      function next(x) { calls++; return x / 2; }
      class Holder {
        constructor(value) { this.value = value; }
        word() { return (this.value * 1.5) | 0; }
      }
      export function plain(x) { return (x * 1.5) | 0; }
      export function method(x) { return new Holder(x).word(); }
      export function closure(x) { const word = y => (y * x) >>> 0; return word(1.5); }
      export function once(x) { const word = next(x) | 0; return word * 10 + calls; }
      """);
    Assert.That(imported.Diagnostics, Is.Empty);
    var target = JvmProfile.Parse(profile);
    var module = Legal(imported.Module! with { Name = "Bodies" }, target);
    Assert.That(JvmEmitter.Check(module, target), Is.Empty);
    // The values are those of node; `>>> 0` gives a u32, whose bits an int holds.
    Assert.That(RunHarness(JvmEmitter.Emit(module, target), """
      public class Harness {
        public static void main(String[] args) {
          System.out.println((long) Bodies.plain(-1) + " " + (long) Bodies.method(-1) + " " + Integer.toUnsignedString(Bodies.closure(-1)) + " " + (long) Bodies.once(-3));
        }
      }
      """), Is.EqualTo("-1 -1 4294967295 -9"));
  }

}
