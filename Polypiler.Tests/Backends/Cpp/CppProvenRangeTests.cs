using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Tests.Optimize;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Integers that cannot overflow in C++ (#3612): sums, differences and products of <c>i32</c>, conversions to it
/// and shift counts, with the operator alone where the ranges of the variables show that the result fits.
/// </summary>
[TestFixture]
public sealed class CppProvenRangeTests {

  private const string Wrapped = "static_cast<std::int32_t>(static_cast<std::uint32_t>(m) + 1u)";

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _m = L("m", IrType.I32);
  private static readonly IrLocal _k = L("k", IrType.I32);
  private static readonly IrLocal _u = L("u", IrType.U32);
  private static readonly IrLocal _v = L("v", IrType.U32);
  private static readonly IrLocal _b = L("b", IrType.U8);
  private static readonly IrLocal _w = L("w", IrType.U64);
  private static readonly IrLocal _l = L("l", IrType.I64);
  private static readonly IrLocal _d = L("d", IrType.F64);
  private static readonly IrLocal _t = L("t", IrType.Bool);
  private static readonly IrLocal _a = L("a", IrType.Array(IrType.I32));
  private static readonly IrLocal[] _parameters = [_n, _u, _b, _w, _d, _t, _a];

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Sub(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Subtract, left, right);

  private static IrBinary Mul(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Multiply, left, right);

  private static IrConvert To(IrType type, IrExpr value, IrConversion contract = IrConversion.Wrap) => new(type, value, contract);

  private static IrConvert Wide(IrLocal local) => To(IrType.I64, R(local));

  /// <summary>The variables <c>m</c> from 0 to 15, <c>k</c> from 0 to 2147483646, <c>v</c> from 0 to 31 and <c>l</c> from 0 to 2^40 - 1.</summary>
  private static IrStmt[] Bounded(params IrStmt[] rest) => [
    new IrDeclare(_m, Bin(IrBinaryOp.And, R(_n), I(15))),
    new IrDeclare(_k, Bin(IrBinaryOp.And, R(_n), I(int.MaxValue - 1))),
    new IrDeclare(_v, Bin(IrBinaryOp.And, R(_u), U(31))),
    new IrDeclare(_l, To(IrType.I64, Bin(IrBinaryOp.And, R(_w), U64((1UL << 40) - 1)))),
    .. rest
  ];

  private static string Text(params IrStmt[] body) => Text(new IrModule("Ranged", [Function("f", body.SelectMany(Returned).FirstOrDefault() ?? IrType.Void, _parameters, body)]));

  private static IEnumerable<IrType> Returned(IrStmt statement) => statement is IrReturn { Value: { } value } ? [value.Type] : IrTree.Blocks(statement).SelectMany(block => block.Statements).SelectMany(Returned);

  private static string Text(IrModule module) => CppEmitter.Emit(module).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static IEnumerable<TestCaseData> Texts() {
    static TestCaseData Row(string name, IrExpr value, string text) => new TestCaseData(value, text).SetArgDisplayNames(name);
    yield return Row("a sum", Add(R(_m), I(1)), "m + 1");
    yield return Row("a product", Mul(R(_m), I(4)), "m * 4");
    yield return Row("a difference of variables", Sub(R(_m), R(_k)), "m - k");
    yield return Row("nested", Add(Mul(R(_m), I(4)), I(3)), "(m * 4) + 3");
    yield return Row("a constant below zero added", Add(R(_m), I(-7)), "m - 7");
    yield return Row("a constant below zero subtracted", Sub(R(_m), I(-7)), "m + 7");
    yield return Row("the smallest constant", Add(R(_m), I(int.MinValue)), "m + (-2147483647 - 1)");
    yield return Row("a factor below zero", Mul(R(_m), I(-7)), "m * -7");
    yield return Row("a byte is widened by the operator", Add(To(IrType.I32, R(_b)), R(_m)), "b + m");
    yield return Row("a length less a constant", Sub(new IrArrayLength(R(_a)), I(16)), "static_cast<std::int32_t>(a.size()) - 16");
    yield return Row("a length and a constant may overflow", Add(new IrArrayLength(R(_a)), I(1)), "static_cast<std::int32_t>(static_cast<std::uint32_t>(static_cast<std::int32_t>(a.size())) + 1u)");
    yield return Row("the largest result", Add(R(_k), I(1)), "k + 1");
    yield return Row("one more", Add(R(_k), I(2)), "static_cast<std::int32_t>(static_cast<std::uint32_t>(k) + 2u)");
    yield return Row("the smallest result", Sub(I(-2), R(_k)), "-2 - k");
    yield return Row("one less", Sub(I(-3), R(_k)), "static_cast<std::int32_t>(4294967293u - static_cast<std::uint32_t>(k))");
    yield return Row("nothing known", Add(R(_n), I(1)), "static_cast<std::int32_t>(static_cast<std::uint32_t>(n) + 1u)");
    yield return Row("beside one that may overflow", Add(R(_n), Mul(R(_m), I(4))), "static_cast<std::int32_t>(static_cast<std::uint32_t>(n) + static_cast<std::uint32_t>(m * 4))");
    yield return Row("the bits of one", Bin(IrBinaryOp.Xor, R(_u), To(IrType.U32, Add(R(_m), I(1)))), "u ^ static_cast<std::uint32_t>(m + 1)");
    yield return Row("cut to a byte", To(IrType.U8, Add(R(_m), I(1))), "static_cast<std::uint8_t>(m + 1)");
    yield return Row("compared", Bin(IrBinaryOp.Less, Add(R(_m), I(1)), R(_n)), "(m + 1) < n");
    yield return Row("a choice", Add(new IrConditional(R(_t), R(_m), I(3)), I(1)), "(t ? m : 3) + 1");
    yield return Row("a remainder", Add(Bin(IrBinaryOp.Remainder, R(_k), I(8)), I(int.MaxValue - 7)), "ply_rem<std::int32_t>(k, 8) + 2147483640");
    yield return Row("a remainder of what may be below zero", Add(Bin(IrBinaryOp.Remainder, R(_n), I(8)), I(1)), "static_cast<std::int32_t>(static_cast<std::uint32_t>(ply_rem<std::int32_t>(n, 8)) + 1u)");
    yield return Row("a mask on the right", Add(Bin(IrBinaryOp.And, R(_n), R(_m)), I(1)), "(n & m) + 1");
    yield return Row("a mask on the left", Add(Bin(IrBinaryOp.And, R(_m), R(_n)), I(1)), "(m & n) + 1");
    yield return Row("a mask of two bounded values", Add(Bin(IrBinaryOp.And, R(_k), R(_m)), I(int.MaxValue - 15)), "(k & m) + 2147483632");
    yield return Row("a mask of what may be below zero", Add(Bin(IrBinaryOp.And, R(_n), I(-2)), I(1)), "static_cast<std::int32_t>((static_cast<std::uint32_t>(n) & 4294967294u) + 1u)");
    yield return Row("a conversion that wraps", Add(To(IrType.I32, R(_u)), I(1)), "static_cast<std::int32_t>(u + 1u)");
    yield return Row("64 bits, all of it fits", To(IrType.I32, Add(Mul(Wide(_m), I64(4)), I64(1)), IrConversion.Trap), "(m * 4) + 1");
    yield return Row("64 bits, wrapping", To(IrType.I32, Sub(I64(32), Wide(_m))), "32 - m");
    yield return Row("64 bits, a constant below zero", To(IrType.I32, Add(Wide(_m), I64(-7)), IrConversion.Trap), "m - 7");
    yield return Row("64 bits, unsigned", To(IrType.I32, Add(Wide(_v), I64(1)), IrConversion.Trap), "static_cast<std::int32_t>(v) + 1");
    yield return Row("64 bits, a byte", To(IrType.I32, Mul(Wide(_b), I64(3)), IrConversion.Trap), "b * 3");
    yield return Row("64 bits, a sum in 32", To(IrType.I32, Mul(To(IrType.I64, Add(R(_m), I(1))), I64(3)), IrConversion.Trap), "(m + 1) * 3");
    yield return Row("64 bits, only the result fits", To(IrType.I32, Sub(Add(Wide(_k), I64(2)), I64(9)), IrConversion.Trap), "static_cast<std::int32_t>((k + 2LL) - 9)");
    yield return Row("64 bits, a part is no variable of 32", To(IrType.I32, Sub(Bin(IrBinaryOp.And, R(_l), I64(7)), I64(1)), IrConversion.Trap), "static_cast<std::int32_t>((static_cast<std::uint64_t>(l) & 7ULL) - 1ULL)");
    yield return Row("64 bits, a value", To(IrType.I32, Bin(IrBinaryOp.And, R(_l), I64(7)), IrConversion.Trap), "static_cast<std::int32_t>(static_cast<std::int64_t>(l & 7LL))");
    yield return Row("64 bits, may be lost", To(IrType.I32, Add(Wide(_k), I64(2)), IrConversion.Trap), "ply_checked_conv<std::int32_t>(k + 2LL)");
    yield return Row("64 bits, a variable that is larger", To(IrType.I32, R(_l), IrConversion.Trap), "ply_checked_conv<std::int32_t>(l)");
    yield return Row("unsigned 64 bits", To(IrType.I32, R(_w), IrConversion.Trap), "ply_checked_conv<std::int32_t>(w)");
    yield return Row("the low bits of a product of unsigned 64 bits", Add(To(IrType.I32, Bin(IrBinaryOp.And, Mul(R(_w), R(_w)), U64(7))), I(1)), "static_cast<std::int32_t>((w * w) & 7ULL) + 1");
    yield return Row("a count below 32", Bin(IrBinaryOp.ShiftRight, R(_u), Mul(R(_m), I(2))), "u >> (m * 2)");
    yield return Row("a count of 32", Bin(IrBinaryOp.ShiftRight, R(_u), Add(Mul(R(_m), I(2)), I(2))), "u >> (((m * 2) + 2) & 31)");
    yield return Row("a count below 64 of 64 bits", Bin(IrBinaryOp.ShiftLeft, R(_w), Add(Mul(R(_m), I(4)), I(3))), "w << ((m * 4) + 3)");
    yield return Row("a count of 64 of 64 bits", Bin(IrBinaryOp.ShiftLeft, R(_w), Add(Mul(R(_m), I(4)), I(4))), "w << (((m * 4) + 4) & 63)");
    yield return Row("a count from 0 on", Bin(IrBinaryOp.ShiftLeft, R(_u), Sub(I(15), R(_m))), "u << (15 - m)");
    yield return Row("a count below zero", Bin(IrBinaryOp.ShiftLeft, R(_u), Sub(I(14), R(_m))), "u << ((14 - m) & 31)");
    yield return Row("a count that was unsigned", Bin(IrBinaryOp.ShiftLeft, R(_u), To(IrType.I32, R(_v))), "u << static_cast<std::int32_t>(v)");
    yield return Row("a conversion of a double, its sign", new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [R(_d)]), "static_cast<std::uint32_t>(ply_to_int32(d))");
    yield return Row("the bits of a double", Bin(IrBinaryOp.And, new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [R(_d)]), I(63)), "ply_to_int32(d) & 63");
    yield return Row("a double shifted", Bin(IrBinaryOp.ShiftRight, new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [R(_d)]), I(7)), "static_cast<std::uint32_t>(ply_to_int32(d)) >> 7");
    yield return Row("a double of the other sign", To(IrType.U32, new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [R(_d)])), "static_cast<std::uint32_t>(ply_to_int32(d))");
  }

  /// <summary>Test design 1 to 4 and 10: the operator alone where the result fits, the casts, the test and the mask elsewhere.</summary>
  [TestCaseSource(nameof(Texts))]
  public void AnInteger_HasTheOperatorAloneWhereItFits(IrExpr value, string text) => Assert.That(Text(Bounded(new IrReturn(value))), Does.Contain($"  return {text};\n"));

  /// <summary>Test design 5: what a place is given that cannot overflow.</summary>
  [TestCase(1L, "++m;")]
  [TestCase(4L, "m += 4;")]
  [TestCase(-1L, "--m;")]
  [TestCase(-4L, "m -= 4;")]
  [TestCase(int.MaxValue - 15L, "m += 2147483632;")]
  [TestCase(int.MaxValue - 14L, "m += 2147483633u;")]
  public void AnAssignmentThatFits_IsTheSignedOperator(long amount, string text)
    => Assert.That(Text(Bounded(new IrAssign(_m, Add(R(_m), I(amount))), new IrReturn(R(_m)))), Does.Contain($"  {text}\n"));

  [Test]
  public void AnAssignmentOfAVariable_IsAddedWithoutACast() {
    Assert.That(Text(Bounded(new IrAssign(_m, Add(R(_m), To(IrType.I32, R(_b)))), new IrReturn(R(_m)))), Does.Contain("  m += b;\n"));
    Assert.That(Text(Bounded(new IrAssign(_m, Add(R(_m), R(_n))), new IrReturn(R(_m)))), Does.Contain("  m += static_cast<std::uint32_t>(n);\n"));
  }

  private static IEnumerable<TestCaseData> Assignments() {
    static TestCaseData Row(string name, IrExpr value, string text) => new TestCaseData(value, text).SetArgDisplayNames(name);
    yield return Row("64 bits, cut", To(IrType.I32, Add(Wide(_m), I64(4))), "m += 4;");
    yield return Row("64 bits, by one", To(IrType.I32, Add(Wide(_m), I64(1))), "++m;");
    yield return Row("64 bits, a part that is computed", To(IrType.I32, Add(Wide(_m), Mul(Wide(_b), I64(3)))), "m += b * 3;");
    // Without its conversion the operand is no int, whatever the result is.
    yield return Row("a value cut from 64 bits", Add(R(_m), To(IrType.I32, Bin(IrBinaryOp.And, R(_l), I64(7)))), "m += static_cast<std::uint32_t>(static_cast<std::int64_t>(l & 7LL));");
    yield return Row("a constant that is no int", To(IrType.I32, Add(To(IrType.I64, R(_m)), I64(3000000000))), "m += 3000000000u;");
  }

  /// <summary>Test design 5: the operand of an assignment is written without the conversions around it, and has to be an <c>int</c> then.</summary>
  [TestCaseSource(nameof(Assignments))]
  public void AnAssignmentOfAConvertedValue_IsTheSignedOperatorForAnInt(IrExpr value, string text) {
    var start = value is IrConvert { Operand: IrBinary { Right: IrConst { Value: > int.MaxValue } } } ? [new IrAssign(_m, Sub(R(_m), I(2000000000)))] : Array.Empty<IrStmt>();
    Assert.That(Text(Bounded([.. start, new IrAssign(_m, value), new IrReturn(R(_m))])), Does.Contain($"  {text}\n"));
  }

  /// <summary>Test design 5: a step the condition of the loop says nothing of, but a test in its body does.</summary>
  [Test]
  public void AStepOfALoop_IsTheOperatorWhereARangeShowsIt() {
    string Loop(params IrStmt[] body) => Text(new IrDeclare(_m, I(0)), new IrFor(Bin(IrBinaryOp.NotEqual, R(_m), R(_n)), Block(body), Block(new IrAssign(_m, Add(R(_m), I(1))))), new IrReturn(R(_m)));
    Assert.That(Loop(new IrIf(Bin(IrBinaryOp.Greater, R(_m), I(99)), Block(new IrBreak()), null)), Does.Contain("; ++m) {"));
    Assert.That(Loop(new IrExprStmt(R(_n))), Does.Contain("; ply_pre_inc(m)) {"));
  }

  /// <summary>Test design 6: a node counts by its identity, and has to fit in every place it stands in.</summary>
  [Test]
  public void ANodeInTwoPlaces_HasToFitInBoth([Values] bool isProvenFirst) {
    var shared = Add(R(_m), I(1));
    IrStmt[] proven = [new IrAssign(_m, I(1)), new IrExprStmt(shared)];
    IrStmt[] open = [new IrAssign(_m, R(_n)), new IrExprStmt(shared)];
    IrStmt[] both = isProvenFirst ? [.. proven, .. open] : [.. open, .. proven];
    var ranges = new CppProvenRanges(new("M", [Function("f", IrType.Void, _parameters, [new IrDeclare(_m, I(0)), .. both])]));
    Assert.That(ranges.Fits(shared), Is.False);
    Assert.That(new CppProvenRanges(new("M", [Function("f", IrType.Void, _parameters, [new IrDeclare(_m, I(0)), .. proven])])).Fits(shared), Is.True);
  }

  /// <summary>Test design 6: a shift count, too, is the largest it is anywhere.</summary>
  [Test]
  public void ACountInTwoPlaces_HasToFitInBoth() {
    var count = R(_m);
    IrStmt Shift() => new IrExprStmt(Bin(IrBinaryOp.ShiftLeft, R(_u), count));
    bool IsCount(params IrStmt[] body) => new CppProvenRanges(new("M", [Function("f", IrType.Void, _parameters, body)])).IsCount(count, 32);
    Assert.That(IsCount(new IrDeclare(_m, I(31)), Shift(), new IrAssign(_m, I(3)), Shift()), Is.True);
    Assert.That(IsCount(new IrDeclare(_m, I(32)), Shift(), new IrAssign(_m, I(3)), Shift()), Is.False);
    Assert.That(IsCount(new IrDeclare(_m, I(3))), Is.False);
  }

  /// <summary>Test design 6: where the state in front of the statement does not hold, nothing is proven.</summary>
  [Test]
  public void WhatIsEvaluatedElsewhere_IsNotProven() {
    var sum = Add(R(_m), I(1));
    var callback = L("g", IrType.Function(IrType.I32));
    Assert.That(Text(Bounded(new IrDeclare(callback, new IrLambda(callback.Type, [_m], [], [], Block(new IrReturn(sum)))))), Does.Contain("+ 1u"));
    Assert.That(Text(Bounded(new IrWhile(Bin(IrBinaryOp.Less, sum, R(_n)), Block(new IrAssign(_m, R(_n)))))), Does.Contain(Wrapped + " < n"));
    var written = Add(new IrStep(R(_m), true, true, false), sum);
    Assert.That(Text(Bounded(new IrReturn(written))), Does.Contain("+ 1u"));
  }

  /// <summary>Test design 6: a variable that is written through a reference to it, and one beside it.</summary>
  [Test]
  public void AVariableHandedOutByReference_ProvesNothing() {
    var place = L("p", IrType.I32) with { Mode = IrLocalMode.Ref };
    var set = Function("set", IrType.Void, [place], new IrRefStore(place, I(int.MaxValue)));
    string Handed(IrExpr handed) => Text(new IrModule("M", [set, Function("f", IrType.I32, _parameters, Bounded(new IrExprStmt(new IrCall("set", IrType.Void, [new IrRef(handed)])), new IrReturn(Add(R(_m), I(1)))))]));
    Assert.That(Handed(R(_m)), Does.Contain(Wrapped));
    Assert.That(Handed(new IrArrayLoad(R(_a), I(0))), Does.Contain("return m + 1;"));
  }

  /// <summary>Test design 6: the statements of a value that write, as the IR may have them before the legalization.</summary>
  [Test]
  public void AValueWhoseStatementsWrite_ProvesNothing() {
    var sum = Add(R(_m), I(1));
    bool Fits(IrStmt inner) => new CppProvenRanges(new("M", [Function("f", IrType.I32, _parameters, Bounded(new IrExprStmt(new IrBlockValue(Block(inner), I(0))), new IrReturn(sum)))])).Fits(sum);
    Assert.That(Fits(new IrDeclare(L("x", IrType.I32), I(1))), Is.True);
    Assert.That(Fits(new IrAssign(_m, R(_n))), Is.False);
  }

  /// <summary>Test design 7: a function the analysis gives up on, and code that never runs.</summary>
  [Test]
  public void WhatTheAnalysisDoesNotReach_IsNotProven() {
    var sum = Add(R(_m), I(1));
    var module = new IrModule("M", [Function("f", IrType.I32, _parameters, Bounded(new IrReturn(sum)))]);
    Assert.That(new CppProvenRanges(module, 5).Fits(sum), Is.True);
    Assert.That(new CppProvenRanges(module, 4).Fits(sum), Is.False);
    Assert.That(new CppProvenRanges(new("M", [])).Fits(sum), Is.False);
    Assert.That(Text(Bounded(new IrIf(Bin(IrBinaryOp.Greater, R(_m), I(15)), Block(new IrReturn(sum)), null), new IrReturn(I(0)))), Does.Contain(Wrapped));
  }

  /// <summary>Test design 7: two tests no number passes, neither of which is decided by itself.</summary>
  [Test]
  public void WhatStandsBehindAContradiction_IsNotProven() {
    var never = Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(_m), I(5)), Bin(IrBinaryOp.Greater, R(_m), I(7)));
    Assert.That(Text(Bounded(new IrIf(never, Block(new IrReturn(Add(R(_m), I(1)))), null), new IrReturn(I(0)))), Does.Contain(Wrapped));
    Assert.That(Text(Bounded(new IrIf(never, Block(new IrReturn(Bin(IrBinaryOp.ShiftLeft, R(_u), R(_m)))), null), new IrReturn(U(0)))), Does.Contain("u << (m & 31)"));
  }

  /// <summary>Test design 9: programs of bounded counters and masks drawn at random; the sanitizer stops on a signed overflow or a shift too far.</summary>
  [Test, Category("Slow")]
  public void DrawnPrograms_GiveTheValuesOfTheInterpreter([Values(CppStandard.Cpp17, CppStandard.Cpp20)] CppStandard standard) {
    var random = new Random(3612);
    var module = new IrModule("Drawn", [.. Enumerable.Range(0, 24).Select(index => new Drawn(random).Function($"f{index}"))]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var ranges = new CppProvenRanges(module);
    var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).ToList();
    Assert.That(nodes.Count(ranges.Fits), Is.GreaterThan(50));
    Assert.That(nodes.Count(node => node is IrBinary { Op: IrBinaryOp.Add } sum && sum.Type == IrType.I32 && !ranges.Fits(node)), Is.GreaterThan(20));

    int[] arguments = [0, 1, -1, 77, int.MaxValue, int.MinValue];
    var calls = module.Functions.SelectMany(function => arguments.Select(n => (function.Name, n))).ToList();
    var output = CompileAndRun(module, AllProfiles.Single(profile => profile.Standard == standard), $$"""
      #include "drawn.hpp"
      #include <exception>
      #include <iostream>

      static void print(std::int32_t (*body)(std::int32_t), std::int32_t n) {
        try {
          std::cout << body(n) << '\n';
        } catch (const std::exception&) {
          std::cout << "thrown\n";
        }
      }

      int main() {
      {{string.Concat(calls.Select(call => $"  print(drawn::{call.Name}, {(call.n == int.MinValue ? "-2147483647 - 1" : call.n)});\n"))}}}
      """, flags: ["-fsanitize=signed-integer-overflow,shift", "-fsanitize-trap=undefined"]);
    Assert.That(output.TrimEnd('\n').Split('\n'), Is.EqualTo(calls.Select(call => FloatCountersTests.Called(module, call.Name, call.n) is var value && value.Contains(':') ? "thrown" : value)));
  }

  /// <summary>A program of nested loops with counters, variables made of them and a sum of it all.</summary>
  private sealed class Drawn(Random random) {

    private readonly List<IrLocal> _known = [];
    private readonly IrLocal _argument = L("n", IrType.I32);
    private readonly IrLocal _sum = L("sum", IrType.I32);
    private int _count;

    public IrFunction Function(string name) {
      this._known.Add(this._argument);
      return CppTestHarness.Function(name, IrType.I32, [this._argument], [new IrDeclare(this._sum, R(this._argument)), .. this.Statements(3), new IrReturn(R(this._sum))]);
    }

    private IEnumerable<IrStmt> Statements(int depth) {
      var known = this._known.Count;
      List<IrStmt> statements = [];
      for (var index = random.Next(2, 5); index > 0; --index)
        statements.AddRange(random.Next(depth > 0 ? 6 : 3) switch {
          0 or 1 => [this.Declared()],
          2 => [new IrAssign(this._sum, Bin(IrBinaryOp.Xor, Mul(R(this._sum), I(31)), this.Value(2)))],
          3 => [new IrIf(Bin(Pick(IrBinaryOp.Less, IrBinaryOp.GreaterOrEqual, IrBinaryOp.Greater), this.Value(1), I(random.Next(-9, 99))), Block([.. this.Statements(depth - 1)]), random.Next(2) == 0 ? null : Block([.. this.Statements(depth - 1)]))],
          _ => this.Loop(depth - 1)
        });
      statements.AddRange(this._known.Skip(known).Select(local => new IrAssign(this._sum, Bin(IrBinaryOp.Xor, Mul(R(this._sum), I(3)), R(local)))));
      this._known.RemoveRange(known, this._known.Count - known);
      return statements;
    }

    private IrDeclare Declared() {
      var value = random.Next(3) == 0 ? Bin(IrBinaryOp.And, this.Value(1), I(Pick(1, 15, 255, int.MaxValue))) : this.Value(2);
      var local = L($"v{this._count++}", IrType.I32);
      this._known.Add(local);
      return new(local, value);
    }

    private IrStmt[] Loop(int depth) {
      var counter = L($"i{this._count++}", IrType.I32);
      var isUp = random.Next(2) == 0;
      var step = random.Next(1, 5);
      this._known.Add(counter);
      var body = Block([.. this.Statements(depth)]);
      this._known.Remove(counter);
      return [
        new IrDeclare(counter, I(isUp ? random.Next(3) : random.Next(5, 9))),
        new IrFor(Bin(isUp ? IrBinaryOp.Less : IrBinaryOp.GreaterOrEqual, R(counter), I(isUp ? random.Next(4, 9) : 0)), body, Block(new IrAssign(counter, Bin(isUp ? IrBinaryOp.Add : IrBinaryOp.Subtract, R(counter), I(step)))))
      ];
    }

    private IrExpr Value(int depth) {
      if (depth == 0)
        return random.Next(4) == 0 ? I(Pick(0, 1, 3, 8, -5, int.MaxValue, int.MinValue)) : R(this._known[random.Next(this._known.Count)]);

      var (left, right) = (this.Value(depth - 1), this.Value(depth - 1));
      return random.Next(9) switch {
        0 or 1 => Add(left, right),
        2 => Sub(left, right),
        3 => Mul(left, I(random.Next(-4, 9))),
        4 => Bin(IrBinaryOp.And, left, right),
        5 => To(IrType.I32, Bin(IrBinaryOp.ShiftLeft, To(IrType.U32, left), right)),
        6 => To(IrType.I32, Bin(IrBinaryOp.ShiftRight, To(IrType.U32, left), Bin(IrBinaryOp.And, right, I(Pick(15, 31, 63))))),
        7 => Bin(IrBinaryOp.Remainder, left, I(random.Next(1, 40))),
        _ => To(IrType.I32, Add(Mul(To(IrType.I64, left), I64(random.Next(1, 9))), To(IrType.I64, right)), random.Next(4) == 0 ? IrConversion.Trap : IrConversion.Wrap)
      };
    }

    private T Pick<T>(params T[] values) => values[random.Next(values.Length)];

  }

}
