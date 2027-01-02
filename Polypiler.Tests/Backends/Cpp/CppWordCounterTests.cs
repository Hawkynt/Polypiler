using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>What the counters of loops can be, and with them the counts of shifts (#3748), in the shapes every frontend makes.</summary>
[TestFixture]
public sealed class CppWordCounterTests {

  private static readonly IrType[] _types = [IrType.I8, IrType.U8, IrType.I32, IrType.U32, IrType.I64, IrType.F64];

  private static IrConst F(double value) => new(IrType.F64, BitConverter.DoubleToInt64Bits(value));

  private static IrExpr N(IrType type, long value) => type == IrType.F64 ? F(value) : C(type, value);

  /// <summary>What a loop says of its counter <c>i</c>, stepped by an amount after each pass.</summary>
  private static (long, long, long)? Of(IrType type, BigInteger start, long step, Func<IrLocal, IrExpr> condition, bool up = true, Func<IrLocal, IrStmt[]>? body = null) {
    var i = L("i", type);
    var loop = new IrFor(condition(i), new IrBlock(body?.Invoke(i) ?? []), new IrBlock([new IrAssign(i, Bin(up ? IrBinaryOp.Add : IrBinaryOp.Subtract, R(i), N(type, step)))]));
    return new CppWordCounters(_ => false).Of(loop, i, start);
  }

  /// <summary>The type of a counter decides whether it wraps around before the end.</summary>
  [Test]
  public void ACounter_IsKnownInATypeThatHoldsIt([ValueSource(nameof(_types))] IrType type, [Values] bool up) {
    var known = type == IrType.F64 || type.Bits >= 32 && (up || type.IsSigned);
    var range = Of(type, up ? 0 : 7, 1, i => up ? Bin(IrBinaryOp.Less, R(i), N(type, 8)) : Bin(IrBinaryOp.GreaterOrEqual, R(i), N(type, 0)), up);
    Assert.That(range, Is.EqualTo(known ? (0L, 7L, 8L) : ((long, long, long)?)null));
  }

  /// <summary>The start and the step are bounded, and the last number is one the steps reach.</summary>
  [TestCase(0, 3, 8, "0..6 in 3")]
  [TestCase(0, 64, 8, "0..0 in 1")]
  [TestCase(0, 65, 8, "")]
  [TestCase(0, 0, 8, "")]
  [TestCase(9, 1, 8, "9..9 in 1")]
  [TestCase((1 << 30) - 1, 1, 8, "1073741823..1073741823 in 1")]
  [TestCase(1 << 30, 1, 8, "")]
  [TestCase(-(1 << 30), 1, 8, "")]
  public void AStart_AndAStep_AreBounded(int start, int step, int end, string expected)
    => Assert.That(Of(IrType.I32, start, step, i => Bin(IrBinaryOp.Less, R(i), I(end))) is var (least, most, passes) ? $"{least}..{most} in {passes}" : "", Is.EqualTo(expected));

  private static IrExpr Limit(string end, IrType type) {
    var n = R(L("n", type));
    IrExpr Min(IrExpr left, IrExpr right) => new IrIntrinsic(IrIntrinsicOp.Min, left.Type, [left, right]);
    return end switch {
      "min(8, n)" => Min(I(8), n),
      "min(n, 8)" => Min(n, I(8)),
      "min(9, 8)" => Min(I(9), I(8)),
      "min(n, n)" => Min(n, n),
      "(i32)8" => new IrConvert(IrType.I32, C(IrType.U8, 8), IrConversion.Wrap),
      "(i32)8L" => new IrConvert(IrType.I32, new IrBigConst(8), IrConversion.Trap),
      _ => n
    };
  }

  /// <summary>An end is a constant or the smaller of one and anything.</summary>
  [TestCase("min(8, n)", 7L)]
  [TestCase("min(n, 8)", 7L)]
  [TestCase("min(9, 8)", 7L)]
  [TestCase("min(n, n)", null)]
  [TestCase("(i32)8", 7L)]
  [TestCase("(i32)8L", 7L)]
  [TestCase("n", null)]
  public void AnEnd_IsAtMostAConstant(string end, long? most)
    => Assert.That(Of(IrType.I32, 0, 1, i => Bin(IrBinaryOp.Less, R(i), Limit(end, IrType.I32)))?.Item2, Is.EqualTo(most));

  /// <summary>An end behind a conversion that may wrap around can be above what was converted.</summary>
  [Test]
  public void AnEndBehindAConversion_IsKnownWhereItKeepsItsOrder() {
    long? Behind(IrType from, IrType to, IrConversion contract) => Of(IrType.I64, 0, 1, i
      => Bin(IrBinaryOp.LessOrEqual, R(i), new IrConvert(to, new IrIntrinsic(IrIntrinsicOp.Min, from, [N(from, 7), R(L("n", from))]), contract)))?.Item2;
    Assert.Multiple(() => {
      Assert.That(Behind(IrType.I32, IrType.I64, IrConversion.Wrap), Is.EqualTo(7), "wider");
      Assert.That(Behind(IrType.U32, IrType.I64, IrConversion.Wrap), Is.EqualTo(7), "wider, from a type without a sign");
      Assert.That(Behind(IrType.I64, IrType.I64, IrConversion.Wrap), Is.EqualTo(7), "as wide");
      Assert.That(Behind(IrType.U64, IrType.I64, IrConversion.Wrap), Is.Null, "as wide, from a type without a sign");
      Assert.That(Behind(IrType.I64, IrType.I32, IrConversion.Wrap), Is.Null, "narrower");
      Assert.That(Behind(IrType.I32, IrType.U64, IrConversion.Wrap), Is.Null, "to a type without a sign");
      Assert.That(Behind(IrType.F64, IrType.I64, IrConversion.Wrap), Is.Null, "a double that wraps around");
      Assert.That(Behind(IrType.I64, IrType.I32, IrConversion.Trap), Is.EqualTo(7), "checked");
      Assert.That(Behind(IrType.I32, IrType.F64, IrConversion.Wrap), Is.EqualTo(7), "to a double");
    });
  }

  /// <summary>The counter may be compared in another type that holds what it is, and by any comparison that points at the end.</summary>
  [Test]
  public void ACondition_NamesTheCounterAndTheEnd() {
    IrExpr In(IrType type, IrLocal i) => new IrConvert(type, R(i), IrConversion.Wrap);
    long? Up(IrType type, Func<IrLocal, IrExpr> condition) => Of(type, 0, 1, condition)?.Item2;
    long? Down(Func<IrLocal, IrExpr> condition) => Of(IrType.I32, 7, 1, condition, false)?.Item1;
    Assert.Multiple(() => {
      Assert.That(Up(IrType.I32, i => Bin(IrBinaryOp.Less, In(IrType.I64, i), C(IrType.I64, 8))), Is.EqualTo(7), "wider");
      Assert.That(Up(IrType.I32, i => Bin(IrBinaryOp.Less, In(IrType.F64, i), F(8))), Is.EqualTo(7), "a double");
      Assert.That(Up(IrType.I64, i => Bin(IrBinaryOp.Less, In(IrType.I32, i), I(8))), Is.Null, "narrower");
      Assert.That(Up(IrType.I32, i => Bin(IrBinaryOp.Less, In(IrType.U32, i), C(IrType.U32, 8))), Is.Null, "without a sign");
      Assert.That(Up(IrType.F64, i => Bin(IrBinaryOp.Less, In(IrType.I32, i), I(8))), Is.Null, "a double that wraps around");
      Assert.That(Up(IrType.I32, _ => Bin(IrBinaryOp.Less, R(L("k", IrType.I32)), I(8))), Is.Null, "another variable");
      Assert.That(Up(IrType.I32, i => Bin(IrBinaryOp.Less, In(IrType.I64, L("k", IrType.I32)), C(IrType.I64, 8))), Is.Null, "another variable, wider");
      Assert.That(Up(IrType.I32, i => Bin(IrBinaryOp.Greater, R(i), I(8))), Is.Null, "away from the end");
      Assert.That(Up(IrType.I32, i => Bin(IrBinaryOp.NotEqual, R(i), I(8))), Is.Null, "no order");
      Assert.That(Up(IrType.I32, _ => new IrConst(IrType.Bool, 1)), Is.Null, "no comparison");
      Assert.That(Down(i => Bin(IrBinaryOp.Greater, R(i), I(0))), Is.EqualTo(1), "down, above");
      Assert.That(Down(i => Bin(IrBinaryOp.GreaterOrEqual, R(i), I(0))), Is.EqualTo(0), "down");
      Assert.That(Down(i => Bin(IrBinaryOp.GreaterOrEqual, R(i), R(L("n", IrType.I32)))), Is.Null, "down to anything");
      Assert.That(Down(i => Bin(IrBinaryOp.Less, R(i), I(8))), Is.Null, "down, away from the end");
      Assert.That(Down(_ => Bin(IrBinaryOp.Greater, R(L("k", IrType.I32)), I(0))), Is.Null, "down, another variable");
    });
  }

  /// <summary>Of two conditions the nearer end counts, and one that says nothing takes nothing away.</summary>
  [Test]
  public void TwoConditions_EndAtTheNearerOne() {
    var free = Bin(IrBinaryOp.Less, R(L("k", IrType.I32)), I(3));
    IrExpr Both(IrExpr left, IrExpr right) => Bin(IrBinaryOp.LogicalAnd, left, right);
    IrExpr To(IrLocal i, IrBinaryOp op, long end) => Bin(op, R(i), I(end));
    Assert.Multiple(() => {
      Assert.That(Of(IrType.I32, 0, 1, i => Both(To(i, IrBinaryOp.Less, 9), To(i, IrBinaryOp.Less, 5)))?.Item2, Is.EqualTo(4));
      Assert.That(Of(IrType.I32, 9, 1, i => Both(To(i, IrBinaryOp.Greater, 1), To(i, IrBinaryOp.Greater, 5)), false)?.Item1, Is.EqualTo(6));
      Assert.That(Of(IrType.I32, 0, 1, i => Both(free, To(i, IrBinaryOp.Less, 5)))?.Item2, Is.EqualTo(4));
      Assert.That(Of(IrType.I32, 0, 1, i => Both(To(i, IrBinaryOp.Less, 5), free))?.Item2, Is.EqualTo(4));
      Assert.That(Of(IrType.I32, 0, 1, _ => Both(free, free)), Is.Null);
    });
  }

  /// <summary>A counter that the body writes too, or whose step is none, is not known.</summary>
  [Test]
  public void ACounterSomethingElseWrites_IsNotKnown() {
    Assert.That(Of(IrType.I32, 0, 1, i => Bin(IrBinaryOp.Less, R(i), I(8)), body: i => [new IrAssign(i, I(0))]), Is.Null);
    var i = L("i", IrType.I32);
    foreach (var step in new IrStmt[] { new IrAssign(i, I(3)), new IrAssign(i, Bin(IrBinaryOp.Add, R(i), R(L("n", IrType.I32)))) })
      Assert.That(new CppWordCounters(_ => false).Of(new IrFor(Bin(IrBinaryOp.Less, R(i), I(8)), new IrBlock([]), new IrBlock([step])), i, 0), Is.Null);
  }

  private static long? Most(Func<IrLocal, IrExpr> count, long least, long most, IrType? type = null) {
    var i = L("i", type ?? IrType.I32);
    var counters = new CppWordCounters(call => call.Function == "same");
    counters.Enter(i, (least, most));
    var shift = new IrBinary(IrBinaryOp.ShiftLeft, new IrBigConst(1), count(i));
    counters.Note(shift);
    return counters.MostOf(shift.Right);
  }

  /// <summary>A count is computed on the ends of what its operands can be.</summary>
  [Test]
  public void ACount_IsComputedOfTheCounter() {
    var n = R(L("n", IrType.I32));
    IrExpr Times(IrLocal i, long by) => Bin(IrBinaryOp.Multiply, R(i), I(by));
    Assert.Multiple(() => {
      Assert.That(Most(i => R(i), 0, 7), Is.EqualTo(7));
      Assert.That(Most(i => R(i), -1, 7), Is.Null, "below zero");
      Assert.That(Most(i => Times(i, 8), 0, 7), Is.EqualTo(56));
      Assert.That(Most(i => Times(i, -8), 0, 7), Is.Null, "a factor below zero");
      Assert.That(Most(i => Times(i, 8), -7, 7), Is.Null, "a counter below zero");
      Assert.That(Most(i => Times(i, 1 << 29), 0, 2), Is.Null, "beyond the limit");
      Assert.That(Most(i => Bin(IrBinaryOp.Multiply, R(i), n), 0, 7), Is.Null, "a factor nobody knows");
      Assert.That(Most(i => Bin(IrBinaryOp.MultiplyChecked, R(i), I(8)), 0, 7), Is.EqualTo(56));
      Assert.That(Most(i => Bin(IrBinaryOp.Subtract, I(56), Times(i, 8)), 0, 7), Is.EqualTo(56));
      Assert.That(Most(i => Bin(IrBinaryOp.Subtract, I(48), Times(i, 8)), 0, 7), Is.Null, "a difference below zero");
      Assert.That(Most(i => Bin(IrBinaryOp.SubtractChecked, I(9), R(i)), 2, 7), Is.EqualTo(7));
      Assert.That(Most(i => Bin(IrBinaryOp.Subtract, n, R(i)), 2, 7), Is.Null);
      Assert.That(Most(i => Bin(IrBinaryOp.Subtract, R(i), n), 2, 7), Is.Null);
      Assert.That(Most(i => Bin(IrBinaryOp.Add, R(i), I(3)), -3, 7), Is.EqualTo(10));
      Assert.That(Most(i => Bin(IrBinaryOp.AddChecked, R(i), I(3)), 0, 7), Is.EqualTo(10));
      Assert.That(Most(i => Bin(IrBinaryOp.Add, R(i), n), 0, 7), Is.Null);
      Assert.That(Most(i => Bin(IrBinaryOp.Add, n, R(i)), 0, 7), Is.Null);
      Assert.That(Most(i => Bin(IrBinaryOp.Or, R(i), I(3)), 0, 7), Is.Null, "another operator");
      Assert.That(Most(i => new IrCall("same", IrType.I32, [R(i)]), 0, 7), Is.EqualTo(7));
      Assert.That(Most(i => new IrCall("other", IrType.I32, [R(i)]), 0, 7), Is.Null);
      Assert.That(Most(_ => n, 0, 7), Is.Null);
    });
  }

  /// <summary>A remainder has the sign of its dividend and is below its divisor, a mask leaves neither a sign nor more than its own bits (#4487).</summary>
  [Test]
  public void ARemainderAndAMask_HaveARange() {
    var n = R(L("n", IrType.I32));
    Assert.Multiple(() => {
      Assert.That(Most(i => Bin(IrBinaryOp.Remainder, R(i), I(8)), 0, 100), Is.EqualTo(7));
      Assert.That(Most(i => Bin(IrBinaryOp.Remainder, R(i), I(8)), 0, 5), Is.EqualTo(5), "a dividend below the divisor");
      Assert.That(Most(i => Bin(IrBinaryOp.Remainder, R(i), I(1)), 0, 5), Is.EqualTo(0));
      Assert.That(Most(i => Bin(IrBinaryOp.Remainder, R(i), I(8)), -1, 100), Is.Null, "a dividend below zero");
      Assert.That(Most(i => Bin(IrBinaryOp.Remainder, R(i), I(0)), 0, 100), Is.Null, "a remainder by nothing");
      Assert.That(Most(i => Bin(IrBinaryOp.Remainder, R(i), n), 0, 100), Is.Null, "a divisor nobody knows");
      Assert.That(Most(i => Bin(IrBinaryOp.Remainder, n, R(i)), 1, 100), Is.Null, "a dividend nobody knows");
      Assert.That(Most(i => Bin(IrBinaryOp.And, R(i), I(3)), -9, 7), Is.EqualTo(3));
      Assert.That(Most(_ => Bin(IrBinaryOp.And, I(7), n), 0, 7), Is.EqualTo(7), "the mask first");
      Assert.That(Most(i => Bin(IrBinaryOp.And, R(i), I(0)), 0, 7), Is.EqualTo(0));
      Assert.That(Most(i => Bin(IrBinaryOp.And, R(i), I(-1)), 0, 7), Is.Null, "a mask with a sign");
      Assert.That(Most(i => Bin(IrBinaryOp.And, R(i), n), 0, 7), Is.Null, "a mask nobody knows");
    });
  }

  /// <summary>A dividend that is not below zero is enough for a remainder, however large it can be (#4815).</summary>
  [Test]
  public void ARemainderOfWhatIsNotBelowZero_HasARange() {
    static long? Of(Func<IrLocal, IrExpr> dividend, IrType? type = null, bool isEntered = true) {
      var i = L("i", type ?? IrType.I32);
      var counters = new CppWordCounters(call => call.Function == "same");
      if (isEntered)
        counters.Enter(i);
      var (left, one) = (dividend(i), new IrBigConst(1));
      var shift = new IrBinary(IrBinaryOp.ShiftLeft, one, new IrBinary(IrBinaryOp.Remainder, left, N(left.Type, 8)));
      counters.Note(shift);
      if (isEntered)
        counters.Leave(i);
      var after = new IrBinary(IrBinaryOp.ShiftLeft, one, new IrBinary(IrBinaryOp.Remainder, R(i), N(i.Type, 8)));
      counters.Note(after);
      Assert.That(counters.MostOf(after.Right), Is.EqualTo(i.Type is { IsInteger: true, IsSigned: false } ? 7 : (long?)null), "behind the loop");
      return counters.MostOf(shift.Right);
    }

    Assert.Multiple(() => {
      Assert.That(Of(i => R(i)), Is.EqualTo(7));
      Assert.That(Of(i => R(i), isEntered: false), Is.Null);
      Assert.That(Of(i => R(i), IrType.U32, false), Is.EqualTo(7), "a type without a sign");
      Assert.That(Of(i => new IrConvert(IrType.F64, R(i), IrConversion.Wrap)), Is.EqualTo(7), "as a double");
      Assert.That(Of(i => new IrConvert(IrType.I64, R(i), IrConversion.Wrap)), Is.EqualTo(7), "wider");
      Assert.That(Of(i => new IrConvert(IrType.I32, R(i), IrConversion.Wrap), IrType.I64), Is.Null, "narrower");
      Assert.That(Of(i => new IrConvert(IrType.I32, R(i), IrConversion.Wrap), IrType.F64), Is.Null, "of a double");
      Assert.That(Of(i => new IrConvert(IrType.I32, R(i), IrConversion.Wrap), IrType.U32), Is.Null, "a sign for the highest bit");
      Assert.That(Of(i => new IrCall("same", IrType.I32, [R(i)])), Is.EqualTo(7));
      Assert.That(Of(i => new IrCall("other", IrType.I32, [R(i)])), Is.Null);
      Assert.That(Of(_ => new IrArrayLength(R(L("a", IrType.Array(IrType.I32))))), Is.EqualTo(7), "a length");
      Assert.That(Of(_ => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(L("a", IrType.List(IrType.I32)))])), Is.EqualTo(7), "a count");
      Assert.That(Of(i => Bin(IrBinaryOp.Add, R(i), I(1))), Is.Null, "a sum may wrap around");
    });
  }

  /// <summary>A counter that only goes up does not fall below its start, unless it wraps around or something else writes it.</summary>
  [Test]
  public void ACounterThatRises_StaysAboveItsStart() {
    static bool Rises(IrType type, IrExpr? end = null, long step = 1, bool up = true, IrBinaryOp op = IrBinaryOp.Less, bool isWritten = false, bool isStepped = true) {
      var i = L("i", type);
      var by = isStepped ? Bin(up ? IrBinaryOp.Add : IrBinaryOp.Subtract, R(i), N(type, step)) : N(type, step);
      return CppWordCounters.Rises(new IrFor(Bin(op, R(i), end ?? R(L("n", type))), new IrBlock(isWritten ? [new IrAssign(i, N(type, -5))] : []), new IrBlock([new IrAssign(i, by)])), i);
    }

    Assert.Multiple(() => {
      Assert.That(_types.Where(type => Rises(type)), Is.EqualTo(new[] { IrType.I32, IrType.U32, IrType.I64, IrType.F64 }));
      Assert.That(Rises(IrType.I32, step: 2), Is.False, "a step that may jump over the end");
      Assert.That(Rises(IrType.I32, I(100), 2), Is.True);
      Assert.That(Rises(IrType.F64, step: 2), Is.True);
      Assert.That(Rises(IrType.I32, op: IrBinaryOp.LessOrEqual), Is.False, "an end that may be the last int");
      Assert.That(Rises(IrType.I32, op: IrBinaryOp.NotEqual), Is.False);
      Assert.That(Rises(IrType.F64, op: IrBinaryOp.NotEqual), Is.True);
      Assert.That(Rises(IrType.I32, up: false, op: IrBinaryOp.Greater), Is.False);
      Assert.That(Rises(IrType.F64, step: 0), Is.False);
      Assert.That(Rises(IrType.I32, isWritten: true), Is.False);
      Assert.That(Rises(IrType.F64, isWritten: true), Is.False);
      Assert.That(Rises(IrType.I32, isStepped: false), Is.False);
    });
  }

  /// <summary>A conversion keeps a range its type holds.</summary>
  [Test]
  public void AConversion_KeepsWhatItsTypeHolds() {
    long? Through(IrType type, long least, long most) => Most(i => new IrConvert(IrType.I32, new IrConvert(type, R(i), IrConversion.Wrap), IrConversion.Wrap), least, most);
    Assert.Multiple(() => {
      Assert.That(Through(IrType.U8, 0, 127), Is.EqualTo(127));
      Assert.That(Through(IrType.U8, 0, 128), Is.Null);
      Assert.That(Through(IrType.U32, 0, 128), Is.EqualTo(128));
      Assert.That(Most(i => Bin(IrBinaryOp.Add, new IrConvert(IrType.U32, R(i), IrConversion.Wrap), C(IrType.U32, 1)), -1, 7), Is.Null);
      Assert.That(Through(IrType.F64, 0, 128), Is.EqualTo(128));
      Assert.That(Through(IrType.BigInt, 0, 128), Is.EqualTo(128));
      Assert.That(Most(i => Bin(IrBinaryOp.Add, new IrConvert(IrType.I8, R(i), IrConversion.Wrap), C(IrType.I8, 1)), -1, 7), Is.Null);
    });
  }

  /// <summary>An expression in two places is known where it is in both, and only a shift of an integer of any size is noted.</summary>
  [Test]
  public void ACountInTwoPlaces_IsTheGreaterOne() {
    var i = L("i", IrType.I32);
    var (count, one) = (R(i), new IrBigConst(1));
    var counters = new CppWordCounters(_ => false);
    void Note(long least, long most, IrExpr expression) {
      counters.Enter(i, (least, most));
      counters.Note(expression);
      counters.Leave(i);
    }
    Note(0, 7, Bin(IrBinaryOp.ShiftLeft, I(1), count));
    Assert.That(counters.MostOf(count), Is.Null);
    Note(0, 7, new IrBinary(IrBinaryOp.ShiftRight, one, count));
    Note(0, 5, new IrBinary(IrBinaryOp.ShiftLeft, one, count));
    Assert.That(counters.MostOf(count), Is.EqualTo(7));
    Note(-1, 5, new IrBinary(IrBinaryOp.ShiftLeft, one, count));
    Assert.That(counters.MostOf(count), Is.Null);
    Note(0, 5, new IrBinary(IrBinaryOp.ShiftLeft, one, count));
    Assert.That(counters.MostOf(count), Is.Null);
  }

  /// <summary>The whole numbers constants are.</summary>
  [Test]
  public void AConstant_IsAWholeNumberBelowTheLimit() {
    const long limit = 1L << 30;
    var color = IrType.Enum(new IrEnumType("Color", IrType.I32, []));
    var cases = new List<(IrExpr Value, long? Number)> {
      (I(-5), -5), (C(IrType.I64, limit - 1), limit - 1), (C(IrType.I64, limit), null), (C(IrType.U64, -1), null), (C(color, 1), null), (new IrConst(IrType.Bool, 1), null),
      (F(8), 8), (F(8.5), null), (F(double.NaN), null), (F(limit), null), (F(-limit + 1), -limit + 1),
      (new IrBigConst(9), 9), (new IrBigConst(limit), null),
      (new IrConvert(IrType.F64, I(9), IrConversion.Wrap), 9), (new IrConvert(IrType.U8, I(200), IrConversion.Wrap), null), (new IrConvert(IrType.U32, I(-1), IrConversion.Wrap), null),
      (new IrConvert(IrType.I32, F(8.5), IrConversion.Wrap), null), (new IrConvert(IrType.I32, R(L("n", IrType.F64)), IrConversion.Wrap), null), (R(L("n", IrType.I32)), null)
    };
    Assert.Multiple(() => {
      foreach (var (value, number) in cases)
        Assert.That(CppWordCounters.Number(value), Is.EqualTo(number), value.ToString());
    });
  }

}
