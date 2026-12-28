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
/// The value of an assignment of BigInt that is used where it stands, as in <c>rot(b, 7n, a += b)</c> (#3723). The oracles
/// are the interpreter on the module before the pass, <c>ulong</c> and <see cref="BigInteger"/> of .NET, and java.
/// </summary>
[TestFixture]
public sealed class JvmWordAssignmentsTests {

  private const string Mixer = """
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} x @param {number} n @param {bigint} y @returns {bigint} */
    ROT rot(x, n, y) { const cut = x & M; return (((cut << BigInt(n)) | (cut >> BigInt(64 - n))) & M) ^ (y & M); }
    /** @param {bigint} seed @returns {bigint} */
    function mix(seed) {
      let a = seed & M, b = (seed ^ 0x9E3779B97F4A7C15n) & M;
      for (let i = 0; i < 4; i++) { b = rot(b, 46, a += b); b = rot(b, 36, a += b); }
      return (a & M) ^ b;
    }
    /** @param {string} text @returns {string} */
    export function f(text) { return mix(BigInt(text)).toString(); }
    """;

  /// <summary>A number of about 80 bits, each second one negative.</summary>
  private const string Wide = """
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {number} n @returns {bigint} */
    function wide(n) { let z = BigInt(n); z = z * 0x1F3A5C7E9B2D4F60813Dn + 0x9E3779B97F4A7C15F39Cn; return n % 2 === 0 ? z : -z; }

    """;

  private static ulong Mix(ulong seed) {
    static ulong Rot(ulong x, int n, ulong y) => BitOperations.RotateLeft(x, n) ^ y;
    var (a, b) = (seed, seed ^ 0x9E3779B97F4A7C15);
    for (var i = 0; i < 4; ++i) {
      a = unchecked(a + b);
      b = Rot(b, 46, a);
      a = unchecked(a + b);
      b = Rot(b, 36, a);
    }

    return a ^ b;
  }

  /// <summary>Whether <c>z</c>, a number of more than 64 bits, is held in a <c>long</c> in a function with a body.</summary>
  private static bool IsHeld(string body) => Of(Same(Script(Wide + $"export function f(n) {{ let z = wide(n); {body} }}")), IrType.U64).Contains("f.z");

