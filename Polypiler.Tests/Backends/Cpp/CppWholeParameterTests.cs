using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Parameters that are <c>f64</c> in the IR and integers in C++, since every call passes a whole number (#3883). Every
/// module is run by the interpreter before and after. The C++ is compiled and run in
/// <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppWholeParameterTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _y = L("y", IrType.F64);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _i = L("i", IrType.F64);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrType _function = IrType.Function(new IrFunctionType([IrType.F64], IrType.I32));

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Times(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Multiply, left, right);

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrConvert Float(IrExpr value) => new(IrType.F64, value);

  private static IrConvert Index(IrExpr value) => new(IrType.I32, value, IrConversion.Trap);

  private static IrCall Call(string name, params IrExpr[] arguments) => new(name, IrType.I32, arguments);

  /// <summary>A function of <c>x</c> no caller of the package sees.</summary>
  private static IrFunction Own(string name, params IrStmt[] body) => Function(name, IrType.I32, [_x], body) with { IsPublic = false };

  /// <summary><c>g(x)</c>, which converts <c>x + 1</c>.</summary>
  private static IrFunction Converts(string name = "g") => Own(name, new IrReturn(Index(Add(R(_x), F64(1)))));

  /// <summary>A module of <c>f(n, y)</c>, which returns a value, and other functions.</summary>
  private static IrModule Module(IrExpr value, params IrFunction[] others) => new("M", [Function("f", IrType.I32, [_n, _y], new IrReturn(value)), .. others]);

  private static string Ran(IrModule module, int argument) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, argument), IrValue.Of(2.5)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The module with its parameters lowered, well typed and with the results of before.</summary>
  private static IrModule Lowered(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = CppWholeNumbers.Run(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var argument in new[] { -1, 0, 1, 5, int.MaxValue })
      Assert.That(Ran(lowered, argument), Is.EqualTo(Ran(module, argument)), $"f({argument})");
    return lowered;
  }

  /// <summary>The functions but <c>f</c>, with the types of their parameters.</summary>
  private static string Shapes(IrModule module)
    => string.Join("; ", Lowered(module).Functions.Skip(1).Select(function => $"{function.Name}({string.Join(", ", function.Parameters.Where(parameter => !parameter.Type.IsObject).Select(parameter => parameter.Type))})"));

  /// <summary>The names of the functions a function calls.</summary>
  private static string Calls(IrModule module, string function = "f")
    => string.Join(", ", IrTree.Nodes(module.Functions.Single(candidate => candidate.Name == function).Body).OfType<IrCall>().Select(call => call.Function));

  [Test]
  public void AFunctionEveryCallGivesWholeNumbers_TakesIntegers() => Assert.Multiple(() => {
    var module = Module(Add(Call("g", F64(4)), Call("g", Times(Float(R(_n)), F64(4)))), Converts());
    Assert.That(Shapes(module), Is.EqualTo("g(i64)"), "the function itself, no copy");
    Assert.That(Lowered(module).Functions[1].IsPublic, Is.False);
    Assert.That(IrTree.Nodes(Lowered(module).Functions[1].Body).Any(node => node.Type == IrType.F64), Is.False, "no float is left");
    Assert.That(Shapes(Module(Call("g", F64(4)), Converts())), Is.EqualTo("g(i32)"));
  });

  [Test]
  public void APublicFunction_StaysBesideItsCopy() => Assert.Multiple(() => {
    var module = Module(Add(Call("g", F64(4)), Call("g", F64(9))), Converts() with { IsPublic = true }, Own("g$whole", new IrReturn(I(1))));
    var lowered = Lowered(module);
    Assert.That(Shapes(module), Is.EqualTo("g(f64); g$whole2(i32); g$whole(f64)"));
    Assert.That(lowered.Functions.Select(function => function.IsPublic), Is.EqualTo(new[] { true, true, false, false }));
    Assert.That(Calls(lowered), Is.EqualTo("g$whole2, g$whole2"));
  });

  [Test]
  public void AParameterPassedOn_IsAnIntegerToo() => Assert.Multiple(() => {
    Assert.That(Shapes(Module(Call("h", F64(4)), Own("h", new IrReturn(Call("g", Add(R(_x), F64(4))))), Converts())), Is.EqualTo("h(i32); g(i32)"));
    // Public, h may be given anything: from there g is called as it was, from its copy with an integer.
    var both = Module(Call("h", F64(4)), Own("h", new IrReturn(Call("g", Add(R(_x), F64(4))))) with { IsPublic = true }, Converts());
    Assert.That(Shapes(both), Is.EqualTo("h(f64); h$whole(i32); g(f64); g$whole(i32)"));
    Assert.That((Calls(Lowered(both), "h"), Calls(Lowered(both), "h$whole")), Is.EqualTo(("g", "g$whole")));
  });

  /// <summary>Through a variable, as the step of a loop, stepped itself, and as the bound of a counter.</summary>
  [Test]
  public void HowAParameterIsRead_Chooses() => Assert.Multiple(() => {
    var t = L("t", IrType.F64);
    string Of(params IrStmt[] body) => Shapes(Module(Call("g", Float(Bin(IrBinaryOp.And, R(_n), I(7)))), Own("g", body)));
    IrStmt[] Loop(IrExpr bound, params IrStmt[] body) => [new IrDeclare(_s, I(0)), new IrDeclare(_i, F64(0)), new IrFor(Less(R(_i), bound), Block(body), Block(new IrAssign(_i, Add(R(_i), F64(1))))), new IrReturn(R(_s))];
    var sum = new IrAssign(_s, Add(R(_s), Index(Add(R(_i), R(_x)))));

    Assert.That(Of(new IrDeclare(t, Times(R(_x), F64(2))), new IrReturn(Index(R(t)))), Is.EqualTo("g(i32)"), "through a variable");
    Assert.That(Of(Loop(F64(4), sum)), Is.EqualTo("g(i32)"), "beside a counter");
    Assert.That(Of(Loop(F64(4), sum, new IrAssign(_x, Add(R(_x), F64(4))))), Is.EqualTo("g(i32)"), "stepped in a counted loop");
    Assert.That(Of(Loop(R(_x), new IrAssign(_s, Add(R(_s), Index(R(_i)))))), Is.EqualTo("g(i32)"), "a bound");
    Assert.That(Of(new IrReturn(new IrConditional(Less(R(_x), F64(4)), I(1), I(2)))), Is.EqualTo("g(f64)"), "only compared");
    Assert.That(Of(new IrReturn(Index(Times(R(_x), F64(0.5))))), Is.EqualTo("g(f64)"), "no tree of whole numbers");
  });

  [TestCase(int.MaxValue, "i32")]
  [TestCase(int.MaxValue + 1.0, "i64")]
  [TestCase(int.MinValue, "i32")]
  [TestCase(int.MinValue - 1.0, "i64")]
  [TestCase(9007199254740990.0, "i64")]
  [TestCase(9007199254740992.0, "f64")]
  [TestCase(0.5, "f64")]
  [TestCase(-0.0, "f64")]
  [TestCase(double.NaN, "f64")]
  [TestCase(double.PositiveInfinity, "f64")]
  public void TheLargestArgument_GivesTheType(double argument, string type)
    => Assert.That(Shapes(Module(Call("g", F64(argument)), Own("g", new IrReturn(Index(R(_x)))))), Is.EqualTo($"g({type})"));

  /// <summary>A call that passes what need not be whole goes to the function itself, any other to the copy.</summary>
  [Test]
  public void ACallOfAFraction_KeepsTheFunction() {
    var module = Module(Add(Call("g", R(_y)), Call("g", F64(4))), Converts());
    Assert.Multiple(() => {
      Assert.That(Shapes(module), Is.EqualTo("g(f64); g$whole(i32)"));
      Assert.That(Calls(Lowered(module)), Is.EqualTo("g, g$whole"));
      Assert.That(Shapes(Module(Call("g", R(_y)), Converts())), Is.EqualTo("g(f64)"));
      Assert.That(Shapes(Module(Call("g", Times(Float(R(_n)), F64(-1))), Converts())), Is.EqualTo("g(f64)"), "0 * -1 is -0");
    });
  }

  /// <summary>A parameter no call gives a whole number stays, and the others are integers; a call that passes one of them a fraction stays.</summary>
  [Test]
  public void EachParameter_IsJudgedByItself() {
    var body = new IrReturn(Add(Index(R(_x)), Index(R(_y))));
    var g = Function("g", IrType.I32, [_x, _n, _y], body) with { IsPublic = false };
    Assert.That(Shapes(Module(Add(Call("g", F64(1), R(_n), R(_y)), Call("g", F64(2), I(1), F64(3))), g)), Is.EqualTo("g(f64, i32, f64); g$whole(i32, i32, i32)"), "the calls differ");
    Assert.That(Shapes(Module(Call("g", F64(1), R(_n), F64(7)), g)), Is.EqualTo("g(i32, i32, i32)"));
    var one = Function("g", IrType.I32, [_x, _y], new IrReturn(Add(Index(R(_x)), new IrConditional(Less(R(_y), F64(2)), I(1), I(2))))) with { IsPublic = false };
    Assert.That(Shapes(Module(Call("g", F64(1), R(_y)), one)), Is.EqualTo("g(i32, f64)"));
  }

  [Test]
  public void ARecursion_SettlesOrIsGivenUp() => Assert.Multiple(() => {
    IrFunction Again(IrExpr next, IrExpr rest) => Function("g", IrType.I32, [_x, _n], new IrIf(Less(R(_n), I(1)), Block(new IrReturn(Index(R(_x)))), null), new IrReturn(Call("g", next, rest))) with { IsPublic = false };
    var less = Bin(IrBinaryOp.Subtract, R(_n), I(1));
    var few = Bin(IrBinaryOp.And, R(_n), I(7));
    Assert.That(Shapes(Module(Call("g", F64(3), few), Again(R(_x), less))), Is.EqualTo("g(i32, i32)"), "passed on");
    Assert.That(Shapes(Module(Call("g", F64(3), few), Again(Add(R(_x), F64(1)), less))), Is.EqualTo("g(f64, i32)"), "grows without end");
    Assert.That(Shapes(Module(Call("g", F64(3), few), Again(new IrConditional(Less(R(_x), F64(5)), F64(5), F64(6)), less))), Is.EqualTo("g(i32, i32)"), "a choice");
    Assert.That(Shapes(Module(Call("g", F64(3), few), Again(new IrIntrinsic(IrIntrinsicOp.Ceiling, IrType.F64, [R(_x)]), less))), Is.EqualTo("g(f64, i32); g$whole(i32, i32)"), "what no interval is known of");
  });

  /// <summary>Named by a value or called in a closure, the function stays; the calls the walk sees use the copy.</summary>
  [Test]
  public void AFunctionNamedOtherwise_Stays() => Assert.Multiple(() => {
    var value = Add(new IrInvoke(IrType.I32, new IrFunctionRef(_function, "g"), [R(_y)]), Call("g", F64(4)));
    Assert.That(Shapes(Module(value, Converts())), Is.EqualTo("g(f64); g$whole(i32)"));
    var closure = new IrLambda(_function, [], [_i], [], Block(new IrReturn(Call("g", R(_i)))));
    Assert.That(Shapes(Module(Add(new IrInvoke(IrType.I32, closure, [R(_y)]), Call("g", F64(4))), Converts())), Is.EqualTo("g(f64); g$whole(i32)"));
    var global = new IrGlobal("w", IrType.I32, Call("g", F64(1)));
    Assert.That(Shapes(Module(Add(new IrGlobalRef(global), Call("g", F64(4))), Converts()) with { Globals = [global, new IrGlobal("v", IrType.I32, null)] }), Is.EqualTo("g(f64); g$whole(i32)"));
  });

  [Test]
  public void WhatIsNotFollowed_Stays() => Assert.Multiple(() => {
    string Of(IrFunction function, IrExpr? call = null) => Shapes(Module(call ?? Call("g", F64(4)), function));
    Assert.That(Of(Function("g", IrType.F64, [_x], new IrReturn(Add(Float(Index(R(_x))), F64(0.5)))), Index(new IrCall("g", IrType.F64, [F64(4)]))), Is.EqualTo("g(f64)"), "returns a fraction: O0030's");
    Assert.That(Shapes(Module(Call("g", F64(4)), Converts()) with { Implementations = [("g", "Ply.Lib.g")] }), Is.EqualTo("g(f64)"), "a helper of the library");
    var closure = new IrLambda(IrType.Function(new IrFunctionType([], IrType.I32)), [_x], [], [], Block(new IrReturn(Index(R(_x)))));
    Assert.That(Of(Own("g", new IrReturn(new IrInvoke(IrType.I32, closure, [])))), Is.EqualTo("g(f64)"), "captured");
    // Nothing calls h: it stays, and what it calls with it.
    Assert.That(Shapes(Module(I(1), Own("h", new IrReturn(Add(Call("g", F64(2)), Index(R(_x))))), Converts())), Is.EqualTo("h(f64); g(i32)"));
    var none = Module(R(_n));
    Assert.That(CppWholeNumbers.Run(none), Is.SameAs(none));
    var idle = Module(Call("g", R(_y)), Converts());
    Assert.That(CppWholeNumbers.Run(idle), Is.SameAs(idle));
  });

  private static readonly IrLocal _value = L("value", IrType.F64);

  /// <summary>A class <c>C</c> with one method <c>m</c> of a float, which <c>f</c> calls.</summary>
  private static IrModule WithMethod(Func<IrMethod, IrMethod> made, IrExpr argument, Func<IrFunction, IrFunction>? changed = null, Func<IrMethod, IrLocal, IrExpr>? more = null, bool isStatic = false) {
    var method = made(new IrMethod("m", "C.m", isStatic));
    var type = new IrClassType("C") { IsSealed = method.Dispatch != IrDispatch.Virtual };
    type.Define([]);
    type.Inherit(null, []);
    type.DefineMembers([new IrConstructor("C.ctor")], [method], [], []);
    var self = L("self", IrType.Object(type));
    var o = L("o", IrType.Object(type));
    var body = Function("C.m", IrType.I32, isStatic ? [_value] : [self, _value], new IrReturn(Index(Add(R(_value), F64(1))))) with { IsPublic = false };
    IrExpr call = new IrMethodCall(IrType.I32, method, isStatic ? null : R(o), [argument]) { Kind = method.IsVirtual ? IrMethodCallKind.Virtual : IrMethodCallKind.Direct };
    var f = Function("f", IrType.I32, [_n, _y], new IrDeclare(o, new IrNew(o.Type, type.Constructors[0], [F64(1)])), new IrReturn(more is null ? call : Add(call, more(method, o))));
    return new("M", [f, changed is null ? body : changed(body), Function("C.ctor", IrType.Void, [self, _value], new IrDeclare(_s, Index(R(_value)))) with { IsPublic = false }]) { Types = [type] };
  }

  [Test]
  public void AMethodOnlyDirectCallsReach_IsChangedItself() => Assert.Multiple(() => {
    Assert.That(Shapes(WithMethod(method => method, F64(4))), Is.EqualTo("C.m(i32); C.ctor(f64)"));
    Assert.That(Shapes(WithMethod(method => method, F64(4), isStatic: true)), Is.EqualTo("C.m(i32); C.ctor(f64)"));
    Assert.That(Shapes(WithMethod(method => method, F64(4), more: (method, o) => new IrMethodCall(IrType.I32, method, R(o), [Float(R(_n))]))), Is.EqualTo("C.m(i32); C.ctor(f64)"));
  });

  [Test]
  public void AMethodReachedOtherwise_Stays() => Assert.Multiple(() => {
    const string stays = "C.m(f64); C.ctor(f64)";
    Assert.That(Shapes(WithMethod(method => method, R(_y))), Is.EqualTo(stays), "a fraction");
    Assert.That(Shapes(WithMethod(method => method, F64(4), more: (method, o) => new IrMethodCall(IrType.I32, method, R(o), [R(_y)]))), Is.EqualTo(stays), "one call of a fraction");
    Assert.That(Shapes(WithMethod(method => method, F64(4), body => body with { IsPublic = true })), Is.EqualTo(stays), "public");
    Assert.That(Shapes(WithMethod(method => method, F64(4), body => body with { Defaults = [F64(2)] })), Is.EqualTo(stays), "a parameter to leave out");
    Assert.That(Shapes(WithMethod(method => method with { Dispatch = IrDispatch.Virtual }, F64(4))), Is.EqualTo(stays), "virtual");
    Assert.That(Shapes(WithMethod(method => method, F64(4), more: (method, o) => new IrInvoke(IrType.I32, new IrBoundMethod(_function, R(o), method), [R(_y)]))), Is.EqualTo(stays), "bound to a value");
  });

  /// <summary>A method nothing calls is one nothing is known of; neither is what only it calls.</summary>
  [Test]
  public void AMethodNothingCalls_Stays() {
    var module = WithMethod(method => method, F64(4));
    var f = Function("f", IrType.I32, [_n, _y], new IrReturn(R(_n)));
    Assert.That(Shapes(module with { Functions = [f, .. module.Functions.Skip(1)] }), Is.EqualTo("C.m(f64); C.ctor(f64)"));
  }

  /// <summary>Without O0006 in any case, which writes a function that is one operator as that operator.</summary>
  [Test]
  public void WithoutO0030_NothingChanges() => Assert.Multiple(() => {
    var module = Module(Call("g", F64(4)), Converts());
    string Of(TargetPassOptions options) => CppEmitter.Legalize(module, () => throw new InvalidOperationException(), passes: options with { Disabled = new HashSet<string>(options.Disabled) { "O0006" } }).Functions[1].Parameters[0].Type.ToString();
    Assert.That(Of(TargetPassOptions.Default), Is.EqualTo("i32"));
    Assert.That(Of(TargetPassOptions.Default with { Level = OptimizationLevel.None }), Is.EqualTo("f64"));
    Assert.That(Of(TargetPassOptions.Default with { Disabled = new HashSet<string> { "O0030" } }), Is.EqualTo("f64"));
  });

  /// <summary>Functions that call each other at random, with whole numbers and fractions, give what they gave.</summary>
  [Test]
  public void RandomCalls_KeepTheirResults() {
    var random = new Random(3519);
    var integers = 0;
    for (var number = 0; number < 300; ++number) {
      var count = random.Next(2, 6);
      IrExpr Leaf(bool inside) => random.Next(inside ? 6 : 3) switch {
        0 => F64(random.Next(-3, 9)),
        1 => Float(R(_n)),
        2 => random.Next(6) == 0 ? F64(0.5) : F64(random.Next(4) * 1e9),
        3 => R(_i),
        _ => R(_x)
      };
      IrExpr Tree(bool inside, int depth) => depth == 0 || random.Next(3) == 0 ? Leaf(inside) : Bin(new[] { IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply }[random.Next(3)], Tree(inside, depth - 1), Tree(inside, depth - 1));
      // Only functions behind this one, so that every module ends.
      IrExpr Next(int self, bool inside) => Call($"g{random.Next(self + 1, count)}", R(_n), Tree(inside, 2));
      IrStmt Mix(IrExpr value) => new IrAssign(_s, Add(Times(R(_s), I(3)), value));
      IrStmt Statement(int self) => random.Next(self + 1 < count ? 6 : 4) switch {
        0 => Mix(Index(Tree(true, 2))),
        1 => new IrAssign(_x, Tree(true, 1)),
        2 => new IrIf(Less(R(_x), F64(random.Next(9))), Block(Mix(Index(Add(R(_x), F64(1)))), new IrAssign(_x, Add(R(_x), F64(1)))), Block(Mix(Index(R(_x))))),
        3 => Mix(new IrConvert(IrType.U32, Tree(true, 1), IrConversion.Saturate) is var cut ? new IrConvert(IrType.I32, cut) : I(0)),
        _ => Mix(Next(self, true))
      };
      IrFunction Made(int self) => Function($"g{self}", IrType.I32, [_n, _x], new IrDeclare(_s, I(self)), new IrDeclare(_i, F64(0)),
        new IrFor(Less(R(_i), random.Next(3) == 0 ? R(_x) : F64(random.Next(4))), Block([.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => Statement(self)), new IrIf(Bin(IrBinaryOp.Greater, R(_i), F64(4)), Block(new IrReturn(R(_s))), null)]), Block(new IrAssign(_i, Add(R(_i), F64(1))))),
        new IrReturn(R(_s))) with { IsPublic = random.Next(3) == 0 };
      var module = new IrModule("M", [Function("f", IrType.I32, [_n, _y], new IrReturn(Add(Next(-1, false), Next(-1, false)))), .. Enumerable.Range(0, count).Select(Made)]);
      var lowered = CppWholeNumbers.Run(module);
      Assert.That(IrVerifier.Verify(lowered), Is.Empty, $"module {number}");
      foreach (var argument in new[] { -1, 0, 1, 6, int.MaxValue })
        Assert.That(Ran(lowered, argument), Is.EqualTo(Ran(module, argument)), $"module {number}, f({argument})");

      integers += lowered.Functions.Count(function => function.Parameters.Count == 2 && function.Parameters[1].Type.IsInteger);
    }

    Assert.That(integers, Is.GreaterThan(200), "functions that take integers");
  }

}
