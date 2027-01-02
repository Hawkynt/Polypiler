using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Python.PythonIr;

namespace Polypiler.Tests.Backends.Python;

/// <summary>
/// #4044: an element access whose index is a double. A load or store at <c>Convert[i32 Trap](x)</c> is one helper,
/// <c>_ply_f2i_index</c>, which raises the overflow trap and then the bounds trap as the two helpers did. The guard of the
/// JavaScript frontend, "x is a whole index", is comparisons, and what runs only where it holds indexes by <c>int(x)</c>,
/// as long as x keeps its value there. Every other access keeps its form. The values and the traps are the interpreter's.
/// </summary>
[TestFixture]
public sealed class PythonDoubleIndexTests {

  private static readonly IrType Words = IrType.Array(IrType.U32);
  private static readonly IrLocal _x = L("x", IrType.F64), _y = L("y", IrType.F64), _a = L("a", Words), _b = L("b", Words), _i = L("i", IrType.I32);

  private static IrExpr Saturated(IrExpr value) => new IrConvert(IrType.I32, value, IrConversion.Saturate);

  private static IrExpr Trapped(IrExpr value) => new IrConvert(IrType.I32, value, IrConversion.Trap);

  /// <summary>The guard the JavaScript frontend puts around an access at a double index: a whole index of the array.</summary>
  private static IrExpr Guard(IrLocal array, IrLocal index) => GuardOf(array, R(index), R(index));

