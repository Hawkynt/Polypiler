using System;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Go's <c>len</c> gives an <c>int</c>: it is compared with a constant and converted to another number
/// without a conversion to <c>int32</c> between, and answers the test for <c>nil</c> in front of it (#3402).
/// The packages are built and run in <c>tests/features/lang/go/be-go-decided-conditions.feature</c>.
/// </summary>
[TestFixture]
public sealed class LengthTests {

  private static readonly IrType Bytes = IrType.Array(IrType.U8);

  private static readonly IrLocal A = L("a", Bytes);

  private static readonly IrLocal B = L("b", Bytes);

  private static readonly IrLocal N = L("n", IrType.I32);

  private static readonly IrLocal P = L("p", IrType.Bool);

  private static readonly IrLocal Q = L("q", IrType.Bool);

  private static IrArrayLength Len(IrLocal array) => new(R(array));

  private static IrConvert To(IrType type, IrExpr value) => new(type, value);

  private static IrBinary Or(IrExpr left, IrExpr right) => Bin(IrBinaryOp.LogicalOr, left, right);

  private static IrBinary And(IrExpr left, IrExpr right) => Bin(IrBinaryOp.LogicalAnd, left, right);

  private static IrUnary Not(IrExpr value) => new(IrUnaryOp.LogicalNot, value);

  private static IrIsNull None(IrLocal array) => new(R(array));

  private static string Text(IrExpr value, params IrLocal[] parameters) {
    var body = Body(value.Type, parameters.Length > 0 ? parameters : [A, B, N, P, Q], value);
    var start = body.IndexOf("return ", StringComparison.Ordinal) + 7;
    return body[start..body.IndexOf('\n', start)];
  }

  [TestCase(IrBinaryOp.Equal, "=="), TestCase(IrBinaryOp.NotEqual, "!="), TestCase(IrBinaryOp.Less, "<"),
   TestCase(IrBinaryOp.LessOrEqual, "<="), TestCase(IrBinaryOp.Greater, ">"), TestCase(IrBinaryOp.GreaterOrEqual, ">=")]
  public void ALengthAndAConstant_AreComparedAsTheyAre_ButAnEqualityHasTheConstantBehind(IrBinaryOp op, string sign) => Assert.Multiple(() => {
    Assert.That(Text(Bin(op, Len(A), I(16))), Is.EqualTo($"len(a) {sign} 16"));
    Assert.That(Text(Bin(op, I(16), Len(A))), Is.EqualTo(sign is "==" or "!=" ? $"len(a) {sign} 16" : $"16 {sign} len(a)"));
    Assert.That(Text(Bin(op, Len(A), Len(B))), Is.EqualTo($"len(a) {sign} len(b)"));
  });

  /// <summary>Go's <c>int</c> may have 32 bits, and a constant it cannot hold does not compile there.</summary>
  [TestCase(-2147483649L, "int64(len(a)) > -2147483649"), TestCase(-2147483648L, "len(a) > -2147483648"), TestCase(-1L, "len(a) > -1"),
   TestCase(0L, "len(a) > 0"), TestCase(2147483647L, "len(a) > 2147483647"), TestCase(2147483648L, "int64(len(a)) > 2147483648")]
  public void AConstantAnIntOf32BitsLacks_KeepsTheConversion(long value, string expected)
    => Assert.That(Text(Bin(IrBinaryOp.Greater, To(IrType.I64, Len(A)), C(IrType.I64, value))), Is.EqualTo(expected));

  [Test]
  public void AnUnsignedLength_IsComparedLikewise() => Assert.Multiple(() => {
    Assert.That(Text(Bin(IrBinaryOp.Greater, To(IrType.U32, Len(A)), C(IrType.U32, 31))), Is.EqualTo("len(a) > 31"));
    Assert.That(Text(Bin(IrBinaryOp.Greater, To(IrType.U64, Len(A)), C(IrType.U64, 31))), Is.EqualTo("len(a) > 31"));
    Assert.That(Text(Bin(IrBinaryOp.Less, To(IrType.U32, Len(A)), C(IrType.U32, 0x80000000))), Is.EqualTo("uint32(len(a)) < 0x80000000"));
    Assert.That(Text(Bin(IrBinaryOp.Greater, To(IrType.I32, To(IrType.U8, Len(A))), I(31))), Is.EqualTo("int32(uint8(len(a))) > 31"), "a byte of it is another number");
  });