  /// <summary>Test design 1: the rounds of a mixer whose sums are arguments, also of a function others can call too.</summary>
  [Test, Combinatorial]
  public void AMixer_AddsInALong([ValueSource(typeof(JvmProfile), nameof(JvmProfile.Names))] string profile, [Values("function", "export function")] string kind) {
    string[] seeds = [.. Enumerable.Range(0, 200).Select(seed => unchecked((ulong)seed * 0xD1342543DE82EF95).ToString(CultureInfo.InvariantCulture)), "18446744073709551615"];
    var target = JvmProfile.Parse(profile);
    var module = Script(Mixer.Replace("ROT", kind, StringComparison.Ordinal));
    var words = Run(module);
    foreach (var seed in seeds.TakeLast(5))
      Assert.That(Called(words, "f", seed), Is.EqualTo(Called(module, "f", seed)), seed);
    Assert.That(Of(words, IrType.U64), Is.SupersetOf(new[] { "mix.a", "mix.b" }));
    Assert.That(words.Functions.Where(function => function.Name is "mix" or "rot$word" || function is { Name: "rot", IsPublic: false }).SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrBinary>().Where(node => node.Type.IsBigInt), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, target), target),
      $"public class Harness {{ public static void main(String[] args) {{ for (String seed : new String[] {{ {string.Join(", ", seeds.Select(seed => $"\"{seed}\""))} }}) System.out.println(Words.f(seed)); }} }}").Split('\n'),
      Is.EqualTo(seeds.Select(seed => Mix(ulong.Parse(seed, CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture))));
  }

  /// <summary>Test design 2: a sum on both sides of 2^64, under a mask and read whole.</summary>
  [TestCase("18446744073709551614")]
  [TestCase("18446744073709551615")]
  [TestCase("18446744073709551616")]
  public void ASumAroundTheLastWord_KeepsItsValue(string text) {
    var number = BigInteger.Parse(text, CultureInfo.InvariantCulture) + 1;
    foreach (var (read, expected, isHeld) in new[] { ("((z += 1n) & M)", number & ulong.MaxValue, true), ("(z += 1n)", number, false) }) {
      var module = Script($"const M = 0xFFFFFFFFFFFFFFFFn;\n/** @param {{string}} text @returns {{string}} */\nexport function f(text) {{ let z = BigInt(text); const read = {read}; return read.toString(); }}");
      var words = Run(module);
      Assert.That(Called(words, "f", text), Is.EqualTo(expected.ToString(CultureInfo.InvariantCulture)), read);
      Assert.That(Of(words, IrType.U64).Contains("f.z"), Is.EqualTo(isHeld), read);
    }
  }

  /// <summary>Test design 3 to 5: what reads the value of an assignment.</summary>
  [TestCase("return ((z += 3n) & M).toString();", true)]
  [TestCase("return ((z *= 3n) & 0xffn).toString() + (z & M).toString();", true)]
  [TestCase("return BigInt.asUintN(32, z -= 5n).toString();", true)]
  [TestCase("return BigInt.asIntN(64, z ^= 5n).toString();", true)]
  [TestCase("return ((5n * (z += 3n) - (z += 4n)) & M).toString();", true)]
  [TestCase("let y = 1n; y = (z += 3n); return (y & M).toString() + (z & M).toString();", true)]
  [TestCase("let y = 1n; return ((y += z += 3n) & M).toString() + (y & M).toString();", true)]
  [TestCase("const w = [0n, 0n]; w[1] = (z += 3n) & M; return w[1].toString() + w[0].toString();", true)]
  [TestCase("return ((n > 2 ? (z += 3n) : (z -= 3n)) & M).toString();", true)]
  [TestCase("return ((~(z += 3n)) & M).toString();", true)]
  [TestCase("return (z += 3n).toString();", false)]
  [TestCase("return (z += 3n) > 5n ? 'more' : 'less';", false)]
  [TestCase("return (((z += 3n) >> 9n) & M).toString();", false)]
  [TestCase("return (((z += 3n) / 9n) & M).toString();", false)]
  [TestCase("const y = (z += 3n); return y.toString();", false)]
  public void TheValueOfAnAssignment_IsHeldWhereItsLowBitsAreEnough(string body, bool isHeld) => Assert.That(IsHeld(body), Is.EqualTo(isHeld));

  /// <summary>What stands behind the assignment gives no more bits than are wanted of it (#3713), on both sides of bit 64.</summary>
  [TestCase("return ((z += 3n, z >> 56n) & 0xffn).toString();", true)]
  [TestCase("return ((z += 3n, z >> 57n) & 0xffn).toString();", false)]
  [TestCase("return Number((z += 3n, z >> 56n) & 0xffn).toString();", true)]
  [TestCase("return BigInt.asUintN(32, (z += 3n, z >> 32n)).toString();", true)]
  [TestCase("return BigInt.asUintN(32, (z += 3n, z >> 33n)).toString();", false)]
  [TestCase("return BigInt.asIntN(8, (z += 3n, (z >> 40n) + (z >> 56n))).toString();", true)]
  [TestCase("return (((z += 3n, z >> 40n) >> 16n) & 0xffn).toString();", true)]
  [TestCase("return ((z += 3n, z >> 8n) & (z += 5n, z >> 1n) & 0xffn).toString();", true)]
  public void TheShiftBehindAnAssignment_GivesTheWantedBits(string body, bool isHeld) => Assert.That(IsHeld(body), Is.EqualTo(isHeld));

  private static readonly IrLocal _n = new("n", IrType.I32);
  private static readonly IrLocal _z = new("z", IrType.BigInt);

  /// <summary><c>(z = z op value, z)</c>.</summary>
  private static IrBlockValue Assigned(IrBinaryOp op, long value) => new(new IrBlock([new IrAssign(_z, new IrBinary(op, new IrLocalRef(_z), new IrBigConst(value)))]), new IrLocalRef(_z));

  /// <summary><c>z = n &amp; 255</c> and the value a function gives, which holds <c>z</c> before and after.</summary>
  private static IrModule Module(IrExpr value) => new("Words", [new IrFunction("f", true, value.Type, [_n], [_z],
    new IrBlock([new IrDeclare(_z, new IrConvert(IrType.BigInt, new IrBinary(IrBinaryOp.And, new IrLocalRef(_n), new IrConst(IrType.I32, 255)))), new IrReturn(value)]))]);

  private static IEnumerable<TestCaseData> Words() {
    yield return new(new IrBinary(IrBinaryOp.Less, Assigned(IrBinaryOp.Add, 3), new IrBigConst(9)));
    yield return new(new IrBinary(IrBinaryOp.GreaterOrEqual, new IrBigConst(9), Assigned(IrBinaryOp.Multiply, 3)));
    yield return new(new IrConvert(IrType.F64, Assigned(IrBinaryOp.Add, 3)));
    yield return new(new IrConvert(IrType.I32, Assigned(IrBinaryOp.Add, 3), IrConversion.Trap));
    yield return new(new IrConvert(IrType.U8, Assigned(IrBinaryOp.Add, 3), IrConversion.Trap));
    yield return new(new IrConvert(IrType.U8, Assigned(IrBinaryOp.Add, 3)));
    yield return new(new IrBinary(IrBinaryOp.ShiftRight, Assigned(IrBinaryOp.Add, 3), new IrConst(IrType.I32, 2)));
    // Its operands are evaluated from the left: the first reads the number before the assignment, the last the one behind it.
    yield return new(new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(_z), Assigned(IrBinaryOp.Add, 3)), new IrLocalRef(_z)));
    yield return new(new IrBinary(IrBinaryOp.Add, Assigned(IrBinaryOp.Multiply, 5), Assigned(IrBinaryOp.Add, 3)));
  }

  /// <summary>Test design 4 and 7: a value that is a word for sure, also where all of it is wanted, and the order of what is done.</summary>
  [TestCaseSource(nameof(Words))]
  public void AnAssignedWord_IsReadFromALong(IrExpr value) {
    var module = Module(value);
    var words = Run(module);
    foreach (var argument in new[] { 0, 1, 5, 6, 7, 84, 85, 86, 252, 253, 255 })
      Assert.That(Called(words, "f", argument), Is.EqualTo(Called(module, "f", argument)), $"f({argument})");
    Assert.That(Of(words, IrType.U64), Does.Contain("f.z"));
  }

  /// <summary>A word that is made whole behind an assignment is not cut to be made whole once more.</summary>
  [Test]
  public void AWordThatIsNotComputedAsOne_StaysAsItIs() {
    var value = new IrBlockValue(Assigned(IrBinaryOp.Add, 1).Body, new IrConvert(IrType.BigInt, new IrBinary(IrBinaryOp.And, new IrLocalRef(_n), new IrConst(IrType.I32, 7))));
    var module = Module(value);
    var words = Run(module);
    Assert.That(Called(words, "f", 13), Is.EqualTo("5").And.EqualTo(Called(module, "f", 13)));
    Assert.That(IrTree.Nodes(words.Functions.Single().Body).OfType<IrConvert>().Count(convert => convert.Type.IsBigInt), Is.EqualTo(1));
  }

  /// <summary>
  /// Test design 6: a call that hands a copy the value of an assignment. Of a word that was computed the copy stays; of a
  /// number that is only cut for it the copy goes, and the function gets all of it.
  /// </summary>
  [TestCase("let z = BigInt(n) & M; return high(z = (z * 5n) & M).toString();", true)]
  [TestCase("return high(n > 2 ? wide(n) : 5n).toString();", false)]
  [TestCase("let y = 0; return high((y = n, wide(y))).toString() + y.toString();", false)]
  public void AnArgumentOfACopy_IsAWordOrAllOfTheNumber(string body, bool isCopied) {
    var words = Same(Script(Wide + $$"""
      /** @param {bigint} v @returns {bigint} */
      export function high(v) { let half = v; half = half / 3n; return half - 1n; }
      export function f(n) { {{body}} }
      """));
    Assert.That(words.Functions.Any(function => function.Name == "high$word"), Is.EqualTo(isCopied));
  }

  /// <summary>Test design 6: hand-built, a copy that saves nothing is called with a number cut behind an assignment; the statements stay where they are.</summary>
  [Test]
  public void ACopyThatIsTakenOut_GivesTheWholeNumberBack() {
    var v = new IrLocal("v", IrType.BigInt);
    var a = new IrLocal("a", IrType.Array(IrType.BigInt));
    var i = new IrLocal("i", IrType.I32);
    // The low bits of the parameter are all the function reads, and it makes no number.
    var low = new IrFunction("low", true, IrType.I32, [v], [], new IrBlock([new IrReturn(new IrConvert(IrType.I32, new IrLocalRef(v)))]));
    var given = new IrBlockValue(new IrBlock([new IrAssign(i, new IrBinary(IrBinaryOp.Add, new IrLocalRef(i), new IrConst(IrType.I32, 1)))]), new IrArrayLoad(new IrLocalRef(a), new IrLocalRef(i)));
    var f = new IrFunction("f", true, IrType.I32, [_n], [a, i, _z], new IrBlock([
      new IrDeclare(a, new IrIntrinsic(IrIntrinsicOp.ArrayOf, a.Type, [new IrBigConst(7), new IrBigConst((BigInteger.One << 70) + 41)])), new IrDeclare(i, new IrConst(IrType.I32, 0)), new IrDeclare(_z, new IrBinary(IrBinaryOp.Add, new IrBigConst(1), new IrBigConst(2))),
      new IrReturn(new IrBinary(IrBinaryOp.Add, new IrCall("low", IrType.I32, [given]), new IrLocalRef(i)))]));
    var module = new IrModule("Words", [low, f]);
    var words = Run(module);
    Assert.That(words.Functions.Select(function => function.Name), Is.EqualTo(new[] { "low", "f" }));
    Assert.That(Called(words, "f", 0), Is.EqualTo("42").And.EqualTo(Called(module, "f", 0)));
  }

  /// <summary>Test design 8: programs drawn at random, with assignments inside of expressions.</summary>
  [TestCase(0, 40)]
  [TestCase(40, 400, Category = "Slow")]
  public void DrawnAssignments_KeepTheirValues(int first, int end) {
    var held = 0;
    for (var seed = first; seed < end; ++seed) {
      var random = new Random(seed);
      var body = string.Join(' ', Enumerable.Range(0, 3).Select(_ => $"{"zy"[random.Next(2)]} = {Drawn(random, 0)};"));
      held += IsHeld($"let y = wide(n + 1) & M; for (let i = 0; i < 2; i++) {{ {body} }} return ({Drawn(random, 1)} & M).toString() + (y & M).toString();") ? 1 : 0;
    }

    Assert.That(held, Is.GreaterThan(0).And.LessThan(end - first), "the programs are all of one kind");
  }

  private static string Drawn(Random random, int depth) {
    string Inner() => Drawn(random, depth + 1);
    return random.Next(depth > 2 ? 3 : 14) switch {
      0 => "z",
      1 => "y",
      2 => $"{random.Next(300)}n",
      3 or 4 or 5 => $"({"zy"[random.Next(2)]} {"+-*^&|"[random.Next(6)]}= {Inner()})",
      6 => $"({"zy"[random.Next(2)]} = {Inner()})",
      7 or 8 => $"({Inner()} & M)",
      9 => $"({Inner()} << {random.Next(20)}n)",
      10 when random.Next(4) == 0 => $"({Inner()} >> {random.Next(66)}n)",
      13 => $"(({"zy"[random.Next(2)]} += {Inner()}, {Inner()} >> {random.Next(60)}n) & {(1 << random.Next(1, 20)) - 1}n)",
      11 when random.Next(3) == 0 => $"({Inner()} > {Inner()} ? {Inner()} : {Inner()})",
      _ => $"({Inner()} {"+-*^"[random.Next(4)]} {Inner()})"
    };
  }

}
