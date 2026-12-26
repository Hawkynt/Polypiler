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
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The 64-bit words of BigInt that the JVM backend holds in a <c>long</c> (#3224). The oracles are the interpreter on the
/// module before the pass, <c>ulong</c> and <see cref="BigInteger"/> of .NET, and java.
/// </summary>
[TestFixture]
public sealed class JvmWordsTests {

  internal const string Helpers = """
    const M = 0xFFFFFFFFFFFFFFFFn;
    /** @param {bigint} a @param {bigint} b @returns {bigint} */
    function xor(a, b) { return a ^ b; }
    /** @param {bigint} v @param {number} n @returns {bigint} */
    function rotr(v, n) { n &= 63; if (n === 0) return v & M; return ((v >> BigInt(n)) | (v << BigInt(64 - n))) & M; }

    """;

  /// <summary>Rounds of a hash: bytes packed into words, an array of them, a table, helpers.</summary>
  private const string Hash = Helpers + """
    const K = [0x428a2f98d728ae22n, 0xf137449123ef65cdn];
    export function f(seed, rounds) {
      const w = [0n, 0n, 0n, 0n];
      for (let t = 0; t < 4; t++) {
        let v = 0n;
        for (let i = 0; i < 8; i++) v = (v << 8n) | BigInt((seed * (t * 8 + i + 1)) & 255);
        w[t] = v;
      }
      let a = w[0], e = w[1];
      for (let t = 0; t < rounds; t++) {
        const s = xor(rotr(a, 14), rotr(e, t));
        const x = (s + w[t & 3] + K[t & 1]) & M;
        a = (x + xor(a, e)) & M;
        e = xor(e, x);
        w[t & 3] = a;
      }
      return (a ^ e).toString();
    }
    """;

  private static readonly int[] _numbers = [0, 1, 2, 3, 7, 63, 64, 200];

  internal static IrModule Script(string source) {
    var imported = JavaScriptFrontend.Import("Words.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Words" };
  }

  /// <summary>What a call gives or how it fails; only a module without globals can be called within a budget.</summary>
  internal static string Called(IrModule module, string function, params object[] arguments) {
    try {
      return Convert.ToString(module.Globals.Count > 0 ? IrInterpreter.Call(module, function, arguments) : IrInterpreter.Call(module, function, arguments, 2_000_000), CultureInfo.InvariantCulture)!;
    } catch (Exception thrown) when (thrown is IrTrapException or IrException or IrBudgetException or NullReferenceException) {
      return thrown.GetType().Name + ": " + thrown.Message;
    }
  }

  internal static IrModule Run(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var words = JvmWords.Run(module);
    Assert.That(IrVerifier.Verify(words), Is.Empty);
    return words;
  }

  /// <summary>Holds what the exported function <c>f</c> of one number gives against what it gave before the pass.</summary>
  internal static IrModule Same(IrModule module) {
    var words = Run(module);
    foreach (var number in _numbers) {
      object[] arguments = [.. module.Functions.Single(function => function.Name == "f").Parameters.Select(parameter => parameter.Type == IrType.F64 ? (object)(double)number : number)];
      Assert.That(Called(words, "f", arguments), Is.EqualTo(Called(module, "f", arguments)), $"f({number})");
    }

    return words;
  }

  /// <summary>The variables, parameters and results of a type, as <c>function.name</c>, a result without a name.</summary>
  internal static string[] Of(IrModule module, IrType type) => [.. module.Functions.SelectMany(function => function.Parameters.Concat(function.Locals).Distinct().Where(local => local.Type == type).Select(local => $"{function.Name}.{local.Name}")
    .Concat(function.ReturnType == type ? [function.Name] : []))];

  /// <summary>Test design 1: nothing of a hash is left on <c>bigint</c> but what its array and its table hold.</summary>
  [Test]
  public void AHash_ComputesOnWords() {
    var words = Same(Script(Hash));
    Assert.That(Of(words, IrType.U64), Is.SupersetOf(new[] { "f.v", "f.a", "f.e", "f.x", "rotr", "rotr.v" }));
    Assert.That(Of(words, IrType.BigInt).Where(name => name.StartsWith("f.", StringComparison.Ordinal) || name.StartsWith("rotr", StringComparison.Ordinal)), Is.Empty);
    Assert.That(words.Functions.Where(function => function.Name is "f" or "rotr").SelectMany(function => IrTree.Nodes(function.Body)).Where(node => node is IrBinary { Type.IsBigInt: true }), Is.Empty);
  }

  /// <summary>Test design 1: java against the same rounds in <c>ulong</c>.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void AHash_GivesOnJavaWhatUlongGives(string profile) {
    static ulong Rounds(int seed, int rounds) {
      var w = Enumerable.Range(0, 4).Select(t => Enumerable.Range(1, 8).Aggregate(0UL, (v, i) => (v << 8) | (byte)(seed * ((t * 8) + i)))).ToArray();
      ulong[] k = [0x428a2f98d728ae22, 0xf137449123ef65cd];
      var (a, e) = (w[0], w[1]);
      for (var t = 0; t < rounds; ++t) {
        var x = unchecked((BitOperations.RotateRight(a, 14) ^ BitOperations.RotateRight(e, t)) + w[t & 3] + k[t & 1]);
        (a, e) = (unchecked(x + (a ^ e)), e ^ x);
        w[t & 3] = a;
      }

      return a ^ e;
    }

    var target = JvmProfile.Parse(profile);
    var module = JvmEmitter.Legalize(Script(Hash), () => PrecomputedImplementations.Module, target);
    Assert.That(JvmEmitter.Check(module, target), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(module, target), """
      public class Harness {
        public static void main(String[] args) {
          for (int seed = 0; seed < 200; seed++) System.out.println(Words.f(seed, seed));
        }
      }
      """).Split('\n'), Is.EqualTo(Enumerable.Range(0, 200).Select(seed => Rounds(seed, seed).ToString(CultureInfo.InvariantCulture))));
  }

  /// <summary>Test design 4 to 7 and 10: a variable that is a word, whatever writes it, in every kind of statement.</summary>
  [TestCase("let z = 0n; for (let i = 0; i < 8; i++) z = (z << 8n) | 255n; return z.toString();")]
  [TestCase("let z = 0n; let i = 0; do { z = (z << 8n) | 255n; i++; } while (i < 8); return z.toString();")]
  [TestCase("let z = 1n; let i = 63; while (i > 0) { z = z * 2n; i -= 1; } return z.toString();")]
  [TestCase("let z = 0n; for (let i = 0; i < 256; i++) z = z + 0xFFFFFFFFFFFFFFn; return z.toString();")]
  [TestCase("let z = w[1]; z = xor(z * z * z - 5n & M, z); return z.toString();")]
  [TestCase("let z = w[1]; z = xor(~z + (-z) & M, z); return z.toString();")]
  [TestCase("let z = 7n; for (let i = 0; i < n; i++) { if (i === 3) continue; if (i === 9) break; z = (z * 31n + BigInt(i)) & M; } return z.toString();")]
  [TestCase("let z = 7n; for (const x of [1n, 2n, 3n]) { z = (z * 31n + x) & M; } return z.toString();")]
  [TestCase("let z = 7n; switch (n) { case 1: z = 8n; break; case 2: z = M; default: z = z >> 1n; } return z.toString();")]
  [TestCase("let z = 7n; switch (n) { case 1: z = 8n; break; case 2: return 'two'; } return z.toString();")]
  [TestCase("let z = 7n; try { z = M; if (n > 2) throw new Error('large'); z = 9n; } catch (e) { z = 3n; } return z.toString();")]
  [TestCase("let z = 0n; for (let i = 0; !(i >= 8); i++) z = (z << 8n) | 255n; return z.toString();")]
  [TestCase("let z = 0n; for (let i = 0; i < 8 && i !== 20; i++) z = (z << 8n) | 255n; return z.toString();")]
  [TestCase("let z = 0n; for (let i = 0; i < 8 || i < 4; i++) z = (z << 8n) | 255n; return z.toString();")]
  [TestCase("let z = 0n, i = 0; while (true) { if (i > 30 || i < 0) break; i++; z = (z * 5n + 1n) & M; } return z.toString();")]
  [TestCase("let z = 0n; for (let i = 0; i > 5 && i < n; i++) z = z - 1n; return z.toString();")]
  [TestCase("let z = 7n; const s = new Set([1n, 2n, M]); for (const x of s) z = (z * 31n + x) & M; return z.toString();")]
  [TestCase("let z = 7n; const m = new Map([[1, 5n], [2, M]]); z = xor(m.get(n) ?? 3n, z); return z.toString();")]
  [TestCase("let z = 7n; for (const x of words()) z = (z * 31n + (x & M)) & M; return z.toString();")]
  [TestCase("let z = n > 2 ? M : 1n; return (z >> 3n).toString();")]
  [TestCase("let z = 5n; z++; ++z; z--; const y = z++; return (z * 10n + y).toString();")]
  [TestCase("let z = BigInt(n) & 0xFFn; return String(z > 5n) + String(z === 7n) + String(5n <= z) + String(z < M) + String(z !== 1n) + String(z >= 64n);")]
  [TestCase("let z = (BigInt(n) + 1n) & M; return (z / 3n).toString() + (z % 3n).toString() + (1000n / z).toString();")]
  [TestCase("let z = (BigInt(n) * 0x123456789ABCDEFn) & M; return Number(z & 0xFFn) + Number(z >> 60n) + Number(z);")]
  [TestCase("let z = (BigInt(n) * 0x123456789ABCDEFn) & M; return Number(z) * 0.5;")]
  [TestCase("let z = BigInt.asUintN(64, BigInt(n) - 3n); return z.toString();")]
  public void AWord_IsHeldInALong(string body) => Assert.That(Of(Same(Script(Helpers + $"function* words() {{ yield 1n; yield M; }} export function f(n) {{ const w = [1n, 2n, M]; {body} }}")), IrType.BigInt), Does.Not.Contain("f.z"));

  /// <summary>Test design 3 to 7: a variable that some path makes more than a word, or less, keeps its value.</summary>
  [TestCase("let z = 0n; for (let i = 0; i < 9; i++) z = (z << 8n) | 255n; return z.toString();")]
  [TestCase("let z = 1n; let i = 64; while (i > 0) { z = z * 2n; i -= 1; } return z.toString();")]
  [TestCase("let z = 0n; for (let i = 0; i < n; i++) z = z * 3n + 1n; return z.toString();")]
  [TestCase("let z = 0n; for (let i = 0; i < 257; i++) z = z + 0xFFFFFFFFFFFFFFn; return z.toString();")]
  [TestCase("let z = BigInt(n) - 1n; return z.toString();")]
  [TestCase("let z = -5n; for (let i = 0; i < n; i++) z = z / 2n; return (z % 3n).toString();")]
  [TestCase("let z = M + 1n; return (z & M).toString() + z.toString();")]
  [TestCase("let z = M * M * M * M; return (z >> 200n).toString();")]
  [TestCase("let z = 1n << BigInt(n); return z.toString();")]
  [TestCase("let z = (M << BigInt(n)) >> 1n; return z.toString();")]
  [TestCase("let z = 7n; const grow = () => { z = z * z; }; for (let i = 0; i < 7; i++) grow(); return z.toString();")]
  [TestCase("let z = 7n; try { z = M * M; if (n > 2) throw new Error('large'); z = 9n; } catch (e) { return z.toString(); } return z.toString();")]
  [TestCase("let z = ~BigInt(n); return z.toString();")]
  [TestCase("let z = 7n; try { z = M; if (n > 2) throw new Error('large'); z = 9n; } catch (e) { z = z >> 1n; } return z.toString();")]
  [TestCase("let z = 7n; for (let i = 0; i < 3; i++) { try { if (i === n) break; z = z * 2n; } finally { z = z & 0xFFn; } } return z.toString();")]
  public void ANumberThatIsNoWord_StaysExact(string body) => Assert.That(Of(Same(Script(Helpers + $"export function f(n) {{ {body} }}")), IrType.BigInt), Does.Contain("f.z"));

  /// <summary>Test design 6: once one element may be more than a word, nothing read from an array is taken as one.</summary>
  [TestCase("w[1] = -1n;", false)]
  [TestCase("w[1] = M + 1n;", false)]
  [TestCase("w.push(BigInt(n) - 1n);", false)]
  [TestCase("w = w.map(x => x * M);", false)]
  [TestCase("w[1] = M;", true)]
  [TestCase("w.push(BigInt(n) & M);", true)]
  public void AnElement_IsAWordWhereEachOneIs(string store, bool isWord) {
    var words = Same(Script(Helpers + $"export function f(n) {{ let w = [1n, 2n, 3n]; {store} let z = w[0]; for (let i = 1; i < 3; i++) z = xor(z, w[i]); return z.toString(); }}"));
    Assert.That(Of(words, IrType.BigInt).Contains("f.z"), Is.EqualTo(!isWord));
  }

  /// <summary>Test design 7: what others than the module call takes any number.</summary>
  [Test]
  public void WhatOthersCall_KeepsItsParameters() {
    var module = Script(Helpers + """
      /** @param {bigint} x @returns {bigint} */
      export function open(x) { return (x * 3n) & M; }
      class Mixer {
        /** @param {bigint} key */
        constructor(key) { this.key = key & M; }
        /** @param {bigint} x @returns {bigint} */
        mix(x) { return (x ^ this.key) + 1n; }
      }
      /** @param {bigint} x @returns {bigint} */
      function square(x) { let z = x; z = z * x; return z; }
      /** @param {bigint} x @returns {bigint} */
      function inner(x) { let z = x; z = (z * x) & M; return z; }
      /** @param {bigint} x @returns {bigint} */
      function never(x) { return x > 5n ? never(inner(x * M)) : x; }
      export function f(n) {
        const mixer = new Mixer(BigInt(n) * M);
        return inner(5n).toString() + open(M * M).toString() + mixer.mix(M * M).toString() + square(M * M).toString() + inner(BigInt(n) & M).toString();
      }
      """);
    var words = Same(module);
    Assert.That(Of(words, IrType.U64), Is.SupersetOf(new[] { "inner", "inner.x" }));
    Assert.That(Of(words, IrType.BigInt), Is.SupersetOf(new[] { "open.x", "never.x" }));
    Assert.That(Called(words, "open", BigInteger.One << 70), Is.EqualTo("0"));
    Assert.That(Called(words, "open", -BigInteger.One), Is.EqualTo((ulong.MaxValue - 2).ToString(CultureInfo.InvariantCulture)));
  }

  /// <summary>Test design 6 and 7: a global the module writes, whose first value counts as well.</summary>
  [TestCase("5n", true)]
  [TestCase("-5n", false)]
  public void AGlobal_IsReadAsAWordWhereEachValueIsOne(string first, bool isWord) {
    var words = Same(Script(Helpers + $"let state = {first}; function next() {{ const old = state; state = (state * 0x5851F42D4C957F2Dn + 1n) & M; return old; }} export function f(n) {{ let z = next(); z = xor(z, next()); return z.toString() + n; }}"));
    Assert.That(Of(words, IrType.U64).Contains("f.z"), Is.EqualTo(isWord));
  }

  /// <summary>A helper that cuts what it is given, one that calls itself, and a chain of two (#3357).</summary>
  private const string Cutting = Helpers + """
    /** @param {bigint} v @returns {bigint} */
    function cut(v) { let word = v & M; word = word ^ (word >> 7n); return word; }
    /** @param {bigint} v @param {number} n @returns {bigint} */
    function turn(v, n) { v = v & M; n &= 63; if (n === 0) return v; return ((v >> BigInt(n)) | (v << BigInt(64 - n))) & M; }
    /** @param {bigint} v @param {number} n @returns {bigint} */
    function again(v, n) { return n > 0 ? again(v * 3n + 1n, n - 1) : cut(v); }
    /** @param {bigint} x @returns {bigint} */
    export function open(x) { return x & M; }

    """;

  /// <summary>#3357, test design 1: java against the same steps in <c>ulong</c>; no product is left on <c>bigint</c>.</summary>
  [Test]
  public void AHelperThatCuts_TakesTheLowWordOnJava() {
    static ulong Cut(ulong v) => v ^ (v >> 7);
    static ulong Again(ulong v, int n) => n > 0 ? Again(unchecked((v * 3) + 1), n - 1) : Cut(v);
    static string Expected(int n) {
      var product = unchecked((ulong)(n - 100L) * 0xBF58476D1CE4E5B9);
      return Cut(unchecked(BitOperations.RotateRight((product * product) - 5, n) + Again(product, n & 7))).ToString(CultureInfo.InvariantCulture);
    }

    var module = Script(Cutting + """
      export function f(n) {
        const seed = BigInt(n) - 100n;
        const product = seed * 0xBF58476D1CE4E5B9n;
        return cut(turn(product * product - 5n, n) + again(product, n & 7)).toString();
      }
      """);
    var words = Same(module);
    Assert.That(Of(words, IrType.U64), Is.SupersetOf(new[] { "cut.v", "turn.v", "again.v", "f.seed", "f.product" }));
    Assert.That(words.Functions.Where(function => function.Name is "f" or "cut" or "turn" or "again").SelectMany(function => IrTree.Nodes(function.Body)).Where(node => node is IrBinary { Type.IsBigInt: true }), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module)), """
      public class Harness {
        public static void main(String[] args) {
          for (int n = 0; n < 200; n++) System.out.println(Words.f(n));
        }
      }
      """).Split('\n'), Is.EqualTo(Enumerable.Range(0, 200).Select(Expected)));
  }

  /// <summary>#3357, test design 2, 4, 6 and 7: a number that is no word, of which every read needs the low bits alone.</summary>
  [TestCase("return ((z + 1n) & M).toString();")]
  [TestCase("return ((1n - z) & M).toString();")]
  [TestCase("return ((z * z) & M).toString();")]
  [TestCase("return (z & 0xFFFFn).toString();")]
  [TestCase("return ((z | 5n) & M).toString();")]
  [TestCase("return ((z ^ (~z * 3n)) & M).toString();")]
  [TestCase("return ((-z) & M).toString();")]
  [TestCase("return ((z << 63n) & M).toString();")]
  [TestCase("return BigInt.asUintN(64, z).toString();")]
  [TestCase("return BigInt.asUintN(32, z).toString() + BigInt.asIntN(64, z).toString();")]
  [TestCase("return ((n > 2 ? z : -z) & M).toString();")]
  [TestCase("let y = z * 7n; y = y - z; return (y & M).toString();")]
  [TestCase("z = z & M; return (z >> 3n).toString() + (z / 3n).toString() + (z > 9n).toString();")]
  [TestCase("for (let i = 0; i < n; i++) z = z * 31n + 7n; return cut(z).toString();")]
  [TestCase("return open(z).toString();")]
  [TestCase("return cut(z * z).toString() + turn(z, n).toString() + again(z, 3).toString();")]
  public void ANumberCutWhereItIsRead_IsHeldInALong(string body) => Assert.That(Of(Same(Script(Cutting + Cut(body))), IrType.BigInt), Does.Not.Contain("f.z").And.Not.Contain("f.y"));

  /// <summary>#3357, test design 2 and 5: one read that needs more keeps the number whole.</summary>
  [TestCase("return ((z << 64n) & M).toString();")]
  [TestCase("return ((z >> 1n) & M).toString();")]
  [TestCase("return ((z / 3n) & M).toString();")]
  [TestCase("return ((z % 1000n) & M).toString();")]
  [TestCase("return String(z > 5n);")]
  [TestCase("return z === 5n ? 'five' : 'other';")]
  [TestCase("return z.toString();")]
  [TestCase("return Number(z);")]
  [TestCase("const w = [z]; return w[0].toString();")]
  [TestCase("const later = () => z & M; return later().toString();")]
  [TestCase("const y = z; return y.toString();")]
  [TestCase("const y = z * 3n; return (y >> 1n).toString() + (z & M).toString();")]
  [TestCase("return ((z & M) + (z >> 64n)).toString();")]
  [TestCase("return high(z).toString();")]
  [TestCase("return through(z, n).toString();")]
  public void ANumberReadWhole_StaysExact(string body) => Assert.That(Of(Same(Script(Cutting + """
    /** @param {bigint} x @returns {bigint} */
    function high(x) { let y = x; y = y >> 64n; return y; }
    /** @param {bigint} x @param {number} n @returns {bigint} */
    function through(x, n) { return n > 0 ? through(x + 1n, n - 1) : high(x); }

    """ + Cut("if (n < 0) return through(5n, 1).toString(); " + body))), IrType.BigInt), Does.Contain("f.z"));

  /// <summary>A function of a number above 2^64, or below 0.</summary>
  private static string Cut(string body) => $"export function f(n) {{ let z = (BigInt(n) - 3n) * 0xFFFFFFFFFFFFFFFFFFFFn; {body} }}";

  /// <summary>#3357, test design 3: arguments around the ends of a word.</summary>
  [Test]
  public void AnArgumentAroundTheEndsOfAWord_IsCut() {
    var words = Same(Script(Cutting + """
      export function f(n) {
        const power = 1n << BigInt(n);
        return [power - 1n, power, power + 1n, -power, -1n, power * power].map(v => cut(v)).concat([cut(power - 1n), cut(power + 1n), cut(-power), turn(power * power, n)]).map(v => v.toString()).join(' ');
      }
      """));
    Assert.That(Of(words, IrType.U64), Does.Contain("turn.v"));
  }

  /// <summary>#3357, test design 8: an argument that traps does so where it did.</summary>
  [Test]
  public void AnArgumentThatTraps_TrapsBeforeTheCall() {
    var words = Same(Script(Cutting + "export function f(n) { return cut((9n / (BigInt(n) & 3n)) * (M + 2n)).toString(); }"));
    Assert.That(Of(words, IrType.U64), Does.Contain("cut.v"));
  }

  private static readonly IrLocal _n = L("n", IrType.I32), _i = L("i", IrType.I32), _x = L("x", IrType.BigInt), _y = L("y", IrType.BigInt), _z = L("z", IrType.BigInt);

  private static IrBigConst Big(BigInteger value) => new(value);

  private static IrExpr Masked(IrExpr value) => Bin(IrBinaryOp.And, value, Big(ulong.MaxValue));

  private static IrIf Unless(IrExpr condition, IrStmt statement) => new(new IrUnary(IrUnaryOp.LogicalNot, condition), Block(statement), null);

  private static IrThrow Thrown() => new(new IrNew(IrType.Object(IrExceptionClass.ArithmeticException), IrExceptionClass.Constructor(IrExceptionClass.ArithmeticException, 0), []));

  /// <summary>What the frontends make of other languages: steps, bindings, filters, a conditional, a thrown value.</summary>
  private static IEnumerable<TestCaseData> Built() {
    static TestCaseData Case(string name, bool isWord, params IrStmt[] body) => new TestCaseData(isWord, body).SetArgDisplayNames(name);
    IrStep Step(IrExpr target, bool up, bool postfix) => new(target, up, postfix, false);
    var ten = Bin(IrBinaryOp.Less, R(_i), I(10));
    var list = L("w", IrType.List(IrType.BigInt));
    var place = new IrLocal("r", IrType.BigInt) { Mode = IrLocalMode.Ref };
    var pointer = L("p", IrType.Pointer(IrType.I32));
    IrExpr List(params IrExpr[] elements) => new IrCollection(IrCollectionOp.ListOf, IrType.List(IrType.BigInt), elements);
    var numbers = L("v", IrType.Array(IrType.I32));
    var two = Bin(IrBinaryOp.Greater, R(_n), I(2));

    yield return Case("step of a counter", true, new IrWhile(Bin(IrBinaryOp.Less, Step(R(_i), true, true), I(8)), Block(new IrAssign(_z, Bin(IrBinaryOp.Or, Bin(IrBinaryOp.ShiftLeft, R(_z), I(7)), Big(127))))));
    yield return Case("step down", true, new IrWhile(Bin(IrBinaryOp.Greater, Step(R(_i), false, false), I(-8)), Block(new IrAssign(_z, Bin(IrBinaryOp.Or, Bin(IrBinaryOp.ShiftLeft, R(_z), I(7)), Big(127))))));
    yield return Case("step of an element", true, new IrDeclare(numbers, new IrNewArray(numbers.Type, I(2))), new IrExprStmt(Step(new IrArrayLoad(R(numbers), I(0)), false, true)), new IrAssign(_z, Masked(new IrConvert(IrType.BigInt, new IrArrayLoad(R(numbers), I(0))))));
    yield return Case("elements", true, new IrDeclare(list, List(Big(1), Big(ulong.MaxValue))), new IrAssign(_z, new IrCollection(IrCollectionOp.ListGet, IrType.BigInt, [R(list), Bin(IrBinaryOp.And, R(_n), I(1))])));
    yield return Case("each element", true, new IrForEachCollection(List(Big(1), Big(ulong.MaxValue)), EnumerationMode.Live, _x, null, Block(new IrAssign(_z, Masked(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(_z), Big(31)), R(_x)))))));
    yield return Case("reference", false, new IrDeclare(place, new IrRef(R(_z))), new IrRefStore(place, Big(-3)), new IrIf(Bin(IrBinaryOp.Less, R(_z), Big(0)), Block(new IrAssign(_y, R(_z))), null));
    yield return Case("reference to an element", false, new IrDeclare(list, List(Big(1), Big(2))), new IrDeclare(place, new IrRef(new IrCollection(IrCollectionOp.ListGet, IrType.BigInt, [R(list), I(0)]))), new IrRefStore(place, Big(-3)), new IrAssign(_z, new IrCollection(IrCollectionOp.ListGet, IrType.BigInt, [R(list), I(0)])));
    yield return Case("pointer", false, new IrDeclare(pointer, new IrIntrinsic(IrIntrinsicOp.AddressOf, pointer.Type, [R(_i)])), new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.PointerStore, IrType.Void, [R(pointer), I(-7)])), new IrAssign(_z, new IrConvert(IrType.BigInt, R(_i))));
    yield return Case("conversions of a word", true, new IrAssign(_z, Masked(new IrConvert(IrType.BigInt, R(_n)))), new IrAssign(_z, Bin(IrBinaryOp.Add, new IrConvert(IrType.BigInt, new IrConvert(IrType.U8, R(_z), IrConversion.Trap)), new IrConvert(IrType.BigInt, new IrConvert(IrType.U8, Bin(IrBinaryOp.And, R(_z), Big(15)), IrConversion.Trap)))));
    yield return Case("value of a function", true, new IrAssign(_z, Masked(new IrInvoke(IrType.BigInt, new IrFunctionRef(IrType.Function(IrType.BigInt, IrType.BigInt), "Double"), [Big(-4)]))));
    yield return Case("return of nothing", true, new IrExprStmt(new IrCall("Nothing", IrType.Void, [])));
    yield return Case("binding", true, new IrAssign(_z, Masked(Bin(IrBinaryOp.Multiply, new IrBind(_y, Masked(Bin(IrBinaryOp.Multiply, R(_z), Big(ulong.MaxValue)))), R(_y)))));
    yield return Case("binding in a comparison", true, new IrIf(Bin(IrBinaryOp.Less, new IrBind(_y, Big(9)), Big(10)), Block(new IrAssign(_z, R(_y))), null));
    yield return Case("nothing yet", true, new IrDeclare(_x, null), new IrAssign(_x, Big(3)), new IrAssign(_z, R(_x)));
    yield return Case("conditional", true, new IrAssign(_z, Masked(new IrConditional(two, Bin(IrBinaryOp.Multiply, R(_z), Big(ulong.MaxValue)), new IrConvert(IrType.BigInt, R(_n))))));
    yield return Case("conditional of one outcome", true, new IrAssign(_z, new IrConditional(B(true), Big(4), Big(-4))), new IrAssign(_z, new IrConditional(Bin(IrBinaryOp.Less, R(_z), Big(0)), Big(-4), Bin(IrBinaryOp.Add, R(_z), Big(1)))));
    yield return Case("conditional of numbers", true, new IrAssign(_z, Masked(new IrConvert(IrType.BigInt, new IrConditional(two, F64(0.5), F64(2)), IrConversion.Trap))));
    yield return Case("thrown value", true, new IrAssign(_z, new IrConditional(two, new IrThrowExpression(IrType.BigInt, Thrown().Exception), Big(4))));
    yield return Case("filter", true, new IrTry(Block(Thrown()), [new IrCatch(IrExceptionClass.ArithmeticException, null, two, Block(new IrAssign(_z, Big(6)))), new IrCatch(IrExceptionClass.Exception, null, null, Block())], Block(new IrAssign(_y, Big(1)))));
    yield return Case("finally that ends", false, new IrTry(Block(new IrAssign(_z, Big(-1))), [], Block(Thrown())), new IrAssign(_z, Big(-2)));
    yield return Case("narrowed through a conversion", true, Unless(Bin(IrBinaryOp.GreaterOrEqual, new IrConvert(IrType.I64, R(_n)), I64(0)), Thrown()), new IrAssign(_z, Bin(IrBinaryOp.ShiftLeft, new IrConvert(IrType.BigInt, R(_n)), I(33))));
    yield return Case("narrowed and widened", false, new IrWhile(ten, Block(new IrAssign(_i, Bin(IrBinaryOp.Add, R(_i), new IrConditional(two, I(1), I(2)))), new IrAssign(_z, Bin(IrBinaryOp.Subtract, R(_z), new IrConvert(IrType.BigInt, R(_i)))))));
    yield return Case("unsigned", true, new IrAssign(_z, new IrConvert(IrType.BigInt, new IrUnary(IrUnaryOp.BitNot, new IrConvert(IrType.U32, R(_n))))), new IrAssign(_z, Masked(Bin(IrBinaryOp.Add, R(_z), new IrConvert(IrType.BigInt, Bin(IrBinaryOp.ShiftRightLogical, R(_n), I(3)))))));
    yield return Case("shifts of an int", true, new IrAssign(_z, Masked(new IrConvert(IrType.BigInt, Bin(IrBinaryOp.ShiftLeft, R(_n), R(_n))))), new IrAssign(_z, Masked(Bin(IrBinaryOp.Add, R(_z), new IrConvert(IrType.BigInt, Bin(IrBinaryOp.ShiftRightLogical, I(-9), I(2)))))));
    yield return Case("saturated", true, new IrAssign(_z, new IrConvert(IrType.BigInt, new IrConvert(IrType.U8, F64(300), IrConversion.Saturate))), new IrAssign(_z, Bin(IrBinaryOp.Add, R(_z), new IrConvert(IrType.BigInt, new IrConvert(IrType.U8, F64(30), IrConversion.Saturate)))));
    yield return Case("checked", true, new IrAssign(_z, Masked(new IrConvert(IrType.BigInt, Bin(IrBinaryOp.AddChecked, R(_n), I(5))))), new IrAssign(_z, Masked(Bin(IrBinaryOp.Add, R(_z), new IrConvert(IrType.BigInt, new IrUnary(IrUnaryOp.NegateChecked, R(_n)))))));
    yield return Case("quotient of doubles", true, new IrAssign(_z, new IrConvert(IrType.BigInt, new IrConvert(IrType.U32, Bin(IrBinaryOp.Divide, F64(7), F64(2)), IrConversion.Saturate))));
    yield return Case("closure", false, new IrExprStmt(new IrLambda(IrType.Function(IrType.BigInt), [_z], [], [], Block(new IrReturn(Bin(IrBinaryOp.Multiply, R(_z), Big(-3)))))));
    yield return Case("large", false, new IrAssign(_z, Big(BigInteger.One << 125)), new IrAssign(_z, Bin(IrBinaryOp.ShiftRight, R(_z), I(1))));
    yield return Case("block of a value", true, new IrAssign(_z, new IrBlockValue(Block(new IrAssign(_y, Big(5))), Bin(IrBinaryOp.Add, R(_y), R(_z)))));
    yield return Case("helper that reads twice", true, new IrAssign(_z, new IrCall("Double", IrType.BigInt, [new IrConvert(IrType.BigInt, Bin(IrBinaryOp.And, R(_n), I(7)))])), new IrAssign(_z, Masked(new IrCall("First", IrType.BigInt, [R(_z), Bin(IrBinaryOp.Divide, Big(9), R(_z))]))));
    yield return Case("helper that leaves one out", true, new IrAssign(_z, new IrCall("First", IrType.BigInt, [Big(8), R(_y)])));
    yield return Case("helper that traps", true, new IrAssign(_z, new IrCall("Quotient", IrType.BigInt, [Big(8), new IrConvert(IrType.BigInt, Bin(IrBinaryOp.And, R(_n), I(3)))])));
    yield return Case("comparison with a helper that never returns", true, new IrIf(two, Block(new IrIf(Bin(IrBinaryOp.Less, R(_n), new IrConvert(IrType.I32, new IrCall("Fail", IrType.BigInt, []))), Block(new IrAssign(_z, Big(-1))), null)), null));
    yield return Case("helper that never returns", true, new IrIf(two, Block(new IrAssign(_z, new IrCall("Fail", IrType.BigInt, [])), new IrAssign(_z, Big(-1))), null));
  }

  /// <summary>Test design 9 and 10: every node of the IR a frontend can give, against the interpreter.</summary>
  [TestCaseSource(nameof(Built))]
  public void ANodeOfTheIr_KeepsItsValue(bool isWord, IrStmt[] body) {
    var (a, b) = (L("a", IrType.BigInt), L("b", IrType.BigInt));
    var words = Same(new IrModule("Words", [
      Function("f", IrType.BigInt, [_n], [new IrDeclare(_i, I(0)), new IrDeclare(_y, Big(1)), new IrDeclare(_z, Big(5)), .. body, new IrReturn(Bin(IrBinaryOp.Add, R(_z), Big(0)))]),
      Function("Double", false, IrType.BigInt, [a], new IrReturn(Bin(IrBinaryOp.Add, R(a), R(a)))),
      Function("First", false, IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Add, R(a), Big(1)))),
      Function("Quotient", false, IrType.BigInt, [a, b], new IrReturn(Bin(IrBinaryOp.Divide, R(a), R(b)))),
      Function("Nothing", false, IrType.Void, [], new IrReturn(null)),
      Function("Fail", false, IrType.BigInt, [], Thrown())
    ]));
    Assert.That(Of(words, IrType.U64).Contains("f.z"), Is.EqualTo(isWord));
  }

  /// <summary>Test design 7: an array a caller gives holds any number.</summary>
  [Test]
  public void AnArrayOfACaller_IsNotTakenAsWords() {
    var words = Run(Script("/** @param {bigint[]} w */ export function f(w) { let z = w[0]; z = z ^ w[1]; return z.toString(); }"));
    Assert.That(Of(words, IrType.BigInt), Does.Contain("f.z"));
  }

  /// <summary>Test design 9: what traps before traps behind the pass.</summary>
  [TestCase("return (10n / ((BigInt(n) & 7n) & M)).toString();")]
  [TestCase("return (10n % ((BigInt(n) & 7n) & M)).toString();")]
  public void AnException_IsTheOneOfBefore(string body) => Same(Script(Helpers + $"export function f(n) {{ {body} }}"));

  /// <summary>Test design 2 and 3: every operator on the ends of the words, on java, against <see cref="BigInteger"/>.</summary>
  [Test]
  public void EveryOperator_GivesOnJavaWhatBigIntegerGives() {
    ulong[] ends = [0, 1, 2, long.MaxValue, 1UL << 63, ulong.MaxValue - 1, ulong.MaxValue];
    var source = Helpers + """
      const E = [0n, 1n, 2n, 0x7FFFFFFFFFFFFFFFn, 0x8000000000000000n, 0xFFFFFFFFFFFFFFFEn, 0xFFFFFFFFFFFFFFFFn];
      /** @param {bigint} a @param {bigint} b @param {number} op @returns {bigint} */
      function one(a, b, op) {
        switch (op) {
          case 0: return (a + b) & M;
          case 1: return (a - b) & M;
          case 2: return (a * b) & M;
          case 3: return a & b;
          case 4: return a | b;
          case 5: return a ^ b;
          case 6: return b === 0n ? 0n : a / b;
          case 7: return b === 0n ? 0n : a % b;
          case 8: return (a << (b & 63n)) & M;
          case 9: return a >> (b & 63n);
          case 10: return (~a) & M;
          case 11: return (-a) & M;
          case 12: return a < b ? 1n : 0n;
          case 13: return a >= b ? 1n : 0n;
          default: return BigInt(Number(a) === Number(b));
        }
      }
      export function f(/** @type {number} */ a, /** @type {number} */ b, /** @type {number} */ op) { return one(E[a], E[b], op).toString(); }
      """.Replace("BigInt(Number(a) === Number(b))", "Number(a) === Number(b) ? 1n : 0n", StringComparison.Ordinal);
    var module = Script(source);
    var words = Run(module);
    Assert.That(Of(words, IrType.U64), Is.SupersetOf(new[] { "one", "one.a", "one.b" }));
    static BigInteger Low(BigInteger value) => value & ulong.MaxValue;
    Func<BigInteger, BigInteger, BigInteger>[] operators = [
      (a, b) => Low(a + b), (a, b) => Low(a - b), (a, b) => Low(a * b), (a, b) => a & b, (a, b) => a | b, (a, b) => a ^ b,
      (a, b) => b.IsZero ? 0 : a / b, (a, b) => b.IsZero ? 0 : a % b, (a, b) => Low(a << (int)(b & 63)), (a, b) => a >> (int)(b & 63),
      (a, _) => Low(-a - 1), (a, _) => Low(-a), (a, b) => a < b ? 1 : 0, (a, b) => a >= b ? 1 : 0, (a, b) => (double)(ulong)a == (double)(ulong)b ? 1 : 0
    ];
    Assert.That(RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module)), """
      public class Harness {
        public static void main(String[] args) {
          for (int op = 0; op < 15; op++) for (int a = 0; a < 7; a++) for (int b = 0; b < 7; b++) System.out.println(Words.f(a, b, op));
        }
      }
      """).Split('\n'), Is.EqualTo(operators.SelectMany(op => ends.SelectMany(a => ends.Select(b => op(a, b).ToString(CultureInfo.InvariantCulture))))));
  }

  /// <summary>Test design 8: a number a caller puts into a field is checked where the module reads it as a word.</summary>
  [Test]
  public void ANumberACallerPutsIntoAField_IsAnExceptionOutsideOfAWord() {
    var module = Script(Helpers + """
      export class Counter {
        constructor() { this.count = xor(0n, 1n); }
        next() { this.count = xor(this.count, 2n); return this.count.toString(); }
      }
      """);
    Assert.That(RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module)), """
      import java.math.BigInteger;
      public class Harness {
        public static void main(String[] args) {
          var counter = new Counter();
          System.out.println(counter.next());
          counter.count = BigInteger.ONE.shiftLeft(64).subtract(BigInteger.ONE);
          System.out.println(counter.next());
          for (var outside : new BigInteger[] { BigInteger.ONE.shiftLeft(64), BigInteger.ONE.negate() }) {
            counter.count = outside;
            try { System.out.println(counter.next()); } catch (ArithmeticException expected) { System.out.println("thrown"); }
          }
        }
      }
      """).Split('\n'), Is.EqualTo(new[] { "3", (ulong.MaxValue - 2).ToString(CultureInfo.InvariantCulture), "thrown", "thrown" }));
  }

  /// <summary>A module without arithmetic of BigInt stays as it is.</summary>
  [Test]
  public void AModuleWithNothingToFind_IsItself() => Assert.That(Script("export function f(n) { return n + 1; }") is var module && ReferenceEquals(JvmWords.Run(module), module));

  /// <summary>Loops with more rounds than the search follows one by one are widened: a word masked in each round is one behind them.</summary>
  [Test]
  public void LoopsTooLongToFollow_KeepTheirWords() {
    var words = Same(Script("export function f(n) { let z = 0n; for (let i = 0; i < 12; i++) for (let j = 0; j < 12; j++) for (let k = 0; k < 12; k++) z = (z * 3n + 1n) & 0xFFFFFFFFFFFFFFFFn; return z.toString(); }"));
    Assert.That(Of(words, IrType.BigInt), Does.Not.Contain("f.z"));
  }

  /// <summary>Test design 6: an element an array begins with counts as one stored later, on both sides of 2^64.</summary>
  [TestCase("0xFFFFFFFFFFFFFFFFn", true)]
  [TestCase("0x10000000000000000n", false)]
  [TestCase("0x1FFFFFFFFFFFFFFFFn", false)]
  public void AnElementOfTheFirstValue_CountsAsStored(string last, bool isWord) {
    var words = Same(Script(Helpers + $"export function f(n) {{ const w = [1n, 2n, {last}]; if (n > 1) w[0] = 5n; let z = w[2]; z = xor(z, w[0]); return z.toString(); }}"));
    Assert.That(Of(words, IrType.BigInt).Contains("f.z"), Is.EqualTo(!isWord));
  }

  /// <summary>Test design 11: programs drawn at random give what they gave before the pass.</summary>
  [TestCase(0, 4)]
  [TestCase(4, 40, Category = "Slow")]
  [TestCase(40, 80, Category = "Slow")]
  [TestCase(80, 120, Category = "Slow")]
  [TestCase(120, 160, Category = "Slow")]
  [TestCase(160, 200, Category = "Slow")]
  public void DrawnPrograms_KeepTheirValues(int first, int end) {
    var (words, imported) = (0, 0);
    // A round of its own seed: one that fails is found again by its number. The frontend cannot type each program.
    for (var round = first; round < end; ++round)
      if (JavaScriptFrontend.Import("Words.mjs", DrawnModule(round)).Module is { } module) {
        ++imported;
        words += Of(Same(module with { Name = "Words" }), IrType.U64).Length;
      }

    Assert.That(imported, Is.GreaterThan((end - first) / 2), "the frontend takes too few programs");
    Assert.That(words, Is.GreaterThan(end - first), "the programs have too few words");
  }

  /// <summary>The program of a round.</summary>
  internal static string DrawnModule(int round) => new Drawn(new Random(round)).Module();

  /// <summary>A function of three BigInts, an array and two helpers in random loops, choices and handlers.</summary>
  private sealed class Drawn(Random random) {

    private int _loops;

    public string Module() => Helpers + $$"""
      /** @param {bigint} a @param {bigint} b @returns {bigint} */
      function pick(a, b) { if (a > b) return {{this.Value(1, "a", "b")}}; return {{this.Value(1, "a", "b")}}; }
      /** @param {bigint} a @param {bigint} b @returns {bigint} */
      function low(a, b) { let c = a, d = b; c = c * d - {{this.Value(2, "c", "d")}}; d = {{this.Value(2, "c", "d")}}; return (c + d) & M; }
      export function f(n) {
        let x = BigInt(n), y = {{this.Constant()}}, z = {{this.Constant()}};
        const w = [1n, 2n, 3n, {{this.Constant()}}];
        {{this.Block(3)}}
        return [x, y, z, w[0], w[1], w[2], w[3]].map(v => v.toString()).join(' ');
      }
      """;

    private string Constant() => random.Next(12) switch { 0 => "-1n", 1 => "0x8000000000000000n", 2 => "0x1FFFFFFFFFFFFFFFFn", 3 => "0n", 4 => "0xFFFFFFFFFFFFFFFFn", _ => random.Next(1, 1 << 30) + "n" };

    private string Value(int depth, params string[] names) {
      string Any() => names[random.Next(names.Length)];
      string Inner() => this.Value(depth + 1, names);
      return random.Next(depth > 3 ? 2 : 15) switch {
        0 => Any(),
        1 => this.Constant(),
        2 or 3 or 4 => $"(({Inner()} {"+-*"[random.Next(3)]} {Inner()}) & M)",
        5 => $"({Inner()} & {Inner()})",
        6 => $"({Inner()} | {Inner()})",
        7 => $"xor({Inner()}, {Inner()})",
        8 => $"rotr({Inner()} & M, {random.Next(70)})",
        9 => $"({Inner()} >> {random.Next(70)}n)",
        10 => $"(({Inner()} << {random.Next(70)}n) & M)",
        11 => $"((~{Inner()}) & 0xFFFFn)",
        12 => $"({Inner()} {(random.Next(2) == 0 ? "/" : "%")} {random.Next(1, 99)}n)",
        13 => $"({Inner()} {(random.Next(2) == 0 ? "<" : "===")} {Inner()} ? {Any()} : {this.Constant()})",
        _ => $"(- {Inner()})"
      };
    }

    private string Block(int depth) => string.Join('\n', Enumerable.Range(0, random.Next(1, 4)).Select(_ => this.Statement(depth)));

    private string Statement(int depth) {
      var target = "xyz"[random.Next(3)];
      string[] all = ["x", "y", "z", $"w[{random.Next(4)}]", "pick(x & M, z & M)", "low(x * z, y - z)"];
      var loop = $"i{this._loops++}";
      return random.Next(depth == 0 ? 4 : 9) switch {
        0 or 1 => $"{target} = {this.Value(0, all)} & M;",
        2 => $"{target} = {this.Value(1, all)} & 0xFFFFFFFFFFFFFFFFFFFFn;",
        3 => $"w[{random.Next(4)}] = {this.Value(1, all)} & {(random.Next(8) == 0 ? "0xFFFFFFFFFFFFFFFFFn" : "M")};",
        4 => $"for (let {loop} = 0; {loop} < {random.Next(1, 6)}; {loop}++) {{ {this.Block(depth - 1)} }}",
        5 => $"for (let {loop} = 0; {loop} < n && {loop} < 5; {loop}++) {{ {this.Block(depth - 1)} if ({target} > {this.Constant()}) {(random.Next(2) == 0 ? "break" : "continue")}; {this.Block(depth - 1)} }}",
        6 => $"if ({target} {(random.Next(2) == 0 ? ">" : "!==")} {this.Constant()}) {{ {this.Block(depth - 1)} }} else {{ {this.Block(depth - 1)} }}",
        7 => $"switch (n) {{ case 1: {this.Block(depth - 1)} break; case 2: {this.Block(depth - 1)} break; default: {this.Block(depth - 1)} }}",
        _ => $"try {{ {this.Block(depth - 1)} if (n > {random.Next(9)}) throw new Error('drawn'); {this.Block(depth - 1)} }} catch (e{loop}) {{ {this.Block(depth - 1)} }}"
      };
    }

  }

}
