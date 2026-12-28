using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;
using static Polypiler.Tests.Backends.Jvm.JvmWordsTests;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The numbers of BigInt that are shifted to the right where only bits below bit 64 are wanted (#3713). The oracles are the
/// interpreter on the module before the pass, <see cref="BigInteger"/> of .NET, and java.
/// </summary>
[TestFixture]
public sealed class JvmWordShiftsTests {

  /// <summary>Numbers of about 80 bits, each second one negative, and a mask the frontend knows nothing of.</summary>
  private const string Wide = """
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {number} n @returns {bigint} */
    function wide(n) { let z = BigInt(n); z = z * 0x1F3A5C7E9B2D4F60813Dn + 0x9E3779B97F4A7C15F39Cn; return n % 2 === 0 ? z : -z; }

    """;

  /// <summary>Whether <c>z</c>, a number of more than 64 bits, is held in a <c>long</c> in a function with a body.</summary>
  private static bool IsHeld(string body) {
    var words = Same(Script(Wide + $"export function f(n) {{ const z = wide(n); {body} }}"));
    return Of(words, IrType.U64).Contains("f.z");
  }

  /// <summary>Test design 1: the bytes of a number, in a helper that others can call too.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void TheBytesOfANumber_AreTakenFromALong(string profile) {
    string[] numbers = ["0", "255", "18446744073709551615", "18446744073709551616", "-1", "-2", "-18446744073709551617", "1311768467463790320", "340282366920938463463374607431768211455"];
    static long Bytes(BigInteger number) => Enumerable.Range(0, 8).Aggregate(0L, (sum, index) => sum * 7 + (long)(number >> 8 * index & 255));
    static string Expected(string text) => Bytes(BigInteger.Parse(text, CultureInfo.InvariantCulture)) + " " + Bytes(BigInteger.Parse(text, CultureInfo.InvariantCulture) * 3 & ulong.MaxValue);
    var target = JvmProfile.Parse(profile);
    var module = Script("""
      const M = 0xFFFFFFFFFFFFFFFFn;
      /** @param {bigint} v @returns {bigint} */
      function cut(v) { let word = v; word = word & M; return word; }
      /** @param {bigint} x @returns {number} */
      export function bytes(x) { let sum = 0; for (let i = 0; i < 8; i++) sum = sum * 7 + Number((x >> BigInt(8 * i)) & 0xffn); return sum; }
      /** @param {string} text @returns {string} */
      export function f(text) { return bytes(BigInt(text)).toString() + ' ' + bytes(cut(BigInt(text) * 3n)).toString(); }
      """);
    var words = Run(module);
    foreach (var number in numbers)
      Assert.That(Called(words, "f", number), Is.EqualTo(Expected(number)), number);
    Assert.That(Of(words, IrType.U64), Does.Contain("bytes$word.x"));
    Assert.That(words.Functions.Where(function => function.Name.StartsWith("bytes", StringComparison.Ordinal)).SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrBinary>().Where(node => node.Type.IsBigInt), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, target), target),
      $"public class Harness {{ public static void main(String[] args) {{ for (String text : new String[] {{ {string.Join(", ", numbers.Select(number => $"\"{number}\""))} }}) System.out.println(Words.f(text)); }} }}").Split('\n'),
      Is.EqualTo(numbers.Select(Expected)));
  }

  /// <summary>Test design 2: the count and the bits of the mask reach bit 64 at most.</summary>
  [TestCase(0, 63, true)]
  [TestCase(0, 64, true)]
  [TestCase(1, 62, true)]
  [TestCase(1, 63, true)]
  [TestCase(1, 64, false)]
  [TestCase(56, 7, true)]
  [TestCase(56, 8, true)]
  [TestCase(56, 9, false)]
  [TestCase(57, 7, true)]
  [TestCase(57, 8, false)]
  [TestCase(63, 1, true)]
  [TestCase(63, 2, false)]
  public void AMask_WantsItsBits(int count, int bits, bool isHeld)
    => Assert.That(IsHeld($"return ((z >> {count}n) & {(BigInteger.One << bits) - 1}n).toString();"), Is.EqualTo(isHeld));

  /// <summary>A mask of nothing wants nothing, but a word is shifted by 63 at most.</summary>
  [TestCase(63, true)]
  [TestCase(64, false)]
  public void AMaskOfZero_IsOneOfABit(int count, bool isHeld)
    => Assert.That(IsHeld($"let sum = 0n; for (let i = 0n; i < 1n; i++) sum = sum + ((z >> {count}n) & i); return sum.toString();"), Is.EqualTo(isHeld));

  /// <summary>Test design 3: a conversion wants the bits of its type.</summary>
  [TestCase("BigInt.asUintN(32, z >> 31n)", true)]
  [TestCase("BigInt.asUintN(32, z >> 32n)", true)]
  [TestCase("BigInt.asUintN(32, z >> 33n)", false)]
  [TestCase("BigInt.asIntN(32, z >> 32n)", true)]
  [TestCase("BigInt.asIntN(32, z >> 33n)", false)]
  [TestCase("BigInt.asIntN(8, z >> 56n)", true)]
  [TestCase("BigInt.asIntN(8, z >> 57n)", false)]
  [TestCase("BigInt.asUintN(64, z >> 0n)", true)]
  [TestCase("BigInt.asUintN(64, z >> 1n)", false)]
  public void AConversion_WantsTheBitsOfItsType(string value, bool isHeld) => Assert.That(IsHeld($"return ({value}).toString();"), Is.EqualTo(isHeld));

  /// <summary>Test design 4 to 6: what hands the wanted bits on, and masks and counts that are no constants.</summary>
  [TestCase("return (((z >> 8n) + (z >> 40n)) & 0xffffffn).toString();", true)]
  [TestCase("return (((z >> 8n) - (z >> 40n)) & 0xffffffn).toString();", true)]
  [TestCase("return (((z >> 8n) * (z >> 40n)) & 0xffffffn).toString();", true)]
  [TestCase("return (((z >> 8n) ^ (z >> 40n) | (z >> 3n)) & 0xffffffn).toString();", true)]
  [TestCase("return ((~(z >> 8n)) & 0xffn).toString();", true)]
  [TestCase("return ((-(z >> 8n)) & 0xffn).toString();", true)]
  [TestCase("return (((z >> 8n) << 4n) & 0xffn).toString();", true)]
  [TestCase("return ((n > 2 ? z >> 8n : z >> 9n) & 0xffn).toString();", true)]
  [TestCase("return ((0xffn & (z >> 8n)) & 0xfffn).toString();", true)]
  [TestCase("return ((z >> 8n >> 48n) & 0xffn).toString();", true)]
  [TestCase("return ((z >> 8n >> 49n) & 0xffn).toString();", false)]
  [TestCase("return (((z >> 8n) / 3n) & 0xffn).toString();", false)]
  [TestCase("const m = BigInt(n & 15); return ((z >> 60n) & m).toString();", true)]
  [TestCase("const m = BigInt(n & 31); return ((z >> 60n) & m).toString();", false)]
  [TestCase("const m = BigInt((n & 15) - 1); return ((z >> 60n) & m).toString();", false)]
  [TestCase("return (z >> 8n).toString();", false)]
  [TestCase("let sum = 0n; for (let i = 0; i < 8; i++) sum = sum * 3n + ((z >> BigInt(8 * i)) & 0xffn); return sum.toString();", true)]
  [TestCase("let sum = 0n; for (let i = 0; i < 9; i++) sum = sum * 3n + ((z >> BigInt(8 * i)) & 0xffn); return sum.toString();", false)]
  [TestCase("return ((z >> BigInt(n)) & 1n).toString();", false)]
  [TestCase("return (((z >> 8n) & 0xffn) + (z >> 64n)).toString();", false)]
  public void ANumberUnderAMask_IsHeldWhereItsLowBitsAreEnough(string body, bool isHeld) => Assert.That(IsHeld(body), Is.EqualTo(isHeld));

  private static readonly IrLocal _z = new("z", IrType.BigInt);

  /// <summary><c>z &gt;&gt; count</c>, wrapped to a type.</summary>
  private static IrExpr Shifted(IrType type, int count) => new IrConvert(type, new IrBinary(IrBinaryOp.ShiftRight, new IrLocalRef(_z), new IrConst(IrType.I32, count)));

  private static IrBinary Masked(IrExpr value, long mask) => new(IrBinaryOp.And, value, new IrConst(value.Type, mask));

  private static IEnumerable<TestCaseData> Integers() {
    yield return new(Masked(new IrUnary(IrUnaryOp.BitNot, Shifted(IrType.I32, 56)), 255), true);
    yield return new(Masked(new IrUnary(IrUnaryOp.Negate, Shifted(IrType.I32, 57)), 255), false);
    yield return new(Masked(new IrBinary(IrBinaryOp.ShiftRight, Shifted(IrType.I32, 32), new IrConst(IrType.I32, 24)), 255), true);
    yield return new(Masked(new IrBinary(IrBinaryOp.ShiftRight, Shifted(IrType.I32, 32), new IrConst(IrType.I32, 25)), 255), true);
    yield return new(Masked(new IrBinary(IrBinaryOp.ShiftRight, Shifted(IrType.I32, 33), new IrConst(IrType.I32, 23)), 255), true);
    yield return new(Masked(new IrBinary(IrBinaryOp.ShiftRight, Shifted(IrType.I32, 33), new IrConst(IrType.I32, 24)), 255), false);
    yield return new(Masked(new IrBinary(IrBinaryOp.ShiftRightLogical, Shifted(IrType.I64, 40), new IrConst(IrType.I32, 16)), 255), true);
    yield return new(Masked(new IrBinary(IrBinaryOp.ShiftLeft, Shifted(IrType.I64, 56), new IrConst(IrType.I32, 3)), 255), true);
    yield return new(Masked(new IrBinary(IrBinaryOp.Multiply, Shifted(IrType.I64, 40), Shifted(IrType.I64, 41)), 0x7FFFFF), true);
    yield return new(Masked(new IrBinary(IrBinaryOp.Multiply, Shifted(IrType.I64, 40), Shifted(IrType.I64, 41)), 0xFFFFFF), false);
    yield return new(Masked(new IrBinary(IrBinaryOp.AddChecked, new IrConvert(IrType.I64, Masked(Shifted(IrType.I32, 40), 0xFFFF)), Shifted(IrType.I64, 56)), 255), false);
    yield return new(new IrIntrinsic(IrIntrinsicOp.SignExtend, IrType.I64, [Shifted(IrType.I64, 56), new IrConst(IrType.I32, 8)]), true);
    yield return new(new IrIntrinsic(IrIntrinsicOp.SignExtend, IrType.I64, [Shifted(IrType.I64, 56), new IrConst(IrType.I32, 9)]), false);
    yield return new(new IrConvert(IrType.I8, Shifted(IrType.I64, 56)), true);
    yield return new(new IrConvert(IrType.I16, Shifted(IrType.I8, 56)), true);
    yield return new(new IrConvert(IrType.I16, Shifted(IrType.I64, 56)), false);
  }

  /// <summary>Test design 4: the same behind a conversion, where O0062 leaves the operators of an integer.</summary>
  [TestCaseSource(nameof(Integers))]
  public void AnInteger_HandsTheWantedBitsOn(IrExpr value, bool isHeld) {
    var n = new IrLocal("n", IrType.I32);
    var number = new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, new IrConvert(IrType.BigInt, new IrLocalRef(n)), new IrBigConst(BigInteger.Parse("147469937060351618089277", CultureInfo.InvariantCulture))), new IrBigConst(-5));
    var module = new IrModule("Words", [new IrFunction("f", true, value.Type, [n], [_z], new IrBlock([new IrDeclare(_z, number), new IrReturn(value)]))]);
    var words = Run(module);
    foreach (var argument in new[] { 0, 1, -1, 2, 3, -77, 12345, -99999, int.MaxValue, int.MinValue })
      Assert.That(Called(words, "f", argument), Is.EqualTo(Called(module, "f", argument)), $"f({argument})");
    Assert.That(Of(words, IrType.U64).Contains("f.z"), Is.EqualTo(isHeld));
  }

  /// <summary>Of two operands that both have few bits only one is cut to those of the other: what is above them has to meet zeros.</summary>
  [TestCase("return (((z >> 8n) & 0xffn) & ((z >> 16n) & 0xffn)).toString();")]
  [TestCase("return (((z >> 8n) & 0xffn) & ((z >> 16n) & 0xfffn)).toString();")]
  [TestCase("return (((z >> 8n) & 0xfffn) & ((z >> 16n) & 0xffn)).toString();")]
  [TestCase("const a = z & M, b = (z >> 3n) & 0xffffn; return ((a >> 60n) & (b >> 1n)).toString() + ((b >> 1n) & (a >> 60n)).toString();")]
  public void TwoMasks_KeepTheValue(string body) => Assert.That(IsHeld(body), Is.True);

  /// <summary>Test design 8: an internal field, and one that is read whole once.</summary>
  [TestCase("return ((this._state >> 24n) & 0xffn).toString();", true)]
  [TestCase("return ((this._state >> 24n) & 0xffn).toString() + (this._state >> 3n).toString();", false)]
  public void AField_IsReadAsAVariableIs(string body, bool isHeld) {
    var module = Script(Wide + $$"""
      class State {
        /** @param {number} n */
        constructor(n) { this._state = wide(n); }
        /** @returns {string} */
        next() { this._state = this._state * 3n; {{body}} }
      }
      export function f(n) { const state = new State(n); return state.next() + state.next(); }
      """);
    var words = Same(module);
    var field = words.Types.Single(type => type.Name == "State").Fields.Single(candidate => candidate.Name == "_state");
    Assert.That(new JvmWordFields(words).IsHeld(field), Is.EqualTo(isHeld));
  }

  /// <summary>Test design 9: sums of masked shifts drawn at random.</summary>
  [TestCase(0, 40)]
  [TestCase(40, 400, Category = "Slow")]
  public void DrawnShifts_KeepTheirValues(int first, int end) {
    var held = 0;
    for (var seed = first; seed < end; ++seed) {
      var random = new Random(seed);
      held += IsHeld($"const y = wide(n + 1); return ({Drawn(random, 0)} & {(BigInteger.One << random.Next(1, 65)) - random.Next(2)}n).toString();") ? 1 : 0;
    }

    Assert.That(held, Is.GreaterThan(0).And.LessThan(end - first), "the programs are all of one kind");
  }

  private static string Drawn(Random random, int depth) {
    string Inner() => Drawn(random, depth + 1);
    return random.Next(depth > 3 ? 2 : 12) switch {
      0 => "z",
      1 => "y",
      2 or 3 or 4 => $"({Inner()} >> {random.Next(66)}n)",
      5 => $"({Inner()} << {random.Next(66)}n)",
      6 or 7 => $"({Inner()} & {(BigInteger.One << random.Next(1, 70)) - 1}n)",
      8 => $"({Inner()} {"+-*|^&"[random.Next(6)]} {Inner()})",
      9 => $"(~{Inner()})",
      10 => $"(-{Inner()})",
      _ => $"(n > {random.Next(9)} ? {Inner()} : {Inner()})"
    };
  }

}
