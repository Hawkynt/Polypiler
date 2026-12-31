using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using Polypiler.Tests.Optimize;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// O0030 in C++ (#3480): arithmetic of JavaScript numbers that only ever hold whole numbers computed with
/// integers, and sums, differences and products of 64 bits that cannot overflow written with the operators
/// of the signed type.
/// </summary>
[TestFixture]
public sealed class CppWholeNumberTests {

  private const string Whole = """
    const T = [3, 1, 4, 1, 5, 9, 2, 6, 5, 3, 5, 8, 9, 7, 9, 3, 2];
    function a(i) { return (i * 13 + 16) % 17; }
    export function f(i) { i = i | 0; return T[a(i + 9)]; }
    export function g(x) { const p = (x | 0) % 17; return 1 / p; }
    export function next(i) { return T[(i | 0) + 1]; }
    """;

  private static readonly Lazy<IrModule> _whole = new(() => JavaScriptFrontend.Import("Whole.mjs", Whole).Module! with { Name = "Whole" });

  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _j = L("j", IrType.I32);
  private static readonly IrLocal _u = L("u", IrType.U32);
  private static readonly IrLocal _v = L("v", IrType.U32);
  private static readonly IrLocal _b = L("b", IrType.U8);
  private static readonly IrLocal _s = L("s", IrType.I16);
  private static readonly IrLocal _l = L("l", IrType.I64);
  private static readonly IrLocal _w = L("w", IrType.U64);

  private static IrConvert Wide(IrLocal local) => new(IrType.I64, R(local));

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Sub(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Subtract, left, right);

