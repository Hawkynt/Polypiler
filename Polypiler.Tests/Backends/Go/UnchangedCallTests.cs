using System;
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
/// Calls of functions that return the number they are given unchanged, as that number (#3260). Every module is run by the
/// interpreter before and after. The packages are built and run in <c>tests/features/lang/go/be-go-integral-floats.feature</c>.
/// </summary>
[TestFixture]
public sealed class UnchangedCallTests {

  private static readonly IrLocal _v = L("v", IrType.F64);
  private static readonly IrLocal _r = L("r", IrType.F64);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _x = L("x", IrType.F64);

  /// <summary>Numbers at the edges of 8, 16 and 32 bits.</summary>
  private static readonly int[] _edges = [int.MinValue, -65536, -32769, -257, -256, -255, -129, -128, -1, 0, 1, 127, 128, 254, 255, 256, 257, 32768, 65535, 65536, int.MaxValue];

  private static IrExpr Float(IrExpr value) => new IrConvert(IrType.F64, value);

  private static IrExpr Call1(IrIntrinsicOp op, params IrExpr[] arguments) => new IrIntrinsic(op, IrType.F64, arguments);

  private static IrExpr Truncated(IrExpr value) => Call1(IrIntrinsicOp.Truncate, value);

  private static IrExpr Modulo(IrExpr value, double by) => Bin(IrBinaryOp.Remainder, value, F64(by));

  private static IrExpr Negative(IrExpr value) => Bin(IrBinaryOp.Less, value, F64(0));

  private static IrFunction Cut(params IrStmt[] body) => Function("cut", IrType.F64, [_v], body) with { IsPublic = false };

  private static IrFunction Cut(IrExpr value) => Cut(new IrReturn(value));

  /// <summary>The function of <c>AlgorithmFramework.js</c>, with another divisor.</summary>
  private static IrFunction Byte(double divisor = 256)
    => Cut(new IrDeclare(_r, Modulo(Truncated(R(_v)), divisor)), new IrReturn(new IrConditional(Negative(R(_r)), Bin(IrBinaryOp.Add, R(_r), F64(divisor)), R(_r))));

  /// <summary><c>f(n, x)</c>, which returns a call of the function.</summary>
  private static IrModule Module(IrFunction cut, params IrExpr[] arguments)
    => new("M", [Function("f", cut.ReturnType, [_n, _x], new IrReturn(new IrCall(cut.Name, cut.ReturnType, arguments))), cut]);

  /// <summary>An argument of the bits of <c>n</c> an integer type holds.</summary>
  private static IrExpr As(IrType type) => Float(type == IrType.I32 ? R(_n) : new IrConvert(type, R(_n)));

  private static IrModule Legal(IrModule module, TargetPassOptions? passes = null)
    => GoEmitter.Legalize(module, () => PrecomputedImplementations.Module, GoProfile.Default, FloatMode.Accurate, null, passes);

  /// <summary>Whether <c>f</c> calls the function, or the copy O0030 makes of it for integers.</summary>
  private static bool Calls(IrModule module) => module.Functions.Where(function => function.Name == "f").SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrCall>().Any(call => call.Function.StartsWith("cut", StringComparison.Ordinal));

