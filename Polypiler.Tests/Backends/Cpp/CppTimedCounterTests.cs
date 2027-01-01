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
/// Counters nothing in the program bounds are integers in C++ where something reads them as one: the time bounds them
/// (#4315). Every module is run by the interpreter before and after. The C++ is compiled and run in
/// <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppTimedCounterTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _t = L("t", IrType.F64);
  private static readonly IrLocal _i = L("i", IrType.F64);
  private static readonly IrLocal _j = L("j", IrType.F64);
  private static readonly IrLocal _k = L("k", IrType.F64);

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrConvert Index(IrExpr value) => new(IrType.I32, value, IrConversion.Trap);

  private static IrAssign Step(IrLocal local, double by) => new(local, Add(R(local), F64(by)));

  /// <summary><c>s = s * 3 + value</c>, which tells the order and the values of the passes.</summary>
  private static IrAssign Sum(IrExpr value) => new(_s, Add(Bin(IrBinaryOp.Multiply, R(_s), I(3)), Index(value)));

  private static IrFor For(IrExpr condition, IrStmt step, params IrStmt[] body) => new(condition, Block(body), Block(step));

  private static IrModule Module(params IrStmt[] body)
    => new("M", [Function("f", IrType.I32, [_n, _x], [new IrDeclare(_s, I(0)), .. body, new IrReturn(R(_s))])]);

  private static string Ran(IrModule module, double bound) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, 3), IrValue.Of(bound)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The type of a variable afterwards; the module is well typed, gives what it gave and is not changed again.</summary>
  private static string TypeOf(IrModule module, string name = "i") {
    var lowered = CppWholeNumbers.Run(module, byTime: true);
    Assert.That(IrVerifier.Verify(module).Concat(IrVerifier.Verify(lowered)), Is.Empty);
    foreach (var bound in new[] { -1, 0, 0.5, 3, 6.25 })
      Assert.That(Ran(lowered, bound), Is.EqualTo(Ran(module, bound)), $"f({bound})");
    Assert.That(CppWholeNumbers.Run(lowered, byTime: true), Is.SameAs(lowered));

    return lowered.Functions[0].Locals.Single(local => local.Name == name).Type.ToString();
  }

  private static IrModule Below(double by, params IrStmt[] body) => Module(new IrDeclare(_i, F64(0)), For(Less(R(_i), R(_x)), Step(_i, by), body));

  [Test]
  public void AnIndexBelowADouble_IsAnInteger() => Assert.Multiple(() => {
    var below = Less(R(_i), R(_x));
    Assert.That(TypeOf(Below(1, Sum(R(_i)))), Is.EqualTo("i64"), "for");
    Assert.That(TypeOf(Module(new IrDeclare(_i, F64(0)), new IrWhile(below, Block(Sum(R(_i)), Step(_i, 1))))), Is.EqualTo("i64"), "while");
    Assert.That(TypeOf(Module(new IrDeclare(_i, F64(0)), new IrDoWhile(Block(Sum(R(_i)), Step(_i, 1)), below))), Is.EqualTo("i64"), "do");
    Assert.That(TypeOf(Module(new IrDeclare(_i, F64(9)), For(Bin(IrBinaryOp.Greater, R(_i), R(_x)), Step(_i, -1), Sum(R(_i))))), Is.EqualTo("i64"), "down");
    Assert.That(TypeOf(Module(new IrDeclare(_i, F64(0)), new IrDeclare(_j, F64(0)), For(below, Step(_i, 1), Sum(R(_j)), Step(_j, 4))), "j"), Is.EqualTo("i64"), "a position beside it");
  });

  [Test]
  public void WithoutTheTime_ItStaysADouble() => Assert.That(CppWholeNumbers.Run(Below(1, Sum(R(_i)))).Functions[0].Locals.Single(local => local.Name == "i").Type, Is.EqualTo(IrType.F64));

  [TestCase(16, "i64")]
  [TestCase(31, "i64")]
  [TestCase(32, "f64")]
  public void TheStepsOfAPass_CountTogether(int by, string type) => Assert.Multiple(() => {
    Assert.That(TypeOf(Below(by, Sum(R(_i)))), Is.EqualTo(type), "one step");
    Assert.That(TypeOf(Below(by - 1, Sum(R(_i)), Step(_i, 1))), Is.EqualTo(type), "two steps");
  });

  [TestCase(4503599627370495.0, "i64")]
  [TestCase(4503599627370496.0, "f64")]
  public void TheFirstValue_CountsAsWell(double first, string type)
    => Assert.That(TypeOf(Module(new IrDeclare(_i, F64(first)), For(Less(R(_i), R(_x)), Step(_i, 16), Sum(R(_i))))), Is.EqualTo(type));

  [Test]
  public void LoopsAroundIt_TakeNoMoreTime() {
    var inner = For(Less(R(_j), R(_x)), Step(_j, 1), Sum(R(_i)), Step(_i, 1));
    var module = Module(new IrDeclare(_i, F64(0)), new IrDeclare(_k, F64(0)), For(Less(R(_k), R(_x)), Step(_k, 1), new IrDeclare(_j, F64(0)), inner));
    Assert.Multiple(() => {
      Assert.That(TypeOf(module), Is.EqualTo("i64"));
      Assert.That(TypeOf(module, "k"), Is.EqualTo("f64"), "nothing reads it");
    });
  }

  [Test]
  public void WhatReadsIt_Chooses() {
    var taken = L("p", IrType.F64);
    var module = Below(1, new IrAssign(_s, Add(R(_s), new IrCall("g", IrType.I32, [R(_i)]))));
    module = module with { Functions = [.. module.Functions, Function("g", IrType.I32, [taken], new IrReturn(Index(R(taken)))) with { IsPublic = false }] };
    Assert.Multiple(() => {
      Assert.That(TypeOf(module), Is.EqualTo("i64"), "passed");
      Assert.That(CppWholeNumbers.Run(module, byTime: true).Functions[1].Parameters.Single().Type, Is.EqualTo(IrType.I64));
      Assert.That(TypeOf(Module(new IrDeclare(_t, F64(0)), new IrDeclare(_i, F64(0)), For(Less(R(_i), R(_x)), Step(_i, 1), new IrAssign(_t, Add(R(_t), Bin(IrBinaryOp.Divide, R(_i), F64(4))))), Sum(R(_t)))), Is.EqualTo("f64"), "added to a float");
    });
  }

  private static IEnumerable<TestCaseData> Floats() {
    TestCaseData Case(string name, IrModule module) => new TestCaseData(module).SetName($"AnUnknownWay_StaysADouble({name})");
    yield return Case("a step by an i32", Module(new IrDeclare(_i, F64(0)), For(Less(R(_i), R(_x)), new IrAssign(_i, Add(R(_i), new IrConvert(IrType.F64, R(_n)))), Sum(R(_i)))));
    yield return Case("a step of a half", Below(0.5, Sum(R(_i))));
    yield return Case("from a parameter", Module(new IrDeclare(_i, Bin(IrBinaryOp.Subtract, R(_x), F64(2))), For(Less(R(_i), R(_x)), Step(_i, 1), Sum(R(_i)))));
    yield return Case("doubled", Module(new IrDeclare(_i, F64(1)), For(Less(R(_i), R(_x)), new IrAssign(_i, Add(R(_i), R(_i))), Sum(R(_i)))));
  }

  [TestCaseSource(nameof(Floats))]
  public void AnUnknownWay_StaysADouble(IrModule module) => Assert.That(TypeOf(module), Is.EqualTo("f64"));

  [TestCase(double.NaN)]
  [TestCase(double.PositiveInfinity)]
  [TestCase(1e300)]
  public void ABoundThatIsNoNumber_GivesWhatItGave(double bound) {
    var module = Below(1, Sum(R(_i)), new IrIf(Bin(IrBinaryOp.Equal, R(_i), F64(5)), Block(new IrBreak()), null));
    Assert.That(Ran(CppWholeNumbers.Run(module, byTime: true), bound), Is.EqualTo(Ran(module, bound)));
  }

  private static string Translated(string source, TargetPassOptions? passes = null)
    => CppEmitter.Emit(CppEmitter.Legalize(JavaScriptFrontend.Import("Timed.mjs", source).Module!, () => PrecomputedImplementations.Module, passes: passes)).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  [Test]
  public void AnotherBound_GivesTheNarrowerType() => Assert.Multiple(() => {
    const string indexed = "/** @param {int32[]} a @param {number} x */ export function f(a, x) { let s = 0; for (let i = 0; i < x; i++) s = (s + a[i]) | 0; return s; }";
    Assert.That(Translated(indexed.Replace("< x", "< a.length", StringComparison.Ordinal)), Does.Contain("std::int32_t i = 0;"), "a length");
    Assert.That(Translated(indexed), Does.Not.Contain("double i = "));
    Assert.That(Translated(indexed, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } }), Does.Contain("double i = "));
    Assert.That(Translated(indexed, TargetPassOptions.None), Does.Contain("double i = "));
  });

}
