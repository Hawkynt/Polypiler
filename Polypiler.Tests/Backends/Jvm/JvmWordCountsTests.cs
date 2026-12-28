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
/// The shifts of words by a count that nothing bounds (#3882). The oracles are the interpreter on the module before the
/// pass, <see cref="BigInteger"/> of .NET, and java.
/// </summary>
[TestFixture]
public sealed class JvmWordCountsTests {

  /// <summary>With masks the frontend knows nothing of the result of, and a number of about 80 bits.</summary>
  private const string Helpers = """
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v; word = word & M; return word; }

    """;

  private static readonly int[] _counts = [int.MinValue, -200, -65, -64, -63, -33, -1, 0, 1, 31, 32, 63, 64, 65, 200];

  private static readonly string[] _words = ["0", "1", "9223372036854775808", "18446744073709551615", "1311768467463790320"];

  private static IEnumerable<IrBinary> Shifts(IrModule module) => module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrBinary>().Where(node => node.Type.IsBigInt && node.Op is IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight);

  /// <summary>A shift to the left; .NET would make a number of 2^31 bits of one by -2^31 to the right.</summary>
  private static BigInteger Left(BigInteger number, int count) => count >= 0 ? number << count : number >> Math.Min(-(count + 1), 1000) >> 1;

  private static BigInteger Right(BigInteger number, int count) => count >= 0 ? number >> count : number << Math.Min(-(count + 1), 1000) << 1;

  private static IEnumerable<TestCaseData> Cases() {
    static TestCaseData Of(string name, string expression, bool isWord, Func<BigInteger, int, BigInteger> value) => new TestCaseData(expression, isWord, value).SetArgDisplayNames(name);
    // Test design 1 and 2: a word by any count, and by one that is not negative.
    yield return Of("a word to the right", "cut(x >> BigInt(k))", true, (x, k) => Right(x, k));
    yield return Of("a word to the left", "cut(x << BigInt(k))", true, (x, k) => Left(x, k));
    yield return Of("a word to the right by 0 to 127", "x >> BigInt(k & 127)", true, (x, k) => x >> (k & 127));
    yield return Of("a word to the left by 0 to 127", "cut(x << BigInt(k & 127))", true, (x, k) => x << (k & 127));
    yield return Of("a word to the right by 0 to 63", "x >> BigInt(k & 63)", true, (x, k) => x >> (k & 63));
    // Test design 3: a number of more bits; one shifted to the right needs what is above bit 64.
    yield return Of("80 bits to the left by 0 to 127", "cut((x * 65537n + 3n) << BigInt(k & 127))", true, (x, k) => (x * 65537 + 3) << (k & 127));
    yield return Of("80 bits to the left", "cut((x * 65537n + 3n) << BigInt(k))", false, (x, k) => Left(x * 65537 + 3, k));
    yield return Of("80 bits to the right by 0 to 127", "cut((x * 65537n + 3n) >> BigInt(k & 127))", false, (x, k) => (x * 65537 + 3) >> (k & 127));
    yield return Of("a negative number to the left by 0 to 127", "cut((-x) << BigInt(k & 127))", true, (x, k) => -x << (k & 127));
    // Test design 4: no mask.
    yield return Of("a word to the left, read whole", "x << BigInt(k & 127)", false, (x, k) => x << (k & 127));
    // Test design 5: inside of others.
    yield return Of("a shift of a shift", "cut((cut(x << BigInt(k)) >> BigInt(k & 31)) ^ x)", true, (x, k) => ((Left(x, k) & ulong.MaxValue) >> (k & 31)) ^ x);
    yield return Of("a rotation", "cut((x << BigInt(k)) | (x >> BigInt(64 - (k & 63))))", true, (x, k) => Left(x, k) | (x >> 64 - (k & 63)));
    yield return Of("a bit of a word", "(x >> BigInt(k & 127)) & 1n", true, (x, k) => (x >> (k & 127)) & 1);
  }

