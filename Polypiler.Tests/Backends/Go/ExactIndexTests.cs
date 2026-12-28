using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The conversions of a float a test proves to be an index (#3152). The packages are built and run in
/// <c>tests/features/lang/go/be-go-exact-indexes.feature</c> and by <c>GoExactIndexTests</c> of the Go layer.
/// </summary>
[TestFixture]
public sealed class ExactIndexTests {

  private const string Clamped = "plyFloatToInt32Sat(";
  private const string Checked = "plyFloatToInt32Checked(";

  private static readonly IrLocal _a = L("a", IrType.Array(IrType.I32));
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _y = L("y", IrType.F64);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _s = L("s", IrType.I32);

  private static IrConvert Clamp(IrExpr value) => new(IrType.I32, value, IrConversion.Saturate);

  private static IrConvert Trap(IrExpr value) => new(IrType.I32, value, IrConversion.Trap);

  private static IrArrayLoad Read(IrExpr index) => new(R(_a), index);

  /// <summary>The test the JavaScript frontend writes in front of a read: <c>length &gt; u32(sat(index)) &amp;&amp; f64(sat(index)) == index</c>.</summary>
  private static IrBinary Test(IrExpr index) => Bin(IrBinaryOp.LogicalAnd,
    Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, new IrArrayLength(R(_a))), new IrConvert(IrType.U32, Clamp(index))),
    Bin(IrBinaryOp.Equal, new IrConvert(IrType.F64, Clamp(index)), index));

  private static IrStmt Mix(IrExpr value) => new IrAssign(_s, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(_s), I(3)), value));

  private static IrIf Tested(params IrStmt[] then) => new(Test(R(_x)), Block(then), null);

  private static IrModule Module(params IrStmt[] body)
    => new("M", [Function("f", IrType.I32, [_a, _x, _y, _n], [new IrDeclare(_s, I(0)), .. body, new IrReturn(R(_s))])]);

  /// <summary>The text of the function, the module well typed.</summary>
  private static string Written(params IrStmt[] body) {
    var module = Module(body);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var text = Emit(module);
    var from = text.IndexOf("func F(", System.StringComparison.Ordinal);
    return text[from..(text.IndexOf("\n}", from, System.StringComparison.Ordinal) + 2)];
  }

  private static int Count(string text, string part) => Regex.Count(text, Regex.Escape(part));

  /// <summary>The test itself is always exact: what else is written with a helper is the read.</summary>
  private static void Unproven(string text, string why) => Assert.That((Count(text, "uint32(int32("), Count(text, Clamped)), Is.EqualTo((1, 1)), $"{why}\n{text}");

  private static void Proven(string text, string why) => Assert.That((Count(text, Clamped), Count(text, Checked)), Is.EqualTo((0, 0)), $"{why}\n{text}");

  [Test]
  public void ATestAndItsRead_AreConvertedByGo() {
    var text = Written(Tested(Mix(Read(Clamp(R(_x))))));
    Assert.That(text, Does.Contain("if uint32(len(a)) > uint32(int32(x)) && float64(int32(x)) == x {").And.Contain("a[int32(x)]"));
    Proven(text, "if");
  }

  [Test]
  public void EveryFormOfAChoice_KnowsItsTest() => Assert.Multiple(() => {
    Proven(Written(Mix(new IrConditional(Test(R(_x)), Read(Clamp(R(_x))), I(0)))), "? :");
    Proven(Written(Tested(new IrStore(R(_a), Clamp(R(_x)), I(7)))), "a write");
    Proven(Written(new IrIf(Bin(IrBinaryOp.LogicalAnd, Test(R(_x)), Bin(IrBinaryOp.Equal, Read(Clamp(R(_x))), I(1))), Block(Mix(I(1))), null)), "the right of &&");
    Proven(Written(new IrIf(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(_n), I(5)), Test(R(_x))), Block(Mix(Read(Clamp(R(_x))))), null)), "one part of a condition");
    Proven(Written(Tested(Mix(Read(Trap(R(_x)))))), "a conversion that traps");
    Proven(Written(Tested(new IrIf(Bin(IrBinaryOp.Less, R(_n), I(5)), Block(Mix(I(1))), Block(Block(Mix(Read(Clamp(R(_x))))))))), "a block inside");
    Proven(Written(Tested(new IrWhile(Bin(IrBinaryOp.Less, R(_s), I(5)), Block(Mix(Read(Clamp(R(_x)))))))), "a loop that leaves it alone");
    Proven(Written(Mix(new IrConditional(Test(R(_x)), new IrBlockValue(Block(Mix(I(1))), Read(Clamp(R(_x)))), I(0)))), "a block value");
  });

  [Test]
  public void AnIndexOfSeveralVariables_IsKnownAsAWhole() {
    var index = Bin(IrBinaryOp.Add, R(_x), Bin(IrBinaryOp.Multiply, F64(0.5), new IrConvert(IrType.F64, R(_n))));
    var other = Bin(IrBinaryOp.Add, R(_x), F64(1));
    IrStmt Behind(params IrStmt[] then) => new IrIf(Test(index), Block(then), null);
    Assert.Multiple(() => {
      Proven(Written(Behind(Mix(Read(Clamp(index))))), "the same");
      Unproven(Written(Behind(Mix(Read(Clamp(other))))), "another");
      Unproven(Written(Behind(new IrAssign(_n, I(1)), Mix(Read(Clamp(index))))), "one of its variables written");
      Proven(Written(Behind(new IrAssign(_y, F64(1)), Mix(Read(Clamp(index))))), "another variable written");
    });
  }

  /// <summary>Behind a write of the variable nothing is known of it.</summary>
  [Test]
  public void AWriteOfTheVariable_EndsIt() {
    var write = new IrAssign(_x, R(_y));
    var read = Mix(Read(Clamp(R(_x))));
    var step = new IrStep(R(_x), true, true, false);
    var less = Bin(IrBinaryOp.Less, R(_s), I(5));
    Assert.Multiple(() => {
      Unproven(Written(Tested(write, read)), "an assignment");
      Unproven(Written(Tested(Block(write), read)), "in a block");
      Unproven(Written(Tested(new IrIf(less, Block(write), null), read)), "in a branch");
      Unproven(Written(Tested(new IrIf(less, Block(), Block(write, read)))), "in front of it in a branch");
      Unproven(Written(Tested(new IrWhile(less, Block(read, write)))), "behind it in a loop");
      Unproven(Written(Tested(new IrFor(less, Block(read), Block(write)))), "in the step of a loop");
      Unproven(Written(Tested(new IrTry(Block(write), [new IrCatch(IrExceptionClass.Exception, null, null, Block(read))], null))), "in a try");
      Unproven(Written(Tested(new IrSwitch(R(_n), [new IrSwitchSection([1], false, Block(write, new IrBreak())), new IrSwitchSection([], true, Block(read, new IrBreak()))]))), "in a switch");
      Unproven(Written(Tested(new IrExprStmt(step), read)), "a step");
      Unproven(Written(Tested(Mix(Bin(IrBinaryOp.Add, Trap(Bin(IrBinaryOp.Multiply, step, F64(0))), Read(Clamp(R(_x))))))).Replace(Checked, "", System.StringComparison.Ordinal), "a step in the statement");
      Unproven(Written(Tested(Mix(new IrBlockValue(Block(write), Read(Clamp(R(_x))))))), "a block value");
      Unproven(Written(Tested(Mix(Bin(IrBinaryOp.Add, new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [new IrBind(_x, F64(1))]), Read(Clamp(R(_x))))))), "an assignment in the statement");
      Unproven(Written(Mix(new IrConditional(Test(R(_x)), new IrBlockValue(Block(write), Read(Clamp(R(_x)))), I(0)))), "in the chosen value");
    });
  }

  /// <summary>An assignment reads what it reads before it writes.</summary>
  [Test]
  public void TheStatementThatWrites_StillKnowsIt() {
    var move = new IrAssign(_x, new IrConvert(IrType.F64, Read(Clamp(R(_x)))));
    var text = Written(Tested(move));
    Proven(text, "x = a[x]");
    Unproven(Written(Tested(move, Mix(Read(Clamp(R(_x)))))), "behind it");
  }

  [Test]
  public void WhereNoTestHolds_TheHelperStays() => Assert.Multiple(() => {
    var read = Read(Clamp(R(_x)));
    Unproven(Written(new IrIf(Test(R(_x)), Block(Mix(I(1))), Block(Mix(read)))), "the other branch");
    Unproven(Written(Tested(Mix(I(1))), Mix(read)), "behind the if");
    Unproven(Written(new IrIf(Bin(IrBinaryOp.LogicalOr, Test(R(_x)), Bin(IrBinaryOp.Less, R(_n), I(5))), Block(Mix(read)), null)), "||");
    Unproven(Written(new IrWhile(Test(R(_x)), Block(Mix(read)))), "the condition of a loop");
    Unproven(Written(Mix(new IrConditional(Test(R(_x)), I(0), read))), "the other value");
    Unproven(Written(Tested(Mix(Read(Clamp(R(_y)))))), "another variable");
    // One node in two places is two reads (#3941): the one behind the test is exact, the other keeps the helper.
    var both = Written(Tested(Mix(read)), Mix(read));
    Assert.That((Count(both, "a[int32(x)]"), Count(both, "a[" + Clamped)), Is.EqualTo((1, 1)), $"one node in both places\n{both}");
  });

  [Test]
  public void AVariableAClosureCaptures_IsNeverKnown() {
    var type = IrType.Function(IrType.F64);
    var made = L("g", type);
    var closure = new IrLambda(type, [_x], [], [], Block(new IrReturn(R(_x))));
    var text = Written(new IrDeclare(made, closure), Mix(Trap(new IrInvoke(IrType.F64, R(made), []))), Tested(Mix(Read(Clamp(R(_x))))));
    Assert.That(Count(text, Clamped), Is.EqualTo(1), text);

    // Nor does the body of a closure know what held where it was made.
    var number = L("m", IrType.I32);
    var reader = IrType.Function(IrType.I32, IrType.F64);
    var own = L("z", IrType.F64);
    var inner = new IrLambda(reader, [_a], [own], [], Block(new IrReturn(new IrConditional(Test(R(own)), Read(Clamp(R(own))), I(0)))));
    Proven(Written(new IrDeclare(L("h", reader), inner), new IrDeclare(number, new IrInvoke(IrType.I32, R(L("h", reader)), [R(_x)])), Mix(R(number))), "a test inside a closure");
  }

  /// <summary>Only what the test asks: its length may be anything, its two indexes are one, saturated to an i32.</summary>
  [Test]
  public void AnotherCondition_ProvesNothing() {
    IrIf If(IrExpr length, IrExpr first, IrExpr second, IrExpr number) => new(Bin(IrBinaryOp.LogicalAnd,
      Bin(IrBinaryOp.Greater, length, new IrConvert(IrType.U32, first)), Bin(IrBinaryOp.Equal, new IrConvert(IrType.F64, second), number)), Block(Mix(Read(Clamp(R(_x))))), null);
    var length = new IrConvert(IrType.U32, new IrArrayLength(R(_a)));
    var x = Clamp(R(_x));
    Assert.Multiple(() => {
      Proven(Written(If(C(IrType.U32, 4), x, x, R(_x))), "any length");
      Assert.That(Count(Written(If(length, Clamp(R(_y)), x, R(_x))), Clamped), Is.EqualTo(3), "another index below");
      Assert.That(Count(Written(If(length, x, x, R(_y))), Clamped), Is.EqualTo(3), "equal to another number");
      Assert.That(Count(Written(If(length, x, R(_n), R(_x))), Clamped), Is.EqualTo(2), "an integer compared");
      Assert.That(Written(If(length, Trap(R(_x)), Trap(R(_x)), R(_x))), Does.Contain(Checked).And.Contain(Clamped), "a conversion that traps");
    });
  }

  /// <summary>The test as it is where the index is computed in it: <c>length &gt; u32(sat(t = x)) &amp;&amp; f64(sat(t)) == t</c>.</summary>
  private static IrBinary Bound(IrLocal local, IrExpr value) => Bin(IrBinaryOp.LogicalAnd,
    Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, new IrArrayLength(R(_a))), new IrConvert(IrType.U32, Clamp(new IrBind(local, value)))),
    Bin(IrBinaryOp.Equal, new IrConvert(IrType.F64, Clamp(R(local))), R(local)));

  [Test]
  public void AnIndexTheTestComputes_IsKnown() {
    var index = L("t", IrType.F64);
    var set = new IrDeclare(index, null);
    var value = Bin(IrBinaryOp.Multiply, R(_x), F64(0.5));
    var read = Read(Clamp(R(index)));
    var text = Written(set, new IrIf(Bound(index, value), Block(Mix(read)), null));
    Assert.Multiple(() => {
      Proven(text, "if");
      Assert.That(text, Does.Contain("t := x * 0.5\n").And.Contain("float64(int32(t)) == t").And.Contain("a[int32(t)]"));
      Proven(Written(set, Mix(new IrConditional(Bound(index, value), read, I(0)))), "? :");
      Unproven(Written(set, new IrIf(Bound(index, value), Block(new IrAssign(index, F64(1)), Mix(read)), null)), "written behind the test");
      Unproven(Written(set, Mix(new IrConditional(Bound(index, value), new IrBlockValue(Block(new IrAssign(index, F64(1))), read), I(0)))), "written again in the statement");
      Unproven(Written(set, new IrIf(Bin(IrBinaryOp.LogicalAnd, Bound(index, value), Bin(IrBinaryOp.Less, new IrBind(index, R(_y)), F64(9))), Block(Mix(read)), null)), "computed again in the condition");
      Assert.That(Count(Written(set, new IrDeclare(L("u", IrType.F64), null), new IrIf(Bin(IrBinaryOp.LogicalAnd, Bound(L("u", IrType.F64), value).Left, Bound(index, value).Right), Block(Mix(R(_n))), null)), Clamped), Is.EqualTo(2), "another variable compared");
    });
  }

  private static IrConvert Wide(IrExpr value) => new(IrType.I64, value);

  /// <summary>A test O0030 made an integer on one side: <c>length &gt; u32(sat(index)) &amp;&amp; i64(sat(index)) == whole</c>.</summary>
  private static IrBinary Whole(IrExpr first, IrExpr index, IrExpr whole) => Bin(IrBinaryOp.LogicalAnd,
    Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, new IrArrayLength(R(_a))), new IrConvert(IrType.U32, Clamp(first))),
    Bin(IrBinaryOp.Equal, Wide(Clamp(index)), whole));

  /// <summary>Where the index is a sum of integers it is not made a float at all.</summary>
  [Test]
  public void AnIndexOfIntegers_IsTheInteger() {
    var wide = L("w", IrType.I64);
    var number = new IrConvert(IrType.F64, R(_n));
    var before = Bin(IrBinaryOp.Subtract, number, F64(1));
    var both = Bin(IrBinaryOp.Add, before, number);
    string Tests(IrExpr index, IrExpr whole) => Written(new IrDeclare(wide, C(IrType.I64, 5000000000)), new IrIf(Whole(index, index, whole), Block(Mix(Read(Clamp(index)))), null));
    Assert.Multiple(() => {
      var less = Tests(before, Bin(IrBinaryOp.Subtract, Wide(R(_n)), C(IrType.I64, 1)));
      Assert.That(less, Does.Contain("if uint32(len(a)) > uint32(n-1) && int64(n-1) == int64(n)-1 {").And.Contain("a[n-1]").And.Not.Contain("float64("));
      Assert.That(Tests(both, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Subtract, Wide(R(_n)), C(IrType.I64, 1)), Wide(R(_n)))), Does.Contain("a[n-1+n]").And.Not.Contain("float64("));
      Assert.That(Tests(new IrConvert(IrType.F64, R(wide)), R(wide)), Does.Contain("uint32(int32(w)) && int64(int32(w)) == w").And.Contain("a[int32(w)]").And.Not.Contain("float64("));
      // Doubles skip integers where a product, or a sum with 64 bits, may get; another integer is another index.
      foreach (var (index, whole, why) in new (IrExpr, IrExpr, string)[] {
        (Bin(IrBinaryOp.Multiply, number, number), Bin(IrBinaryOp.Multiply, Wide(R(_n)), Wide(R(_n))), "a product"),
        (Bin(IrBinaryOp.Add, new IrConvert(IrType.F64, R(wide)), F64(1)), Bin(IrBinaryOp.Add, R(wide), C(IrType.I64, 1)), "64 bits in a sum"),
        (Bin(IrBinaryOp.Add, number, F64(0.5)), Wide(R(_n)), "a fraction"),
        (before, Wide(R(_n)), "another integer"),
        (Bin(IrBinaryOp.Add, number, R(_x)), Wide(R(_n)), "a float in it")
      })
        Assert.That(Count(Tests(index, whole), Clamped), Is.EqualTo(3), why);
    });
  }

  [Test]
  public void AnIntegerTheTestComputes_IsTheInteger() {
    var wide = L("w", IrType.I64);
    var bound = new IrConvert(IrType.F64, new IrBind(wide, Bin(IrBinaryOp.Multiply, Wide(R(_n)), Wide(R(_n)))));
    var index = new IrConvert(IrType.F64, R(wide));
    var text = Written(new IrDeclare(wide, null), new IrIf(Whole(bound, index, R(wide)), Block(Mix(Read(Clamp(index)))), null));
    Assert.That(text, Does.Contain("w := int64(n) * int64(n)\n").And.Contain("uint32(int32(w)) && int64(int32(w)) == w").And.Contain("a[int32(w)]").And.Not.Contain("float64("));
  }

  /// <summary>The length is computed before anything is compared: a conversion in it is not proven.</summary>
  [Test]
  public void AConversionInTheLength_IsNotKnown() {
    var length = new IrConvert(IrType.U32, Read(Clamp(R(_x))));
    var test = Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Greater, length, new IrConvert(IrType.U32, Clamp(R(_x)))), Bin(IrBinaryOp.Equal, new IrConvert(IrType.F64, Clamp(R(_x))), R(_x)));
    Assert.That(Written(new IrIf(test, Block(Mix(I(1))), null)), Does.Contain("a[plyFloatToInt32Sat(x)]) > uint32(int32(x)) && float64(int32(x)) == x"));
  }

  /// <summary>A field or the result of a call may be another one at the read.</summary>
  [Test]
  public void AnIndexThatIsRead_IsNotKnown() {
    var numbers = L("d", IrType.Array(IrType.F64));
    var element = new IrArrayLoad(R(numbers), I(0));
    var module = new IrModule("M", [Function("f", IrType.I32, [_a, numbers], new IrIf(Test(element), Block(new IrReturn(Read(Clamp(element)))), null), new IrReturn(I(0)))]);
    var constant = new IrModule("M", [Function("f", IrType.I32, [_a], new IrIf(Test(F64(1)), Block(new IrReturn(Read(Clamp(F64(1))))), null), new IrReturn(I(0)))]);
    Assert.Multiple(() => {
      Assert.That(Emit(module), Does.Contain(Clamped).And.Not.Contain("a[int32("));
      Assert.That(Emit(constant), Does.Not.Contain("int32(1.0)"), "Go refuses the conversion of a constant with a fraction");
    });
  }

  /// <summary>To another type the number need not fit; an i32 below a length does.</summary>
  [Test]
  public void AConversionToAnotherType_KeepsItsHelper()
    => Assert.That(Written(Tested(Mix(new IrConvert(IrType.I32, new IrConvert(IrType.U8, R(_x), IrConversion.Saturate))))), Does.Contain("plyFloatToUint8Sat(x)"));

  /// <summary>What an operand in front of the index reads needs no temporary: the conversion calls nothing.</summary>
  [Test]
  public void AProvenConversion_IsNoCall() {
    var rows = L("rows", IrType.Array(IrType.Array(IrType.I32)));
    var row = new IrArrayLoad(R(rows), I(1));
    var module = new IrModule("M", [Function("f", IrType.I32, [rows, _a, _x], new IrIf(Test(R(_x)), Block(new IrReturn(new IrArrayLoad(row, Clamp(R(_x))))), null), new IrReturn(I(0)))]);
    Assert.That(Emit(module), Does.Contain("return rows[1][int32(x)]"));
  }

}
