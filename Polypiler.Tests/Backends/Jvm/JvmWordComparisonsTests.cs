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
/// The comparisons of numbers in two <c>long</c> (#3866). The oracles are the interpreter on the module before the pass,
/// <see cref="BigInteger"/> and <see cref="UInt128"/> of .NET, and java.
/// </summary>
[TestFixture]
public sealed class JvmWordComparisonsTests {

  /// <summary>With masks the frontend knows nothing of the result of; <c>whole</c> puts two words together.</summary>
  private const string Helpers = """
    const M = 0xFFFFFFFFFFFFFFFFn;
    const W = 0xFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFn;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v; word = word & M; return word; }

    """;

  private static readonly string[] _operators = ["===", "!==", "<", "<=", ">", ">="];

  private static IrModule Legal(IrModule module, JvmProfile? target = null) => JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, target);

  /// <summary>The comparisons of whole numbers in the code of a source, without the helpers of the library.</summary>
  private static IEnumerable<IrBinary> Comparisons(IrModule module) => module.Functions.Where(function => !function.Name.StartsWith("Ply", StringComparison.Ordinal) && !function.Name.StartsWith('$')).SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrBinary>().Where(node => node.Op >= IrBinaryOp.Equal && node.Left.Type.IsBigInt);

  private static bool Holds(string op, BigInteger left, BigInteger right) => op switch {
    "===" => left == right,
    "!==" => left != right,
    "<" => left < right,
    "<=" => left <= right,
    ">" => left > right,
    _ => left >= right
  };

  private static string Text(BigInteger number) => number.ToString(CultureInfo.InvariantCulture);

  /// <summary>Test design 1: a generator whose seed is checked, as Cipher writes LFSR258: its components go over 64 bits.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void AStateThatIsCompared_IsTwoLongs(string profile) {
    static string Expected(ulong seed) {
      if (seed < 512)
        return "small";
      UInt128 a = seed, b = seed;
      var sum = 0UL;
      for (var i = 0; i < 12; ++i) {
        a = ((a & 0xFFFFFFFFFFFFFFFE) << 10) ^ (((a << 1) ^ a) >> 53);
        b = ((b & 0xFFFFFFFFFFFFFE00) << 5) ^ (((b << 24) ^ b) >> 50);
        sum = unchecked(sum * 31) ^ (ulong)a ^ (ulong)b;
      }

      return sum.ToString(CultureInfo.InvariantCulture) + (a > b);
    }

    var target = JvmProfile.Parse(profile);
    var module = Script(Helpers + """
      class Generator {
        /** @param {bigint} seed */
        constructor(seed) { this._a = 7n; this._b = 7n; this.start(seed); }
        /** @param {bigint} seed */
        start(seed) { this._a = cut(seed); this._b = cut(seed); this.check(); }
        check() { if (this._a < 2n) throw new Error('small'); if (this._b < 512n) throw new Error('small'); }
        /** @returns {bigint} */
        next() {
          let b = ((this._a << 1n) ^ this._a) >> 53n;
          this._a = ((this._a & 0xFFFFFFFFFFFFFFFEn) << 10n) ^ b;
          b = ((this._b << 24n) ^ this._b) >> 50n;
          this._b = ((this._b & 0xFFFFFFFFFFFFFE00n) << 5n) ^ b;
          return (this._a ^ this._b) & M;
        }
        /** @returns {boolean} */
        order() { return this._a > this._b; }
      }
      /** @param {string} text @returns {string} */
      export function f(text) {
        try {
          const g = new Generator(BigInt(text));
          let sum = 0n;
          for (let i = 0; i < 12; i++) sum = ((sum * 31n) ^ g.next()) & M;
          return sum.toString() + (g.order() ? 'True' : 'False');
        } catch (e) { return e.message; }
      }
      """);
    ulong[] seeds = [0, 1, 2, 511, 512, 513, 123456789123456789, ulong.MaxValue];
    var words = Run(module);
    Assert.That(words.Types.SelectMany(type => type.Fields).Select(field => field.Name), Is.EqualTo(new[] { "_a$low", "_a$high", "_b$low", "_b$high" }));
    Assert.That(Comparisons(words), Is.Empty);
    foreach (var seed in seeds)
      Assert.That(Called(words, "f", Text(seed)), Is.EqualTo(Expected(seed)), Text(seed));
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module, target), target), $$"""
      public class Harness { public static void main(String[] args) { for (String seed : new String[] { {{string.Join(", ", seeds.Select(seed => $"\"{seed}\""))}} }) System.out.println(Words.f(seed)); } }
      """).Split('\n'), Is.EqualTo(seeds.Select(Expected)));
  }

  private static readonly BigInteger[] _numbers = [0, 1, 2, ulong.MaxValue - 1, ulong.MaxValue, BigInteger.One << 64, (BigInteger.One << 64) + 1, (BigInteger.One << 65) - 1, BigInteger.One << 127, (BigInteger.One << 127) + ulong.MaxValue, (BigInteger.One << 128) - (BigInteger.One << 64), (BigInteger.One << 128) - 1];

  /// <summary>Test design 2: each operator on numbers whose high words, low words, both or none are the same, in the interpreter and on java.</summary>
  [Test]
  public void TwoNumbersOf128Bits_CompareAsUInt128() {
    var module = Script(Helpers + $$"""
      /** @param {string} ah @param {string} al @param {string} bh @param {string} bl @returns {string} */
      export function f(ah, al, bh, bl) {
        const a = (cut(BigInt(ah)) << 64n) | cut(BigInt(al)), b = (cut(BigInt(bh)) << 64n) | cut(BigInt(bl));
        return {{string.Join(" + ", _operators.Select(op => $"(a {op} b ? '1' : '0')"))}};
      }
      """);
    var words = Run(module);
    Assert.That(Comparisons(words), Is.Empty);
    Assert.That(Of(words, IrType.BigInt).Where(name => name.StartsWith("f.", StringComparison.Ordinal)), Is.Empty);
    var pairs = _numbers.SelectMany(a => _numbers.Select(b => (A: a, B: b))).ToList();
    static string[] Arguments((BigInteger A, BigInteger B) pair) => [Text(pair.A >> 64), Text(pair.A & ulong.MaxValue), Text(pair.B >> 64), Text(pair.B & ulong.MaxValue)];
    var expected = pairs.Select(pair => string.Concat(_operators.Select(op => Holds(op, pair.A, pair.B) ? '1' : '0'))).ToList();
    Assert.That(pairs.Select(pair => Called(words, "f", [.. Arguments(pair)])), Is.EqualTo(expected));
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module)), $$"""
      public class Harness { public static void main(String[] args) { for (String line : "{{string.Join(";", pairs.Select(pair => string.Join(",", Arguments(pair))))}}".split(";")) { String[] p = line.split(","); System.out.println(Words.f(p[0], p[1], p[2], p[3])); } } }
      """).Split('\n'), Is.EqualTo(expected));
  }

  private static IEnumerable<BigInteger> Constants() => [0, 1, 512, ulong.MaxValue, BigInteger.One << 64, (BigInteger.One << 64) + 1, BigInteger.One << 127, (BigInteger.One << 128) - 1];

  /// <summary>Test design 3: a number against a constant on either side, whose high word is zero or not.</summary>
  [TestCaseSource(nameof(Constants))]
  public void ANumberAgainstAConstant_IsComparedByItsWords(BigInteger constant) {
    var module = Script(Helpers + $$"""
      /** @param {string} high @param {string} low @returns {string} */
      export function f(high, low) {
        const a = (cut(BigInt(high)) << 64n) | cut(BigInt(low));
        return {{string.Join(" + ", _operators.Select(op => $"(a {op} {constant}n ? '1' : '0') + ({constant}n {op} a ? '1' : '0')"))}};
      }
      """);
    var words = Run(module);
    Assert.That(Comparisons(words), Is.Empty);
    foreach (var number in _numbers)
      Assert.That(Called(words, "f", Text(number >> 64), Text(number & ulong.MaxValue)), Is.EqualTo(string.Concat(_operators.SelectMany(op => new[] { Holds(op, number, constant), Holds(op, constant, number) }).Select(holds => holds ? '1' : '0'))), Text(number));
  }

  private const string Wide = "((cut(BigInt(n)) * 0x9E3779B97F4A7C15n) << 60n) + 12345678901234567890n";

  private static IEnumerable<TestCaseData> Cases() {
    const string Double = "const x = (" + Wide + ") & W;";
    TestCaseData Of(string name, string body, int left, string? more = null) => new TestCaseData((more ?? "") + $"\nexport function f(n) {{ {body} }}", left).SetName(name);
    // Test design 4: the numbers that are compared.
    yield return Of("ANumberThatMayBeNegative", $"const x = ({Wide}) - (cut(BigInt(n)) << 70n); return (x > 5n ? 1 : 2).toString() + cut(x);", 1);
    yield return Of("ANumberThatMayHaveMoreBits", $"const x = ({Wide}) * ({Wide}); return (x > 5n ? 1 : 2).toString() + cut(x >> 64n);", 1);
    yield return Of("AConstantOf129Bits", Double + " return (x < 340282366920938463463374607431768211456n ? 1 : 2).toString() + cut(x >> 64n);", 1);
    yield return Of("ANegativeConstant", Double + " return (x > -1n ? 1 : 2).toString() + cut(x >> 64n);", 1);
    yield return Of("AQuotient", Double + " return (x / 3n > 5n ? 1 : 2).toString();", 1);
    yield return Of("ASum", Double + " return (((x >> 9n) + 7n) >= ((x >> 2n) ^ 9n) ? 1 : 2).toString();", 0);
    yield return Of("AWordAndAPair", Double + " const w = cut(BigInt(n) * 3n); return (w < x ? 1 : 2).toString() + (x < w ? 1 : 2) + (w === x ? 1 : 2);", 0);
    yield return Of("ANumberThatIsAlsoReadWhole", Double + " return (x > 5n ? 1 : 2).toString() + x;", 1);
    // Test design 5: where it stands.
    yield return Of("TheConditionOfALoop", "let x = (" + Wide + ") & W; let k = 0; while (x > M) { x = x >> 7n; k++; } return k.toString() + cut(x);", 0);
    yield return Of("BehindAnOperatorThatMayNotEvaluateIt", Double + " return (n > 1 && x > 5n || x === 9n ? 1 : 2).toString();", 0);
    yield return Of("AClosure", Double + " return [1n, 2n].map(k => x > k ? 1 : 2).join('');", 1);
    yield return Of("ACallBesideIt", Double + " return (next(n) > x ? 1 : 2).toString() + (x > next(n) ? 1 : 2) + calls;", 0, "let calls = 0; /** @param {number} n @returns {bigint} */ function next(n) { calls = calls > 1 ? 1 : calls + 1; if (n > 100) throw new Error('large'); return cut(BigInt(n) * 5n); }");
    // Test design 6: the fields.
    yield return Of("TwoPublicFields", "const a = new A(n); return (a.x > a.y ? 1 : 2).toString();", 1, $"class A {{ constructor(n) {{ this.x = ({Wide}) & W; this.y = this.x ^ 1n; }} }}");
    yield return Of("AFieldThatCannotBeTwo_AndAPair", Double + " const a = new A(n); return (a._x > x ? 1 : 2).toString() + (x === a._x ? 1 : 2) + a._x$low;", 0, $"class A {{ constructor(n) {{ this._x = ({Wide}) & W; this._x$low = n; }} }}");
    yield return Of("TwoFieldsThatCannotBeTwo", "const a = new A(n); return (a._x > a._y ? 1 : 2).toString() + a._x$low + a._y$low;", 1, $"class A {{ constructor(n) {{ this._x = ({Wide}) & W; this._y = this._x ^ 1n; this._x$low = n; this._y$low = n; }} }}");
    yield return Of("APublicFieldAndAPair", Double + " const a = new A(n); return (a.x > x ? 1 : 2).toString();", 1, $"class A {{ constructor(n) {{ this.x = ({Wide}) & W; }} }}");
    yield return Of("AFieldThatGrowsWithoutEnd", "const a = new A(); for (let i = 0; i < n % 9; i++) a.step(); return (a._x > 5n ? 1 : 2).toString();", 1, "class A { constructor() { this._x = 1n; } step() { this._x = this._x << 9n; } }");
    yield return Of("AFieldThatGrowsUpTo128Bits", "const a = new A(); for (let i = 0; i < n % 9; i++) a.step(); return (a._x > 5n ? 1 : 2).toString();", 0, "class A { constructor() { this._x = 1n; } step() { this._x = ((this._x & M) << 9n) ^ (((this._x << 9n) ^ this._x) >> 20n); } }");
  }

  /// <summary>Test design 4 to 6: how many comparisons are left on <c>bigint</c>, and the values, in the interpreter and on java.</summary>
  [TestCaseSource(nameof(Cases))]
  public void AComparison_IsOnWordsWhereItsNumbersAllow(string source, int left) {
    var module = Script(Helpers + source);
    var words = Same(module);
    Assert.That(Comparisons(words).Count(), Is.EqualTo(left), IrPrinter.Print(words));
    int[] numbers = [0, 1, 2, 7, 1000];
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module)), $$"""
      public class Harness { public static void main(String[] args) { for (int n : new int[] { {{string.Join(", ", numbers)}} }) try { System.out.println(Words.f(n)); } catch (Throwable e) { System.out.println("fails"); } } }
      """).Split('\n'), Is.EqualTo(numbers.Select(n => Called(module, "f", (double)n)).Select(text => text.Contains("Exception", StringComparison.Ordinal) ? "fails" : text)));
  }

  /// <summary>Test design 7: programs drawn at random, which compare, shift by counts nothing bounds and compute on 128 bits.</summary>
  [Test]
  public void RandomPrograms_KeepTheirValues([Range(1, 40)] int seed) {
    var random = new Random(seed);
    string Number(int depth) => random.Next(depth > 2 ? 3 : 12) switch {
      0 or 1 => "xyz"[random.Next(3)].ToString(),
      2 => $"{Constants().ElementAt(random.Next(8))}n",
      3 or 4 or 5 => $"(({Number(depth + 1)} {"+*^|&"[random.Next(5)]} {Number(depth + 1)}) & {"MW"[random.Next(2)]})",
      6 => $"({Number(depth + 1)} >> {random.Next(128)}n)",
      7 => $"(({Number(depth + 1)} << {random.Next(128)}n) & W)",
      8 => $"(({Number(depth + 1)} >> BigInt(k * {random.Next(40)} - {random.Next(3) * 20})) & M)",
      9 => $"(({Number(depth + 1)} << BigInt(k * {random.Next(40)} - {random.Next(3) * 20})) & M)",
      _ => $"({Truth(depth + 1)} ? {Number(depth + 1)} : {Number(depth + 1)})"
    };
    string Truth(int depth) => $"{Number(depth)} {_operators[random.Next(6)]} {Number(depth)}";
    var steps = string.Join(' ', Enumerable.Range(0, 4).Select(_ => $"if ({Truth(1)}) {"xyz"[random.Next(3)]} = {Number(0)};"));
    Same(Script(Helpers + $"/** @param {{number}} n @returns {{string}} */\nexport function f(n) {{ let x = cut(BigInt(n) * 0x9E3779B97F4A7C15n), y = (x << 50n) & W, z = 3n; let k = 0; for (; k < 4; k++) {{ {steps} }} return cut(x ^ y ^ z).toString() + ({Truth(1)} ? 'a' : 'b'); }}"));
  }

}