  /// <summary>Test design 1 to 5: whether the shift is one of a <c>long</c>, and its values at the limits of the count, in the interpreter and on java.</summary>
  [TestCaseSource(nameof(Cases))]
  public void AShiftOfAWord_IsOneOfALong(string expression, bool isWord, Func<BigInteger, int, BigInteger> value) {
    var module = Script(Helpers + $"/** @param {{string}} text @param {{int32}} k @returns {{string}} */\nexport function f(text, k) {{ const x = cut(BigInt(text)); return ({expression}).toString(); }}");
    var words = Run(module);
    Assert.That(Shifts(words).Any(), Is.EqualTo(!isWord));
    var isCut = expression.StartsWith("cut", StringComparison.Ordinal);
    var pairs = _words.SelectMany(word => _counts.Select(count => (Word: word, Count: count))).ToList();
    var expected = pairs.Select(pair => value(BigInteger.Parse(pair.Word, CultureInfo.InvariantCulture), pair.Count) is var number && isCut ? (number & ulong.MaxValue).ToString(CultureInfo.InvariantCulture) : number.ToString(CultureInfo.InvariantCulture)).ToList();
    Assert.That(pairs.Select(pair => Called(words, "f", pair.Word, pair.Count)), Is.EqualTo(expected));
    Assert.That(RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module)), $$"""
      public class Harness { public static void main(String[] args) { for (String line : "{{string.Join(";", pairs.Select(pair => $"{pair.Word},{pair.Count}"))}}".split(";")) { String[] p = line.split(","); System.out.println(Words.f(p[0], Integer.parseInt(p[1]))); } } }
      """).Split('\n'), Is.EqualTo(expected));
  }

  private static IEnumerable<TestCaseData> Orders() {
    static TestCaseData Of(string name, string body, bool isWord) => new TestCaseData(body, isWord).SetName(name);
    // Test design 6: what else happens as it is computed.
    yield return Of("ACountThatThrows", "return cut(first(n) >> BigInt(second(n))).toString() + log;", true);
    yield return Of("ACountThatIsNoInteger", "return cut(first(n) << BigInt(n / 2)).toString() + log;", true);
    yield return Of("ACountThatWritesTheWord", "let x = first(n); let k = n; const y = cut(x >> BigInt((x = cut(x * 5n), k + 1))); return y.toString() + x + log;", true);
    // Test design 7: in a closure.
    yield return Of("AVariableInAClosure", "const x = first(n); return [1, 65].map(k => cut(x >> BigInt(k + n)).toString()).join();", false);
    yield return Of("AWordOfAClosure", "return [1, 65].map(k => cut(first(n) >> BigInt(k - n)).toString()).join() + log;", true);
  }

  /// <summary>Test design 6 and 7: the number and the count are evaluated once and in their order.</summary>
  [TestCaseSource(nameof(Orders))]
  public void AShift_EvaluatesItsPartsInOrder(string body, bool isWord) {
    var module = Script(Helpers + $$"""
      let log = '';
      /** @param {number} n @returns {bigint} */
      function first(n) { log += 'a'; if (n === 3) throw new Error('three'); return cut(BigInt(n) * 0x9E3779B97F4A7C15n); }
      /** @param {number} n @returns {number} */
      function second(n) { log += 'b'; if (n === 7) throw new Error('seven'); return n - 2; }
      /** @param {number} n @returns {string} */
      function run(n) { {{body}} }
      /** @param {number} n @returns {string} */
      export function f(n) { log = ''; try { return run(n); } catch (e) { return log; } }
      """);
    Assert.That(Shifts(Same(module)).Any(), Is.EqualTo(!isWord));
    int[] numbers = [0, 1, 2, 3, 7, 63, 64, 200];
    Assert.That(RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module)), $$"""
      public class Harness { public static void main(String[] args) { for (int n : new int[] { {{string.Join(", ", numbers)}} }) System.out.println(Words.f(n)); } }
      """).Split('\n'), Is.EqualTo(numbers.Select(n => Called(module, "f", (double)n))));
  }

  /// <summary>Test design 9: the functions that shift take names that are free, and a second pass adds none.</summary>
  [Test]
  public void TheFunctionsThatShift_TakeFreeNames() {
    var (x, k) = (L("x", IrType.BigInt), L("k", IrType.I32));
    var word = Bin(IrBinaryOp.And, R(x), new IrBigConst(ulong.MaxValue));
    IrExpr Cut(IrBinaryOp op) => Bin(IrBinaryOp.And, Bin(op, word, new IrCall("$shiftRight", IrType.I32, [R(k)])), new IrBigConst(ulong.MaxValue));
    var module = new IrModule("Words", [
      Function("f", IrType.BigInt, [x, k], new IrReturn(Bin(IrBinaryOp.Xor, Cut(IrBinaryOp.ShiftLeft), Cut(IrBinaryOp.ShiftRight)))),
      Function("$shiftRight", false, IrType.I32, [k], new IrReturn(Bin(IrBinaryOp.Subtract, R(k), new IrConst(IrType.I32, 1))))
    ]);
    var words = Run(module);
    Assert.That(words.Functions.Select(function => function.Name), Is.EquivalentTo(new[] { "f", "$shiftRight", "$shiftLeft", "$shiftRight$" }));
    foreach (var count in _counts.Where(count => count > -1000))
      Assert.That(Called(words, "f", (BigInteger)1311768467463790320, count), Is.EqualTo(Called(module, "f", (BigInteger)1311768467463790320, count)), $"{count}");
    Assert.That(Run(words).Functions, Has.Count.EqualTo(4));
  }

}
