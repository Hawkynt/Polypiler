using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Calls of functions that only convert the number they are given, as the conversion itself (#3460). Every module is run
/// by the interpreter before and after, and one by java, whose values are written out as ECMA-262 gives them.
/// </summary>
[TestFixture]
public sealed class JvmConversionCallTests {

  private static readonly IrLocal _v = L("v", IrType.F64);
  private static readonly IrLocal _w = L("w", IrType.F64);
  private static readonly IrLocal _a = L("a", IrType.U32);
  private static readonly IrLocal _b = L("b", IrType.U32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _s = L("s", IrType.F64);

  private static readonly long[] _edges = [0, 1, int.MaxValue, int.MaxValue + 1L, uint.MaxValue - 1L, uint.MaxValue];

  private static IrExpr Float(IrExpr value) => new IrConvert(IrType.F64, value);

  private static IrExpr ToInt32(IrExpr value) => new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [value]);

  private static IrExpr Unsigned(IrExpr value) => new IrConvert(IrType.U32, value);

  /// <summary><c>ToUint32</c> as the Cipher files write it.</summary>
  private static readonly IrFunction _toUint32 = Converting(IrType.U32, Unsigned(ToInt32(R(_v))));

  private static readonly IrExpr _sum = Bin(IrBinaryOp.Add, Float(R(_a)), Float(R(_i)));

  private static IrFunction Converting(IrType result, IrExpr value) => Function("conv", result, [_v], new IrReturn(value)) with { IsPublic = false };

  private static IrCall Call(IrFunction function, params IrExpr[] arguments) => new(function.Name, function.ReturnType, arguments);

  /// <summary><c>f(a, b, i, x)</c>, which returns a call of the converting function.</summary>
  private static IrModule Module(IrFunction conversion, params IrExpr[] arguments)
    => new("M", [Function("f", conversion.ReturnType, [_a, _b, _i, _x], new IrReturn(Call(conversion, arguments))), conversion]);

  private static IrModule Legal(IrModule module, TargetPassOptions? passes = null)
    => JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: passes);

  private static IEnumerable<IrExpr> Nodes(IrModule module) => module.Functions.Where(function => function.Name == "f").SelectMany(function => IrTree.Nodes(function.Body));

  /// <summary>Whether <c>f</c> calls the conversion, or its copy for whole numbers (#3957).</summary>
  private static bool Calls(IrModule module) => Nodes(module).OfType<IrCall>().Any(call => call.Function is "conv" or "conv$whole");

  private static bool HasFloats(IrModule module) => Nodes(module).Any(node => node.Type == IrType.F64);

  private static string Ran(IrModule module, long a, long b, long i) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.U32, a), IrValue.Of(IrType.U32, b), IrValue.Of(IrType.I32, i), IrValue.Of(2.5)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The legalized module, well typed and with the results of the one before.</summary>
  private static IrModule Checked(IrModule module) {
    var legal = Legal(module);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrVerifier.Verify(legal), Is.Empty);
    foreach (var a in _edges)
      foreach (var b in _edges)
        foreach (var i in new[] { int.MinValue, -1, 0, 7, int.MaxValue })
          Assert.That(Ran(legal, a, b, i), Is.EqualTo(Ran(module, a, b, i)), $"f({a}, {b}, {i})");
    return legal;
  }

  private static void IsOnIntegers(IrModule module, string what) {
    var legal = Checked(module);
    Assert.That(Calls(legal), Is.False, what);
    Assert.That(HasFloats(legal), Is.False, what);
  }

  /// <summary>Holds a module whose call is no conversion: O0006 may write it in place, once the function takes an integer (#3957).</summary>
  private static void Stays(IrModule module, string what) {
    Checked(module);
    Assert.That(Calls(Legal(module, _uncalled)), Is.True, what);
  }

  private static readonly TargetPassOptions _uncalled = new() { Disabled = new HashSet<string> { "O0006" } };

  /// <summary>Test design 1 and 2.</summary>
  [Test, Category("Slow")]
  public void ATreeOfWholeNumbers_IsComputedWithIntegers() => Assert.Multiple(() => {
    var less = Bin(IrBinaryOp.Less, R(_a), R(_b));
    IsOnIntegers(Module(_toUint32, Bin(IrBinaryOp.Add, Float(R(_a)), Float(R(_b)))), "a sum");
    IsOnIntegers(Module(_toUint32, Bin(IrBinaryOp.Subtract, Float(R(_a)), F64(2654435769))), "a difference with a constant");
    IsOnIntegers(Module(_toUint32, _sum), "operands of both signs");
    IsOnIntegers(Module(_toUint32, Float(R(_i))), "one integer");
    IsOnIntegers(Module(_toUint32, new IrUnary(IrUnaryOp.Negate, Float(R(_a)))), "a negation");
    IsOnIntegers(Module(_toUint32, Bin(IrBinaryOp.Remainder, Float(R(_a)), F64(17))), "a remainder");
    IsOnIntegers(Module(_toUint32, new IrConditional(less, Float(R(_a)), Float(R(_i)))), "a choice");
  });

  /// <summary>Test design 1: the call was the one read of the variable that is no conversion.</summary>
  [Test]
  public void AVariableThatHoldsASum_IsAnInteger() {
    var function = Function("f", IrType.U32, [_a, _b, _i, _x], new IrDeclare(_s, Bin(IrBinaryOp.Add, Float(R(_a)), Float(R(_b)))), new IrReturn(Call(_toUint32, R(_s))));
    IsOnIntegers(new IrModule("M", [function, _toUint32]), "a variable");
  }

  /// <summary>A variable may hold anything: the conversion is that of the float then.</summary>
  [Test]
  public void ASumWithAParameter_IsConvertedWhereItStands() => Assert.Multiple(() => {
    foreach (var argument in new IrExpr[] { Bin(IrBinaryOp.Add, R(_x), Float(R(_a))), R(_x) }) {
      var legal = Checked(Module(_toUint32, argument));
      Assert.That(Calls(legal), Is.False);
      Assert.That(HasFloats(legal), Is.True);
    }
  });

  /// <summary>Test design 3.</summary>
  [Test]
  public void AProductADoubleRounds_StaysACall() => Assert.Multiple(() => {
    IsOnIntegers(Module(_toUint32, Bin(IrBinaryOp.Multiply, Float(R(_a)), F64(1 << 20))), "below 2^53");
    Stays(Module(_toUint32, Bin(IrBinaryOp.Multiply, Float(R(_a)), F64(1 << 21))), "at 2^53");
    Stays(Module(_toUint32, Bin(IrBinaryOp.Multiply, Float(R(_a)), Float(R(_b)))), "two words");
    Stays(Module(_toUint32, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, Float(R(_a)), Float(R(_b))), F64(1))), "inside a sum");
  });

  /// <summary>Test design 4.</summary>
  [Test, Category("Slow")]
  public void AnArgumentOfOtherNumbers_StaysACall() => Assert.Multiple(() => {
    var less = Bin(IrBinaryOp.Less, R(_a), R(_b));
    Stays(Module(_toUint32, Bin(IrBinaryOp.Add, Float(R(_a)), F64(0.5))), "a fraction");
    Stays(Module(_toUint32, Bin(IrBinaryOp.Add, F64(double.NaN), Float(R(_a)))), "no number");
    Stays(Module(_toUint32, F64(double.PositiveInfinity)), "an infinity");
    Stays(Module(_toUint32, Bin(IrBinaryOp.Divide, Float(R(_a)), F64(3))), "a quotient");
    Stays(Module(_toUint32, Bin(IrBinaryOp.Remainder, Float(R(_a)), F64(0))), "a remainder by nothing");
    Stays(Module(_toUint32, Bin(IrBinaryOp.Remainder, Float(R(_a)), Float(R(_b)))), "a remainder by what may be nothing");
    Stays(Module(_toUint32, new IrConditional(less, Float(R(_a)), F64(0.5))), "a choice with a fraction");
    Stays(Module(_toUint32, new IrConditional(less, F64(0.5), Float(R(_a)))), "a choice with a fraction first");
    Stays(Module(_toUint32, Float(new IrConvert(IrType.I64, R(_a)))), "64 bits");
    Stays(Module(_toUint32, new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [R(_x)])), "another function's value");
  });

  /// <summary>Test design 5.</summary>
  [Test, Category("Slow")]
  public void AFunctionThatDoesMore_IsCalled() => Assert.Multiple(() => {
    Stays(Module(Converting(IrType.I32, Bin(IrBinaryOp.Xor, ToInt32(R(_v)), ToInt32(R(_v)))), _sum), "reads it twice");
    Stays(Module(Converting(IrType.I32, I(3)), _sum), "never reads it");
    Stays(Module(Converting(IrType.I32, ToInt32(Bin(IrBinaryOp.Divide, R(_v), F64(3)))), _sum), "divides first");
    Stays(Module(Converting(IrType.F64, new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [R(_v)])), _sum), "gives a float");
    Stays(Module(Converting(IrType.I32, Bin(IrBinaryOp.Add, ToInt32(R(_v)), I(1))), _sum), "adds");
    Stays(Module(Function("conv", IrType.U32, [_v], new IrAssign(_v, F64(1)), new IrReturn(Unsigned(ToInt32(R(_v))))), _sum), "writes it");
    Stays(Module(Function("conv", IrType.I32, [_v, _w], new IrReturn(ToInt32(R(_v)))), _sum, _sum), "takes two");
    // O0006 writes a function of integers that is no more than one operator (#3652); O0030 leaves it.
    Assert.That(Calls(Legal(Module(Function("conv", IrType.I32, [_i], new IrReturn(R(_i))), R(_i)), _uncalled)), Is.True, "takes an integer");
  });

  /// <summary>Test design 6: the number that does not fit traps where the call did.</summary>
  [Test]
  public void AConversionThatTraps_Traps() {
    var module = Module(Converting(IrType.I32, new IrConvert(IrType.I32, R(_v), IrConversion.Trap)), _sum);
    IsOnIntegers(module, "a trap");
    Assert.That(Ran(Legal(module), uint.MaxValue, 0, 0), Is.EqualTo(Ran(module, uint.MaxValue, 0, 0)).And.Contain("Overflow"));
  }

  /// <summary>Test design 7.</summary>
  [Test, Category("Slow")]
  public void EveryFormOfAConversion_IsSeenThrough() => Assert.Multiple(() => {
    IsOnIntegers(Module(Converting(IrType.I32, ToInt32(R(_v))), _sum), "ToInt32");
    IsOnIntegers(Module(Converting(IrType.U32, new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [R(_v)])), _sum), "ToUint32");
    // O0030 leaves a sum that may saturate a double.
    Assert.That(Calls(Checked(Module(Converting(IrType.I32, new IrConvert(IrType.I32, R(_v), IrConversion.Saturate)), _sum))), Is.False, "a saturation");
    IsOnIntegers(Module(Converting(IrType.U8, new IrConvert(IrType.U8, Bin(IrBinaryOp.And, ToInt32(R(_v)), I(255)))), _sum), "a byte");
    foreach (var op in new[] { IrBinaryOp.Or, IrBinaryOp.Xor, IrBinaryOp.ShiftLeft, IrBinaryOp.ShiftRight, IrBinaryOp.ShiftRightLogical })
      IsOnIntegers(Module(Converting(IrType.I32, Bin(op, ToInt32(R(_v)), I(3))), _sum), $"{op}");
  });

  /// <summary>Test design 8.</summary>
  [Test]
  public void ACallInACallOrAGlobal_IsSeenThrough() {
    IrExpr Sum(IrExpr left) => Call(_toUint32, Bin(IrBinaryOp.Add, Float(left), Float(R(_b))));
    IsOnIntegers(Module(_toUint32, Bin(IrBinaryOp.Add, Float(Sum(R(_a))), Float(R(_a)))), "a call in a call");

    var global = new IrGlobal("g", IrType.U32, Call(_toUint32, Bin(IrBinaryOp.Add, Float(C(IrType.U32, 5)), F64(1))));
    var read = new IrModule("M", [Function("f", IrType.U32, [_a, _b, _i, _x], new IrReturn(new IrGlobalRef(global))), _toUint32]) { Globals = [global] };
    Assert.That(IrTree.Nodes(Checked(read).Globals[0].Initializer!).OfType<IrCall>(), Is.Empty);
  }

  /// <summary>Test design 9.</summary>
  [Test]
  public void TheOptions_SwitchItOff() {
    var module = Module(_toUint32, _sum);
    Assert.That(Calls(Legal(module, TargetPassOptions.Default)), Is.False);
    Assert.That(Calls(Legal(module, TargetPassOptions.None)), Is.True);
    Assert.That(Calls(Legal(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } })), Is.True);
  }

  /// <summary>Test design 2 on java: the low 32 bits of the exact sum, difference and product, and of a product a double rounds.</summary>
  [Test]
  public void TheClass_GivesWhatEcmaScriptGives() {
    IrFunction Of(string name, IrExpr argument) => Function(name, IrType.I32, [_a, _b], new IrReturn(new IrConvert(IrType.I32, Call(_toUint32, argument))));
    var module = new IrModule("M", [
      Of("add", Bin(IrBinaryOp.Add, Float(R(_a)), Float(R(_b)))),
      Of("sub", Bin(IrBinaryOp.Subtract, Float(R(_a)), Float(R(_b)))),
      Of("mul", Bin(IrBinaryOp.Multiply, Float(R(_a)), F64(1 << 20))),
      Of("rounded", Bin(IrBinaryOp.Multiply, Float(R(_a)), Float(R(_b)))),
      _toUint32
    ]);
    var output = RunHarness(JvmEmitter.Emit(Legal(module)), """
      public class Harness {
        public static void main(String[] args) {
          int[] edges = { 0, 1, Integer.MAX_VALUE, Integer.MIN_VALUE, -1 };
          for (int a : edges)
            for (int b : edges)
              System.out.println(M.add(a, b) + " " + M.sub(a, b) + " " + M.mul(a, b) + " " + M.rounded(a, b));
        }
      }
      """);
    uint[] edges = [0, 1, int.MaxValue, 1u << 31, uint.MaxValue];
    // The product as the double nearest to it, whose low 32 bits ToUint32 takes.
    static int Rounded(uint a, uint b) => unchecked((int)(uint)(UInt128)((double)a * b));
    Assert.That(output.Split('\n'), Is.EqualTo(
      from a in edges from b in edges select unchecked($"{(int)(a + b)} {(int)(a - b)} {(int)(a << 20)} {Rounded(a, b)}")));
    Assert.That(Rounded(uint.MaxValue, uint.MaxValue), Is.Zero, "not the 1 of the exact product");
  }

}