  private static IrBinary Mul(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Multiply, left, right);

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrModule Legalized(IrModule module, TargetPassOptions? passes = null) => CppEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: passes);

  private static string Text(IrModule module) => CppEmitter.Emit(module).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  /// <summary>Whether <c>a</c>, only called with whole numbers and only read as an index, takes and gives integers.</summary>
  private static bool Narrows(IrModule legalized) => legalized.Functions.Single(function => function.Name == "a") is { ReturnType.IsInteger: true } a && a.Parameters[0].Type == IrType.I64;

  [Test]
  public void AnIndexOfWholeNumbers_IsComputedWithIntegers_WhatShowsTheSignOfItsZeroIsNot() {
    var legalized = Legalized(_whole.Value);
    Assert.That(Text(legalized), Does.Contain("ply_checked_conv<std::int32_t>(i + 1LL)").And.Contain("std::fmod("));
    Assert.That(legalized.Functions.Single(function => function.Name == "g").Locals.Single(local => local.Name == "p").Type, Is.EqualTo(IrType.F64));
  }

  [Test]
  public void TheOptions_SwitchThePassOff() {
    Assert.That(CppEmitter.IntegralFloats, Is.SameAs(IntegralFloatNarrowing.Entry));
    Assert.That(Narrows(Legalized(_whole.Value)), Is.True);
    Assert.That(Narrows(Legalized(_whole.Value, TargetPassOptions.None)), Is.False);
    Assert.That(Narrows(Legalized(_whole.Value, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } })), Is.False);
    Assert.That(Narrows(Legalized(_whole.Value, new TargetPassOptions { Disabled = new HashSet<string> { "O0005" } })), Is.True);
  }

  [Test]
  public void ALegalizedModule_IsLegalizedToTheSameText() {
    var legalized = Legalized(_whole.Value);
    Assert.That(Text(Legalized(legalized)), Is.EqualTo(Text(legalized)));
  }

  /// <summary>The counters a condition bounds (#3492): every form of loop, its indexes without a conversion of a <c>double</c>.</summary>
  [TestCase("for (let p = 0; p < T.length; p += 2) t = (t * 7 + T[p]) | 0;", "for (std::int64_t p = 0LL; p < static_cast<std::int32_t>(ply_c_t.size()); p += 2LL) {", TestName = "Steps of two")]
  [TestCase("for (let p = n - 1; p >= 0; p--) t = (t * 7 + T[p]) | 0;", "for (std::int64_t p = static_cast<std::int64_t>(n - 1LL); p >= 0LL; --p) {", TestName = "Down from a parameter")]
  [TestCase("for (let p = 0; p < n - 1; p++) t = (t * 7 + T[p % 3]) | 0;", "for (std::int32_t p = 0; p < (n - 1LL); ++p) {", TestName = "Below a difference")]
  [TestCase("let p = 0; while (p < 9) { t = (t * 7 + T[p]) | 0; p += 4; }", "for (std::int32_t p = 0; p < 9; p += 4) {", TestName = "A while")]
  public void ACounterAConditionBounds_IsAnInteger(string loop, string text) {
    var module = JavaScriptFrontend.Import("Counted.mjs", $"const T = [3, 1, 4, 1, 5, 9, 2, 6, 5]; export function f(n) {{ n = n | 0; let t = 0; {loop} return t; }}").Module! with { Name = "Counted" };
    Assert.That(Text(Legalized(module)), Does.Contain(text).And.Not.Contain("double p").And.Not.Contain("ply_float_to_int").And.Not.Contain("ply_pre_"));
    Assert.That(Text(Legalized(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } })), Does.Contain("double p"));
  }

  /// <summary>JavaScript's test for NaN of a counter is decided once the counter is an integer; the one of a <c>double</c> is not.</summary>
  [Test]
  public void ANumberComparedWithItself_IsDecidedForAnInteger() {
    var module = JavaScriptFrontend.Import("Same.mjs", "export function f(n, x) { x = +x; let t = n | 0; for (let p = 0; p < 9; p += 2) { if (p !== p) t = 77; if (x !== x) t = 78; t = (t + (p | 0)) | 0; } return t; }").Module! with { Name = "Same" };
    Assert.That(Text(Legalized(module)), Does.Not.Contain("77").And.Contain("78").And.Contain("x != x"));
  }

  /// <summary>What may differ from one read to the next is compared.</summary>
  [Test]
  public void ACallComparedWithItself_IsWritten() {
    var call = new IrCall("next", IrType.I32, []);
    var next = Function("next", IrType.I32, [], new IrReturn(I(1)));
    Assert.That(Text(new("Calls", [next, Function("f", IrType.Bool, [], new IrReturn(Bin(IrBinaryOp.Equal, call, call)))])), Does.Contain("return next() == next();"));
  }

  /// <summary>A counter whose bound is no whole number stays a <c>double</c>, and so does one that may pass 2^53.</summary>
  [TestCase("let t = 0; for (let p = 0.5; p < 9; p += 2) t += p; return t;")]
  [TestCase("let t = 1; for (let p = 1; p < x; p *= 3) t = (t + (p % 7)) | 0; return t;")]
  public void ACounterOfOtherNumbers_StaysADouble(string body) {
    var module = JavaScriptFrontend.Import("Counted.mjs", $"export function f(x) {{ x = +x; {body} }}").Module! with { Name = "Counted" };
    Assert.That(Text(Legalized(module)), Does.Contain("double p"));
  }

  /// <summary>Programs drawn at random, of loops, choices and handlers around doubles (#3492): g++ takes them without a warning, and they give what the interpreter gives before the passes.</summary>
  [Test, Category("Slow")]
  public void DrawnPrograms_GiveTheValuesOfTheInterpreter([Values(CppStandard.Cpp17, CppStandard.Cpp20)] CppStandard standard) {
    var random = new Random(3492);
    var functions = Enumerable.Range(0, 24).Select(index => new FloatCountersTests.Drawn(random).Module().Functions[0] with { Name = $"f{index}" }).ToList();
    var all = new IrModule("Drawn", functions);
    var calls = functions.SelectMany(function => FloatCountersTests.Arguments.Select(n => (function.Name, n))).ToList();
    var output = CompileAndRun(Legalized(all), AllProfiles.Single(profile => profile.Standard == standard), $$"""
      #include "drawn.hpp"
      #include <exception>
      #include <iostream>

      static void print(std::int32_t (*body)(std::int32_t, double), std::int32_t n) {
        try {
          std::cout << body(n, n / 2.0) << '\n';
        } catch (const std::exception&) {
          std::cout << "thrown\n";
        }
      }

      int main() {
      {{string.Concat(calls.Select(call => $"  print(drawn::{call.Name}, {call.n});\n"))}}}
      """);
    Assert.That(output.TrimEnd('\n').Split('\n'), Is.EqualTo(calls.Select(call => FloatCountersTests.Called(all, call.Name, call.n, call.n / 2.0) is var value && value.Contains(':') ? "thrown" : value)));
  }

  private static IEnumerable<TestCaseData> Texts() {
    static TestCaseData Row(string name, IrExpr value, string text) => new TestCaseData(value, text).SetArgDisplayNames(name);
    static IrExpr To(IrType type, IrExpr value) => new IrConvert(type, value);
    yield return Row("a value and a constant", To(IrType.I32, Add(Mul(Wide(_i), I64(4)), I64(1))), "static_cast<std::int32_t>((i * 4LL) + 1)");
    yield return Row("a constant first", To(IrType.I32, Sub(I64(32), Wide(_i))), "static_cast<std::int32_t>(32LL - i)");
    yield return Row("a constant below zero", To(IrType.I32, Add(Wide(_i), I64(-7))), "static_cast<std::int32_t>(i - 7LL)");
    yield return Row("a constant below zero subtracted", To(IrType.I32, Sub(Wide(_i), I64(-7))), "static_cast<std::int32_t>(i + 7LL)");
    yield return Row("a factor below zero", To(IrType.I32, Mul(Wide(_i), I64(-7))), "static_cast<std::int32_t>(i * -7LL)");
    yield return Row("two values: one is widened", Add(Wide(_i), Wide(_j)), "static_cast<std::int64_t>(i) + j");
    yield return Row("a small constant beside a tree", Add(Add(Wide(_i), Wide(_j)), I64(int.MinValue + 1L)), "(static_cast<std::int64_t>(i) + j) - 2147483647");
    yield return Row("a large constant beside a tree", Add(Add(Wide(_i), Wide(_j)), I64(2147483648)), "static_cast<std::int64_t>((static_cast<std::int64_t>(i) + j) + 2147483648LL)");
    yield return Row("a tree beside a value", Sub(Mul(Wide(_i), Wide(_j)), Wide(_u)), "(static_cast<std::int64_t>(i) * j) - u");
    yield return Row("a value beside a tree", Add(Wide(_b), Mul(Wide(_i), Wide(_s))), "b + (static_cast<std::int64_t>(i) * s)");
    yield return Row("a literal needs the type named", Mul(Wide(_i), I64(4)), "static_cast<std::int64_t>(i * 4LL)");
    yield return Row("made a double", To(IrType.F64, Add(Wide(_i), I64(1))), "static_cast<double>(i + 1LL)");
    yield return Row("checked", new IrConvert(IrType.I32, Add(Wide(_i), I64(1)), IrConversion.Trap), "ply_checked_conv<std::int32_t>(i + 1LL)");
    yield return Row("a variable of 64 bits", Add(R(_l), I64(1)), "static_cast<std::int64_t>(static_cast<std::uint64_t>(l) + 1ULL)");
    yield return Row("a tree beside a variable of 64 bits", Add(R(_l), Add(Wide(_i), Wide(_j))), "static_cast<std::int64_t>(static_cast<std::uint64_t>(l) + static_cast<std::uint64_t>(static_cast<std::int64_t>(i) + j))");
    yield return Row("the bits of a tree", Bin(IrBinaryOp.And, Add(Wide(_i), Wide(_j)), R(_l)), "(static_cast<std::int64_t>(i) + j) & l");
    yield return Row("unsigned 64 bits", Add(To(IrType.U64, R(_u)), R(_w)), "static_cast<std::uint64_t>(u) + w");
    // (2^32 - 1)^2 is above 2^63 - 1.
    yield return Row("a product of unsigned values may overflow", Mul(Wide(_u), Wide(_v)), "static_cast<std::int64_t>(static_cast<std::uint64_t>(u) * static_cast<std::uint64_t>(v))");
    // 2147483648 values of i32 above 0 beside 2^63 - 2^31 end at 2^63 - 1.
    yield return Row("the largest constant that fits", Add(Wide(_i), I64(long.MaxValue - int.MaxValue)), "static_cast<std::int64_t>(i + 9223372034707292160LL)");
    yield return Row("the next one", Add(Wide(_i), I64(long.MaxValue - int.MaxValue + 1)), "static_cast<std::int64_t>(static_cast<std::uint64_t>(i) + 9223372034707292161ULL)");
    yield return Row("the smallest constant", Add(Wide(_u), I64(long.MinValue)), "static_cast<std::int64_t>(u + (-9223372036854775807LL - 1))");
    yield return Row("the smallest constant subtracted", Sub(Wide(_i), I64(long.MinValue)), "static_cast<std::int64_t>(static_cast<std::uint64_t>(i) + 9223372036854775808ULL)");
    yield return Row("cut to 32 bits, unsigned", To(IrType.U32, Add(Wide(_u), Wide(_v))), "u + v");
    yield return Row("cut to 32 bits, with a constant", To(IrType.U32, Mul(Add(Wide(_u), Wide(_v)), I64(3))), "(u + v) * 3u");
    yield return Row("cut to 32 bits, signed", To(IrType.I32, Add(Wide(_u), Wide(_v))), "static_cast<std::int32_t>(u + v)");
    yield return Row("cut to 8 bits", To(IrType.U8, Add(Wide(_u), Wide(_v))), "static_cast<std::uint8_t>(u + v)");
    yield return Row("cut to 32 bits, one signed", To(IrType.U32, Add(Wide(_u), Wide(_i))), "static_cast<std::uint32_t>(static_cast<std::int64_t>(u) + i)");
    yield return Row("cut to 32 bits, below zero", To(IrType.U32, Add(Wide(_u), I64(-1))), "static_cast<std::uint32_t>(u - 1LL)");
    yield return Row("cut inside an operation", Bin(IrBinaryOp.Xor, To(IrType.U32, Add(Wide(_u), Wide(_v))), R(_u)), "(u + v) ^ u");
    yield return Row("compared, of one sign", Less(Wide(_i), Wide(_j)), "i < j");
    yield return Row("compared, unsigned", Less(Wide(_u), Wide(_v)), "u < v");
    yield return Row("compared, a byte and an int", Less(Wide(_b), Wide(_j)), "b < j");
    yield return Row("compared, of two signs", Less(Wide(_i), Wide(_u)), "static_cast<std::int64_t>(i) < u");
    yield return Row("compared with a constant", Less(Wide(_i), I64(5)), "i < 5");
    yield return Row("a constant compared", Less(I64(5), Wide(_u)), "5u < u");
    yield return Row("compared with one outside", Less(Wide(_i), I64(3000000000)), "true");
    yield return Row("one outside compared", Less(Wide(_u), I64(-1)), "false");
    yield return Row("compared with the end of the type", Bin(IrBinaryOp.GreaterOrEqual, Wide(_u), I64(0)), "true");
    yield return Row("compared with the end of the type, open", Less(I64(0), Wide(_u)), "0u < u");
    yield return Row("never above the end", Bin(IrBinaryOp.Greater, Wide(_b), I64(255)), "false");
    yield return Row("never at most what is below", Bin(IrBinaryOp.LessOrEqual, Wide(_b), I64(-1)), "false");
    yield return Row("always at most the end", Bin(IrBinaryOp.LessOrEqual, Wide(_b), I64(255)), "true");
    yield return Row("always above what is below", Bin(IrBinaryOp.Greater, Wide(_b), I64(-1)), "true");
    yield return Row("never at least what is above", Bin(IrBinaryOp.GreaterOrEqual, Wide(_b), I64(256)), "false");
    yield return Row("not the same as one outside", Bin(IrBinaryOp.Equal, Wide(_b), I64(256)), "false");
    yield return Row("other than one outside", Bin(IrBinaryOp.NotEqual, Wide(_b), I64(-1)), "true");
    yield return Row("other than one inside", Bin(IrBinaryOp.NotEqual, Wide(_b), I64(7)), "b != 7");
    yield return Row("a comparison that is decided, of what may throw", Less(new IrConvert(IrType.I64, Bin(IrBinaryOp.AddChecked, R(_i), I(1))), I64(3000000000)), "(static_cast<void>(static_cast<std::int64_t>(ply_checked_add<std::int32_t>(i, 1))), true)");
    yield return Row("the same as the end of the type", Bin(IrBinaryOp.Equal, Wide(_u), I64(0)), "u == 0u");
    yield return Row("a tree compared", Bin(IrBinaryOp.LessOrEqual, Add(Wide(_i), I64(4)), Wide(_j)), "(i + 4LL) <= j");
    yield return Row("a variable of 64 bits compared", Less(Wide(_i), R(_l)), "i < l");
    yield return Row("two constants", Less(I64(1), I64(2)), "true");
    yield return Row("the same as itself", Bin(IrBinaryOp.Equal, R(_i), R(_i)), "true");
    yield return Row("other than itself", Bin(IrBinaryOp.NotEqual, R(_u), R(_u)), "false");
    yield return Row("below itself", Less(R(_l), R(_l)), "false");
    yield return Row("above itself", Bin(IrBinaryOp.Greater, R(_u), R(_u)), "false");
    yield return Row("at most itself, widened", Bin(IrBinaryOp.LessOrEqual, Wide(_i), Wide(_i)), "true");
    yield return Row("at least itself, a tree", Bin(IrBinaryOp.GreaterOrEqual, Add(Wide(_i), I64(1)), Add(Wide(_i), I64(1))), "true");
    yield return Row("a sum of itself is computed", Bin(IrBinaryOp.And, R(_i), R(_i)), "i & i");
    yield return Row("a remainder", Bin(IrBinaryOp.Remainder, Wide(_i), I64(8)), "static_cast<std::int64_t>(i) % 8");
  }

  [TestCaseSource(nameof(Texts))]
  public void ASumOf64Bits_HasTheOperatorsOfTheSignedTypeWhereItFits(IrExpr value, string text) {
    var function = Function("f", value.Type, [_i, _j, _u, _v, _b, _s, _l, _w], new IrReturn(value));
    Assert.That(Text(new("Wide", [function])), Does.Contain($"  return {text};\n"));
  }

  /// <summary>A test of a range the type has already leaves nothing, once its numbers are integers.</summary>
  [Test]
  public void ATestTheIntegersDecide_IsNotWritten() {
    var module = JavaScriptFrontend.Import("Byte.mjs", "export function f(n) { const b = n | 0; if (b + 1 > 3000000000) throw new Error('wide'); return (b & 7) | 0; }").Module! with { Name = "Byte" };
    Assert.That(Text(Legalized(module)), Does.Not.Contain("wide"));
    Assert.That(Text(Legalized(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0005" } })), Does.Contain("if (false)").And.Contain("wide"));
  }

  /// <summary>An operation or comparison of two values of at most 32 bits in 64, on the edges of their types, kept and cut.</summary>
  [Test, Category("Slow")]
  public void AWideOperation_ComputesTheValueOfTheInterpreter([Values(IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply, IrBinaryOp.Less, IrBinaryOp.GreaterOrEqual, IrBinaryOp.Equal)] IrBinaryOp op, [Values(CppStandard.Cpp17, CppStandard.Cpp20)] CppStandard standard) {
    var cases = new CppIntegerCastTests.Cases();
    IrType[] types = [IrType.U8, IrType.I16, IrType.I32, IrType.U32];
    long[] constants = [0, 1, -7, int.MaxValue, int.MinValue, uint.MaxValue, long.MaxValue - int.MaxValue, long.MinValue];
    foreach (var left in types) {
      var a = L("a", left);
      IrExpr wide = new IrConvert(IrType.I64, R(a));
      foreach (var constant in constants) {
        Both(cases, op, [a], wide, I64(constant));
        Both(cases, op, [a], I64(constant), wide);
      }

      foreach (var right in types) {
        var b = L("b", right);
        Both(cases, op, [a, b], wide, new IrConvert(IrType.I64, R(b)));
      }
    }

    cases.Check(standard);
  }

  private static void Both(CppIntegerCastTests.Cases cases, IrBinaryOp op, IrLocal[] parameters, IrExpr left, IrExpr right) {
    var value = Bin(op, left, right);
    if (value.Type == IrType.Bool) {
      cases.Add(IrType.I32, parameters, new IrConditional(value, I(1), I(0)));
      return;
    }

    cases.Add(IrType.I64, parameters, value);
    cases.Add(IrType.U32, parameters, new IrConvert(IrType.U32, value));
    cases.Add(IrType.I32, parameters, new IrConvert(IrType.I32, Add(value, left)));
  }

}
