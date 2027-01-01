using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A position that is an <c>i64</c> already, which a function takes as an <c>f64</c>, is an integer there as well (#4887).
/// Every module is run by the interpreter before and after. The C++ is compiled and run in
/// <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppPassedPositionTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I64);
  private static readonly IrLocal _j = L("j", IrType.I64);
  private static readonly IrLocal _d = L("d", IrType.F64);
  private static readonly IrLocal _p = L("p", IrType.F64);

  private static IrConst Long(long value) => new(IrType.I64, value);

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrConvert Float(IrExpr value) => new(IrType.F64, value);

  /// <summary><c>s = s * 3 + g(value)</c>.</summary>
  private static IrAssign Passed(IrExpr value) => new(_s, Add(Bin(IrBinaryOp.Multiply, R(_s), I(3)), new IrCall("g", IrType.I32, [value])));

  /// <summary>A module of <c>f(n, x)</c> and <c>g(p)</c>, which converts <c>p + more</c>.</summary>
  private static IrModule Module(double more, params IrStmt[] body) => new("M", [
    Function("f", IrType.I32, [_n, _x], [new IrDeclare(_s, I(0)), .. body, new IrReturn(R(_s))]),
    Function("g", IrType.I32, [_p], new IrReturn(new IrConvert(IrType.I32, Add(R(_p), F64(more)), IrConversion.Trap))) with { IsPublic = false }
  ]);

  private static IrStmt[] While(IrExpr condition, params IrStmt[] body) => [new IrDeclare(_i, Long(0)), new IrWhile(condition, Block(body))];

  private static IrAssign Step(long by) => new(_i, Add(R(_i), Long(by)));

  private static string Ran(IrModule module, int n, double x) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, n), IrValue.Of(x)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The type the parameter has afterwards; the module is well typed and gives what it gave.</summary>
  /// <param name="module">The module.</param>
  /// <param name="isExact">Whether <c>i</c> is known to be a whole number a double holds.</param>
  private static string Taken(IrModule module, bool isExact = false) {
    var before = module with { Functions = [module.Functions[0] with { Locals = [] }, module.Functions[1]] };
    var lowered = CppWholeNumbers.Run(module, byTime: true, exact: isExact ? CppExactLocals.Of(before, module) : null);
    Assert.That(IrVerifier.Verify(module).Concat(IrVerifier.Verify(lowered)), Is.Empty);
    foreach (var n in new[] { -1, 0, 3, 4, 9 })
      foreach (var x in new[] { -1, 0, 2.5, 6 })
        Assert.That(Ran(lowered, n, x), Is.EqualTo(Ran(module, n, x)), $"f({n}, {x})");
    return lowered.Functions[1].Parameters.Single().Type.ToString();
  }

  /// <summary>A loop over whole numbers below <c>n</c>.</summary>
  private static IrModule Below(params IrStmt[] body) => Module(1, While(Bin(IrBinaryOp.Less, R(_i), new IrConvert(IrType.I64, R(_n))), body));

  /// <summary>A loop that triples a number, which nothing bounds.</summary>
  private static IrModule Tripled(double more, IrExpr condition) => Module(more, [new IrDeclare(_i, Long(1)), new IrWhile(condition, Block(Passed(Float(R(_i))), new IrAssign(_i, Bin(IrBinaryOp.Multiply, R(_i), Long(3)))))]);

  private static IrBinary Compare(IrBinaryOp op, IrExpr left) => Bin(op, left, new IrConvert(IrType.I64, R(_n)));

  private static IEnumerable<TestCaseData> Positions() {
    TestCaseData Case(string name, IrModule module) => new TestCaseData(module).SetName($"AnI64Position_IsPassedAsOne({name})");
    yield return Case("itself", Below(Passed(Float(R(_i))), Step(1)));
    yield return Case("stepped in the call", Below(Passed(Float(new IrStep(R(_i), true, true, false)))));
    yield return Case("stepped by a statement", Below(Passed(Float(R(_i))), new IrExprStmt(new IrStep(R(_i), true, false, false))));
    yield return Case("moved by a number", Below(Passed(Add(Float(R(_i)), F64(2))), Step(3)));
    yield return Case("copied", Below(new IrDeclare(_j, R(_i)), Passed(Float(R(_j))), Step(1)));
    yield return Case("the smaller one", Below(Passed(Float(new IrIntrinsic(IrIntrinsicOp.Min, IrType.I64, [R(_i), Long(2)]))), Step(1)));
    yield return Case("a product", Below(new IrDeclare(_j, Bin(IrBinaryOp.Multiply, Bin(IrBinaryOp.Remainder, R(_i), Long(8)), Long(4))), Passed(Float(R(_j))), Step(1)));
    yield return Case("a choice", Below(Passed(Float(new IrConditional(Bin(IrBinaryOp.Less, R(_i), Long(2)), R(_i), Long(7)))), Step(1)));
    yield return Case("written behind a test", Below(new IrDeclare(_j, Long(0)), Passed(Float(new IrBind(_j, Add(R(_i), Long(1))))), Step(1)));
    yield return Case("of a double", Below(new IrDeclare(_d, Float(R(_i))), new IrDeclare(_j, new IrConvert(IrType.I64, R(_d), IrConversion.Trap)), Passed(Float(R(_j))), Step(1)));
  }

  [TestCaseSource(nameof(Positions))]
  public void AnI64Position_IsPassedAsOne(IrModule module) => Assert.That(Taken(module), Does.StartWith("i"));

  [Test]
  public void WithoutTheTime_ThePositionIsPassedAsADouble()
    => Assert.That(CppWholeNumbers.Run(Below(Passed(Float(R(_i))), Step(1))).Functions[1].Parameters.Single().Type, Is.EqualTo(IrType.F64));

  /// <summary>What a multiplication makes of it may be any number of the type, unless it is known to be one a double holds.</summary>
  [Test]
  public void WhatNothingBounds_IsAnIntegerWhereItIsKnownToBeExact() => Assert.Multiple(() => {
    var few = Compare(IrBinaryOp.Less, new IrConvert(IrType.I64, R(_s)));
    Assert.That(Taken(Tripled(0, few)), Is.EqualTo("f64"), "not known");
    Assert.That(Taken(Tripled(0, few), isExact: true), Is.EqualTo("i64"), "known");
    Assert.That(Taken(Tripled(1, few), isExact: true), Is.EqualTo("f64"), "one more may be 2^53");
  });

  private static IEnumerable<TestCaseData> Bounds() {
    TestCaseData Case(string name, IrExpr condition, double more) => new TestCaseData(condition, more).SetName($"ABoundOfASum_BoundsThePosition({name})");
    yield return Case("i + 3 < n", Compare(IrBinaryOp.Less, Add(R(_i), Long(3))), 3);
    yield return Case("i + 3 <= n", Compare(IrBinaryOp.LessOrEqual, Add(R(_i), Long(3))), 3);
    yield return Case("i - 3 < n", Compare(IrBinaryOp.Less, Bin(IrBinaryOp.Subtract, R(_i), Long(3))), 1);
    yield return Case("n > i + 3", Bin(IrBinaryOp.Greater, new IrConvert(IrType.I64, R(_n)), Add(R(_i), Long(3))), 3);
    yield return Case("n >= i + 3", Bin(IrBinaryOp.GreaterOrEqual, new IrConvert(IrType.I64, R(_n)), Add(R(_i), Long(3))), 3);
  }

  [TestCaseSource(nameof(Bounds))]
  public void ABoundOfASum_BoundsThePosition(IrExpr condition, double more) => Assert.That(Taken(Tripled(more, condition)), Does.StartWith("i"));

  /// <summary>A lower bound alone leaves the upper end open, and lets a number be taken away.</summary>
  [Test]
  public void ALowerBoundOfASum_LetsANumberBeTakenAway() => Assert.Multiple(() => {
    var condition = Bin(IrBinaryOp.LogicalAnd, Compare(IrBinaryOp.Greater, Add(R(_i), Long(1))), Bin(IrBinaryOp.Less, R(_s), I(50)));
    IrModule Of(double more) => Module(more, new IrDeclare(_i, Long(5)), new IrWhile(condition, Block(Passed(Float(R(_i))), new IrAssign(_i, Bin(IrBinaryOp.Multiply, R(_i), Long(3))))));
    Assert.That(Taken(Of(-3), isExact: true), Is.EqualTo("i64"));
    Assert.That(Taken(Of(3), isExact: true), Is.EqualTo("f64"));
  });

  /// <summary>A sum bounds a variable that is a float as well: the one that counts down ends at the lower bound.</summary>
  [TestCase(0, "i32")]
  [TestCase(3, "i32")]
  [TestCase(0.5, "f64")]
  public void ABoundOfASumOfFloats_MakesACounterAnInteger(double by, string type) {
    var module = Module(0, new IrDeclare(_d, F64(9)), new IrWhile(Bin(IrBinaryOp.Greater, Add(R(_d), F64(by)), F64(0)), Block(Passed(R(_d)), new IrAssign(_d, Bin(IrBinaryOp.Subtract, R(_d), F64(1))))));
    Assert.Multiple(() => {
      Assert.That(Ran(CppWholeNumbers.Run(module), 1, 1), Is.EqualTo(Ran(module, 1, 1)));
      Assert.That(CppWholeNumbers.Run(module).Functions[1].Parameters.Single().Type.ToString(), Is.EqualTo(type));
    });
  }

  /// <summary>A constant no double holds may wrap the sum.</summary>
  [TestCase(9007199254740991, "i32")]
  [TestCase(9007199254740992, "f64")]
  public void AConstantOfTheBound_IsOneADoubleHolds(long by, string type)
    => Assert.That(Taken(Tripled(1, Bin(IrBinaryOp.Less, Bin(IrBinaryOp.Subtract, R(_i), Long(by)), Long(5 - by))), isExact: true), Is.EqualTo(type));

  /// <summary>In 32 bits the sum wraps: a bound of it is none of the variable.</summary>
  [Test]
  public void ASumOf32Bits_BoundsNothing() {
    var k = L("k", IrType.I32);
    var module = Module(1, new IrDeclare(k, I(0)), new IrWhile(Bin(IrBinaryOp.Less, Add(R(k), I(3)), R(_n)), Block(Passed(Float(R(k))), new IrAssign(k, Add(R(k), I(1))))));
    Assert.That(Taken(module), Is.EqualTo("i32"));
  }

  [Test]
  public void WhatSomethingElseWrites_StaysADouble() => Assert.Multiple(() => {
    var parameter = L("q", IrType.I64);
    var given = Module(1, Passed(F64(1)));
    var h = Function("h", IrType.I32, [parameter], new IrReturn(new IrCall("g", IrType.I32, [Float(R(parameter))])));
    var lowered = CppWholeNumbers.Run(given with { Functions = [.. given.Functions, h] }, byTime: true).Functions.Single(function => function.Name == "h");
    Assert.That(IrTree.Nodes(lowered.Body).OfType<IrCall>().Single().Arguments.Single().Type, Is.EqualTo(IrType.F64), "a parameter");
    var closure = new IrLambda(IrType.Function(new IrFunctionType([], IrType.I32)), [_i], [], [], Block(new IrAssign(_i, Long(long.MaxValue)), new IrReturn(I(1))));
    Assert.That(Taken(Below(Passed(Float(R(_i))), new IrExprStmt(closure), Step(1))), Is.EqualTo("f64"), "one a closure sees");
  });

  [Test]
  public void NoChange_KnowsNoVariable() {
    var module = Below(Passed(Float(R(_i))), Step(1));
    Assert.Multiple(() => {
      Assert.That(CppExactLocals.Of(module, module), Is.SameAs(CppExactLocals.None));
      Assert.That(CppExactLocals.None.In("f"), Is.Empty);
      Assert.That(CppExactLocals.Of(module with { Functions = [module.Functions[0] with { Locals = [] }, module.Functions[1]] }, module).In("f"), Is.EquivalentTo(new[] { _i }));
      Assert.That(CppExactLocals.Of(module with { Functions = [module.Functions[0] with { Locals = [] }, module.Functions[1]] }, module).In("g"), Is.Empty);
    });
  }

  private const string Source = "class C { constructor() { this.least = 2; this.most = 9; } /** @param {uint8[]} b */ _word(b, at) { return (b[at] | (b[at + 1] << 8) | (b[at + 2] << 16) | (b[at + 3] << 24)) >>> 0; } /** @param {uint8[]} b */ run(b) { let pos = 0, h = 0; const n = b.length; const seen = new Int32Array(16); while (pos + 3 < n) { const w = this._word(b, pos); const c = seen[w & 15]; seen[w & 15] = pos; h = (h ^ w ^ c) >>> 0; let m = this.least; while (pos + m < n && b[c + m] === b[pos + m] && m < this.most) ++m; const end = pos + m; ++pos; while (pos < end && pos + 3 < n) { seen[this._word(b, pos) & 15] = pos; ++pos; } pos = end; } return h; } } /** @param {int32} n */ export function f(n) { const b = new Uint8Array(n); for (let i = 0; i < n; i++) b[i] = i >> 1; return new C().run(b) % 65537; }";

  private static string Translated(string source, TargetPassOptions? passes = null)
    => CppEmitter.Emit(CppEmitter.Legalize(JavaScriptFrontend.Import("Passed.mjs", source).Module!, () => PrecomputedImplementations.Module, passes: passes)).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  [Test]
  public void ThePositionOfACompressor_IsAnIntegerInItsHelper() => Assert.Multiple(() => {
    Assert.That(Translated(Source), Does.Contain("std::int64_t at)").And.Not.Contain("double at").And.Not.Contain("ply_float_to_int"));
    Assert.That(Translated(Source.Replace("w = this._word(b, pos)", "w = this._word(b, pos / 2)", StringComparison.Ordinal)), Does.Contain("double at"), "a half");
    Assert.That(Translated(Source, TargetPassOptions.Default with { Disabled = new HashSet<string> { "O0030" } }), Does.Contain("double at"), "without O0030");
    Assert.That(Translated(Source, TargetPassOptions.Default with { Level = OptimizationLevel.None }), Does.Contain("double at"), "without optimization");
  });

}
