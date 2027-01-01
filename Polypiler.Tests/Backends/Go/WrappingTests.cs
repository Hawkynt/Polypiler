using System;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// A computation wrapped to an integer type runs on the type that needs the fewest conversions (#3106);
/// what depends on the bits above, or on the sign, stays where it is.
/// </summary>
[TestFixture]
public sealed class WrappingTests {

  private static readonly IrLocal A = L("a", IrType.U32);

  private static readonly IrLocal B = L("b", IrType.U32);

  private static readonly IrLocal N = L("n", IrType.I32);

  private static readonly IrLocal S = L("s", IrType.I8);

  private static readonly IrLocal H = L("h", IrType.U16);

  private static readonly IrLocal W = L("w", IrType.U64);

  private static readonly IrLocal D = L("d", IrType.Array(IrType.U8));

  private static IrConvert To(IrType type, IrExpr value) => new(type, value);

  private static IrConvert Signed(IrLocal local) => To(IrType.I32, R(local));

  private static string Text(IrType type, IrExpr value) {
    var body = Body(type, [A, B, N, S, H, W, D], value);
    var start = body.IndexOf("return ", StringComparison.Ordinal) + 7;
    return body[start..body.IndexOf('\n', start)];
  }

  [TestCase(IrBinaryOp.Add, "a + b"), TestCase(IrBinaryOp.Subtract, "a - b"), TestCase(IrBinaryOp.Multiply, "a * b"),
   TestCase(IrBinaryOp.And, "a & b"), TestCase(IrBinaryOp.Or, "a | b"), TestCase(IrBinaryOp.Xor, "a ^ b"),
   TestCase(IrBinaryOp.ShiftLeft, "a << (n & 31)"), TestCase(IrBinaryOp.ShiftRightLogical, "a >> (n & 31)")]
  public void AComputationOfTheOtherSign_RunsOnTheTypeItEndsIn(IrBinaryOp op, string expected)
    => Assert.That(Text(IrType.U32, To(IrType.U32, Bin(op, Signed(A), op is IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRightLogical ? R(N) : Signed(B)))), Is.EqualTo(expected));

  [Test]
  public void WhatDependsOnTheSignOrTheBitsAbove_Stays() => Assert.Multiple(() => {
    Assert.That(Text(IrType.U32, To(IrType.U32, Bin(IrBinaryOp.ShiftRight, Signed(A), I(1)))), Is.EqualTo("uint32(int32(a) >> 1)"));
    Assert.That(Text(IrType.U32, To(IrType.U32, Bin(IrBinaryOp.Divide, Signed(A), I(3)))), Is.EqualTo("uint32(int32(a) / 3)"));
    Assert.That(Text(IrType.U32, To(IrType.U32, Bin(IrBinaryOp.Remainder, Signed(A), I(3)))), Is.EqualTo("uint32(int32(a) % 3)"));
    Assert.That(Text(IrType.U32, To(IrType.U32, Bin(IrBinaryOp.AddChecked, Signed(A), Signed(B)))), Does.StartWith("uint32(ply").And.Contain("int32(a), int32(b)"));
    Assert.That(Text(IrType.U32, new IrConvert(IrType.U32, Bin(IrBinaryOp.Add, Signed(A), Signed(B)), IrConversion.Trap)), Does.Contain("int32(a) + int32(b)"));
    Assert.That(Text(IrType.U32, To(IrType.U32, Bin(IrBinaryOp.Add, new IrConvert(IrType.I32, R(A), IrConversion.Trap), R(N)))), Does.StartWith("uint32(").And.Contain("(a) + n"));
    // A byte has no bit a count of the IR's 32-bit mask leaves above it.
    Assert.That(Text(IrType.U8, To(IrType.U8, Bin(IrBinaryOp.ShiftLeft, To(IrType.I32, R(H)), R(N)))), Is.EqualTo("uint8(uint32(h) << (n & 31))").Or.EqualTo("uint8(int32(h) << (n & 31))"));
    Assert.That(Text(IrType.I32, To(IrType.I32, Bin(IrBinaryOp.ShiftRightLogical, R(N), I(3)))), Is.EqualTo("int32(uint32(n) >> 3)"));
  });

  [TestCase(255L, "uint8(a ^ b)"), TestCase(511L, "uint8(a ^ b)"), TestCase(127L, "uint8((a ^ b) & 127)"), TestCase(0x1FEL, "uint8((a ^ b) & 510)"), TestCase(-1L, "uint8(a ^ b)")]
  public void AMaskThatKeepsTheWholeType_IsLeftOut(long mask, string expected)
    => Assert.That(Text(IrType.U8, To(IrType.U8, Bin(IrBinaryOp.And, Bin(IrBinaryOp.Xor, Signed(A), Signed(B)), I(mask)))), Is.EqualTo(expected));

  [Test]
  public void AByteOfAWord_IsOneConversion() => Assert.Multiple(() => {
    Assert.That(Text(IrType.U8, To(IrType.U8, Bin(IrBinaryOp.And, To(IrType.I32, Bin(IrBinaryOp.ShiftRight, R(A), I(8))), I(255)))), Is.EqualTo("uint8(a >> 8)"));
    Assert.That(Text(IrType.U8, To(IrType.U8, Bin(IrBinaryOp.And, R(N), I(255)))), Is.EqualTo("uint8(n)"));
    Assert.That(Text(IrType.U32, To(IrType.U32, To(IrType.I32, To(IrType.U8, R(A))))), Is.EqualTo("uint32(uint8(a))"));
    Assert.That(Text(IrType.U16, To(IrType.U16, Bin(IrBinaryOp.And, To(IrType.I64, Bin(IrBinaryOp.ShiftRight, R(W), I(48))), C(IrType.I64, 0xFFFF)))), Is.EqualTo("uint16(w >> 48)"));
  });

