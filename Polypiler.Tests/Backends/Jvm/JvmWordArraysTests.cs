using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;
using static Polypiler.Tests.Backends.Jvm.JvmWordsTests;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The arrays and lists of BigInt words that stay in the module and hold <c>long</c> (#3420). The oracles are the
/// interpreter on the module before the pass, <c>ulong</c> of .NET, and java.
/// </summary>
[TestFixture]
public sealed class JvmWordArraysTests {

  private static readonly IrType _numbers = IrType.Array(IrType.BigInt);
  private static readonly IrType _words = IrType.Array(IrType.U64);
  private static readonly IrType _list = IrType.List(IrType.BigInt);
  private static readonly IrBigConst _mask = new(ulong.MaxValue);

  /// <summary>A round as BLAKE2b has it, on a list that is made by the function that calls it.</summary>
  private const string Rounds = JvmWordsTests.Helpers + """
    /** @param {bigint[]} v @param {number} a @param {number} b @param {bigint} x */
    export function round(v, a, b, x) {
      v[a] = (v[a] + v[b] + x) & M;
      v[b] = rotr(v[b] ^ v[a], 24);
    }
    export function f(n) {
      const v = [];
      for (let i = 0; i < 4; i++) v[i] = (BigInt(n + i) * 0x9E3779B97F4A7C15n) & M;
      for (let i = 0; i < 12; i++) round(v, i & 3, (i + 1) & 3, BigInt(i));
      return (v[0] ^ v[1] ^ v[2] ^ v[3]).toString();
    }
    """;

  /// <summary>The variables, parameters and results that hold words, and those that hold any numbers.</summary>
  private static (string[] Held, string[] Kept) Arrays(IrModule module)
    => ([.. Of(module, _words), .. Of(module, IrType.List(IrType.U64))], [.. Of(module, _numbers), .. Of(module, _list)]);

  private static IrModule Built(params IrStmt[] body) => new("Words", [Function("f", IrType.BigInt, [L("n", IrType.I32)], body)]);

  private static IrExpr Sum(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  /// <summary>Test design 1: java against the same rounds in <c>ulong</c>, and the list of the copy.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void TheListOfAHash_IsOneOfLong(string profile) {
    static ulong Hash(int n) {
      var v = Enumerable.Range(0, 4).Select(i => unchecked((ulong)(n + i) * 0x9E3779B97F4A7C15)).ToArray();
      for (var i = 0; i < 12; ++i) {
        var (a, b) = (i & 3, (i + 1) & 3);
        v[a] = unchecked(v[a] + v[b] + (ulong)i);
        v[b] = BitOperations.RotateRight(v[b] ^ v[a], 24);
      }

      return v[0] ^ v[1] ^ v[2] ^ v[3];
    }

    var target = JvmProfile.Parse(profile);
    var module = Script(Rounds);
    var words = Same(module);
    Assert.That(Arrays(words).Held, Is.SupersetOf(new[] { "f.v", "round$word.v" }));
    Assert.That(Arrays(words).Kept, Is.EqualTo(new[] { "round.v" }));
    Assert.That(words.Functions.Where(function => function.Name is "f" or "round$word").SelectMany(function => IrTree.Nodes(function.Body)).Where(node => node is IrBinary { Type.IsBigInt: true }), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, target), target), """
      public class Harness {
        public static void main(String[] args) {
          for (int n = 0; n < 200; n++) System.out.println(Words.f(n));
        }
      }
      """).Split('\n'), Is.EqualTo(Enumerable.Range(0, 200).Select(n => Hash(n).ToString(CultureInfo.InvariantCulture))));
  }

  /// <summary>Test design 2 and 3: an element on both sides of the ends of a word, there at first or stored.</summary>
  [TestCase("0n", true)]
  [TestCase("0xFFFFFFFFFFFFFFFFn", true)]
  [TestCase("0x10000000000000000n", false)]
  [TestCase("-1n", false)]
  public void AnElement_IsAWordOrTheArrayStays(string element, bool isHeld) {
    foreach (var body in new[] { $"const w = [BigInt(n) & M, {element}];", $"const w = [BigInt(n) & M, 2n]; w[1] = {element};", $"const w = []; w.push(BigInt(n) & M); w.push({element});" })
      Assert.That(Arrays(Same(Script(JvmWordsTests.Helpers + $"export function f(n) {{ {body} return ((w[1] >> 3n) + w[0] * BigInt(n)).toString(); }}"))).Held, isHeld ? Is.EqualTo(new[] { "f.w" }) : Is.Empty, body);
  }

  /// <summary>Test design 4 and 5: what a group may do with its arrays, each with the names that hold words.</summary>
  [TestCase("", "const w = new Array(4); w[1] = 5n; w[2] = w[1] * 3n & M; return (w[0] + w[2] + BigInt(w.length)).toString();", "f.w")]
  [TestCase("", "const w = [1n, 2n]; w.push(BigInt(n) & M); w.pop(); return (w[1] ^ BigInt(w.length)).toString();", "f.w")]
  [TestCase("", "const w = [BigInt(n) & M, 2n]; const u = [3n, 4n, 5n]; let v = w; if (n > 2) v = u; v[1] = 9n; return (w[1] + u[1] * 2n).toString();", "f.w f.u f.v")]
  [TestCase("", "const w = [BigInt(n) & M, 2n], u = [3n, 4n]; const v = n > 2 ? w : u; v[0] = 9n; return (w[0] + u[0] * 2n).toString();", "f.w f.u f.v")]
  [TestCase("/** @param {bigint} v @returns {bigint[]} */ function made(v) { const l = [v, v ^ 5n]; return l; }", "const w = made(BigInt(n) & M); return (w[0] + w[1]).toString();", "f.w made made.l")]
  [TestCase("/** @param {bigint[]} l @param {number} n @returns {bigint[]} */ function down(l, n) { if (n > 0) { l[0] = (l[0] * 3n) & M; return down(l, n - 1); } return l; }", "const w = down([BigInt(n) & M, 1n], 70); return (w[0] + w[1]).toString();", "f.w down down.l")]
  [TestCase("/** @param {bigint[]} l @returns {bigint} */ function first(l) { return l[0] & M; }", "return (first([BigInt(n) & M]) + first([7n, 8n])).toString();", "first.l")]
  [TestCase("", "const w = [BigInt(n) & M, 2n]; let z = BigInt(n); for (const v of w) z = z + v * 3n; return z.toString();", "f.w")]
  [TestCase("", "const w = [BigInt(n) & M, 2n]; return w.map(v => (v * 3n).toString()).join(' ');", "f.w f$map.array")]
  public void AnArrayThatStays_HoldsWords(string functions, string body, string held) {
    var arrays = Arrays(Same(Script(JvmWordsTests.Helpers + functions + $"\nexport function f(n) {{ {body} }}")));
    Assert.That(arrays.Kept, Is.Empty);
    Assert.That(arrays.Held, Is.SupersetOf(held.Split(' ')));
  }

  /// <summary>Test design 6: what else can see an array keeps it as it is.</summary>
  [TestCase("class Box { constructor(l) { /** @type {bigint[]} */ this.l = l; } }", "const w = [1n, 2n]; const b = new Box(w); b.l[0] = 1n << 70n; return (w[0] + w[1] * 3n).toString();")]
  [TestCase("const all = [[1n]];", "const w = [1n, 2n]; all[0] = w; all[0][1] = 1n << 70n; return (w[0] + w[1] * 3n).toString();")]
  [TestCase("", "const w = [1n, 2n]; const set = v => { w[0] = v; }; set(1n << 70n); return (w[0] + w[1] * 3n).toString();")]
  [TestCase("class Maker { constructor() { this.count = 0; } /** @param {bigint} v @returns {bigint[]} */ make(v) { this.count++; return [v, 1n << 70n]; } }", "const w = new Maker().make(5n); return ((w[0] >> 1n) + (w[1] >> 1n)).toString();")]
  [TestCase("", "const make = () => [5n, 1n << 70n]; const w = make(); return ((w[0] >> 1n) + (w[1] >> 1n)).toString();")]
  [TestCase("class Sum { constructor() { this.count = 0; } /** @param {bigint[]} l @returns {bigint} */ of(l) { this.count++; return l[0] * 3n + l[1]; } }", "const w = [1n, 2n]; let sum = new Sum(); if (n > 1) sum = new Sum(); return sum.of(w).toString();")]
  public void AnArrayThatIsSeen_KeepsItsNumbers(string functions, string body) {
    var arrays = Arrays(Same(Script(JvmWordsTests.Helpers + functions + $"\nexport function f(n) {{ {body} }}")));
    Assert.That(arrays.Held, Has.None.EqualTo("f.w"));
    Assert.That(arrays.Kept, Does.Contain("f.w"));
  }

  /// <summary>#4225: the method of an object the caller made takes the words in its copy, and the array of Java code in itself.</summary>
  [Test]
  public void AnArrayGivenToAnObjectTheCallerMade_HoldsWords() {
    var arrays = Arrays(Same(Script(JvmWordsTests.Helpers + """
      class Sum { constructor() { this.count = 0; } /** @param {bigint[]} l @returns {bigint} */ of(l) { this.count++; return l[0] * 3n + l[1]; } }
      export function f(n) { const w = [1n, 2n]; return new Sum().of(w).toString(); }
      """)));
    Assert.That(arrays.Held, Is.EquivalentTo(new[] { "f.w", "of$word.l" }));
    Assert.That(arrays.Kept, Is.EquivalentTo(new[] { "Sum.of.l" }));
  }

  /// <summary>Test design 6: an array an exported function takes or gives keeps its type.</summary>
  [Test]
  public void AnArrayOfTheInterface_KeepsItsNumbers() {
    var words = Same(Script(JvmWordsTests.Helpers + """
      /** @param {bigint[]} l @returns {bigint[]} */
      export function twice(l) { const r = [BigInt(l.length) * 3n]; for (let i = 0; i < l.length; i++) r.push((l[i] * 2n) & M); return r; }
      export function f(n) { return n.toString(); }
      """));
    Assert.That(Arrays(words).Held, Is.Empty);
    Assert.That(Arrays(words).Kept, Is.EquivalentTo(new[] { "twice", "twice.l", "twice.r" }));
  }

  /// <summary>Whether a variable that takes what an array, a field or a global has is a word.</summary>
  private static bool ReadsWords(IrModule words, string variable) => Of(words, IrType.U64).Contains(variable);

  /// <summary>
  /// Test design 12: a number in one field, global or array says nothing of another one. The counter goes over 64 bits,
  /// the state does not.
  /// </summary>
  [Test]
  public void EachFieldAndGlobal_IsKnownForItself() {
    var words = Same(Script(JvmWordsTests.Helpers + """
      const START = [0x6A09E667F3BCC908n, 0xBB67AE8584CAA73Bn];
      const LARGE = [1n << 64n, 0xBB67AE8584CAA73Bn];
      let total = 1n;
      let seed = 0xBB67AE8584CAA73Bn;
      class Hash {
        constructor() { /** @type {bigint} */ this.count = 0n; /** @type {bigint} */ this.word = START[1]; }
        /** @param {bigint} v @returns {string} */
        next(v) {
          this.count = this.count + (v << 60n);
          this.word = (this.word * 5n + v) & M;
          total = total * 3n + (1n << 64n);
          seed = (seed * 5n) & M;
          let a = this.word; a = a ^ (a >> 7n);
          let b = this.count; b = b + (b >> 7n);
          let c = seed; c = c ^ (c >> 7n);
          let d = total; d = d + (d >> 7n);
          let e = START[0]; e = e ^ (e >> 7n);
          let g = LARGE[0]; g = g + (g >> 7n);
          return [a, b, c, d, e, g].map(x => x.toString()).join(' ');
        }
      }
      export function f(n) { const h = new Hash(); return h.next(BigInt(n) & M) + h.next(3n); }
      """));
    Assert.That("abcdeg".Where(name => ReadsWords(words, $"Hash.next.{name}")), Is.EqualTo("ace"));
  }

  /// <summary>Test design 13: what others give an exported function is any number, and what it hands on is too.</summary>
  [Test]
  public void WhatOthersGive_IsAnyNumber() {
    var module = Script(JvmWordsTests.Helpers + """
      const TABLE = [5n, 0xFFFFFFFFFFFFFFFFn];
      /** @param {bigint[]} l @param {bigint} v @returns {bigint} */
      export function outer(l, v) { l[0] = v; return inner(l) + (l[1] >> 1n); }
      /** @param {bigint[]} l @returns {bigint} */
      export function inner(l) { let z = l[0]; z = z + (z >> 3n); return z; }
      export function f(n) { let a = TABLE[1]; a = a ^ (a >> 3n); return (a + outer([BigInt(n) & M, 7n], 9n)).toString(); }
      """);
    Assert.That(ReadsWords(Same(module), "f.a"), "what others give is not in the table");
    Assert.That(RunHarness(JvmEmitter.Emit(JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module)), """
      import java.math.BigInteger;
      public class Harness {
        public static void main(String[] args) {
          var given = new BigInteger[] { BigInteger.ONE.shiftLeft(70), BigInteger.ONE.shiftLeft(65) };
          System.out.println(Words.outer(given, BigInteger.ONE.shiftLeft(80)));
          System.out.println(Words.inner(given));
        }
      }
      """).Split('\n'), Is.EqualTo(new[] { (BigInteger.One << 80) + (BigInteger.One << 77) + (BigInteger.One << 64), (BigInteger.One << 80) + (BigInteger.One << 77) }.Select(number => number.ToString(CultureInfo.InvariantCulture))));
  }

  /// <summary>Test design 13: a function too large for a copy writes to the array of the module it is given, which then has any number.</summary>
  [TestCase(0, true)]
  [TestCase(63, false)]
  public void AnArrayGivenToALargeFunction_IsWhatThatWrites(int shift, bool isWord) {
    var filling = string.Concat(Enumerable.Range(0, 90).Select(i => $"l[0] = (l[0] * {i + 3}n + 1n) & M; "));
    var words = Same(Script(JvmWordsTests.Helpers + $$"""
      /** @param {bigint[]} l @param {bigint} v */
      export function large(l, v) { {{filling}} l[1] = (v & M) << {{shift}}n; }
      class Runner {
        constructor() { this.count = 0; }
        run(n) { this.count++; const w = [BigInt(n) & M, 7n]; large(w, 9n); let z = w[1]; z = z ^ (z >> 3n); return z.toString(); }
      }
      export function f(n) { return new Runner().run(n); }
      """));
    Assert.That(words.Functions.Select(function => function.Name), Has.None.EqualTo("large$word"));
    Assert.That(Arrays(words).Kept, Does.Contain("Runner.run.w"));
    Assert.That(ReadsWords(words, "Runner.run.z"), Is.EqualTo(isWord));
  }

  /// <summary>Test design 6: a function that can leave a parameter out keeps its type, and gets arrays with any numbers.</summary>
  [Test]
  public void AParameterThatCanBeLeftOut_HasTheNumbersOfItsArguments() {
    var (n, w, l, c, z) = (L("n", IrType.I32), L("w", _numbers), L("l", _numbers), L("c", IrType.I32), L("z", IrType.BigInt));
    var words = Same(new IrModule("Words", [
      Function("f", IrType.BigInt, [n], [
        new IrDeclare(w, new IrNewArray(_numbers, I(2))),
        new IrStore(R(w), I(0), new IrBigConst(BigInteger.One << 70)),
        new IrReturn(new IrCall("read", IrType.BigInt, [R(w), I(0)]))
      ]),
      Function("read", false, IrType.BigInt, [l, c], [new IrDeclare(z, new IrArrayLoad(R(l), R(c))), new IrReturn(Sum(R(z), Bin(IrBinaryOp.ShiftRight, R(z), I(3))))]) with { Defaults = [I(1)] }
    ]));
    Assert.That(Called(words, "f", 1), Is.EqualTo(((BigInteger.One << 70) + (BigInteger.One << 67)).ToString(CultureInfo.InvariantCulture)));
  }

  /// <summary>Test design 14: a constant and an element of a table are the numbers they are.</summary>
  [TestCase(false, true)]
  [TestCase(true, false)]
  public void AConstant_IsItsNumber(bool isNegative, bool isWord) {
    var (n, w, y) = (L("n", IrType.I32), L("w", _numbers), L("y", IrType.BigInt));
    var one = new IrModuleConst("ONE", IrType.I64, [isNegative ? -1 : long.MaxValue]) { IsValue = true };
    var table = new IrModuleConst("TABLE", IrType.Array(IrType.I64), [5, isNegative ? -7 : 7]);
    var module = new IrModule("Words", [Function("f", IrType.BigInt, [n], [
      new IrDeclare(w, new IrNewArray(_numbers, I(2))),
      new IrStore(R(w), I(0), new IrConvert(IrType.BigInt, new IrConstRef(one))),
      new IrStore(R(w), I(1), new IrConvert(IrType.BigInt, new IrArrayLoad(new IrConstRef(table), Bin(IrBinaryOp.And, R(n), I(1))))),
      new IrDeclare(y, Sum(new IrArrayLoad(R(w), I(0)), new IrArrayLoad(R(w), I(1)))),
      new IrReturn(R(y))
    ])], [one, table]);
    Assert.That(Of(Same(module), _words).Contains("f.w"), Is.EqualTo(isWord));
  }

  /// <summary>Test design 7: a larger number takes back its own group, not the one beside it.</summary>
  [Test]
  public void TwoGroups_AreHeldEachForItself() {
    var arrays = Arrays(Same(Script(JvmWordsTests.Helpers + "export function f(n) { const w = [1n, 2n], big = [1n, 2n]; w[0] = BigInt(n) & M; big[0] = BigInt(n) << 70n; return ((w[0] >> 1n) + (big[0] >> 1n)).toString(); }")));
    Assert.That(arrays.Held, Is.EqualTo(new[] { "f.w" }));
    Assert.That(arrays.Kept, Is.EqualTo(new[] { "f.big" }));
  }

  /// <summary>Test design 4: a list that is cleared and one that is made of an array, which is one group with it.</summary>
  [TestCase(false)]
  [TestCase(true)]
  public void AListOfAnArray_IsHeldWithIt(bool isWide) {
    var (w, l) = (L("w", _numbers), L("l", _list));
    IrExpr Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new IrCollection(op, type, arguments);
    var words = Same(Built(
      new IrDeclare(w, new IrIntrinsic(IrIntrinsicOp.ArrayOf, _numbers, [new IrBigConst(5), new IrBigConst(isWide ? BigInteger.One << 64 : 6)])),
      new IrDeclare(l, Op(IrCollectionOp.ListFromArray, _list, R(w))),
      new IrExprStmt(Op(IrCollectionOp.ListSet, IrType.Void, R(l), I(0), Op(IrCollectionOp.ListGet, IrType.BigInt, R(l), I(1)))),
      new IrStore(R(w), I(1), Op(IrCollectionOp.ListGet, IrType.BigInt, R(l), I(0))),
      new IrExprStmt(Op(IrCollectionOp.ListClear, IrType.Void, R(l))),
      new IrExprStmt(Op(IrCollectionOp.ListAdd, IrType.Void, R(l), new IrBigConst(9))),
      new IrReturn(Sum(Op(IrCollectionOp.ListGet, IrType.BigInt, R(l), I(0)), Sum(new IrArrayLoad(R(w), I(1)), new IrConvert(IrType.BigInt, Op(IrCollectionOp.ListCount, IrType.I32, R(l))))))));
    Assert.That(Arrays(words).Held, isWide ? Is.Empty : Is.EquivalentTo(new[] { "f.w", "f.l" }));
  }

  /// <summary>Test design 5: an array that a binding and a block carry.</summary>
  [Test]
  public void AnArrayInsideAnExpression_IsFollowed() {
    var (w, u, t) = (L("w", _numbers), L("u", _numbers), L("t", _numbers));
    var words = Same(Built(
      new IrDeclare(u, null),
      new IrDeclare(t, null),
      new IrDeclare(w, new IrBlockValue(new IrBlock([new IrAssign(t, new IrNewArray(_numbers, I(2))), new IrStore(R(t), I(0), _mask)]), R(t))),
      new IrStore(new IrBind(u, R(w)), I(1), new IrBigConst(7)),
      new IrReturn(Sum(new IrArrayLoad(R(w), I(0)), new IrArrayLoad(R(u), I(1))))));
    Assert.That(Of(words, _words), Is.EquivalentTo(new[] { "f.w", "f.u", "f.t" }));
  }

  /// <summary>Test design 8: an index outside of the array, and an array that was never made.</summary>
  [Test]
  public void AnAccessThatFails_FailsAsBefore() {
    var (n, w, z) = (L("n", IrType.I32), L("w", _numbers), L("z", IrType.BigInt));
    foreach (var made in new IrExpr?[] { new IrNewArray(_numbers, I(3)), null }) {
      var words = Same(Built(
        new IrDeclare(w, made),
        new IrStore(R(w), R(n), new IrBigConst(5)),
        new IrDeclare(z, new IrArrayLoad(R(w), R(n))),
        new IrReturn(Sum(R(z), new IrBigConst(1)))));
      Assert.That(Of(words, _words), Is.EqualTo(new[] { "f.w" }));
      Assert.That(Called(words, "f", 3), Does.Contain(":"));
    }
  }

  /// <summary>Test design 9: a second run finds the arrays as the first one left them.</summary>
  [Test]
  public void ASecondRun_ChangesNoArray() {
    var once = Same(Script(Rounds));
    var twice = Same(once);
    Assert.That(Arrays(twice).Held, Is.EqualTo(Arrays(once).Held));
    Assert.That(Arrays(twice).Kept, Is.EqualTo(Arrays(once).Kept));
  }

  /// <summary>Test design 10: a step over the end of a word, on an array of the function and on one a field holds.</summary>
  [TestCase("", "const w = [0xFFFFFFFFFFFFFFFFn, 1n]; w[0] += 1n; return ((w[0] >> 1n) + w[1]).toString();")]
  [TestCase("class Box { constructor() { /** @type {bigint[]} */ this.l = [0xFFFFFFFFFFFFFFFFn, 1n]; } }", "const b = new Box(); b.l[0] += 1n; return ((b.l[0] >> 1n) + b.l[1]).toString();")]
  public void AStepOverTheEndOfAWord_IsWhole(string functions, string body) {
    var module = Script(JvmWordsTests.Helpers + functions + $"\nexport function f(n) {{ {body} }}");
    Assert.That(Called(module, "f", 1.0), Is.EqualTo("9223372036854775809"));
    Assert.That(Arrays(Same(module)).Held, Is.Empty);
  }

  /// <summary>Test design 6: whoever has the address of an element can write any number to it.</summary>
  [Test]
  public void AnElementWithAnAddress_KeepsTheArray() {
    var (n, w, u, r) = (L("n", IrType.I32), L("w", _numbers), L("u", _numbers), new IrLocal("r", IrType.BigInt) { Mode = IrLocalMode.Ref });
    var module = new IrModule("Words", [
      Function("f", IrType.BigInt, [n], [
        new IrDeclare(w, new IrNewArray(_numbers, I(2))),
        new IrDeclare(u, new IrNewArray(_numbers, I(2))),
        new IrStore(R(u), I(0), _mask),
        new IrExprStmt(new IrCall("set", IrType.Void, [new IrRef(new IrArrayLoad(R(w), I(1)))])),
        new IrReturn(Sum(new IrArrayLoad(R(w), I(1)), new IrArrayLoad(R(u), I(0))))
      ]),
      Function("set", false, IrType.Void, [r], new IrRefStore(r, new IrBigConst(BigInteger.One << 70)), new IrReturn(null))
    ]);
    Assert.That(Of(Same(module), _words), Is.EqualTo(new[] { "f.u" }));
  }

  /// <summary>Test design 5: an array that is one of two is in one group with both.</summary>
  [TestCase(63, true)]
  [TestCase(64, false)]
  public void AnArrayThatIsOneOfTwo_IsInTheGroupOfBoth(int bit, bool isHeld) {
    var (w, u, v) = (L("w", _numbers), L("u", _numbers), L("v", _numbers));
    var words = Same(Built(
      new IrDeclare(w, new IrNewArray(_numbers, I(2))),
      new IrDeclare(u, new IrNewArray(_numbers, I(2))),
      new IrDeclare(v, new IrConditional(Bin(IrBinaryOp.Less, R(L("n", IrType.I32)), I(2)), R(w), R(u))),
      new IrStore(R(w), I(0), new IrBigConst(3)),
      new IrStore(R(u), I(0), new IrBigConst(5)),
      new IrStore(R(v), I(0), new IrBigConst(BigInteger.One << bit)),
      new IrReturn(Sum(new IrArrayLoad(R(w), I(0)), Sum(new IrArrayLoad(R(u), I(0)), new IrArrayLoad(R(u), I(0)))))));
    Assert.That(Arrays(words).Held, isHeld ? Is.EquivalentTo(new[] { "f.w", "f.u", "f.v" }) : Is.Empty);
  }

  /// <summary>Test design 13: a number written through the address of a field or a global is one of that place.</summary>
  [TestCase(false)]
  [TestCase(true)]
  public void APlaceWithAnAddress_HasAnyNumber(bool isGlobal) {
    var constructor = new IrConstructor("Holder..ctor");
    var holder = new IrClassType("Holder") { IsSealed = true };
    holder.Define([new IrField("Value", IrType.BigInt, false)]);
    holder.Inherit(null, []);
    holder.DefineMembers([constructor], [], [], []);
    var state = new IrGlobal("state", IrType.BigInt, new IrBigConst(1));
    var (h, z, r) = (L("h", IrType.Object(holder)), L("z", IrType.BigInt), new IrLocal("r", IrType.BigInt) { Mode = IrLocalMode.Ref });
    IrExpr place = isGlobal ? new IrGlobalRef(state) : new IrFieldLoad(R(h), holder.Fields[0]);
    var words = Same(new IrModule("Words", [
      Function("Holder..ctor", false, IrType.Void, [L("this", IrType.Object(holder))], new IrReturn(null)),
      Function("f", IrType.BigInt, [L("n", IrType.I32)],
        new IrDeclare(h, new IrNew(h.Type, constructor, [])),
        new IrExprStmt(new IrCall("set", IrType.Void, [new IrRef(place)])),
        new IrDeclare(z, place),
        new IrAssign(z, Sum(R(z), Bin(IrBinaryOp.ShiftRight, R(z), I(3)))),
        new IrReturn(R(z))),
      Function("set", false, IrType.Void, [r], new IrRefStore(r, new IrBigConst(BigInteger.One << 70)), new IrReturn(null))
    ]) { Types = [holder], Globals = [state] });
    Assert.That(Called(words, "f", 1), Is.EqualTo(((BigInteger.One << 70) + (BigInteger.One << 67)).ToString(CultureInfo.InvariantCulture)));
    Assert.That(ReadsWords(words, "f.z"), Is.False);
  }

  /// <summary>Test design 11: random programs, their array also a list and also written by a helper.</summary>
  [TestCase(2000, 2008)]
  [TestCase(2008, 2040, Category = "Slow")]
  [TestCase(2040, 2072, Category = "Slow")]
  [TestCase(2072, 2104, Category = "Slow")]
  [TestCase(2104, 2136, Category = "Slow")]
  [TestCase(2136, 2168, Category = "Slow")]
  [TestCase(2168, 2200, Category = "Slow")]
  public void DrawnProgramsOfArrays_KeepTheirValues(int first, int end) {
    var (held, imported) = (0, 0);
    for (var round = first; round < end; ++round) {
      var source = Regex.Replace(DrawnModule(round), @"const w = \[(.*)\];", round % 2 == 0 ? "const w = [$1]; w.push(5n);" : "const w = [$1];");
      source = Regex.Replace(source, @"\bw\[(\d)\] = ([^;]*);", "put(w, $1, $2);")
        .Replace("export function f(", "/** @param {bigint[]} l @param {number} i @param {bigint} v */\n" + (round % 3 == 0 ? "export " : "") + "function put(l, i, v) { l[i] = v; }\nexport function f(", StringComparison.Ordinal);
      if (JavaScriptFrontend.Import("Words.mjs", source).Module is { } module) {
        ++imported;
        held += Arrays(Same(module with { Name = "Words" })).Held.Length;
      }
    }

    Assert.That(imported, Is.GreaterThan((end - first) / 2), "the frontend takes too few programs");
    Assert.That(held, Is.GreaterThan((end - first) / 3), "the programs hold too few arrays");
  }

}
