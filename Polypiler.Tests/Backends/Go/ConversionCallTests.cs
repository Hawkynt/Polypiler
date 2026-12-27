using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Calls of functions that only convert the number they are given, as the conversion itself (#3242). Every module is run by
/// the interpreter before and after. The packages are built and run in <c>tests/features/lang/go/be-go-integral-floats.feature</c>.
/// </summary>
[TestFixture]
public sealed class ConversionCallTests {

  private static readonly IrLocal _v = L("v", IrType.F64);
  private static readonly IrLocal _w = L("w", IrType.F64);
  private static readonly IrLocal _a = L("a", IrType.U32);
  private static readonly IrLocal _b = L("b", IrType.U32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.F64);

  private static readonly long[] _edges = [0, 1, int.MaxValue, int.MaxValue + 1L, uint.MaxValue - 1L, uint.MaxValue];

  private static IrExpr Float(IrExpr value) => new IrConvert(IrType.F64, value);

  private static IrExpr ToInt32(IrExpr value) => new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [value]);

  private static IrExpr Unsigned(IrExpr value) => new IrConvert(IrType.U32, value);

  /// <summary><c>ToUint32</c> as the Cipher files write it.</summary>
  private static readonly IrFunction _toUint32 = Converting(IrType.U32, Unsigned(ToInt32(R(_v))));

  private static IrFunction Converting(IrType result, IrExpr value) => Function("conv", result, [_v], new IrReturn(value)) with { IsPublic = false };

  private static IrCall Call(IrFunction function, params IrExpr[] arguments) => new(function.Name, function.ReturnType, arguments);

  /// <summary><c>f(a, b, i, x)</c>, which returns a call of the converting function.</summary>
  private static IrModule Module(IrFunction conversion, params IrExpr[] arguments)
    => new("M", [Function("f", conversion.ReturnType, [_a, _b, _i, _x], new IrReturn(Call(conversion, arguments))), conversion]);

  private static IrModule Legal(IrModule module, TargetPassOptions? passes = null)
    => GoEmitter.Legalize(module, () => PrecomputedImplementations.Module, GoProfile.Default, FloatMode.Accurate, null, passes);

  private static bool Calls(IrModule module) => module.Functions.Where(function => function.Name == "f").SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrCall>().Any(call => call.Function == "conv");

  private static string Ran(IrModule module, long a, long b, long i) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.U32, a), IrValue.Of(IrType.U32, b), IrValue.Of(IrType.I32, i), IrValue.Of(2.5)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>
  /// Whether the call is still there after the legalization, the module well typed and its results those of before, with
  /// O0006 and without: O0006 writes a function that is one operator as that operator (#3282), so only without it is a call this pass left seen.
  /// </summary>
  private static bool Stays(IrModule module) {
    var (all, alone) = (Legal(module), Legal(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0006" } }));
    foreach (var legal in new[] { all, alone }) {
      Assert.That(IrVerifier.Verify(legal), Is.Empty);
      foreach (var a in _edges)
        foreach (var b in _edges)
          foreach (var i in new[] { int.MinValue, -1, 0, 7, int.MaxValue })
            Assert.That(Ran(legal, a, b, i), Is.EqualTo(Ran(module, a, b, i)), $"f({a}, {b}, {i})");
    }

    return Calls(alone);
  }

  private static string Text(IrModule module) => string.Join("\n", Legalized(module).Where(file => file.Path == "m.go").Select(file => file.Content));

  [Test]
  public void ASumOfWholeNumbers_IsASumOfIntegers() => Assert.Multiple(() => {
    var sum = Module(_toUint32, Bin(IrBinaryOp.Add, Float(R(_a)), Float(R(_b))));
    Assert.That(Stays(sum), Is.False);
    Assert.That(Text(sum), Does.Contain("return a + b\n"));
    var difference = Module(_toUint32, Bin(IrBinaryOp.Subtract, Float(R(_a)), F64(2654435769)));
    Assert.That(Stays(difference), Is.False);
    Assert.That(Text(difference), Does.Not.Contain("float64(a)"));
    Assert.That(Stays(Module(_toUint32, Bin(IrBinaryOp.Add, Float(R(_a)), Float(R(_i))))), Is.False, "operands of both signs");
    Assert.That(Stays(Module(_toUint32, Float(R(_i)))), Is.False, "one integer");
    Assert.That(Stays(Module(_toUint32, new IrUnary(IrUnaryOp.Negate, Float(R(_a))))), Is.False, "a negation");
    Assert.That(Stays(Module(_toUint32, Bin(IrBinaryOp.Remainder, Float(R(_a)), F64(17)))), Is.False, "a remainder");
    Assert.That(Stays(Module(_toUint32, new IrConditional(Bin(IrBinaryOp.Less, R(_a), R(_b)), Float(R(_a)), Float(R(_i))))), Is.False, "a choice");
  });

  [Test]
  public void AProductADoubleRounds_StaysACall() => Assert.Multiple(() => {
    Assert.That(Stays(Module(_toUint32, Bin(IrBinaryOp.Multiply, Float(R(_a)), F64(1 << 20)))), Is.False, "below 2^53");
    Assert.That(Stays(Module(_toUint32, Bin(IrBinaryOp.Multiply, Float(R(_a)), F64(1 << 21)))), Is.True, "at 2^53");
    Assert.That(Stays(Module(_toUint32, Bin(IrBinaryOp.Multiply, Float(R(_a)), Float(R(_b))))), Is.True);
    Assert.That(Stays(Module(_toUint32, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, Float(R(_a)), Float(R(_b))), F64(1)))), Is.True, "inside a sum");
  });

  [Test]
  public void AnArgumentOfOtherNumbers_StaysACall() => Assert.Multiple(() => {
    Assert.That(Stays(Module(_toUint32, Bin(IrBinaryOp.Add, Float(R(_a)), F64(0.5)))), Is.True, "a fraction");
    Assert.That(Stays(Module(_toUint32, Bin(IrBinaryOp.Add, F64(double.NaN), Float(R(_a))))), Is.True, "no number");
    Assert.That(Stays(Module(_toUint32, Bin(IrBinaryOp.Divide, Float(R(_a)), F64(3)))), Is.True, "a quotient");
    Assert.That(Stays(Module(_toUint32, Bin(IrBinaryOp.Remainder, Float(R(_a)), F64(0)))), Is.True, "a remainder by nothing");
    Assert.That(Stays(Module(_toUint32, Bin(IrBinaryOp.Remainder, Float(R(_a)), Float(R(_b))))), Is.True, "a remainder by what may be nothing");
    Assert.That(Stays(Module(_toUint32, new IrConditional(Bin(IrBinaryOp.Less, R(_a), R(_b)), Float(R(_a)), F64(0.5)))), Is.True, "a choice with a fraction");
    Assert.That(Stays(Module(_toUint32, new IrConditional(Bin(IrBinaryOp.Less, R(_a), R(_b)), F64(0.5), Float(R(_a))))), Is.True, "a choice with a fraction first");
    Assert.That(Stays(Module(_toUint32, Float(new IrConvert(IrType.I64, R(_a))))), Is.True, "64 bits");
    Assert.That(Stays(Module(_toUint32, R(_x))), Is.True, "a variable alone");
    Assert.That(Stays(Module(_toUint32, F64(5))), Is.True, "a constant alone");
  });

  /// <summary>A variable may hold anything: the conversion is that of the float then.</summary>
  [Test]
  public void ASumWithAVariable_IsConvertedWhereItStands()
    => Assert.That(Stays(Module(_toUint32, Bin(IrBinaryOp.Add, R(_x), Float(R(_a))))), Is.False);

  [Test]
  public void EveryFormOfAConversion_IsSeenThrough() => Assert.Multiple(() => {
    var sum = Bin(IrBinaryOp.Add, Float(R(_a)), Float(R(_i)));
    Assert.That(Stays(Module(Converting(IrType.I32, ToInt32(R(_v))), sum)), Is.False, "ToInt32");
    Assert.That(Stays(Module(Converting(IrType.U32, new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [R(_v)])), sum)), Is.False, "ToUint32");
    Assert.That(Stays(Module(Converting(IrType.I32, new IrConvert(IrType.I32, R(_v), IrConversion.Saturate)), sum)), Is.False, "a saturation");
    Assert.That(Stays(Module(Converting(IrType.U8, new IrConvert(IrType.U8, Bin(IrBinaryOp.And, ToInt32(R(_v)), I(255)))), sum)), Is.False, "a byte");
    foreach (var op in new[] { IrBinaryOp.Or, IrBinaryOp.Xor, IrBinaryOp.ShiftLeft, IrBinaryOp.ShiftRight, IrBinaryOp.ShiftRightLogical })
      Assert.That(Stays(Module(Converting(IrType.I32, Bin(op, ToInt32(R(_v)), I(3))), sum)), Is.False, $"{op}");
  });

  /// <summary>The number that does not fit traps where the call did.</summary>
  [Test]
  public void AConversionThatTraps_Traps() {
    var module = Module(Converting(IrType.I32, new IrConvert(IrType.I32, R(_v), IrConversion.Trap)), Bin(IrBinaryOp.Add, Float(R(_a)), Float(R(_i))));
    Assert.That(Stays(module), Is.False);
    Assert.That(Ran(Legal(module), uint.MaxValue, 0, 0), Is.EqualTo(Ran(module, uint.MaxValue, 0, 0)).And.Contain("Overflow"));
  }

  [Test]
  public void AFunctionThatDoesMore_IsCalled() => Assert.Multiple(() => {
    var sum = Bin(IrBinaryOp.Add, Float(R(_a)), Float(R(_i)));
    Assert.That(Stays(Module(Converting(IrType.I32, Bin(IrBinaryOp.Xor, ToInt32(R(_v)), ToInt32(R(_v)))), sum)), Is.True, "reads it twice");
    Assert.That(Stays(Module(Converting(IrType.I32, I(3)), sum)), Is.True, "never reads it");
    Assert.That(Stays(Module(Converting(IrType.I32, ToInt32(Bin(IrBinaryOp.Divide, R(_v), F64(3)))), sum)), Is.True, "divides first");
    Assert.That(Stays(Module(Converting(IrType.F64, new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [R(_v)])), sum)), Is.True, "gives a float");
    Assert.That(Stays(Module(Converting(IrType.I32, Bin(IrBinaryOp.Add, ToInt32(R(_v)), I(1))), sum)), Is.True, "adds");
    Assert.That(Stays(Module(Function("conv", IrType.U32, [_v], new IrAssign(_v, F64(1)), new IrReturn(Unsigned(ToInt32(R(_v))))) with { IsPublic = false }, sum)), Is.True, "writes it");
    Assert.That(Stays(Module(Function("conv", IrType.I32, [_v, _w], new IrReturn(ToInt32(R(_v)))) with { IsPublic = false }, sum, sum)), Is.True, "takes two");
    Assert.That(Stays(Module(Function("conv", IrType.I32, [_i], new IrReturn(R(_i))), R(_i))), Is.True, "takes an integer");
  });

  [Test]
  public void ACallInACallOrAGlobal_IsSeenThrough() {
    IrExpr Sum(IrExpr left) => Call(_toUint32, Bin(IrBinaryOp.Add, Float(left), Float(R(_b))));
    var nested = Module(_toUint32, Bin(IrBinaryOp.Add, Float(Sum(R(_a))), Float(R(_a))));
    Assert.That(Stays(nested), Is.False);
    Assert.That(Text(nested), Does.Contain("return a + b + a\n"));

    var global = new IrGlobal("g", IrType.U32, Call(_toUint32, Bin(IrBinaryOp.Add, Float(C(IrType.U32, 5)), F64(1))));
    var read = new IrModule("M", [Function("f", IrType.U32, [_a, _b, _i, _x], new IrReturn(new IrGlobalRef(global))), _toUint32]) { Globals = [global] };
    Assert.That(IrTree.Nodes(Legal(read).Globals[0].Initializer!).OfType<IrCall>(), Is.Empty);
  }

  [Test]
  public void TheOptions_SwitchItOff() {
    var module = Module(_toUint32, Bin(IrBinaryOp.Add, Float(R(_a)), Float(R(_b))));
    Assert.That(Calls(Legal(module, TargetPassOptions.Default)), Is.False);
    Assert.That(Calls(Legal(module, TargetPassOptions.None)), Is.True);
    Assert.That(Calls(Legal(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } })), Is.True);
  }

}