  private static IrExpr GuardOf(IrLocal array, IrExpr tested, IrExpr held)
    => Bin(IrBinaryOp.LogicalAnd,
      Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, new IrArrayLength(R(array)), IrConversion.Wrap), new IrConvert(IrType.U32, Saturated(tested), IrConversion.Wrap)),
      Bin(IrBinaryOp.Equal, new IrConvert(IrType.F64, Saturated(held), IrConversion.Wrap), held));

  private static IrStmt Made(IrLocal array) => new IrDeclare(array, new IrNewArray(Words, I(4)));

  /// <summary><c>load(x)</c>: 7 at index 2 of four words, read at x.</summary>
  private static IrFunction Load()
    => Function("load", IrType.U32, [_x], Made(_a), new IrStore(R(_a), I(2), C(IrType.U32, 7)), new IrReturn(new IrArrayLoad(R(_a), Trapped(R(_x)))));

  /// <summary><c>store(x)</c>: 9 stored at x where x is a whole index of four words, the words read back as one number.</summary>
  private static IrFunction Store(IrStmt[]? then = null) {
    IrExpr At(int index) => new IrArrayLoad(R(_a), I(index));
    IrExpr Scaled(int index, long by) => Bin(IrBinaryOp.Multiply, At(index), C(IrType.U32, by));
    var sum = Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Add, At(0), Scaled(1, 10)), Bin(IrBinaryOp.Add, Scaled(2, 100), Scaled(3, 1000)));
    return Function("store", IrType.U32, [_x], Made(_a), Made(_b),
      new IrIf(Guard(_a, _x), Block(then ?? [new IrStore(R(_a), Saturated(R(_x)), C(IrType.U32, 9))]), null), new IrReturn(sum));
  }

  private static IrModule Module(params IrFunction[] functions) => new("M", functions);

  /// <summary>A guarded read: the element at a whole index, 99 for every other double.</summary>
  private static IrExpr Read(IrExpr? condition = null, IrExpr? index = null)
    => new IrConditional(condition ?? Guard(_a, _x), new IrArrayLoad(R(_a), Saturated(index ?? R(_x))), C(IrType.U32, 99));

  /// <summary>A function of x over the four words 1, 2, 3, 4.</summary>
  private static IrFunction Over(string name, params IrStmt[] body)
    => Function(name, IrType.U32, [_x], [Made(_a), .. Enumerable.Range(0, 4).Select(at => new IrStore(R(_a), I(at), C(IrType.U32, at + 1))), .. body]);

  private static IrExpr F(double value) => new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, value));

  private static IrFunction GuardedRead() => Over("read", new IrReturn(Read()));

  /// <summary>An index computed once, in the guard: <c>x + 1</c> bound to y.</summary>
  private static IrFunction BoundRead() => Over("bound", new IrDeclare(_y, null),
    new IrReturn(Read(GuardOf(_a, new IrBind(_y, Bin(IrBinaryOp.Add, R(_x), F(1))), R(_y)), R(_y))));

  /// <summary>An index computed of a variable each time it is read.</summary>
  private static IrFunction ComputedRead() {
    var sum = Bin(IrBinaryOp.Add, R(_x), F(1));
    return Over("computed", new IrReturn(Read(GuardOf(_a, sum, sum), sum)));
  }

  /// <summary>A test behind the guard that reads the element, before what the whole condition guards does.</summary>
  private static IrFunction GuardedTest() => Over("tested", new IrReturn(Read(Bin(IrBinaryOp.LogicalAnd, Guard(_a, _x),
    Bin(IrBinaryOp.Greater, new IrArrayLoad(R(_a), Saturated(R(_x))), C(IrType.U32, 2))))));

  /// <summary>Two arrays of which the guard measures the longer one: the access still traps past the end of the shorter.</summary>
  private static IrFunction ShorterArray() => Over("shorter", new IrDeclare(_b, new IrNewArray(Words, I(2))),
    new IrIf(Guard(_a, _x), Block(new IrStore(R(_b), Saturated(R(_x)), C(IrType.U32, 9))), null), new IrReturn(new IrArrayLoad(R(_b), I(1))));

  /// <summary>x changes between the guard and the store.</summary>
  private static IrFunction ChangedIndex() => Over("changed",
    new IrIf(Guard(_a, _x), Block(new IrAssign(_x, F(-1)), new IrStore(R(_a), Saturated(R(_x)), C(IrType.U32, 9))), null), new IrReturn(new IrArrayLoad(R(_a), I(0))));

  /// <summary>The value stored changes x: the index is the one from before.</summary>
  private static IrFunction ValueChangesIndex() => Over("value",
    new IrIf(Guard(_a, _x), Block(new IrStore(R(_a), Saturated(R(_x)), new IrConvert(IrType.U32, new IrBind(_x, F(3)), IrConversion.Trap))), null),
    new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLoad(R(_a), I(0)), Bin(IrBinaryOp.Multiply, new IrArrayLoad(R(_a), I(3)), C(IrType.U32, 10)))));

  /// <summary>A trap in the value comes before the bounds trap of the index, and after its overflow trap.</summary>
  private static IrFunction TrappingValue() => Over("trapping",
    new IrStore(R(_a), Trapped(R(_x)), new IrArrayLoad(R(_a), Trapped(R(_x)))), new IrReturn(new IrArrayLoad(R(_a), I(1))));

  private static IrModule Everything() => Module(Load(), Store(), GuardedRead(), BoundRead(), ComputedRead(), GuardedTest(), ShorterArray(), ChangedIndex(), ValueChangesIndex(), TrappingValue());

  [Test]
  public void ALoadAtADouble_IsOneHelper() {
    var text = Emit(Module(Load()));
    Assert.That(text, Does.Contain("a[_ply_f2i_index(x)]"));
    Assert.That(text, Does.Not.Contain("_ply_f2i_trap(x"));
  }

  [Test]
  public void AStoreAtADouble_IsOneHelper_WhereTheValueCannotTell() {
    var text = Emit(Module(Over("f", new IrStore(R(_a), Trapped(R(_x)), C(IrType.U32, 9)), new IrReturn(I32Of(0)))));
    Assert.That(text, Does.Contain("a[_ply_f2i_index(x)] = 9"));
    Assert.That(Emit(Module(TrappingValue())), Does.Contain(" = _ply_f2i_trap(x, -2147483648, 2147483647)").And.Contain("] = a[_ply_f2i_index(x)]"));
  }

  private static IrExpr I32Of(int index) => new IrArrayLoad(R(_a), I(index));

  [Test]
  public void AGuardedStoreAtADouble_IsComparisonsAndInt() {
    var text = Emit(Module(Store()));
    Assert.That(text, Does.Contain("if len(a) > x >= 0.0 and x == int(x):"));
    Assert.That(text, Does.Contain("a[int(x)] = 9"));
    Assert.That(text, Does.Not.Contain("_ply_f2i_sat"));
  }

  [Test]
  public void AGuardedRead_IsComparisonsAndInt() {
    Assert.That(Emit(Module(GuardedRead())), Does.Contain("return a[int(x)] if len(a) > x >= 0.0 and x == int(x) else 99"));
    Assert.That(Emit(Module(BoundRead())), Does.Contain("return a[int(y)] if len(a) > (y := x + 1.0) >= 0.0 and y == int(y) else 99"));
    Assert.That(Emit(Module(ComputedRead())), Does.Contain("return a[int(x + 1.0)] if len(a) > x + 1.0 >= 0.0 and x + 1.0 == int(x + 1.0) else 99"));
    Assert.That(Emit(Module(GuardedTest())), Does.Contain("return a[int(x)] if len(a) > x >= 0.0 and x == int(x) and a[int(x)] > 2 else 99"));
  }

  [Test]
  public void AGuardWithMoreThanTheStore_GuardsAllOfIt() {
    var text = Emit(Module(Store([new IrStore(R(_a), Saturated(R(_x)), C(IrType.U32, 9)), new IrStore(R(_a), I(0), C(IrType.U32, 1))])));
    Assert.That(text, Does.Contain("a[int(x)] = 9").And.Not.Contain("_ply_f2i_sat"));
  }

  [Test]
  public void AnIndexWrittenBehindItsGuard_KeepsItsForm() {
    Assert.That(Emit(Module(ChangedIndex())), Does.Contain("a[_ply_index(_ply_f2i_sat(x, -2147483648, 2147483647))] = 9"));
    Assert.That(Emit(Module(ValueChangesIndex())), Does.Contain(" = _ply_f2i_sat(x, -2147483648, 2147483647)"));
    var tested = Bin(IrBinaryOp.LogicalAnd, Guard(_a, _x), Bin(IrBinaryOp.Equal, new IrBind(_x, F(-1)), F(-1)));
    Assert.That(Emit(Module(Over("f", new IrReturn(Read(tested))))), Does.Contain("a[_ply_index(_ply_f2i_sat(x"));
  }

  [Test]
  public void ALambdaBehindAGuard_KeepsItsForm() {
    var type = IrType.Function(IrType.U32);
    var lambda = new IrLambda(type, [_a, _x], [], [], Block(new IrReturn(new IrArrayLoad(R(_a), Saturated(R(_x))))));
    var held = L("g", type);
    var text = Emit(Module(Function("f", IrType.Void, [_a, _x], new IrIf(Guard(_a, _x), Block(new IrDeclare(held, lambda)), null))));
    Assert.That(text, Does.Contain("_ply_f2i_sat(x").And.Not.Contain("a[int(x)]"));
  }

  [Test]
  public void AnotherCondition_IsNoGuard() {
    IrExpr Wide(IrExpr value) => new IrConvert(IrType.U32, value, IrConversion.Wrap);
    IrExpr Same(IrLocal of) => Bin(IrBinaryOp.Equal, new IrConvert(IrType.F64, Saturated(R(of)), IrConversion.Wrap), R(of));
    IrExpr Fits(IrExpr length, IrExpr index) => Bin(IrBinaryOp.Greater, Wide(length), Wide(index));
    var length = new IrArrayLength(R(_a));
    IrExpr[] others = [
      Bin(IrBinaryOp.LogicalAnd, Fits(length, Saturated(R(_x))), Same(_y)),
      Bin(IrBinaryOp.LogicalAnd, Fits(length, Saturated(new IrBind(_y, R(_x)))), Same(_x)),
      Bin(IrBinaryOp.LogicalAnd, Fits(R(_i), Saturated(R(_x))), Same(_x)),
      Bin(IrBinaryOp.LogicalAnd, Fits(length, R(_i)), Same(_x)),
      Bin(IrBinaryOp.LogicalOr, Fits(length, Saturated(R(_x))), Same(_x)),
      Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Greater, new IrConvert(IrType.U64, length, IrConversion.Wrap), new IrConvert(IrType.U64, Saturated(R(_x)), IrConversion.Wrap)), Same(_x)),
      Fits(length, Saturated(R(_x)))
    ];
    foreach (var other in others) {
      var text = Emit(Module(Function("f", IrType.U32, [_a, _x, _y, _i], new IrReturn(Read(other)))));
      Assert.That(text, Does.Contain("a[_ply_index(_ply_f2i_sat(x").And.Not.Contain("int(x)"), text);
    }
  }

  [Test]
  public void AGuardOverAListOrAView_MeasuresItsLength() {
    var items = L("items", IrType.List(IrType.U32));
    var view = L("view", IrType.Span(IrType.U32));
    IrExpr Inside(IrExpr length) => Bin(IrBinaryOp.LogicalAnd,
      Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, length, IrConversion.Wrap), new IrConvert(IrType.U32, Saturated(R(_x)), IrConversion.Wrap)),
      Bin(IrBinaryOp.Equal, new IrConvert(IrType.F64, Saturated(R(_x)), IrConversion.Wrap), R(_x)));
    var counted = Emit(Module(Function("f", IrType.Bool, [items, _x], new IrReturn(Inside(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(items)]))))));
    Assert.That(counted, Does.Contain("return len(items) > x >= 0.0 and x == int(x)"));
    var viewed = Emit(Module(Function("f", IrType.Bool, [view, _x], new IrReturn(Inside(new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [R(view)]))))));
    Assert.That(viewed, Does.Contain("return len(view) > x >= 0.0 and x == int(x)"));
  }

  [Test]
  public void AnIntegerIndex_KeepsItsForm() {
    var text = Emit(Module(Function("f", IrType.U32, [_i], Made(_a), new IrReturn(new IrArrayLoad(R(_a), R(_i))))));
    Assert.That(text, Does.Contain("a[_ply_index(i)]"));
    Assert.That(text, Does.Not.Contain("_ply_f2i_index"));
  }

  [Test]
  public void ASaturatedIndexOutsideAGuard_KeepsItsForm() {
    var text = Emit(Module(Function("f", IrType.U32, [_x], Made(_a), new IrReturn(new IrArrayLoad(R(_a), Saturated(R(_x)))))));
    Assert.That(text, Does.Contain("a[_ply_index(_ply_f2i_sat(x"));
  }

  private static readonly double[] Indices = [0.0, -0.0, 1.0, 2.0, 3.0, 4.0, 2.5, -0.5, -1.0, double.NaN, double.PositiveInfinity, double.NegativeInfinity,
    2147483647.0, 2147483648.0, -2147483648.0, -2147483649.0];

  private static string Literal(double value)
    => double.IsNaN(value) ? "math.nan" : double.IsPositiveInfinity(value) ? "math.inf" : double.IsNegativeInfinity(value) ? "-math.inf"
      : value == 0 && double.IsNegative(value) ? "-0.0" : value.ToString("R", CultureInfo.InvariantCulture) + (value % 1 == 0 ? ".0" : "");

  private static string Shown(double value) => Literal(value).Replace("math.", "", StringComparison.Ordinal);

  private static string Interpreted(IrModule module, string function, double index) {
    try {
      return Convert.ToInt64(IrInterpreter.Call(module, function, [index])).ToString(CultureInfo.InvariantCulture);
    } catch (IrTrapException trap) {
      return trap.Trap == IrTrap.IndexOutOfRange ? "bounds" : "overflow";
    }
  }

  [TestCase("3.14")]
  [TestCase("3.8")]
  [Category("EndToEnd")]
  public void EveryIndex_GivesWhatTheInterpreterGives(string version) {
    var module = Everything();
    var names = PythonEmitter.FunctionNames(module);
    var script = Emit(module, version) + $$"""


      import math
      for function in ({{string.Join(", ", module.Functions.Select(function => names[function.Name]))}}):
          for index in [{{string.Join(", ", Indices.Select(Literal))}}]:
              try:
                  print(function.__name__, index, function(index))
              except OverflowError:
                  print(function.__name__, index, "overflow")
              except IndexError:
                  print(function.__name__, index, "bounds")
      """;
    var start = new ProcessStartInfo("python3", ["-I", "-c", script]) { RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error.Result + "\n" + script);
    var expected = module.Functions.SelectMany(function => Indices.Select(index => $"{names[function.Name]} {Shown(index)} {Interpreted(module, function.Name, index)}"));
    Assert.That(output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Is.EqualTo(expected), script);
  }

}
