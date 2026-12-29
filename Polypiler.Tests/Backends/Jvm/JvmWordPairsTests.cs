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
/// The numbers of BigInt of which both halves of 128 bits are computed in <c>long</c> (#3629). The oracles are the
/// interpreter on the module before the pass, <see cref="UInt128"/> and <see cref="BigInteger"/> of .NET, and java.
/// </summary>
[TestFixture]
public sealed class JvmWordPairsTests {

  /// <summary>A mask that is a function of statements, and one that keeps a word the frontend knows nothing of.</summary>
  private const string Cut = """
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v; word = word & M; return word; }

    """;

  private const string Fold = Cut + """
    /** @param {bigint} a @param {bigint} b @returns {bigint} */
    function fold(a, b) { const product = cut(a) * cut(b); return cut(product ^ (product >> 64n)); }
    export function f(n) { let z = BigInt(n); for (let i = 0; i < 4; i++) z = fold(z ^ 0xa0761d6478bd642fn, z + 0xe7037ed1a0b428dbn); return z.toString(); }
    """;

  /// <summary>The ends of words and halves of them.</summary>
  private static readonly ulong[] _words = [0, 1, 2, uint.MaxValue, 1UL << 32, (1UL << 32) + 1, long.MaxValue, 1UL << 63, ulong.MaxValue - 1, ulong.MaxValue, 0x9E3779B97F4A7C15, 0xBF58476D1CE4E5B9];

