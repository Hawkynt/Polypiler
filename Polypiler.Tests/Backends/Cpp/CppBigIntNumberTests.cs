using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Specialize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// <c>BigInt(n)</c> of a whole number and <c>Number(x &amp; 0xFFn)</c> without a <c>double</c> between the integers. Every
/// module is run by the interpreter before and after each pass; the C++ is built and run in
/// <c>tests/features/lang/cpp/be-cpp-words.feature</c>, against the values of node.
/// </summary>
[TestFixture]
public sealed class CppBigIntNumberTests {

  private static readonly int[] _numbers = [0, 1, 2, 3, 4, 7, 8, 63, 64, 200, -1, -9, int.MaxValue, int.MinValue];

  private const string Num = "/** @param {bigint} v @returns {int32} */ function num(v) { /** @type {int32} */ const n = Number(v); return n; }";

  private const string Half = "/** @param {number} n @returns {number} */ function half(n) { return n / 2; }";

  private static IrModule F(string body) {
    var imported = JavaScriptFrontend.Import("Numbers.mjs", $"{(body.Contains("num(", StringComparison.Ordinal) ? Num : "")} {(body.Contains("half(", StringComparison.Ordinal) ? Half : "")} /** @param {{int32}} n */ export function f(n) {{ {body} }}");
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Numbers" };
  }

  private static string Called(IrModule module, int number) {
    try {
      return Convert.ToString(IrInterpreter.Call(module, "f", [number], 2_000_000), CultureInfo.InvariantCulture)!;
    } catch (Exception thrown) when (thrown is IrTrapException or IrException or NullReferenceException) {
      return thrown.GetType().Name + ": " + thrown.Message;
    }
  }

  private static IrModule Same(IrModule before, IrModule after) {
    Assert.That(IrVerifier.Verify(after), Is.Empty);
    foreach (var number in _numbers)
      Assert.That(Called(after, number), Is.EqualTo(Called(before, number)), $"f({number})");
    return after;
  }

  /// <summary>The passes in the order the legalization runs them, each with the results of the one before.</summary>
  private static IrModule Passed(IrModule module) {
    var masked = Same(module, CppMaskedNumbers.Run(CppOperatorCalls.RunOfAnySize(module)));
    var whole = Same(masked, CppWholeNumbers.Run(masked, ranges: new(masked)));
    return Same(whole, CppWords.Run(whole));
  }

  private static string Text(IrModule module, TargetPassOptions? passes = null)
    => CppEmitter.Emit(CppEmitter.Legalize(PyIntSpecialization.Run(module).Module, () => PrecomputedImplementations.Module, CppProfile.Cpp20, passes: passes), CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content.ReplaceLineEndings("\n");

  private static bool MakesFloats(IrModule module) => module.Functions.Single(function => function.Name == "f") is var f && IrTree.Nodes(f.Body).Any(CppWholeNumbers.IsOfAnySize);

  // ---- BigInt(n) ------------------------------------------------------------------------------

  [TestCase("let r = 0n; for (let i = 0; i < 8; i++) r ^= BigInt(n >>> 0) << BigInt((i % 4) * 8); return r.toString();")]
  [TestCase("let r = 1n; for (let i = 7; i >= 0; i--) r = r * 3n + BigInt(i * 8 - 100); return r.toString();")]
  [TestCase("let r = 0n; for (let i = 0; i < 9; i += 2) r += BigInt(i + 1); return r.toString();")]
  [TestCase("let r = 0n; let p = 0; for (let i = 0; i < 5; i++) { p = p + 7; r += BigInt(p % 64); } return r.toString();")]
  [TestCase("return (BigInt((n & 7) * -3) + 5n).toString();")]
  [TestCase("const a = (n & 7) - 8; return BigInt(a * 0).toString();")]
  [TestCase("return BigInt(Math.min((n & 255) * 3, 100)).toString();")]
  [TestCase("return BigInt(n < 5 ? (n & 3) * 2 : (n & 7) * 5).toString();")]
  [TestCase("return BigInt(Math.floor((n & 255) * 4)).toString();")]
  public void ABigIntOfWholeNumbers_IsMadeOfAnInteger(string body) {
    Assert.That(MakesFloats(Passed(F(body))), Is.False);
    Assert.That(Text(F(body)), Does.Not.Contain("of_double(ply").And.Not.Contain("ply_js_integer"));
  }

  [TestCase("return BigInt(half(n)).toString();")]
  [TestCase("return BigInt(n / 4).toString();")]
  [TestCase("let x = 1; for (let i = 0; i < 1100; i++) x = x * 2; return BigInt(x) > 5n ? 1 : 0;")]
  [TestCase("return BigInt((n >>> 0) * 9007199254740991).toString();")]
  public void ANumberThatMayHaveAFractionOrBeRounded_IsStillTested(string body) => Assert.That(MakesFloats(Passed(F(body))), Is.True);

  [Test]
  public void ACount_IsAnIntegerOfTheWord() {
    var text = Text(F("let x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n; let r = 0; for (let i = 0; i < 8; i++) r = (r * 31 + Number((x >> BigInt((i % 8) * 8)) & 0xFFn)) | 0; return r;"));
    Assert.That(text, Does.Contain("std::uint64_t x = ").And.Not.Contain("PlyBigInt").And.Not.Contain("double"));
  }

  [TestCase("(i % 8) * 8", true)]
  [TestCase("(i % 9) * 8", false)]
  [TestCase("(i & 7) * 8", true)]
  [TestCase("(i & 15) * 8", false)]
  [TestCase("(n % 8) * 8", false)]
  [TestCase("(i % (n | 1)) * 8", false)]
  public void ACountOfARemainderOrAMask_IsBounded(string count, bool isWord) {
    var module = F($"const x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n; let r = 0; for (let i = 0; i < 20; i++) r = (r * 31 + Number((x >> BigInt({count})) & 0xFFn)) | 0; return r;");
    Passed(module);
    Assert.That(Text(module), Does.Contain(isWord ? "std::uint64_t x = " : "PlyBigInt x = "));
  }

  // ---- The type of an offset ------------------------------------------------------------------

  [TestCase("for (let i = 0; i < 8; i++) { const at = i * 8; r = (r * 31 + b[at + 3]) | 0; }", "std::int32_t")]
  [TestCase("for (let i = 0; i < 268435456; i += 134217728) { const at = i * 8; r = (r + at % 1000003 + b[at % 64]) | 0; }", "std::int32_t")]
  [TestCase("for (let i = 0; i < 268435458; i += 134217729) { const at = i * 8; r = (r + at % 1000003 + b[at % 64]) | 0; }", "std::int64_t")]
  [TestCase("{ const at = n * 8; r = b[at & 63]; }", "std::int64_t")]
  [TestCase("if (n >= 0 && n < 8) { const at = n * 8; r = b[at]; }", "std::int32_t")]
  public void AnOffset_HasTheTypeItsRangeNeeds(string loop, string type) {
    var module = F($"const b = new Array(64); for (let i = 0; i < 64; i++) b[i] = (n + i) & 255; let r = 0; {loop} return r;");
    Assert.That(Text(module), Does.Contain($"{type} at = "));
    Same(module, CppWholeNumbers.Run(module, ranges: new(module)));
  }

  [Test]
  public void ThePass_IsSwitchedOffByItsNumber() {
    const string body = "let r = 0n; for (let i = 0; i < 8; i++) r ^= 5n << BigInt((i % 4) * 8); return r.toString();";
    Assert.That(Text(F(body), new() { Disabled = new HashSet<string> { "O0030" } }), Does.Contain("ply_js_integer("));
    Assert.That(Text(F(body), new() { Level = OptimizationLevel.None }), Does.Contain("ply_js_integer("));
  }

  // ---- Number(x) ------------------------------------------------------------------------------

  private static IrType Made(IrExpr wide) {
    var function = new IrFunction("f", true, IrType.F64, [_x, _w, _l, _n], [], new([new IrReturn(new IrConvert(IrType.F64, wide))]));
    var module = new IrModule("M", [function]);
    var after = CppMaskedNumbers.Run(module);
    Assert.That(IrVerifier.Verify(after), Is.Empty);
    foreach (var (big, word) in new (System.Numerics.BigInteger, ulong)[] { (-1, 0), (0, ulong.MaxValue), (System.Numerics.BigInteger.Pow(2, 70) + 12345, 0x0123456789ABCDEF), (0xFFFFFFFF, 0x8000000080000000) }) {
      object[] arguments = [big, word, unchecked((long)word), unchecked((int)word)];
      string Result(IrModule of) {
        try {
          return Convert.ToString(IrInterpreter.Call(of, "f", arguments), CultureInfo.InvariantCulture)!;
        } catch (IrTrapException trap) {
          return trap.Message;
        }
      }

      Assert.That(Result(after), Is.EqualTo(Result(module)));
    }

    if (ReferenceEquals(after, module))
      return IrType.F64;
    var made = ((IrConvert)((IrReturn)after.Functions[0].Body.Statements[0]).Value!).Operand;
    // Nothing is cut twice.
    Assert.That(made is not IrConvert { Operand: IrConvert { Operand.Type.IsBigInt: true } });
    return made.Type;
  }

  private static readonly IrLocal _x = L("x", IrType.BigInt);
  private static readonly IrLocal _w = L("w", IrType.U64);
  private static readonly IrLocal _l = L("l", IrType.I64);
  private static readonly IrLocal _n = L("n", IrType.I32);

  private static IrBigConst Big(long value) => new(value);

  private static IrConst Word(ulong value) => new(IrType.U64, unchecked((long)value));

  private static IrBinary And(IrExpr left, IrExpr right) => Bin(IrBinaryOp.And, left, right);

  private static IrConst Count(int by) => new(IrType.I32, by);

  private static TestCaseData Case(string name, IrExpr wide, IrType made) => new TestCaseData(wide, made).SetArgDisplayNames(name);

  private static readonly TestCaseData[] _masks = [
    Case("a byte of any size", And(R(_x), Big(255)), IrType.I32),
    Case("the mask first", And(Big(255), R(_x)), IrType.I32),
    Case("31 bits", And(R(_x), Big(0x7FFFFFFF)), IrType.I32),
    Case("32 bits", And(R(_x), Big(0xFFFFFFFF)), IrType.U32),
    Case("33 bits", And(R(_x), Big(0x1FFFFFFFF)), IrType.F64),
    Case("no mask", R(_x), IrType.F64),
    Case("a mask that is negative", And(R(_x), Big(-2)), IrType.F64),
    Case("two masks", And(And(R(_x), Big(0xFFFFFFFFF)), Big(0xF0)), IrType.I32),
    Case("cut to a word", new IrConvert(IrType.U64, And(R(_x), Big(255))), IrType.I32),
    Case("cut to a word that traps", new IrConvert(IrType.U64, And(R(_x), Big(255)), IrConversion.Trap), IrType.I32),
    Case("a word that traps, any value", new IrConvert(IrType.U64, R(_x), IrConversion.Trap), IrType.F64),
    Case("a byte of a word", And(R(_w), Word(255)), IrType.I32),
    Case("a byte of a word with a sign", And(R(_l), new IrConst(IrType.I64, 255)), IrType.I32),
    Case("a word with a sign", R(_l), IrType.F64),
    Case("the upper half", Bin(IrBinaryOp.ShiftRightLogical, R(_w), Count(32)), IrType.U32),
    Case("the upper 33 bits", Bin(IrBinaryOp.ShiftRightLogical, R(_w), Count(31)), IrType.F64),
    Case("the upper 31 bits", Bin(IrBinaryOp.ShiftRightLogical, R(_w), Count(33)), IrType.I32),
    Case("an unknown count", Bin(IrBinaryOp.ShiftRightLogical, R(_w), And(R(_n), Count(63))), IrType.F64),
    Case("a negative number shifted", Bin(IrBinaryOp.ShiftRight, R(_l), Count(40)), IrType.F64),
    Case("a masked number shifted", Bin(IrBinaryOp.ShiftRight, And(R(_x), Big(0xFFFFFFFFFF)), Count(8)), IrType.U32),
    Case("shifted out", Bin(IrBinaryOp.ShiftRight, And(R(_x), Big(255)), Count(60)), IrType.I32),
    Case("bytes joined", Bin(IrBinaryOp.Or, And(R(_x), Big(255)), And(R(_x), Big(0xF000))), IrType.I32),
    Case("a byte joined with anything", Bin(IrBinaryOp.Xor, And(R(_x), Big(255)), R(_x)), IrType.F64),
    Case("a sum", Bin(IrBinaryOp.Add, And(R(_x), Big(255)), Big(1)), IrType.F64),
    Case("a narrow number widened", new IrConvert(IrType.I64, new IrConvert(IrType.U8, R(_n))), IrType.I32),
    Case("a narrow number with a sign widened", new IrConvert(IrType.I64, R(_n)), IrType.F64),
    Case("a constant", Word(5), IrType.F64)
  ];

  [TestCaseSource(nameof(_masks))]
  public void ANumberOfAFewBits_IsMadeOfAnIntegerOf32(IrExpr wide, IrType made) => Assert.That(Made(wide), Is.EqualTo(made));

  private static IrExpr Settled(IrType to, IrType between, IrExpr wide) {
    var module = new IrModule("M", [new("f", true, to, [_x, _w, _l, _n], [], new([new IrReturn(new IrConvert(to, new IrConvert(between, wide)))]))]);
    return ((IrReturn)CppMaskedNumbers.Settle(module).Functions[0].Body.Statements[0]).Value!;
  }

  [Test]
  public void AWideNumberOfAFewBits_IsNotCutInBetween() {
    var (half, all) = (And(R(_w), Word(0x7FFFFFFF)), And(R(_w), Word(0xFFFFFFFF)));
    Assert.That(Settled(IrType.U64, IrType.U32, all), Is.EqualTo(all));
    Assert.That(Settled(IrType.I64, IrType.U32, all), Is.EqualTo(new IrConvert(IrType.I64, all)));
    Assert.That(Settled(IrType.I64, IrType.I32, half), Is.EqualTo(new IrConvert(IrType.I64, half)));
    // The sign, the bits above, a number of 32 bits and no integer keep it.
    foreach (var (to, between, wide) in new (IrType, IrType, IrExpr)[] { (IrType.I64, IrType.I32, all), (IrType.U64, IrType.U32, R(_w)), (IrType.U64, IrType.U32, R(_n)), (IrType.F64, IrType.U32, all), (IrType.U64, IrType.U8, all) })
      Assert.That(Settled(to, between, wide), Is.EqualTo(new IrConvert(to, new IrConvert(between, wide))));
  }

  [Test]
  public void AnIndexCutFromAWord_IsNoFloat() {
    var module = F("const t = [3n, 5n, 7n, 9n, 1n, 2n, 4n, 8n]; const x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n & 0xFFFFFFFFFFFFFFFFn; return Number((t[num(x & 7n)] ^ (x >> BigInt((n & 3) + num(x & 15n)))) & 0xFFn) | 0;");
    Passed(module);
    var text = Text(module);
    Assert.That(text, Does.Contain("static_cast<std::int32_t>(x & 15ULL)").And.Not.Contain("ply_js_integer").And.Not.Contain("double"));
  }

  // ---- Numbers held in a variable or an array (#4751) -----------------------------------------

  private const string Low = "/** @param {bigint} v @returns {number} */ function low(v) { return Number(v & 0xFFn); }";

  private const string Bytes = "const x = BigInt(n >>> 0) * 0x9E3779B97F4A7C15n & 0xFFFFFFFFFFFFFFFFn; const b = new Array(8); for (let i = 0; i < 8; ++i) b[i] = low(x >> BigInt(i * 8)); const o = new Array(8);";

  private const string Load = "let w = 0n; for (let j = 0; j < 8; ++j) w = (w | BigInt(o[j]) << BigInt(j * 8)) & 0xFFFFFFFFFFFFFFFFn; return ((w >> 3n) ^ w).toString();";

  /// <summary>A module in front of <see cref="CppWordNumbers"/> and behind it.</summary>
  private static IrModule Held(string body) {
    var module = JavaScriptFrontend.Import("Numbers.mjs", $"{Low} export function f(n) {{ {body} }}").Module!;
    var before = CppWords.Run(CppWholeNumbers.Run(CppMaskedNumbers.Run(CppOperatorCalls.RunOfAnySize(module)), ranges: new(module)));
    var after = CppWordNumbers.Run(before);
    Assert.That(IrVerifier.Verify(after), Is.Empty);
    var type = before.Functions.Single(function => function.Name == "f").Parameters[0].Type;
    foreach (var number in _numbers) {
      object argument = type == IrType.F64 ? (object)(double)number : type == IrType.U32 ? (uint)number : number;
      Assert.That(Result(after, argument), Is.EqualTo(Result(before, argument)), $"f({number})");
    }

    return after;
  }

  private static string Result(IrModule module, object argument) {
    try {
      return Convert.ToString(IrInterpreter.Call(module, "f", [argument], 2_000_000), CultureInfo.InvariantCulture)!;
    } catch (Exception thrown) when (thrown is IrTrapException or IrException) {
      return thrown.GetType().Name + ": " + thrown.Message;
    }
  }

  private static IrType ElementOf(IrModule module, string name) => module.Functions.Single(function => function.Name == "f").Locals.First(local => local.Name == name).Type.Element!;

  [TestCase("for (let i = 0; i < 8; ++i) o[i] = b[7 - i];", true)]
  [TestCase("for (let i = 0; i < 5; ++i) o[i] = b[i + 3]; for (let i = 0; i < 3; ++i) o[i + 5] = b[i];", true)]
  [TestCase("for (let i = 0; i < 8; ++i) o[i] = n > 2 ? b[i] : 7;", true)]
  [TestCase("for (let i = 0; i < 8; ++i) o[i] = b[i] / 2;", false)]
  [TestCase("for (let i = 0; i < 8; ++i) o[i] = b[i] * 1e10;", false)]
  [TestCase("for (let i = 0; i < 8; ++i) o[i] = b[i]; o[3] = 0 / (n - 1);", false)]
  public void NumbersABigIntIsMadeOf_AreIntegersWhereAllAre(string fill, bool isInteger) {
    var after = Held($"{Bytes} {fill} {Load}");
    Assert.That(ElementOf(after, "o").IsInteger, Is.EqualTo(isInteger));
    // The test is gone with the floats, and only with them.
    Assert.That(IrTree.Nodes(after.Functions.Single(function => function.Name == "f").Body).OfType<IrCall>().Any(call => after.Functions.Any(function => function.Name == call.Function && CppWordFacts.IsIntegerTest(function))), Is.EqualTo(!isInteger));
  }

  // ---- The tests for a fraction ---------------------------------------------------------------

  /// <summary>A function that throws where its number has a fraction, of integers as O0030 leaves it.</summary>
  private static IrFunction Test(IrType type, IrExpr? given = null, IrBinaryOp op = IrBinaryOp.NotEqual) {
    var v = L("v", type);
    var number = new IrConvert(IrType.F64, R(v));
    return new("test", false, type, [v], [], new([
      new IrIf(new IrBinary(op, new IrIntrinsic(IrIntrinsicOp.Truncate, IrType.F64, [number]), number), new([new IrThrow(new IrConst(IrType.I32, 0))]), null),
      new IrReturn(given ?? R(v))]));
  }

  private static IrExpr Kept(IrFunction test, Func<IrExpr, IrExpr> around, out IrModule after) {
    var call = new IrCall("test", test.ReturnType, [R(_l)]);
    var value = around(call);
    var module = new IrModule("M", [test, new("f", true, value.Type, [_l], [], new([new IrReturn(value)]))]);
    after = CppIntegerTests.Run(module);
    return ((IrReturn)after.Functions.Single(function => function.Name == "f").Body.Statements[0]).Value!;
  }

  [Test]
  public void ATestOfAnInteger_IsTheInteger() {
    Assert.That(Kept(Test(IrType.I64), call => call, out var after), Is.EqualTo(R(_l)));
    Assert.That(after.Functions.Select(function => function.Name), Is.EqualTo(new[] { "f" }));
    Assert.That(Kept(Test(IrType.I64), call => new IrConvert(IrType.F64, call), out _), Is.EqualTo(new IrConvert(IrType.F64, R(_l))));
    Assert.That(Kept(Test(IrType.I64), call => new IrConvert(IrType.BigInt, new IrConvert(IrType.F64, call), IrConversion.Trap), out _), Is.EqualTo(new IrConvert(IrType.BigInt, R(_l))));
    Assert.That(Kept(Test(IrType.I64), call => new IrConvert(IrType.I64, new IrConvert(IrType.F64, call), IrConversion.Trap), out _), Is.EqualTo(R(_l)));
    Assert.That(Kept(Test(IrType.I64), call => new IrConvert(IrType.I32, new IrConvert(IrType.F64, call), IrConversion.Trap), out _), Is.EqualTo(new IrConvert(IrType.I32, R(_l), IrConversion.Trap)));
    Assert.That(Kept(Test(IrType.I64), call => new IrConvert(IrType.I32, new IrConvert(IrType.F64, call), IrConversion.Saturate), out _), Is.EqualTo(new IrConvert(IrType.I32, new IrConvert(IrType.F64, R(_l)), IrConversion.Saturate)));
  }

  [Test]
  public void AnythingElse_StaysACall() {
    Assert.That(Kept(Test(IrType.I64, new IrConst(IrType.I64, 1)), call => call, out _), Is.InstanceOf<IrCall>());
    Assert.That(Kept(Test(IrType.I64, op: IrBinaryOp.Equal), call => call, out _), Is.InstanceOf<IrCall>());
  }

}