  [Test]
  public void WhatIsNoComparisonWithAConstant_KeepsTheConversion() => Assert.Multiple(() => {
    Assert.That(Text(Bin(IrBinaryOp.Less, R(N), Len(A))), Is.EqualTo("n < int32(len(a))"));
    Assert.That(Text(Bin(IrBinaryOp.Less, Len(A), R(N))), Is.EqualTo("int32(len(a)) < n"));
    Assert.That(Text(Bin(IrBinaryOp.Add, Len(A), I(1))), Is.EqualTo("int32(len(a)) + 1"));
    Assert.That(Text(Bin(IrBinaryOp.Equal, Bin(IrBinaryOp.And, Len(A), I(7)), I(0))), Is.EqualTo("int32(len(a))&7 == 0"));
    Assert.That(Text(Len(A)), Is.EqualTo("int32(len(a))"));
  });

  [Test]
  public void TheCountsOfCollections_AreLengths() {
    var (list, map, set) = (L("l", IrType.List(IrType.I32)), L("d", IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion)), L("s", IrType.Set(IrType.String, MapOrder.Insertion)));
    IrBinary Filled(IrCollectionOp op, IrLocal collection) => Bin(IrBinaryOp.Greater, new IrCollection(op, IrType.I32, [R(collection)]), I(0));
    Assert.Multiple(() => {
      Assert.That(Text(Filled(IrCollectionOp.ListCount, list), list), Is.EqualTo("len(*l) > 0"));
      Assert.That(Text(Filled(IrCollectionOp.MapCount, map), map), Is.EqualTo("len(d) > 0"));
      Assert.That(Text(Filled(IrCollectionOp.SetCount, set), set), Is.EqualTo("len(s) > 0"));
    });
  }

  [Test]
  public void AnotherNumberOfALength_IsOneConversion() => Assert.Multiple(() => {
    Assert.That(Text(To(IrType.I64, Len(A))), Is.EqualTo("int64(len(a))"));
    Assert.That(Text(To(IrType.U32, Len(A))), Is.EqualTo("uint32(len(a))"));
    Assert.That(Text(To(IrType.U8, Len(A))), Is.EqualTo("uint8(len(a))"));
    Assert.That(Text(To(IrType.F64, Len(A))), Is.EqualTo("float64(len(a))"));
    Assert.That(Text(To(IrType.F32, Len(A))), Is.EqualTo("float32(len(a))"));
    Assert.That(Text(To(IrType.F64, To(IrType.I64, Len(A)))), Is.EqualTo("float64(len(a))"));
    Assert.That(Text(To(IrType.F64, To(IrType.U8, Len(A)))), Is.EqualTo("float64(uint8(len(a)))"));
    Assert.That(Text(To(IrType.F64, Bin(IrBinaryOp.Subtract, Len(A), I(1)))), Is.EqualTo("float64(int32(len(a)) - 1)"));
  });

  [Test]
  public void TheDigitsOfALength_AreItoa() => Assert.Multiple(() => {
    Assert.That(Text(new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [Len(A)])), Is.EqualTo("strconv.Itoa(len(a))"));
    Assert.That(Text(new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [Len(A)])), Is.EqualTo("strconv.Itoa(len(a))"));
    Assert.That(Text(new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [R(N)])), Is.EqualTo("strconv.FormatInt(int64(n), 10)"));
  });

  /// <summary>The length of <c>nil</c> is 0: where the comparison holds for 0, <c>nil</c> passes it.</summary>
  [TestCase(IrBinaryOp.Equal, 0L, "len(a) == 0"), TestCase(IrBinaryOp.NotEqual, 32L, "len(a) != 32"), TestCase(IrBinaryOp.Less, 1L, "len(a) < 1"),
   TestCase(IrBinaryOp.LessOrEqual, 0L, "len(a) <= 0"), TestCase(IrBinaryOp.GreaterOrEqual, 0L, "len(a) >= 0"), TestCase(IrBinaryOp.Greater, -1L, "len(a) > -1"),
   TestCase(IrBinaryOp.Equal, 32L, "a == nil || len(a) == 32"), TestCase(IrBinaryOp.NotEqual, 0L, "a == nil || len(a) != 0"), TestCase(IrBinaryOp.Less, 0L, "a == nil || len(a) < 0"),
   TestCase(IrBinaryOp.LessOrEqual, -1L, "a == nil || len(a) <= -1"), TestCase(IrBinaryOp.GreaterOrEqual, 1L, "a == nil || len(a) >= 1"), TestCase(IrBinaryOp.Greater, 0L, "a == nil || len(a) > 0")]
  public void NullOrALengthThatHoldsForNone_IsTheLength(IrBinaryOp op, long value, string expected)
    => Assert.That(Text(Or(None(A), Bin(op, Len(A), I(value)))), Is.EqualTo(expected));

  [TestCase(IrBinaryOp.Greater, 0L, "len(a) > 0"), TestCase(IrBinaryOp.Equal, 32L, "len(a) == 32"), TestCase(IrBinaryOp.NotEqual, 0L, "len(a) != 0"),
   TestCase(IrBinaryOp.Equal, 0L, "a != nil && len(a) == 0"), TestCase(IrBinaryOp.LessOrEqual, 32L, "a != nil && len(a) <= 32")]
  public void NotNullAndALengthThatFailsForNone_IsTheLength(IrBinaryOp op, long value, string expected)
    => Assert.That(Text(And(Not(None(A)), Bin(op, Len(A), I(value)))), Is.EqualTo(expected));

  [Test]
  public void AConstantInFront_IsReadTheOtherWay() => Assert.Multiple(() => {
    Assert.That(Text(Or(None(A), Bin(IrBinaryOp.Greater, I(1), Len(A)))), Is.EqualTo("1 > len(a)"));
    Assert.That(Text(Or(None(A), Bin(IrBinaryOp.Less, I(1), Len(A)))), Is.EqualTo("a == nil || 1 < len(a)"));
  });

  [Test]
  public void InAChain_TheTestRightInFrontCounts() {
    var empty = Bin(IrBinaryOp.Equal, Len(A), I(0));
    Assert.Multiple(() => {
      Assert.That(Text(Or(Or(Or(R(P), None(A)), empty), R(Q))), Is.EqualTo("p || len(a) == 0 || q"));
      Assert.That(Text(And(And(R(P), Not(None(A))), Bin(IrBinaryOp.Greater, Len(A), I(0)))), Is.EqualTo("p && len(a) > 0"));
      Assert.That(Text(Or(Or(None(A), R(P)), empty)), Is.EqualTo("a == nil || p || len(a) == 0"));
      Assert.That(Text(Or(And(R(P), None(A)), empty)), Does.StartWith("(p && a == nil) || ").Or.StartWith("p && a == nil || "));
    });
  }

  [Test]
  public void WhatTheLengthDoesNotAnswer_Stays() {
    var list = L("l", IrType.List(IrType.I32));
    Assert.Multiple(() => {
      Assert.That(Text(Or(None(B), Bin(IrBinaryOp.Equal, Len(A), I(0)))), Is.EqualTo("b == nil || len(a) == 0"));
      Assert.That(Text(Or(None(A), Bin(IrBinaryOp.Equal, R(N), I(0)))), Is.EqualTo("a == nil || n == 0"));
      Assert.That(Text(Or(None(A), Bin(IrBinaryOp.Less, Len(A), R(N)))), Is.EqualTo("a == nil || int32(len(a)) < n"));
      Assert.That(Text(Or(None(A), R(P))), Is.EqualTo("a == nil || p"));
      Assert.That(Text(And(None(A), Bin(IrBinaryOp.Equal, R(N), I(0)))), Is.EqualTo("a == nil && n == 0"));
      Assert.That(Text(Or(new IrIsNull(R(list)), Bin(IrBinaryOp.Equal, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(list)]), I(0))), list), Is.EqualTo("l == nil || len(*l) == 0"), "the length of an absent list panics");
      // The test the other way round leaves an array that may be null, whose length panics.
      Assert.That(Text(And(None(A), Bin(IrBinaryOp.Equal, Len(A), I(0)))), Is.EqualTo("a == nil && len(plyNotNilUint8s(a)) == 0"));
      Assert.That(Text(Or(Not(None(A)), Bin(IrBinaryOp.Equal, Len(A), I(0)))), Is.EqualTo("a != nil || len(plyNotNilUint8s(a)) == 0"));
    });
  }

  /// <summary>Two calls may give two arrays, and each of them runs.</summary>
  [Test]
  public void AnArrayACallGives_IsTestedAsBefore() {
    var made = new IrCall("make", Bytes, []);
    var test = Or(new IrIsNull(made), Bin(IrBinaryOp.Equal, new IrArrayLength(made), I(0)));
    var text = Emit(new IrModule("M", [Function("make", Bytes, [], new IrReturn(new IrNull(Bytes))), Function("f", IrType.Bool, [], new IrReturn(test))]));
    Assert.That(text, Does.Contain("Make() == nil || len(plyNotNilUint8s(Make())) == 0"));
  }

  [Test]
  public void TheNegationOfAComparison_IsTheOtherOne() => Assert.Multiple(() => {
    Assert.That(Text(Not(Bin(IrBinaryOp.Equal, Len(A), I(0)))), Is.EqualTo("len(a) != 0"));
    Assert.That(Text(Not(Bin(IrBinaryOp.Less, Len(A), Len(B)))), Is.EqualTo("len(a) >= len(b)"));
  });

}