  private static IrModule Legal(IrModule module, JvmProfile? target = null) => JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, target);

  /// <summary>The operators on arbitrary-precision integers a function is left with.</summary>
  private static IEnumerable<IrExpr> Arithmetic(IrModule module, string function = "f")
    => module.Functions.Where(candidate => candidate.Name == function).SelectMany(candidate => IrTree.Nodes(candidate.Body)).Where(node => node is IrBinary { Type.IsBigInt: true } or IrUnary { Type.IsBigInt: true });

  /// <summary>Test design 1.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void AFoldedProduct_IsComputedInLongs(string profile) {
    static string Expected(int n) {
      var z = (ulong)n;
      for (var i = 0; i < 4; ++i) {
        var product = (UInt128)(z ^ 0xa0761d6478bd642f) * unchecked(z + 0xe7037ed1a0b428db);
        z = (ulong)(product >> 64) ^ unchecked((ulong)product);
      }

      return z.ToString(CultureInfo.InvariantCulture);
    }

    var target = JvmProfile.Parse(profile);
    var module = Script(Fold);
    var words = Same(module);
    Assert.That(Arithmetic(words, "fold"), Is.Empty);
    Assert.That(Of(words, IrType.BigInt).Where(name => name.StartsWith("fold", StringComparison.Ordinal)), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module, target), target), "public class Harness { public static void main(String[] args) { for (int n = 0; n < 50; n++) System.out.println(Words.f(n)); } }").Split('\n'),
      Is.EqualTo(Enumerable.Range(0, 50).Select(Expected)));
  }

  /// <summary>A module whose <c>f</c> takes two words as texts and gives an expression of <c>a</c> and <c>b</c>, cut to 64 bits.</summary>
  private static IrModule Two(string statements, string result) => Script(Cut + $$"""
    /** @param {bigint} x @param {bigint} y @returns {bigint} */
    function g(x, y) { const a = cut(x), b = cut(y); {{statements}} return cut({{result}}); }
    /** @param {string} x @param {string} y @returns {string} */
    export function f(x, y) { return g(BigInt(x), BigInt(y)).toString(); }
    """);

  /// <summary>Test design 2 to 5: every pair of words, against <see cref="BigInteger"/> and on java.</summary>
  private static void Holds(IrModule module, Func<BigInteger, BigInteger, BigInteger> expected, bool isPair = true) {
    var words = Run(module);
    Assert.That(Arithmetic(words, "g"), isPair ? Is.Empty : Is.Not.Empty);
    var pairs = _words.SelectMany(a => _words.Select(b => (A: a, B: b))).ToList();
    var numbers = pairs.Select(pair => (expected(pair.A, pair.B) & ulong.MaxValue).ToString(CultureInfo.InvariantCulture)).ToList();
    Assert.That(pairs.Select(pair => Called(words, "f", pair.A.ToString(CultureInfo.InvariantCulture), pair.B.ToString(CultureInfo.InvariantCulture))), Is.EqualTo(numbers));
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module)), $$"""
      public class Harness { public static void main(String[] args) {
        String[] words = { {{string.Join(", ", _words.Select(word => $"\"{word}\""))}} };
        for (String a : words) for (String b : words) System.out.println(Words.f(a, b));
      } }
      """).Split('\n'), Is.EqualTo(numbers));
  }

  /// <summary>Test design 2 and 3: the count of the shift.</summary>
  [TestCase(1, true)]
  [TestCase(63, true)]
  [TestCase(64, true)]
  [TestCase(65, true)]
  [TestCase(127, true)]
  [TestCase(128, false)]
  public void AProductShiftedToTheRight_IsAPairBelow128(int count, bool isPair) => Holds(Two("", $"(a * b) >> {count}n"), (a, b) => (a * b) >> count, isPair);

  /// <summary>Test design 2: a sum that may have 129 bits shifted by more than 64 brings down one a pair does not have.</summary>
  [TestCase(64, true)]
  [TestCase(65, false)]
  public void ASumOfProductsShiftedToTheRight_IsAPairUpTo64(int count, bool isPair) => Holds(Two("", $"(a * b + a * b) >> {count}n"), (a, b) => (a * b * 2) >> count, isPair);

  private static IEnumerable<TestCaseData> Expressions() {
    static TestCaseData Of(string expression, Func<BigInteger, BigInteger, BigInteger> value) => new TestCaseData(expression, value).SetArgDisplayNames(expression);
    BigInteger large = (BigInteger.One << 100) + 12345;
    yield return Of("(a + b) >> 1n", (a, b) => (a + b) >> 1);
    yield return Of("(a + b + a) >> 64n", (a, b) => (a + b + a) >> 64);
    yield return Of("(a - b) >> 64n", (a, b) => (a - b) >> 64);
    yield return Of("(a - b) >> 3n", (a, b) => (a - b) >> 3);
    yield return Of("(a * b + a) >> 64n", (a, b) => (a * b + a) >> 64);
    yield return Of("(a * b - (b << 64n)) >> 64n", (a, b) => (a * b - (b << 64)) >> 64);
    yield return Of("(-a) >> 64n", (a, _) => -a >> 64);
    yield return Of("(-(a * b)) >> 7n", (a, b) => -(a * b) >> 7);
    yield return Of("(~a) >> 64n", (a, _) => ~a >> 64);
    yield return Of("(~(a * b)) >> 17n", (a, b) => ~(a * b) >> 17);
    yield return Of("((a * b) & (b << 63n)) >> 32n", (a, b) => ((a * b) & (b << 63)) >> 32);
    yield return Of("((a * b) | (b << 33n)) >> 64n", (a, b) => ((a * b) | (b << 33)) >> 64);
    yield return Of("((a * b) ^ (b << 1n)) >> 64n", (a, b) => ((a * b) ^ (b << 1)) >> 64);
    yield return Of("((a * b) << 0n) >> 64n", (a, b) => (a * b) >> 64);
    yield return Of("((a * b) << 63n) >> 64n", (a, b) => ((a * b) << 63) >> 64);
    yield return Of("((a * b) << 64n) >> 64n", (a, b) => ((a * b) << 64) >> 64);
    yield return Of("((a * b) << 65n) >> 64n", (a, b) => ((a * b) << 65) >> 64);
    yield return Of("((a * b) << 127n) >> 64n", (a, b) => ((a * b) << 127) >> 64);
    yield return Of("(((a * b) >> 0n) + a) >> 64n", (a, b) => (a * b + a) >> 64);
    yield return Of("(((a * b) >> 1n) + a) >> 64n", (a, b) => (((a * b) >> 1) + a) >> 64);
    yield return Of("(((a * b) >> 63n) * b) >> 64n", (a, b) => (((a * b) >> 63) * b) >> 64);
    yield return Of("(((a * b) >> 64n) * b) >> 64n", (a, b) => (((a * b) >> 64) * b) >> 64);
    yield return Of("(((a * b) >> 65n) * b) >> 64n", (a, b) => (((a * b) >> 65) * b) >> 64);
    yield return Of("(((a * b) >> 127n) + a) >> 1n", (a, b) => (((a * b) >> 127) + a) >> 1);
    yield return Of("((a * b) * (a - b)) >> 64n", (a, b) => (a * b * (a - b)) >> 64);
    yield return Of("(((a & 0xFFFFn) - (b & 0xFFn)) * a) >> 64n", (a, b) => (((a & 0xFFFF) - (b & 0xFF)) * a) >> 64);
    yield return Of("(a * 1267650600228229401496703217721n) >> 64n", (a, _) => (a * large) >> 64);
    yield return Of("((a << 64n) * b + a * b) >> 64n", (a, b) => ((a << 64) * b + a * b) >> 64);
    yield return Of("(b * (a << 64n) + a * b) >> 64n", (a, b) => (b * (a << 64) + a * b) >> 64);
    yield return Of("(a * -3n) >> 64n", (a, _) => (a * -3) >> 64);
    yield return Of("(a * 18446744073709551616n) >> 64n", (a, _) => a);
    yield return Of("(((a * b) & 340282366920938463463374607431768211455n) >> 64n) + a", (a, b) => ((a * b) >> 64) + a);
  }

  /// <summary>Test design 4 and 5.</summary>
  [TestCaseSource(nameof(Expressions))]
  public void AnOperator_IsExactModulo128Bits(string expression, Func<BigInteger, BigInteger, BigInteger> value) => Holds(Two("", expression), value);

  /// <summary>Test design 5: a shift inside brings down bits a pair does not have, where the number may have more than 128.</summary>
  [TestCase("((a * b * b) >> 8n) * b >> 64n")]
  [TestCase("((a - b) >> 8n) * b >> 64n")]
  [TestCase("((a / (b + 1n)) * (a << 130n)) >> 64n")]
  [TestCase("(a * b) >> (b & 63n)")]
  [TestCase("((a * b) << (b & 63n)) >> 64n")]
  [TestCase("(((a * b) >> (b & 63n)) * a) >> 64n")]
  [TestCase("((((a * b) / 3n) >> 3n) * a) >> 64n")]
  public void AnotherExpression_StaysExact(string expression) {
    var module = Two("", expression);
    var words = Run(module);
    Assert.That(Arithmetic(words, "g"), Is.Not.Empty);
    foreach (var (a, b) in _words.SelectMany(a => _words.Select(b => (a.ToString(CultureInfo.InvariantCulture), b.ToString(CultureInfo.InvariantCulture)))))
      Assert.That(Called(words, "f", a, b), Is.EqualTo(Called(module, "f", a, b)));
  }

  /// <summary>Test design 5: a power is multiplied out in statements of its own, whose variables are pairs too (#3645).</summary>
  [TestCase("(a ** 3n) >> 64n")]
  [TestCase("(-(a ** 3n)) >> 64n")]
  [TestCase("(a * b + a ** 3n) >> 64n")]
  [TestCase("((a ** 3n) << 3n) >> 64n")]
  public void APower_IsExactModulo128Bits(string expression) {
    var module = Two("", expression);
    var words = Run(module);
    Assert.That(Arithmetic(words, "g"), Is.Empty);
    foreach (var (a, b) in _words.SelectMany(a => _words.Select(b => (a.ToString(CultureInfo.InvariantCulture), b.ToString(CultureInfo.InvariantCulture)))))
      Assert.That(Called(words, "f", a, b), Is.EqualTo(Called(module, "f", a, b)));
  }

  /// <summary>Test design 6: a variable that is read low, by shifts, or by another pair.</summary>
  [TestCase("const p = a * b;", "p ^ (p >> 64n)", "p")]
  [TestCase("const p = a * b; const q = p + a;", "q >> 64n", "p q")]
  [TestCase("let p = a * b; p = p + (p >> 64n) * 5n; p = p * p + b;", "p + (p >> 40n)", "p")]
  [TestCase("let p; p = a * b; p = p << 64n;", "p >> 64n", "p")]
  [TestCase("let p = a * b; p = (p << 64n) | b;", "p >> 32n", "p")]
  [TestCase("let p = 1n; for (let i = 0; i < 9; i++) { const q = p * a + b; p = cut(q ^ (q >> 64n)); }", "p ^ a", "q")]
  [TestCase("let p = 0n; for (let i = 0; i < 9; i++) { p += a; if ((p & 1n) === 1n) continue; p *= b; }", "p >> 64n", "p")]
  [TestCase("let p = a; if (a > b) p = a * b; else p = b - a;", "p >> 64n", "p")]
  [TestCase("const p = a * b;", "p > 5n ? p >> 64n : 1n", "p")]
  [TestCase("const p = a * b; const low = Number(p & 0xFFn);", "(p >> 64n) + BigInt(low)", "p")]
  public void AVariableReadInHalves_IsTwoLongs(string statements, string result, string variables) {
    var module = Two(statements, result);
    var words = Run(module);
    Assert.That(Arithmetic(words, "g"), Is.Empty);
    Assert.That(Of(words, IrType.U64), Is.SupersetOf(variables.Split(' ').SelectMany(name => new[] { $"g.{name}$low", $"g.{name}$high" })));
    Agree(module, words);
  }

  /// <summary>Test design 7: a variable that is read whole or that something else writes.</summary>
  [TestCase("const p = a * b + a * b;", "p >> 65n")]
  [TestCase("const p = a * b;", "(p >> 64n) + BigInt(p.toString().length)")]
  [TestCase("const p = a * b; const q = p + 1n;", "(p >> 64n) + q / 3n")]
  [TestCase("let p = a * b; p = p / 3n;", "p >> 64n")]
  [TestCase("const p = a * b; const later = () => p >> 64n;", "later()")]
  [TestCase("let p = 0n; [1n, 2n].forEach(k => { const own = a * b * k; p = cut(own >> 64n) + p; });", "p >> 1n")]
  public void AVariableReadWhole_StaysExact(string statements, string result) {
    var module = Two(statements, result);
    var words = Run(module);
    Assert.That(Of(words, IrType.U64).Where(name => name.StartsWith("g.p$", StringComparison.Ordinal)), Is.Empty);
    Agree(module, words);
  }

  /// <summary>Test design 7: a parameter keeps what it is given.</summary>
  [Test]
  public void AParameterReadInHalves_StaysABigInteger() {
    var module = Script(Cut + """
      /** @param {bigint} v @param {number} n @returns {bigint} */
      function half(v, n) { return n > 0 ? half(v + 1n, n - 1) : cut(v ^ (v >> 64n)); }
      export function f(n) { return half(BigInt(n) << 63n, 2).toString(); }
      """);
    Assert.That(Of(Same(module), IrType.BigInt), Does.Contain("half.v"));
  }

  private static void Agree(IrModule module, IrModule words) {
    var pairs = _words.SelectMany(a => _words.Select(b => (A: a.ToString(CultureInfo.InvariantCulture), B: b.ToString(CultureInfo.InvariantCulture)))).ToList();
    var expected = pairs.Select(pair => Called(module, "f", pair.A, pair.B)).ToList();
    Assert.That(pairs.Select(pair => Called(words, "f", pair.A, pair.B)), Is.EqualTo(expected));
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module)), $$"""
      public class Harness { public static void main(String[] args) {
        String[] words = { {{string.Join(", ", _words.Select(word => $"\"{word}\""))}} };
        for (String a : words) for (String b : words) System.out.println(Words.f(a, b));
      } }
      """).Split('\n'), Is.EqualTo(expected));
  }

  /// <summary>Test design 9: the parts run once and in their order, one that throws before those behind it.</summary>
  [Test]
  public void PartsWithEffects_RunOnceInTheirOrder() {
    var module = Script(Cut + """
      let log = '';
      /** @param {string} name @param {bigint} v @returns {bigint} */
      function note(name, v) { log += name; if (v === 7n) throw new Error('seven at ' + log); return cut(v); }
      export function f(n) {
        log = '';
        let x = BigInt(n);
        try {
          const p = note('a', x) * note('b', x + 5n) - note('c', x + 4n);
          const q = ((x * M) + (x = 3n) * (x + M)) >> 64n;
          return cut(p >> 64n) + ' ' + cut(q) + ' ' + cut(p) + log;
        } catch (e) { return e.message; }
      }
      """);
    Same(module);
    int[] numbers = [0, 2, 3, 7, 64];
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module)), $$"""public class Harness { public static void main(String[] args) { for (int n : new int[] { {{string.Join(", ", numbers)}} }) System.out.println(Words.f(n)); } }""").Split('\n'),
      Is.EqualTo(numbers.Select(n => Called(module, "f", (double)n))));
    Assert.That(Called(module, "f", 7.0), Is.EqualTo("seven at a"));
  }

  /// <summary>Test design 6: a pair in the condition of a loop, where its statements cannot stand in front.</summary>
  [Test]
  public void AProductInTheConditionOfALoop_IsComputedForEveryPass() {
    var module = Script(Cut + "export function f(n) { let a = cut(BigInt(n) + 1n), i = 0; while (i < 50 && cut(((a * 0x9E3779B97F4A7C15n + a) >> 64n) ^ a) !== 5n) { a = cut(a * 3n + 1n); i++; } return i + ' ' + a; }");
    Assert.That(Arithmetic(Same(module)), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module)), "public class Harness { public static void main(String[] args) { for (int n = 0; n < 9; n++) System.out.println(Words.f(n)); } }").Split('\n'),
      Is.EqualTo(Enumerable.Range(0, 9).Select(n => Called(module, "f", (double)n))));
  }

  /// <summary>Test design 9: no statement inside of an expression may await, so such a product stays one of <c>BigInteger</c>; a variable takes it.</summary>
  [TestCase("return cut((cut(await one(a)) * b) >> 64n);", false)]
  [TestCase("const p = cut(await one(a)) * b; return cut(p >> 64n);", true)]
  public void AProductThatAwaits_IsEmitted(string body, bool isPair) {
    var words = Run(Script(Cut + $$"""
      /** @param {bigint} v @returns {Promise<bigint>} */
      async function one(v) { return cut(v); }
      /** @param {bigint} x @param {bigint} y @returns {Promise<bigint>} */
      async function g(x, y) { const a = cut(x), b = cut(y); {{body}} }
      export async function f(n) { const v = await g(BigInt(n), M); return v.toString(); }
      """));
    Assert.That(Arithmetic(words, "g"), isPair ? Is.Empty : Is.Not.Empty);
    Assert.That(JvmEmitter.Check(Legal(words)), Is.Empty);
  }

  /// <summary>Test design 6: a variable that is bound or stepped inside of an expression is no pair.</summary>
  [Test]
  public void AVariableBoundInsideAnExpression_StaysABigInteger() {
    var p = L("p", IrType.BigInt);
    var module = new IrModule("Words", [Function("f", IrType.BigInt, [], [
      new IrDeclare(p, new IrBigConst(BigInteger.One << 90)),
      new IrReturn(Bin(IrBinaryOp.And, Bin(IrBinaryOp.Add,
        Bin(IrBinaryOp.ShiftRight, new IrBind(p, Bin(IrBinaryOp.Multiply, R(p), new IrBigConst(3))), new IrConst(IrType.I32, 64)),
        Bin(IrBinaryOp.ShiftRight, R(p), new IrConst(IrType.I32, 63))), new IrBigConst(ulong.MaxValue)))
    ])]);
    var words = Run(module);
    Assert.That(Of(words, IrType.BigInt), Does.Contain("f.p"));
    Assert.That((Called(words, "f"), Called(module, "f")), Is.EqualTo(("603979776", "603979776")));
  }

  /// <summary>Test design 6: a step inside of an expression, here of a counter, is a part that runs once.</summary>
  [Test]
  public void ACounterSteppedInsideAProduct_StepsOnce() {
    var module = Script(Cut + "export function f(n) { let i = 0; const a = cut(BigInt(n) * 0x9E3779B97F4A7C15n); const w = [3n, 5n, 7n]; const p = a * cut(w[i++]) + cut(w[i++]) * a; return cut(p >> 64n) + ' ' + cut(p) + ' ' + i; }");
    Assert.That(Of(Same(module), IrType.U64), Does.Contain("f.p$high"));
    Assert.That(RunHarness(JvmEmitter.Emit(Legal(module)), "public class Harness { public static void main(String[] args) { for (int n = 0; n < 9; n++) System.out.println(Words.f(n)); } }").Split('\n'),
      Is.EqualTo(Enumerable.Range(0, 9).Select(n => Called(module, "f", (double)n))));
  }

  // Test design 8: the ranges.

  private static readonly BigInteger _power120 = BigInteger.One << 120;
  private static readonly BigInteger _power128 = BigInteger.One << 128;

  private static JvmWholeRange Up(BigInteger to) => JvmWholeRange.Of(BigInteger.Zero).With(JvmWholeRange.Of(to));

  private static JvmWholeRange Shifted(JvmWholeRange range, int count) => JvmWholeRange.Of(IrBinaryOp.ShiftRight, range, JvmWholeRange.Of(new BigInteger(count)));

  /// <summary>A number shifted by 64 is a word up to 2^128 - 1.</summary>
  [TestCase(119, true)]
  [TestCase(120, true)]
  [TestCase(127, true)]
  [TestCase(128, false)]
  [TestCase(200, false)]
  public void AConstantShiftedBy64_IsAWordBelow128Bits(int bit, bool isWord) {
    Assert.That(Shifted(JvmWholeRange.Of(BigInteger.One << bit), 64).IsIn(JvmWholeRange.Word), Is.EqualTo(isWord));
    Assert.That(Shifted(JvmWholeRange.Of((BigInteger.One << bit) - 1), 64).IsIn(JvmWholeRange.Word), Is.EqualTo(bit <= 128));
    Assert.That(Shifted(JvmWholeRange.Of(-(BigInteger.One << bit)), 64).IsIn(JvmWholeRange.Word), Is.False);
  }

  /// <summary>Every operator at the ends of 120 and 128 bits: the results are in the range it gives.</summary>
  [Test, Combinatorial]
  public void AnOperator_GivesARangeWithItsResults([Values(IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply, IrBinaryOp.And, IrBinaryOp.Or, IrBinaryOp.Xor, IrBinaryOp.Divide, IrBinaryOp.Remainder, IrBinaryOp.ShiftLeft, IrBinaryOp.ShiftRight)] IrBinaryOp op, [Values] bool isNegative) {
    BigInteger[] numbers = [0, 1, 5, 7, 8, 63, 64, 120, 127, 128, ulong.MaxValue, _power120 - 1, _power120, _power120 + 1, _power128 - 1, _power128, _power128 * 9];
    foreach (var left in numbers.Select(number => isNegative ? -number : number))
      foreach (var right in numbers.Where(number => op is not (IrBinaryOp.Divide or IrBinaryOp.Remainder) || !number.IsZero).Where(number => op is not (IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight) || number <= 128)) {
        var result = op switch {
          IrBinaryOp.Add => left + right,
          IrBinaryOp.Subtract => left - right,
          IrBinaryOp.Multiply => left * right,
          IrBinaryOp.And => left & right,
          IrBinaryOp.Or => left | right,
          IrBinaryOp.Xor => left ^ right,
          IrBinaryOp.Divide => BigInteger.Divide(left, right),
          IrBinaryOp.Remainder => BigInteger.Remainder(left, right),
          IrBinaryOp.ShiftLeft => left << (int)right,
          _ => left >> (int)right
        };
        foreach (var from in new[] { JvmWholeRange.Of(left), Up(left) })
          foreach (var by in new[] { JvmWholeRange.Of(right), Up(right) })
            Assert.That(Has(JvmWholeRange.Of(op, from, by), result), $"{left} {op} {right} = {result}");
      }
  }

  /// <summary>What a comparison leaves of a range still has the numbers it holds for.</summary>
  [Test]
  public void AComparison_LeavesTheNumbersItHoldsFor([Values(IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual, IrBinaryOp.Equal, IrBinaryOp.NotEqual)] IrBinaryOp op) {
    BigInteger[] numbers = [0, 1, ulong.MaxValue, _power120 - 1, _power120, _power120 + 1, _power128 - 1, _power128];
    foreach (var left in numbers)
      foreach (var right in numbers) {
        var holds = op switch {
          IrBinaryOp.Less => left < right,
          IrBinaryOp.LessOrEqual => left <= right,
          IrBinaryOp.Greater => left > right,
          IrBinaryOp.GreaterOrEqual => left >= right,
          IrBinaryOp.Equal => left == right,
          _ => left != right
        };
        if (holds)
          Assert.That(Up(left).Where(op, JvmWholeRange.Of(right)) is { } rest && Has(rest, left), $"{left} {op} {right}");
      }
  }

  /// <summary>Whether a number may be in a range: below 2^120 it is told exactly, up to 2^128 - 1 by the word it is shifted to.</summary>
  private static bool Has(JvmWholeRange range, BigInteger number) {
    if (BigInteger.Abs(number) < _power120)
      return JvmWholeRange.Of(number).IsIn(range);
    if (number.Sign < 0)
      return !range.IsIn(JvmWholeRange.Natural) && range.Low < -(Int128)(_power120 - 1);
    return number < _power128 ? range.High >= JvmWholeRange.Double.High : range.High >= JvmWholeRange.Natural.High;
  }

}
