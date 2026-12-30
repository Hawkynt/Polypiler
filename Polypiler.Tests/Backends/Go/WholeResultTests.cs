using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Results that are <c>f64</c> in the IR and integers in Go, since every <c>return</c> gives a whole number (#3560), and the
/// variables that hold them. Every module is run by the interpreter before and after. The packages are built and run in
/// <c>tests/features/lang/go/be-go-float-counters.feature</c>.
/// </summary>
[TestFixture]
public sealed class WholeResultTests {

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _y = L("y", IrType.F64);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _t = L("t", IrType.F64);
  private static readonly IrType _function = IrType.Function(new IrFunctionType([IrType.I32], IrType.F64));

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrBinary Less(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Less, left, right);

  private static IrBinary Few(IrExpr value) => Bin(IrBinaryOp.And, value, I(7));

  private static IrConvert Float(IrExpr value) => new(IrType.F64, value);

  private static IrConvert Index(IrExpr value) => new(IrType.I32, value, IrConversion.Trap);

  private static IrIntrinsic Word(IrExpr value) => new(IrIntrinsicOp.ToInt32, IrType.I32, [value]);

  private static IrCall Call(string name, params IrExpr[] arguments) => new(name, IrType.F64, arguments);

  /// <summary>A function of <c>n</c> no caller of the package sees, which returns an <c>f64</c>.</summary>
  private static IrFunction Own(string name, params IrStmt[] body) => Function(name, IrType.F64, [_n], body) with { IsPublic = false };

  /// <summary><c>g(n)</c>, which returns <c>n &amp; 7</c> as a float.</summary>
  private static IrFunction Whole(string name = "g") => Own(name, new IrReturn(Float(Few(R(_n)))));

  /// <summary><c>g(x)</c>, which returns <c>x % 8</c>.</summary>
  private static IrFunction Mod8() => Function("g", IrType.F64, [_x], new IrReturn(Bin(IrBinaryOp.Remainder, R(_x), F64(8)))) with { IsPublic = false };

  private static IrModule Module(IrExpr value, params IrFunction[] others) => Of([new IrReturn(value)], others);

  private static IrModule Of(IrStmt[] body, params IrFunction[] others) => new("M", [Function("f", IrType.I32, [_n, _y], body), .. others]);

  private static string Ran(IrModule module, int argument) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, argument), IrValue.Of(2.5)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The module with its results lowered, well typed and with the values of before.</summary>
  private static IrModule Lowered(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = GoFloatCounters.Run(module);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var argument in new[] { -1, 0, 1, 5, int.MaxValue })
      Assert.That(Ran(lowered, argument), Is.EqualTo(Ran(module, argument)), $"f({argument})");
    return lowered;
  }

  /// <summary>The functions but <c>f</c>, with the types of their numbers.</summary>
  private static string Shapes(IrModule module)
    => string.Join("; ", Lowered(module).Functions.Skip(1).Select(function => $"{function.Name}({string.Join(", ", function.Parameters.Where(parameter => !parameter.Type.IsObject).Select(parameter => parameter.Type))}) {function.ReturnType}"));

  /// <summary>The names of the functions a function calls.</summary>
  private static string Calls(IrModule module, string function = "f")
    => string.Join(", ", IrTree.Nodes(module.Functions.Single(candidate => candidate.Name == function).Body).OfType<IrCall>().Select(call => call.Function));

  private static bool HasFloat(IrModule module) => module.Functions.Any(function => IrTree.Nodes(function.Body).Any(node => node.Type == IrType.F64));

  [Test]
  public void AFunctionThatReturnsWholeNumbers_ReturnsAnInteger() => Assert.Multiple(() => {
    var module = Module(Index(Call("g", R(_n))), Whole());
    Assert.That(Shapes(module), Is.EqualTo("g(i32) i32"), "the function itself, no copy");
    Assert.That(HasFloat(Lowered(module)), Is.False, "no float is left");
    Assert.That(Shapes(Module(Index(Add(Call("g", R(_n)), Call("g", I(3)))), Whole())), Is.EqualTo("g(i32) i32"), "in a tree");
    Assert.That(Shapes(Module(Word(Add(Call("g", R(_n)), R(_y))), Whole())), Is.EqualTo("g(i32) f64"), "a tree with a fraction reads floats");
  });

  /// <summary>The registers of a cipher: written results and words, read as words.</summary>
  [Test]
  public void AVariableThatHoldsAResult_IsAnInteger() => Assert.Multiple(() => {
    var word = new IrBinary(IrBinaryOp.ShiftLeft, new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [R(_t)]), I(8));
    var module = Of([new IrDeclare(_t, Call("g", R(_n))), new IrAssign(_t, Float(word)), new IrAssign(_t, Call("g", Word(R(_t)))), new IrReturn(Word(R(_t)))], Whole());
    Assert.That(Shapes(module), Is.EqualTo("g(i32) i32"));
    Assert.That(HasFloat(Lowered(module)), Is.False);
    Assert.That(Lowered(module).Functions[0].Locals.Single().Type, Is.EqualTo(IrType.I64), "a u32 does not fit an i32");
  });

  /// <summary>A variable is an integer by how it is read, whatever it was computed from.</summary>
  [Test]
  public void AVariableOfWords_IsAnInteger() {
    var module = Of([new IrDeclare(_t, Float(Few(R(_n)))), new IrIf(Less(R(_n), I(3)), Block(new IrAssign(_t, F64(9))), null), new IrReturn(Word(R(_t)))]);
    Assert.That(HasFloat(Lowered(module)), Is.False);
    Assert.That(HasFloat(Lowered(Of([new IrDeclare(_t, F64(3)), new IrWhile(Less(R(_t), F64(4)), Block(new IrReturn(Index(R(_t))))), new IrReturn(I(0))]))), Is.False, "written in no loop");
  }

  /// <summary>A mask bounds what it leaves, on either side; one that is negative does not.</summary>
  [Test]
  public void AMask_GivesTheType() => Assert.Multiple(() => {
    string Of(IrExpr value) => Shapes(Module(Word(Call("g", R(_n))), Own("g", new IrReturn(Bin(IrBinaryOp.Multiply, Float(value), F64(2))))));
    Assert.That(Of(Few(R(_n))), Is.EqualTo("g(i32) i32"));
    Assert.That(Of(Bin(IrBinaryOp.And, I(0x3FFFFFFF), R(_n))), Is.EqualTo("g(i32) i32"));
    Assert.That(Of(Bin(IrBinaryOp.And, I(0x40000000), R(_n))), Is.EqualTo("g(i32) i64"));
    Assert.That(Of(Bin(IrBinaryOp.And, R(_n), I(-2))), Is.EqualTo("g(i32) i64"));
  });

  [Test]
  public void APublicFunction_StaysBesideItsCopy() => Assert.Multiple(() => {
    var module = Module(Index(Call("g", R(_n))), Whole() with { IsPublic = true });
    Assert.That(Shapes(module), Is.EqualTo("g(i32) f64; g$whole(i32) i32"));
    Assert.That(Lowered(module).Functions.Select(function => function.IsPublic), Is.EqualTo(new[] { true, true, false }));
    Assert.That(Calls(Lowered(module)), Is.EqualTo("g$whole"));
  });

  /// <summary>
  /// A sum is <c>-0</c> where both operands are, a difference where <c>-0</c> loses <c>+0</c> (#4169): <c>x % 8 + 8</c>, which brings
  /// a negative number into a range, never is.
  /// </summary>
  [Test]
  public void ASumWithARemainder_IsNegativeZeroOnlyForTwo() => Assert.Multiple(() => {
    var remainder = Bin(IrBinaryOp.Remainder, Float(R(_n)), F64(8));
    string Of(IrBinaryOp op, IrExpr left, IrExpr right) => Shapes(Module(Index(Call("g", R(_n))), Own("g", new IrReturn(Bin(op, left, right)))));
    Assert.That(Of(IrBinaryOp.Remainder, Add(remainder, F64(8)), F64(8)), Is.EqualTo("g(i32) i32"));
    foreach (var number in new[] { -1, 0, 1 })
      Assert.That(Of(IrBinaryOp.Add, remainder, F64(number)), Is.EqualTo("g(i32) i32"), $"plus {number}");
    Assert.That(Of(IrBinaryOp.Add, F64(0), remainder), Is.EqualTo("g(i32) i32"));
    Assert.That(Of(IrBinaryOp.Add, remainder, F64(-0.0)), Is.EqualTo("g(i32) f64"), "-0 + -0");
    Assert.That(Of(IrBinaryOp.Add, remainder, remainder), Is.EqualTo("g(i32) f64"));
    foreach (var (number, type) in new[] { (-1, "i32"), (0, "f64"), (1, "i32") })
      Assert.That(Of(IrBinaryOp.Subtract, remainder, F64(number)), Is.EqualTo($"g(i32) {type}"), $"minus {number}");
    Assert.That(Of(IrBinaryOp.Subtract, remainder, Float(Few(R(_n)))), Is.EqualTo("g(i32) f64"), "it may be 0");
    Assert.That(Of(IrBinaryOp.Subtract, F64(0), remainder), Is.EqualTo("g(i32) i32"), "0 - -0 is 0");
    Assert.That(Of(IrBinaryOp.Multiply, remainder, F64(2)), Is.EqualTo("g(i32) f64"));
  });

  /// <summary>A result computed from a parameter holds for the calls that pass whole numbers.</summary>
  [Test]
  public void AResultOfAParameter_StandsOnTheArguments() => Assert.Multiple(() => {
    Assert.That(Shapes(Module(Index(Call("g", Float(Few(R(_n))))), Mod8())), Is.EqualTo("g(i32) i32"));
    var both = Module(Add(Index(Call("g", Float(Few(R(_n))))), Word(Call("g", R(_y)))), Mod8());
    Assert.That(Shapes(both), Is.EqualTo("g(f64) f64; g$whole(i32) i32"));
    Assert.That(Calls(Lowered(both)), Is.EqualTo("g$whole, g"));
    Assert.That(Shapes(Module(Index(Call("g", Float(R(_n)))), Mod8())), Is.EqualTo("g(f64) f64"), "-8 % 8 is -0");
    Assert.That(Shapes(Module(Word(Call("g", R(_y))), Mod8())), Is.EqualTo("g(f64) f64"), "no call passes a whole number");
  });

  /// <summary>A parameter the intervals stand on has to be whole in a call of the copy, one that stays a float too.</summary>
  [Test]
  public void AParameterThatOnlyBounds_HasToBeWhole() {
    var g = Function("g", IrType.F64, [_n, _x], new IrIf(Less(R(_x), F64(4)), Block(new IrReturn(F64(1))), null), new IrReturn(Float(Few(R(_n))))) with { IsPublic = false };
    var module = Module(Add(Index(Call("g", R(_n), F64(3))), Index(Call("g", R(_n), R(_y)))), g);
    Assert.That(Calls(Lowered(module)), Is.EqualTo("g$whole, g"));
  }

  /// <summary>
  /// No call gives <c>g</c> a whole <c>y</c>, so that what <c>g</c> returns is known only once <c>y</c> is given up. What
  /// takes the result has to know it as well: 3 and [0, 7] are what <c>h</c> gets, not 3 alone, which would decide <c>x &lt; 4</c>.
  /// </summary>
  [Test]
  public void AResultKnownLate_ReachesWhatItIsPassedTo() {
    var g = Function("g", IrType.F64, [_n, _y], new IrIf(Less(R(_y), F64(1)), Block(new IrReturn(F64(6))), null), new IrReturn(Float(Few(R(_n))))) with { IsPublic = false };
    var h = Function("h", IrType.I32, [_x], new IrReturn(new IrConditional(Less(R(_x), F64(4)), Index(R(_x)), I(100)))) with { IsPublic = false };
    IrCall H(IrExpr value) => new("h", IrType.I32, [value]);
    // A function without a parameter to follow: nothing else has its calls settled again.
    var k = Function("k", IrType.I32, [_n], new IrReturn(Add(H(F64(3)), H(Call("g", R(_n), F64(0.5)))))) with { IsPublic = false };
    Assert.That(Shapes(Module(new IrCall("k", IrType.I32, [R(_n)]), k, g, h)), Is.EqualTo("k(i32) i32; g(i32, f64) i32; h(i32) i32"));
  }

  [Test]
  public void AResultReturnedAgain_IsAnIntegerToo() => Assert.Multiple(() => {
    Assert.That(Shapes(Module(Index(Call("g", R(_n))), Own("g", new IrReturn(Add(Call("h", R(_n)), F64(1)))), Whole("h"))), Is.EqualTo("g(i32) i32; h(i32) i32"));
    // Whoever reads g gets a float: h keeps its own.
    Assert.That(Shapes(Module(Index(Call("g", R(_n))), Own("g", new IrReturn(Add(Call("h", R(_n)), F64(0.5)))), Whole("h"))), Is.EqualTo("g(i32) f64; h(i32) f64"));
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
  public void TheLargestResult_GivesTheType(double value, string type)
    => Assert.That(Shapes(Module(Word(Call("g", R(_n))), Own("g", new IrIf(Less(R(_n), I(3)), Block(new IrReturn(F64(value))), null), new IrReturn(F64(1))))), Is.EqualTo($"g(i32) {type}"));

  [Test]
  public void AWordReturned_IsAnI64() {
    var g = Own("g", new IrReturn(Float(new IrConvert(IrType.U32, R(_n)))));
    Assert.That(Shapes(Module(Word(Call("g", R(_n))), g)), Is.EqualTo("g(i32) i64"));
  }

  [Test]
  public void ARecursion_SettlesOrIsGivenUp() => Assert.Multiple(() => {
    IrFunction Again(Func<IrExpr, IrExpr> made) => Own("g", new IrIf(Less(R(_n), I(1)), Block(new IrReturn(F64(3))), null), new IrReturn(made(Call("g", Bin(IrBinaryOp.Subtract, R(_n), I(1))))));
    Assert.That(Shapes(Module(Index(Call("g", Few(R(_n)))), Again(next => next))), Is.EqualTo("g(i32) i32"));
    Assert.That(Shapes(Module(Index(Call("g", Few(R(_n)))), Again(next => Add(next, F64(1))))), Is.EqualTo("g(i32) f64"), "grows without end");
    var never = Own("g", new IrReturn(Call("h", R(_n))));
    Assert.That(GoFloatCounters.Run(Module(Index(Call("g", R(_n))), never, Own("h", new IrReturn(Call("g", R(_n)))))).Functions.Skip(1).Select(function => function.ReturnType), Is.All.EqualTo(IrType.F64), "returns nothing anybody knows");
  });

  [Test]
  public void AResultReadAsAFloat_Stays() => Assert.Multiple(() => {
    Assert.That(Shapes(Module(new IrConditional(Less(Call("g", R(_n)), R(_y)), I(1), I(2)), Whole())), Is.EqualTo("g(i32) f64"));
    // Beside a call that wants the integer, a float is made of it.
    Assert.That(Shapes(Module(new IrConditional(Less(Call("g", R(_n)), R(_y)), Index(Call("g", R(_n))), I(2)), Whole())), Is.EqualTo("g(i32) i32"));
  });

  /// <summary>Named by a value or called in a closure, the function stays; the calls the walk sees use the copy.</summary>
  [Test]
  public void AFunctionNamedOtherwise_Stays() => Assert.Multiple(() => {
    var value = Add(Index(new IrInvoke(IrType.F64, new IrFunctionRef(_function, "g"), [R(_n)])), Index(Call("g", R(_n))));
    Assert.That(Shapes(Module(value, Whole())), Is.EqualTo("g(i32) f64; g$whole(i32) i32"));
    var inner = L("m", IrType.I32);
    var closure = new IrLambda(_function, [], [inner], [], Block(new IrReturn(Call("g", R(inner)))));
    Assert.That(Shapes(Module(Add(Index(new IrInvoke(IrType.F64, closure, [R(_n)])), Index(Call("g", R(_n)))), Whole())), Is.EqualTo("g(i32) f64; g$whole(i32) i32"));
    Assert.That(Shapes(Module(Index(Call("g", R(_n))), Whole()) with { Implementations = [("g", "Ply.Lib.g")] }), Is.EqualTo("g(i32) f64"), "a helper of the library");
  });

  /// <summary>A class <c>C</c> with one method <c>m</c>, which returns <c>n &amp; 7</c> as a float and which <c>f</c> calls.</summary>
  private static IrModule WithMethod(Func<IrMethod, IrMethod> made, bool isPublic = false, Func<IrMethod, IrLocal, IrExpr>? more = null) {
    var method = made(new IrMethod("m", "C.m", false));
    var type = new IrClassType("C") { IsSealed = method.Dispatch != IrDispatch.Virtual };
    type.Define([]);
    type.Inherit(null, []);
    type.DefineMembers([new IrConstructor("C.ctor")], [method], [], []);
    var self = L("self", IrType.Object(type));
    var o = L("o", IrType.Object(type));
    IrExpr call = Index(new IrMethodCall(IrType.F64, method, R(o), [R(_n)]) { Kind = method.IsVirtual ? IrMethodCallKind.Virtual : IrMethodCallKind.Direct });
    var f = Function("f", IrType.I32, [_n, _y], new IrDeclare(o, new IrNew(o.Type, type.Constructors[0], [])), new IrReturn(more is null ? call : Add(call, more(method, o))));
    return new("M", [f, Function("C.m", IrType.F64, [self, _n], new IrReturn(Float(Few(R(_n))))) with { IsPublic = isPublic }, Function("C.ctor", IrType.Void, [self]) with { IsPublic = false }]) { Types = [type] };
  }

  [Test]
  public void AMethodOnlyDirectCallsReach_IsChangedItself() => Assert.Multiple(() => {
    Assert.That(Shapes(WithMethod(method => method)), Is.EqualTo("C.m(i32) i32; C.ctor() void"));
    const string stays = "C.m(i32) f64; C.ctor() void";
    Assert.That(Shapes(WithMethod(method => method, true)), Is.EqualTo(stays), "public");
    Assert.That(Shapes(WithMethod(method => method with { Dispatch = IrDispatch.Virtual })), Is.EqualTo(stays), "virtual");
    Assert.That(Shapes(WithMethod(method => method, more: (method, o) => Index(new IrInvoke(IrType.F64, new IrBoundMethod(_function, R(o), method), [R(_n)])))), Is.EqualTo(stays), "bound to a value");
  });

  [Test]
  public void WithoutO0030_NothingChanges() => Assert.Multiple(() => {
    var module = Module(Index(Call("g", R(_n))), Whole());
    IrType Of(TargetPassOptions options) => GoEmitter.Legalize(module, () => throw new InvalidOperationException(), GoProfile.Default, FloatMode.Accurate, null, options).Functions[1].ReturnType;
    Assert.That(Of(TargetPassOptions.Default), Is.EqualTo(IrType.I32));
    Assert.That(Of(TargetPassOptions.Default with { Level = OptimizationLevel.None }), Is.EqualTo(IrType.F64));
    Assert.That(Of(TargetPassOptions.Default with { Disabled = new HashSet<string> { "O0030" } }), Is.EqualTo(IrType.F64));
  });

  /// <summary>Functions that return what others return at random, whole numbers and fractions, give what they gave.</summary>
  [Test]
  public void RandomResults_KeepTheirValues() {
    var random = new Random(3560);
    var integers = 0;
    for (var number = 0; number < 300; ++number) {
      var count = random.Next(2, 6);
      IrExpr Leaf() => random.Next(8) switch {
        0 => F64(random.Next(-3, 9)),
        1 => Float(R(_n)),
        2 => random.Next(8) == 0 ? F64(0.5) : F64(random.Next(4) * 1e9),
        3 or 4 => R(_t),
        5 => Float(new IrConvert(IrType.U32, Word(R(_t)))),
        _ => R(_x)
      };
      // Only functions behind this one, so that every module ends.
      IrExpr Tree(int self, int depth) => depth == 0 || random.Next(4) == 0 ? self + 1 < count && random.Next(2) == 0 ? Call($"g{random.Next(self + 1, count)}", R(_n), Leaf()) : Leaf()
        : Bin(new[] { IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply }[random.Next(3)], Tree(self, depth - 1), Tree(self, depth - 1));
      IrStmt Statement(int self) => random.Next(3) switch {
        0 => new IrAssign(_t, Float(Word(Tree(self, 1)))),
        1 => new IrIf(Less(Tree(self, 1), F64(random.Next(9))), Block(new IrReturn(Tree(self, 1))), null),
        _ => new IrAssign(_t, Tree(self, 1))
      };
      IrFunction Made(int self) => Function($"g{self}", IrType.F64, [_n, _x], [new IrDeclare(_t, F64(self)), .. Enumerable.Range(0, random.Next(1, 4)).Select(_ => Statement(self)), new IrReturn(random.Next(2) == 0 ? Float(Word(Tree(self, 1))) : Tree(self, 1))]) with { IsPublic = random.Next(3) == 0 };
      var module = new IrModule("M", [Function("f", IrType.I32, [_n, _y], new IrReturn(Bin(IrBinaryOp.Xor, Word(Call("g0", R(_n), F64(3))), Word(Call("g1", R(_n), random.Next(3) == 0 ? R(_y) : Float(R(_n))))))), .. Enumerable.Range(0, count).Select(Made)]);
      var lowered = GoFloatCounters.Run(module);
      Assert.That(IrVerifier.Verify(lowered), Is.Empty, $"module {number}");
      foreach (var argument in new[] { -1, 0, 1, 6, int.MaxValue })
        Assert.That(Ran(lowered, argument), Is.EqualTo(Ran(module, argument)), $"module {number}, f({argument})");

      integers += lowered.Functions.Skip(1).Count(function => function.ReturnType.IsInteger);
    }

    Assert.That(integers, Is.GreaterThan(200), "functions that return integers");
  }

}