  /// <summary>What <c>ToUint32(Xor32(a, b))</c> leaves: the conversion inside is looked at as well as the one around it (#4187).</summary>
  [Test]
  public void AConversionInsideOneThatGoes_IsLookedAtToo() => Assert.Multiple(() => {
    IrExpr Joined(IrExpr left, IrExpr right) => To(IrType.U32, Bin(IrBinaryOp.Xor, To(IrType.I32, left), To(IrType.I32, right)));
    IrExpr Through(IrExpr value) => To(IrType.U32, To(IrType.I64, value));
    Assert.That(Text(IrType.U32, Through(Joined(R(A), R(B)))), Is.EqualTo("a ^ b"));
    Assert.That(Text(IrType.U32, Through(Through(Joined(R(A), R(B))))), Is.EqualTo("a ^ b"), "twice");
    Assert.That(Text(IrType.U32, Through(Joined(Through(Joined(R(A), R(B))), R(A)))), Is.EqualTo("a ^ b ^ a"), "in an operand");
    Assert.That(Text(IrType.U32, Through(To(IrType.U32, Bin(IrBinaryOp.ShiftRight, To(IrType.I32, R(A)), I(3))))), Is.EqualTo("uint32(int32(a) >> 3)"), "one that depends on the sign");
  });

  [Test]
  public void AConstant_IsWrappedToTheType() => Assert.Multiple(() => {
    Assert.That(Text(IrType.U32, To(IrType.U32, Bin(IrBinaryOp.Xor, Signed(A), I(-1)))), Is.EqualTo("a ^ 0xFFFFFFFF"));
    Assert.That(Text(IrType.U32, To(IrType.U32, Bin(IrBinaryOp.Add, Signed(A), I(int.MinValue)))), Is.EqualTo("a + 0x80000000"));
    Assert.That(Text(IrType.U32, To(IrType.U32, Bin(IrBinaryOp.And, Signed(A), I(int.MaxValue)))), Is.EqualTo("a & 0x7FFFFFFF"));
    Assert.That(Text(IrType.I32, To(IrType.I32, Bin(IrBinaryOp.Subtract, To(IrType.U32, Bin(IrBinaryOp.ShiftLeft, R(N), I(4))), new IrUnary(IrUnaryOp.BitNot, R(A))))), Is.EqualTo("n<<4 - ^int32(a)"), "every operand has the type");
    Assert.That(Text(IrType.U32, To(IrType.U32, new IrUnary(IrUnaryOp.BitNot, Signed(A)))), Is.EqualTo("^a"));
    Assert.That(Text(IrType.U16, To(IrType.U16, Bin(IrBinaryOp.Add, To(IrType.U32, R(H)), C(IrType.U32, 65535)))), Is.EqualTo("h + 65535"));
    Assert.That(Text(IrType.U16, To(IrType.U16, Bin(IrBinaryOp.Add, To(IrType.U32, R(H)), C(IrType.U32, 65536)))), Is.EqualTo("uint16(uint32(h) + 0x10000)"), "no number of the type");
  });

  [Test]
  public void AsManyConversionsAsBefore_ChangeNothing() => Assert.Multiple(() => {
    Assert.That(Text(IrType.U32, To(IrType.U32, Bin(IrBinaryOp.Add, To(IrType.I32, R(S)), R(N)))), Is.EqualTo("uint32(int32(s) + n)"));
    Assert.That(Text(IrType.U32, To(IrType.U32, Bin(IrBinaryOp.Add, R(N), I(1)))), Is.EqualTo("uint32(n + 1)"));
  });

  /// <summary>Where only the conversion of a BigInt or of a double is left, it is written as one of its own: a wrapping one of a BigInt by its low bits, a saturating one of a double by its helper.</summary>
  [Test]
  public void AConversionBackToTheWord_LeavesTheOneOfTheBigInt() {
    var (big, number) = (L("big", IrType.BigInt), L("d", IrType.F64));
    IrExpr Back(IrExpr word) => new IrConvert(IrType.I32, new IrConvert(IrType.U32, word));
    Assert.That(GoIr.Body(IrType.I32, [big], Back(new IrConvert(IrType.I32, R(big)))), Does.Match(@"return int32\(plyBigLow\(big\w*\)\)"));
    Assert.That(GoIr.Body(IrType.I32, [number], Back(new IrConvert(IrType.I32, R(number), IrConversion.Saturate))), Does.Contain("return plyFloatToInt32Sat(d)"));
  }

  [Test]
  public void AWordOfABigInt_IsOneConversionOfMany() {
    var big = L("big", IrType.BigInt);
    IrExpr Low(IrType type) => To(type, R(big));
    Assert.Multiple(() => {
      Assert.That(Body(IrType.U32, [big], To(IrType.U32, Bin(IrBinaryOp.Xor, Low(IrType.I32), I(1)))), Does.Match(@"return uint32\(int32\(.*\) \^ 1\)"));
      Assert.That(Body(IrType.U8, [big], To(IrType.U8, Bin(IrBinaryOp.And, Low(IrType.U64), C(IrType.U64, 255)))), Does.Match(@"return uint8\(.*\)\n").And.Not.Contain("& 255"));
    });
  }

  [Test]
  public void TheLengthOfASlice_IsConvertedOnce() => Assert.Multiple(() => {
    Assert.That(Text(IrType.U32, To(IrType.U32, new IrArrayLength(R(D)))), Is.EqualTo("uint32(len(d))"));
    Assert.That(Text(IrType.I64, To(IrType.I64, new IrArrayLength(R(D)))), Is.EqualTo("int64(len(d))"));
  });

}