  private static string Ran(IrModule module, int n) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, n), IrValue.Of(-2.5)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>
  /// Whether the call is still there after the legalization, the module well typed and its results those of before, with
  /// O0006 and without: O0006 writes a function that is one operator as that operator (#3282), so only without it is a call this pass left seen.
  /// </summary>
  private static bool Stays(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var (all, alone) = (Legal(module), Legal(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0006" } }));
    foreach (var legal in new[] { all, alone }) {
      Assert.That(IrVerifier.Verify(legal), Is.Empty);
      foreach (var n in _edges)
        Assert.That(Ran(legal, n), Is.EqualTo(Ran(module, n)), $"f({n})");
    }

    return Calls(alone);
  }

  [Test]
  public void AByteCutToAByte_IsTheByte() {
    var module = Module(Byte(), As(IrType.U8));
    Assert.That(Stays(module), Is.False);
    var legal = Legal(module);
    for (var n = 0; n < 256; ++n)
      Assert.That(Ran(legal, n), Is.EqualTo(Ran(module, n)));

    Assert.That(string.Join("\n", Legalized(module).Select(file => file.Content)), Does.Contain("return float64(uint8(n))\n"));
  }

  [Test]
  public void ARemainder_LeavesWhatIsBelowTheDivisor() => Assert.Multiple(() => {
    Assert.That(Stays(Module(Byte(255), As(IrType.U8))), Is.True, "255 of a byte");
    Assert.That(Stays(Module(Byte(257), As(IrType.U8))), Is.False, "257 of a byte");
    Assert.That(Stays(Module(Cut(Modulo(R(_v), -256)), As(IrType.U8))), Is.False, "a negative divisor");
    Assert.That(Stays(Module(Cut(Modulo(R(_v), 128)), As(IrType.I8))), Is.True, "128 of a signed byte");
    Assert.That(Stays(Module(Cut(Modulo(R(_v), 129)), As(IrType.I8))), Is.False, "129 of a signed byte");
    Assert.That(Stays(Module(Cut(Modulo(R(_v), 0)), As(IrType.U8))), Is.True, "nothing");
    Assert.That(Stays(Module(Cut(Modulo(R(_v), 256.5)), As(IrType.U8))), Is.True, "a fraction");
    Assert.That(Stays(Module(Cut(Modulo(R(_v), double.PositiveInfinity)), As(IrType.U8))), Is.True, "no end");
    Assert.That(Stays(Module(Cut(Bin(IrBinaryOp.Remainder, F64(300), R(_v))), As(IrType.U8))), Is.True, "by the number");
  });

  [Test]
  public void EveryTypeOfArgument_IsRead() => Assert.Multiple(() => {
    Assert.That(Stays(Module(Byte(), As(IrType.I8))), Is.True, "i8");
    Assert.That(Stays(Module(Byte(), As(IrType.U16))), Is.True, "u16");
    Assert.That(Stays(Module(Byte(65536), As(IrType.U16))), Is.False, "u16 of 16 bits");
    Assert.That(Stays(Module(Byte(), As(IrType.I32))), Is.True, "i32");
    Assert.That(Stays(Module(Byte(4294967296), As(IrType.U32))), Is.False, "u32 of 32 bits");
    Assert.That(Stays(Module(Byte(4294967295), As(IrType.U32))), Is.True, "u32 of one less");
    Assert.That(Stays(Module(Byte(), Float(new IrConvert(IrType.I64, R(_n))))), Is.True, "i64");
    Assert.That(Stays(Module(Byte(), Float(new IrConvert(IrType.I32, new IrConvert(IrType.U8, R(_n)))))), Is.False, "a byte widened");
    Assert.That(Stays(Module(Byte(), Float(new IrConvert(IrType.U32, new IrConvert(IrType.I8, R(_n)))))), Is.True, "a signed byte widened to unsigned");
    Assert.That(Stays(Module(Byte(), Float(Bin(IrBinaryOp.And, R(_n), I(255))))), Is.False, "eight bits");
    Assert.That(Stays(Module(Byte(), Float(Bin(IrBinaryOp.And, R(_n), I(256))))), Is.True, "the ninth bit");
    Assert.That(Stays(Module(Byte(), Float(Bin(IrBinaryOp.And, R(_n), I(-2))))), Is.True, "all bits but one");
    Assert.That(Stays(Module(Byte(), R(_x))), Is.True, "a float");
    Assert.That(Stays(Module(Byte(), Float(new IrConvert(IrType.F32, R(_n))))), Is.True, "a float widened");
  });

  [Test]
  public void AConstant_IsItself() => Assert.Multiple(() => {
    Assert.That(Stays(Module(Byte(), F64(0))), Is.False);
    Assert.That(Stays(Module(Byte(), F64(255))), Is.False);
    Assert.That(Stays(Module(Byte(), F64(256))), Is.True);
    Assert.That(Stays(Module(Byte(), F64(-1))), Is.True);
    Assert.That(Stays(Module(Byte(), F64(-0.0))), Is.True, "the negative zero");
    Assert.That(Stays(Module(Byte(), F64(0.5))), Is.True, "a fraction");
    Assert.That(Stays(Module(Byte(), F64(double.NaN))), Is.True, "no number");
  });

  [Test]
  public void ABoundThatNeverCuts_IsNotTaken() => Assert.Multiple(() => {
    IrFunction Bounded(IrIntrinsicOp op, double bound) => Cut(Call1(op, R(_v), F64(bound)));
    Assert.That(Stays(Module(Bounded(IrIntrinsicOp.Min, 255), As(IrType.U8))), Is.False);
    Assert.That(Stays(Module(Bounded(IrIntrinsicOp.Min, 254), As(IrType.U8))), Is.True);
    Assert.That(Stays(Module(Bounded(IrIntrinsicOp.Max, 0), As(IrType.U8))), Is.False);
    Assert.That(Stays(Module(Bounded(IrIntrinsicOp.Max, 1), As(IrType.U8))), Is.True);
    Assert.That(Stays(Module(Bounded(IrIntrinsicOp.Min, -1), As(IrType.U8))), Is.True, "always the bound");
    Assert.That(Stays(Module(Bounded(IrIntrinsicOp.Max, 256), As(IrType.U8))), Is.True, "always the bound");
    Assert.That(Stays(Module(Bounded(IrIntrinsicOp.Min, 255.5), As(IrType.U8))), Is.True, "a fraction");
    Assert.That(Stays(Module(Cut(Call1(IrIntrinsicOp.Max, F64(0), Call1(IrIntrinsicOp.Min, F64(255), R(_v)))), As(IrType.U8))), Is.False, "between two");
    Assert.That(Stays(Module(Cut(Call1(IrIntrinsicOp.Min, Bin(IrBinaryOp.Add, R(_v), F64(1)), F64(9))), As(IrType.U8))), Is.True, "another number");
  });

  [TestCase(IrIntrinsicOp.Truncate)]
  [TestCase(IrIntrinsicOp.Floor)]
  [TestCase(IrIntrinsicOp.Ceiling)]
  [TestCase(IrIntrinsicOp.RoundEven)]
  [TestCase(IrIntrinsicOp.RoundAway)]
  [TestCase(IrIntrinsicOp.RoundHalfUp)]
  public void AWholeNumberRounded_IsItself(IrIntrinsicOp op) => Assert.Multiple(() => {
    Assert.That(Stays(Module(Cut(Call1(op, R(_v))), As(IrType.U8))), Is.False);
    Assert.That(Stays(Module(Cut(Call1(op, R(_v))), As(IrType.I32))), Is.False);
    Assert.That(Stays(Module(Cut(Call1(op, R(_v))), R(_x))), Is.True);
  });

  /// <summary>Each comparison of a byte with a bound: whether the function returns it for every byte.</summary>
  [TestCase(IrBinaryOp.Less, 256, false)]
  [TestCase(IrBinaryOp.Less, 255, true)]
  [TestCase(IrBinaryOp.LessOrEqual, 255, false)]
  [TestCase(IrBinaryOp.LessOrEqual, 254, true)]
  [TestCase(IrBinaryOp.Greater, -1, false)]
  [TestCase(IrBinaryOp.Greater, 0, true)]
  [TestCase(IrBinaryOp.GreaterOrEqual, 0, false)]
  [TestCase(IrBinaryOp.GreaterOrEqual, 1, true)]
  [TestCase(IrBinaryOp.NotEqual, 256, true)]
  public void AComparison_CountsWhereItIsDecided(IrBinaryOp op, double bound, bool stays) => Assert.Multiple(() => {
    var holds = Bin(op, R(_v), F64(bound));
    Assert.That(Stays(Module(Cut(new IrReturn(new IrConditional(holds, R(_v), F64(7)))), As(IrType.U8))), Is.EqualTo(stays), "a choice");
    Assert.That(Stays(Module(Cut(new IrIf(holds, Block(new IrReturn(R(_v))), null), new IrReturn(F64(7))), As(IrType.U8))), Is.EqualTo(stays), "a branch");
    Assert.That(Stays(Module(Cut(new IrIf(holds, Block(new IrReturn(F64(7))), Block(new IrReturn(R(_v)))), new IrReturn(F64(7))), As(IrType.U8))), Is.True, "the other branch");
  });

  [Test]
  public void ABranchNotTaken_IsNotRead() => Assert.Multiple(() => {
    Assert.That(Stays(Module(Cut(new IrIf(Negative(R(_v)), Block(new IrReturn(F64(7))), null), new IrReturn(R(_v))), As(IrType.U8))), Is.False, "no other branch");
    Assert.That(Stays(Module(Cut(new IrIf(Negative(R(_v)), Block(new IrReturn(F64(7))), Block(new IrReturn(R(_v)))), new IrReturn(F64(7))), As(IrType.U8))), Is.False, "the other branch");
    var condition = new IrIf(Negative(R(_r)), Block(new IrAssign(_r, F64(7))), null);
    Assert.That(Stays(Module(Cut(new IrDeclare(_r, null), Block(new IrAssign(_r, Truncated(R(_v)))), condition, new IrReturn(R(_r))), As(IrType.U8))), Is.False, "a variable written in a block");
    Assert.That(Stays(Module(Cut(new IrAssign(_v, F64(-7)), new IrIf(Negative(R(_v)), Block(new IrReturn(F64(7))), null), new IrReturn(R(_v))), As(IrType.U8))), Is.True, "what was written before counts");
    Assert.That(Stays(Module(Cut(new IrIf(C(IrType.Bool, 1), Block(new IrReturn(R(_v))), null), new IrReturn(F64(7))), R(_x))), Is.True, "a float");
  });

  [Test]
  public void AFunctionThatDoesMore_IsCalled() => Assert.Multiple(() => {
    var add = Bin(IrBinaryOp.Add, R(_v), F64(1));
    Assert.That(Stays(Module(Cut(add), As(IrType.U8))), Is.True, "adds");
    Assert.That(Stays(Module(Cut(F64(5)), As(IrType.U8))), Is.True, "gives a constant");
    Assert.That(Stays(Module(Cut(new IrDeclare(_r, add), new IrReturn(R(_v))), As(IrType.U8))), Is.True, "declares what is not followed");
    Assert.That(Stays(Module(Cut(new IrDeclare(_r, R(_v)), new IrAssign(_r, add), new IrReturn(R(_r))), As(IrType.U8))), Is.True, "writes what is not followed");
    Assert.That(Stays(Module(Cut(new IrWhile(Negative(R(_v)), Block(new IrAssign(_v, F64(1)))), new IrReturn(R(_v))), As(IrType.U8))), Is.True, "has a loop");
    Assert.That(Stays(Module(Cut(new IrIf(Bin(IrBinaryOp.Less, add, F64(0)), Block(), null), new IrReturn(R(_v))), As(IrType.U8))), Is.True, "tests what is not followed");
    Assert.That(Stays(Module(Cut(new IrIf(Bin(IrBinaryOp.Less, F64(0), add), Block(), null), new IrReturn(R(_v))), As(IrType.U8))), Is.True, "tests against what is not followed");
    Assert.That(Stays(Module(Function("cut", IrType.F64, [_v, _r], new IrReturn(R(_v))), As(IrType.U8), F64(1))), Is.True, "takes two");
    Assert.That(Stays(Module(Function("cut", IrType.I32, [_n], new IrReturn(R(_n))), R(_n))), Is.True, "gives an integer");
    Assert.That(Stays(Module(Function("cut", IrType.F32, [_v], new IrReturn(new IrConvert(IrType.F32, R(_v)))), As(IrType.U8))), Is.True, "gives another type");
  });

  [Test]
  public void ANamesakeInABlock_IsAnotherVariable() {
    var module = Module(Cut(new IrDeclare(_r, R(_v)), Block(new IrDeclare(_r, F64(5)), new IrAssign(_r, F64(6))), new IrReturn(R(_r))), As(IrType.U8));
    Assert.That(Calls(Legal(module)), Is.True);
  }

  /// <summary>The function as a frontend gives it where every caller has an integer: the parameter is one, and the body makes a float of it.</summary>
  [Test]
  public void AParameterThatIsAnInteger_IsReadAsTheNumber() => Assert.Multiple(() => {
    IrModule Given(IrType type, IrExpr argument) {
      var value = L("v", type);
      return Module(Function("cut", IrType.F64, [value], new IrDeclare(_r, Modulo(Truncated(Float(R(value))), 256)), new IrReturn(new IrConditional(Negative(R(_r)), Bin(IrBinaryOp.Add, R(_r), F64(256)), R(_r)))) with { IsPublic = false }, argument);
    }

    var narrow = Given(IrType.U8, new IrConvert(IrType.U8, R(_n)));
    Assert.That(Stays(narrow), Is.False, "a byte");
    Assert.That(string.Join("\n", Legalized(narrow).Select(file => file.Content)), Does.Contain("return float64(uint8(n))\n"));
    Assert.That(Stays(Given(IrType.I32, R(_n))), Is.True, "i32");
    Assert.That(Stays(Given(IrType.I32, new IrConvert(IrType.I32, new IrConvert(IrType.U8, R(_n))))), Is.False, "a byte widened");
    Assert.That(Stays(Given(IrType.I32, I(255))), Is.False, "a constant");
    Assert.That(Stays(Given(IrType.I32, I(256))), Is.True, "a constant it cuts");
    Assert.That(Stays(Given(IrType.I32, I(-1))), Is.True, "a constant below");
    Assert.That(Stays(Given(IrType.I64, new IrConvert(IrType.I64, R(_n)))), Is.True, "i64");
  });

  /// <summary>What no frontend writes: a number that is nowhere given, and a path without a return.</summary>
  [Test]
  public void ABodyWithAHole_IsCalled() => Assert.Multiple(() => {
    Assert.That(Calls(Legal(Module(Cut(new IrDeclare(_r, null), new IrReturn(R(_r))), As(IrType.U8)))), Is.True, "read before it is written");
    Assert.That(Calls(Legal(Module(Cut(new IrIf(Negative(R(_v)), Block(new IrReturn(R(_v))), null)), As(IrType.U8)))), Is.True, "no return");
  });

  [Test]
  public void ACallInACall_IsLeftOutToo()
    => Assert.That(Stays(Module(Byte(), new IrCall("cut", IrType.F64, [new IrCall("cut", IrType.F64, [As(IrType.U8)])]))), Is.False);

  [Test]
  public void TheOptions_SwitchItOff() => Assert.Multiple(() => {
    var module = Module(Byte(), As(IrType.U8));
    Assert.That(Calls(Legal(module, TargetPassOptions.Default)), Is.False);
    Assert.That(Calls(Legal(module, TargetPassOptions.None)), Is.True);
    Assert.That(Calls(Legal(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } })), Is.True);
  });

}
