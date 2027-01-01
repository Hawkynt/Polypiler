using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Passes;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>
/// The 64-bit integers of the PowerBASIC backend: a <c>long</c> is a <c>QUAD</c> and a <c>ulong</c> a
/// <c>QWORD</c> where the dialect has one, PowerBASIC's own operators where they compute exactly and the
/// limb library on the 32-bit halves elsewhere. And the <c>TYPE</c> and <c>UNION</c> declarations of the
/// syntax tree.
/// </summary>
[TestFixture]
public sealed class PowerBasicWideTests {

  private static IrLocalRef Ref(IrLocal local) => new(local);

  private static IrModule Returning(IrType returns, IReadOnlyList<IrLocal> parameters, params IrStmt[] body)
    => new("M", [new IrFunction("F", true, returns, parameters, [], new IrBlock(body))]);

  private static string Emitted(IrModule module, PowerBasicProfile? profile = null) {
    profile ??= PowerBasicProfile.Default;
    var problems = PowerBasicEmitter.Check(module, profile);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    var text = PowerBasicEmitter.Emit(module, profile, Core.Optimize.Target.TargetPassOptions.Default).Files.Single().Content;
    Assert.That(PbPrinter.Print(PbSyntaxReader.Module("M", text)), Is.EqualTo(text));
    return text;
  }

  private static string Problems(IrModule module)
    => string.Join("\n", PowerBasicEmitter.Check(module, PowerBasicProfile.Default).Select(problem => problem.ToString()));

  [Test]
  public void ALong_IsAQuad_InTheSignature() {
    var (a, b) = (new IrLocal("a", IrType.I64), new IrLocal("b", IrType.U64));
    var text = Emitted(Returning(IrType.U64, [a, b], new IrReturn(Ref(b))));
    Assert.That(text, Does.Contain("DECLARE FUNCTION F&&(BYVAL a AS QUAD, BYVAL b AS QUAD)").And.Contain("F&& = b"));
  }

  [Test]
  public void AULong_IsAQword_OnPb36_WithAnAsClause() {
    var (a, b) = (new IrLocal("a", IrType.I64), new IrLocal("b", IrType.U64));
    var text = Emitted(Returning(IrType.U64, [a, b], new IrReturn(Ref(b))), PowerBasicProfile.Pb36);
    Assert.That(text, Does.Contain("DECLARE FUNCTION F(BYVAL a AS QUAD, BYVAL b AS QWORD) AS QWORD").And.Contain("\n  F = b\n"));
    Assert.That(PowerBasicEmitter.FunctionNames(Returning(IrType.U64, [b], new IrReturn(Ref(b))), PowerBasicProfile.Pb36)["F"], Is.EqualTo("F"));
    Assert.That(PowerBasicProfile.Pb35.CarriesQword, Is.False);
    Assert.That(PowerBasicProfile.Pb36.CarriesQword, Is.True);
  }

  [Test]
  public void ALongLocal_IsAQuad() {
    var (a, x) = (new IrLocal("a", IrType.I64), new IrLocal("x", IrType.U64));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I64, [a], [x], new IrBlock([new IrDeclare(x, new IrConvert(IrType.U64, Ref(a), IrConversion.Wrap)), new IrReturn(new IrConvert(IrType.I64, Ref(x), IrConversion.Wrap))]))]);
    Assert.That(Emitted(module), Does.Contain("FUNCTION F&&(BYVAL a AS QUAD)\n  LOCAL x AS QUAD\n  x = a\n"));
  }

  [Test]
  public void AChangedLongParameter_IsChangedInPlace() {
    var (a, b) = (new IrLocal("a", IrType.I64), new IrLocal("b", IrType.I64));
    var module = Returning(IrType.I64, [a, b], new IrAssign(a, Ref(b)), new IrReturn(Ref(a)));
    Assert.That(Emitted(module), Does.Contain("FUNCTION F&&(BYVAL a AS QUAD, BYVAL b AS QUAD)\n  a = b\n"));
  }

  [Test]
  public void ALongParameter_IsStoredAsItIs() {
    var longs = IrType.Array(IrType.I64);
    var (data, value) = (new IrLocal("data", longs), new IrLocal("value", IrType.I64));
    var stored = Returning(IrType.Void, [data, value], new IrStore(Ref(data), new IrConst(IrType.I32, 0), Ref(value)));
    Assert.That(Emitted(stored), Does.Contain("SUB F(data_() AS QUAD, BYVAL value AS QUAD)\n").And.Not.Contain("PlyQuad"));
  }

  [Test]
  public void ALong_IsAQuad_OnPb36() {
    var a = new IrLocal("a", IrType.I64);
    Assert.That(Emitted(Returning(IrType.I64, [a], new IrReturn(Ref(a))), PowerBasicProfile.Pb36), Does.Contain("FUNCTION F&&(BYVAL a AS QUAD)"));
  }

  [TestCase(5L, "F&& = 5")]
  [TestCase(-2147483648L, "F&& = &H80000000&")]
  [TestCase(4294967296L, "F&& = 4294967296&&")]
  [TestCase(-1L - 2147483648L, "F&& = -2147483649&&")]
  [TestCase(long.MaxValue, "F&& = 9223372036854775807&&")]
  [TestCase(long.MinValue, "F&& = PlyJoin&&(2147483648???, 0)")]
  public void ALongLiteral_IsALongAQuadOrJoinedFromItsHalves(long value, string expected)
    => Assert.That(Emitted(Returning(IrType.I64, [], new IrReturn(new IrConst(IrType.I64, value)))), Does.Contain(expected));

  [TestCase(IrBinaryOp.Equal, false, false, true)]
  [TestCase(IrBinaryOp.NotEqual, false, false, true)]
  [TestCase(IrBinaryOp.And, false, false, true)]
  [TestCase(IrBinaryOp.Or, true, false, true)]
  [TestCase(IrBinaryOp.Xor, true, true, true)]
  [TestCase(IrBinaryOp.Less, true, false, true)]
  [TestCase(IrBinaryOp.GreaterOrEqual, false, false, false)]
  [TestCase(IrBinaryOp.LessOrEqual, false, true, true)]
  [TestCase(IrBinaryOp.Greater, false, true, true)]
  [TestCase(IrBinaryOp.Add, true, true, false)]
  [TestCase(IrBinaryOp.Add, false, false, false)]
  [TestCase(IrBinaryOp.Subtract, false, true, true)]
  [TestCase(IrBinaryOp.Multiply, false, true, true)]
  [TestCase(IrBinaryOp.Divide, false, true, true)]
  [TestCase(IrBinaryOp.Divide, true, true, false)]
  [TestCase(IrBinaryOp.Remainder, false, true, true)]
  [TestCase(IrBinaryOp.ShiftLeft, false, true, false)]
  [TestCase(IrBinaryOp.AddChecked, false, true, false)]
  public void ALongOperation_IsWrittenAsItIs_WhenPowerBasicComputesItExactly(IrBinaryOp op, bool signed, bool qword, bool written) {
    var type = signed ? IrType.I64 : IrType.U64;
    var binary = new IrBinary(op, Ref(new IrLocal("a", type)), op == IrBinaryOp.ShiftLeft ? new IrConst(IrType.I32, 1) : Ref(new IrLocal("b", type)));
    Assert.That(PowerBasicEmitter.WritesLong(binary, qword ? PowerBasicProfile.Pb36 : PowerBasicProfile.Pb35), Is.EqualTo(written));
  }

  [Test]
  public void ALongOperation_OfAnEnumOrNotOfALong_IsNotWrittenAsItIs() {
    var flags = IrType.Enum(new IrEnumType("Flags", IrType.I64, [], true));
    var (e, n) = (new IrLocal("e", flags), new IrLocal("n", IrType.I32));
    Assert.That(PowerBasicEmitter.WritesLong(new IrBinary(IrBinaryOp.And, Ref(e), Ref(e)), PowerBasicProfile.Pb36), Is.False);
    Assert.That(PowerBasicEmitter.WritesLong(new IrBinary(IrBinaryOp.And, Ref(n), Ref(n)), PowerBasicProfile.Pb36), Is.False);
    Assert.That(PowerBasicEmitter.WritesLong(new IrUnary(IrUnaryOp.Negate, Ref(new IrLocal("a", IrType.I64))), PowerBasicProfile.Pb36), Is.False);
    Assert.That(PowerBasicEmitter.WritesLong(new IrUnary(IrUnaryOp.BitNot, Ref(new IrLocal("a", IrType.I64))), PowerBasicProfile.Pb35), Is.True);
  }

  [TestCase(IrBinaryOp.Less, "I64", "pb35", "F% = a < b")]
  [TestCase(IrBinaryOp.And, "I64", "pb35", "F&& = a AND b")]
  [TestCase(IrBinaryOp.Or, "U64", "pb35", "F&& = a OR b")]
  [TestCase(IrBinaryOp.Xor, "I64", "pb36", "F&& = a XOR b")]
  [TestCase(IrBinaryOp.Add, "U64", "pb36", "F = a + b")]
  [TestCase(IrBinaryOp.Subtract, "U64", "pb36", "F = a - b")]
  [TestCase(IrBinaryOp.Multiply, "U64", "pb36", "F = a * b")]
  [TestCase(IrBinaryOp.Divide, "U64", "pb36", "F = a \\ b")]
  [TestCase(IrBinaryOp.Remainder, "U64", "pb36", "F = a MOD b")]
  [TestCase(IrBinaryOp.GreaterOrEqual, "U64", "pb36", "F% = a >= b")]
  public void ALongOperation_IsPowerBasicsOwn(IrBinaryOp op, string kind, string dialect, string expected) {
    var type = kind == "I64" ? IrType.I64 : IrType.U64;
    var (a, b) = (new IrLocal("a", type), new IrLocal("b", type));
    var result = op is IrBinaryOp.Less or IrBinaryOp.GreaterOrEqual ? IrType.Bool : type;
    var text = Emitted(Returning(result, [a, b], new IrReturn(new IrBinary(op, Ref(a), Ref(b)))), PowerBasicProfile.Parse("powerbasic/" + dialect));
    Assert.That(text, Does.Contain(expected));
  }

  [TestCase("U32", "U64", true)]
  [TestCase("U32", "I64", true)]
  [TestCase("I32", "I64", true)]
  [TestCase("U8", "U64", true)]
  [TestCase("I16", "I64", true)]
  [TestCase("I32", "U64", false)]
  [TestCase("I8", "U64", false)]
  public void AWideningToALong_IsWrittenAsItIs_WhenItsRangeHoldsTheValue(string from, string to, bool written) {
    var convert = new IrConvert(Kind(to), Ref(new IrLocal("a", Kind(from))));
    Assert.That(PowerBasicEmitter.WritesLong(convert, PowerBasicProfile.Pb36), Is.EqualTo(written));
    Assert.That(PowerBasicEmitter.WritesLong(convert, PowerBasicProfile.Pb35), Is.EqualTo(written));

    static IrType Kind(string name) => name switch {
      "U8" => IrType.U8,
      "I8" => IrType.I8,
      "I16" => IrType.I16,
      "U32" => IrType.U32,
      "I32" => IrType.I32,
      "I64" => IrType.I64,
      _ => IrType.U64
    };
  }

  [Test]
  public void AWidenedDword_IsAQwordVariable_SoTheProductIsTakenAt64Bits() {
    var (a, b) = (new IrLocal("a", IrType.U32), new IrLocal("b", IrType.U32));
    var product = new IrBinary(IrBinaryOp.Multiply, new IrConvert(IrType.U64, Ref(a)), new IrConvert(IrType.U64, Ref(b)));
    var text = Emitted(Returning(IrType.U64, [a, b], new IrReturn(product)), PowerBasicProfile.Pb36);
    Assert.That(text, Does.Contain("LOCAL tmp AS QWORD, tmp2 AS QWORD").And.Contain("  tmp = a\n  tmp2 = b\n  F = tmp * tmp2\n"));
    var widened = Emitted(Returning(IrType.I64, [], new IrReturn(new IrConvert(IrType.I64, new IrConst(IrType.I32, 5)))), PowerBasicProfile.Pb35);
    Assert.That(widened, Does.Contain("F&& = 5\n"));
  }

  [Test]
  public void TheComplementOfALong_IsNot() {
    var a = new IrLocal("a", IrType.I64);
    Assert.That(Emitted(Returning(IrType.I64, [a], new IrReturn(new IrUnary(IrUnaryOp.BitNot, Ref(a))))), Does.Contain("F&& = NOT a"));
  }

  [Test]
  public void ALongOperation_PowerBasicDoesNotComputeExactly_IsInexpressible() {
    var (a, b) = (new IrLocal("a", IrType.I64), new IrLocal("b", IrType.I64));
    Assert.That(Problems(Returning(IrType.I64, [a, b], new IrReturn(new IrBinary(IrBinaryOp.Add, Ref(a), Ref(b))))), Does.Contain("Add of i64"));
  }

  [TestCase(9223372036854775807L, "F = 9223372036854775807&&")]
  [TestCase(7L, "F = 7\n")]
  [TestCase(-1L, "F = 18446744073709551615\n")]
  [TestCase(long.MinValue, "F = 9223372036854775808\n")]
  public void AULongLiteral_OnPb36_IsItsQuadOrDecimalQwordLiteral(long bits, string expected)
    => Assert.That(Emitted(Returning(IrType.U64, [], new IrReturn(new IrConst(IrType.U64, bits))), PowerBasicProfile.Pb36), Does.Contain(expected));

  [TestCase(-1L, "F&& = -1\n")]
  [TestCase(long.MinValue, "F&& = PlyJoin&&(2147483648???, 0)")]
  public void AULongLiteral_OnPb35_IsTheQuadOfItsBits(long bits, string expected)
    => Assert.That(Emitted(Returning(IrType.U64, [], new IrReturn(new IrConst(IrType.U64, bits))), PowerBasicProfile.Pb35), Does.Contain(expected));

  /// <summary>
  /// The halves of a <c>ulong</c>, which the helpers read from a <c>QUAD</c>: on pb36, where the two are
  /// distinct types, the <c>QWORD</c> is handed over as its bits.
  /// </summary>
  [Test]
  public void TheHalvesOfAULong_OnPb36_AreThoseOfItsBits() {
    var y = new IrLocal("y", IrType.U64);
    IrModule Module() => new("M", [new IrFunction("F", true, IrType.U32, [y], [], new IrBlock([
      new IrSwitch(Ref(y), [new IrSwitchSection([5], false, new IrBlock([new IrReturn(new IrConst(IrType.U32, 1))]))]),
      new IrReturn(new IrConvert(IrType.U32, Ref(y)))
    ]))]);
    var text = Emitted(Module(), PowerBasicProfile.Pb36);
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("PlyLo???(PlyAsQuad&&(y))"));
      Assert.That(text, Does.Contain(" = PlyAsQuad&&(y)\n"), "the switch reinterprets its value once");
    });
    Assert.That(Emitted(Module(), PowerBasicProfile.Pb35), Does.Not.Contain("PlyAs"));
  }

  [Test]
  public void ATableOfULongs_OnPb36_JoinsItsHalvesIntoQwords() {
    var table = new IrModuleConst("T", IrType.Array(IrType.U64), [1, unchecked((long)0xFFFFFFFF00000002UL)]);
    var text = Emitted(new IrModule("M", [new IrFunction("F", true, IrType.U64, [], [], new IrBlock([new IrReturn(new IrArrayLoad(new IrConstRef(table), new IrConst(IrType.I32, 1)))]))], [table]), PowerBasicProfile.Pb36);
    Assert.That(text, Does.Contain("T(PlyIndex) = PlyAsQword(PlyJoin&&(PlyHigh, PlyLow))"));
  }

  [Test]
  public void AnUnsignedLiteral_ReadsAndPrintsItsDigits() {
    var read = PbSyntaxReader.Procedures("FUNCTION F() AS QWORD\n  F = 18446744073709551615\nEND FUNCTION\n");
    Assert.That(PbPrinter.Print(read[0].Body), Does.Contain("F = 18446744073709551615"));
    Assert.That(PbPrinter.Print(new PbUnary("-", new PbInteger(-1) { Unsigned = true })), Is.EqualTo("-18446744073709551615"));
  }

  [TestCase(true, "PlyAsQuad&&(")]
  [TestCase(false, "PlyAsQword(")]
  public void AConversionBetweenTheLongTypes_OnPb36_KeepsTheBits(bool toSigned, string helper) {
    var (fromType, toType) = toSigned ? (IrType.U64, IrType.I64) : (IrType.I64, IrType.U64);
    var x = new IrLocal("x", fromType);
    var emitted = Emitted(Returning(toType, [x], new IrReturn(new IrConvert(toType, Ref(x)))), PowerBasicProfile.Pb36);
    Assert.That(emitted, Does.Contain(helper));
    Assert.That(Emitted(Returning(toType, [x], new IrReturn(new IrConvert(toType, Ref(x)))), PowerBasicProfile.Pb35), Does.Not.Contain("PlyAs"));
  }

  [Test]
  public void HighWordAndJoinWords_AreTheirHelpers() {
    var s = new IrLocal("s", IrType.I64);
    var high = new IrIntrinsic(IrIntrinsicOp.HighWord, IrType.U32, [Ref(s)]);
    var joined = new IrIntrinsic(IrIntrinsicOp.JoinWords, IrType.I64, [high, new IrConvert(IrType.U32, Ref(s), IrConversion.Wrap)]);
    Assert.That(Emitted(Returning(IrType.I64, [s], new IrReturn(joined))), Does.Contain("F&& = PlyJoin&&(PlyHi???(s), PlyLo???(s))"));
  }

  [Test]
  public void TheHalves_AreSplitAndJoinedThroughAnExt() {
    var s = new IrLocal("s", IrType.I64);
    var text = Emitted(Returning(IrType.U32, [s], new IrReturn(new IrIntrinsic(IrIntrinsicOp.HighWord, IrType.U32, [Ref(s)]))));
    Assert.That(text, Does.Contain("d = INT(e / 4294967296##)").And.Not.Contain("PlyJoin"));
  }

  [Test]
  public void ASwitchOnALong_ComparesItsHalves() {
    var (s, r) = (new IrLocal("s", IrType.I64), new IrLocal("r", IrType.I32));
    var choice = new IrSwitch(Ref(s), [
      new IrSwitchSection([1, 4294967296], false, new IrBlock([new IrAssign(r, new IrConst(IrType.I32, 1)), new IrBreak()])),
      new IrSwitchSection([], true, new IrBlock([new IrAssign(r, new IrConst(IrType.I32, 2)), new IrBreak()]))
    ]);
    var text = Emitted(new IrModule("M", [new IrFunction("F", true, IrType.I32, [s], [r], new IrBlock([new IrDeclare(r, null), choice, new IrReturn(Ref(r))]))]));
    Assert.That(text, Does.Contain("tmp = PlyHi???(s)").And.Contain("tmp2 = PlyLo???(s)")
      .And.Contain("IF (tmp = 0 AND tmp2 = 1) OR (tmp = 1 AND tmp2 = 0) THEN").And.Contain("ELSE\n    r = 2").And.Not.Contain("SELECT"));
  }

  [Test]
  public void ASwitchOnALong_WithOnlyADefault_IsItsBody() {
    var (s, r) = (new IrLocal("s", IrType.I64), new IrLocal("r", IrType.I32));
    var choice = new IrSwitch(Ref(s), [new IrSwitchSection([], true, new IrBlock([new IrAssign(r, new IrConst(IrType.I32, 2)), new IrBreak()]))]);
    var text = Emitted(new IrModule("M", [new IrFunction("F", true, IrType.I32, [s], [r], new IrBlock([new IrDeclare(r, null), choice, new IrReturn(Ref(r))]))]));
    Assert.That(text, Does.Contain("  r = 2\n").And.Not.Contain("IF").And.Not.Contain("SELECT"));
  }

  [Test]
  public void ATableOfLongs_IsReadAsHalves() {
    var table = new IrModuleConst("T", IrType.Array(IrType.U64), [1, unchecked((long)0xFFFFFFFF00000002UL)]);
    var text = Emitted(new IrModule("M", [new IrFunction("F", true, IrType.U64, [], [], new IrBlock([new IrReturn(new IrArrayLoad(new IrConstRef(table), new IrConst(IrType.I32, 1)))]))], [table]));
    Assert.That(text, Does.Contain("DATA 0, 1, 4294967295, 2").And.Contain("READ PlyHigh\n    READ PlyLow\n    T(PlyIndex) = PlyJoin&&(PlyHigh, PlyLow)")
      .And.Contain("LOCAL PlyIndex AS LONG, PlyHigh AS DWORD, PlyLow AS DWORD"));
  }

  [Test]
  public void AThrowOfALibraryException_WithAConstantMessage_IsItsError() {
    var created = new IrNew(IrType.Object(IrExceptionClass.OverflowException), IrExceptionClass.Constructor(IrExceptionClass.OverflowException, 1), [new IrStrConst("integer overflow")]);
    Assert.That(Emitted(Returning(IrType.Void, [], new IrThrow(created))), Does.Contain("ERROR 6"));
  }

  [Test]
  public void AThrowOfALibraryException_WithAComputedMessage_WritesTheMessage() {
    var text = new IrLocal("text", IrType.String);
    var created = new IrNew(IrType.Object(IrExceptionClass.OverflowException), IrExceptionClass.Constructor(IrExceptionClass.OverflowException, 1), [new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [Ref(text), new IrStrConst("!")])]);
    Assert.That(Problems(Returning(IrType.Void, [text], new IrThrow(created))), Is.Empty);
  }

  [Test]
  public void ALambdaCalledInPlace_IsWrittenWhereItIsCalled() {
    var (a, before, after) = (new IrLocal("a", IrType.I32), new IrLocal("$before", IrType.I32), new IrLocal("$after", IrType.I32));
    var lambda = new IrLambda(IrType.Function(IrType.I32), [a], [], [before, after], new IrBlock([
      new IrDeclare(before, Ref(a)),
      new IrDeclare(after, new IrBinary(IrBinaryOp.Add, Ref(before), new IrConst(IrType.I32, 1))),
      new IrAssign(a, Ref(after)),
      new IrReturn(Ref(before))
    ]));
    var text = Emitted(Returning(IrType.I32, [a], new IrReturn(new IrBinary(IrBinaryOp.Add, new IrInvoke(IrType.I32, lambda, []), Ref(a)))));
    Assert.That(text, Does.Contain("before = a\n").And.Contain("after = before + 1\n").And.Contain("a = after\n").And.Contain("LOCAL before AS LONG, after AS LONG"));
  }

  [Test]
  public void ALambdaThatBranchesAndAssignsItsCapture_IsRefused() {
    var a = new IrLocal("a", IrType.I32);
    var lambda = new IrLambda(IrType.Function(IrType.I32), [a], [], [], new IrBlock([
      new IrIf(new IrConst(IrType.Bool, 1), new IrBlock([new IrAssign(a, new IrConst(IrType.I32, 1))]), null),
      new IrReturn(Ref(a))
    ]));
    // Not in place, it is a function value (#3744), whose closure would copy the variable it assigns.
    Assert.That(Problems(Returning(IrType.I32, [a], new IrReturn(new IrInvoke(IrType.I32, lambda, [])))), Does.Contain("captures the variable 'a', which is assigned"));
  }

  [Test]
  public void ALambdaWithoutAReturnAtItsEnd_IsAFunctionValue() {
    var lambda = new IrLambda(IrType.Function(IrType.I32), [], [], [], new IrBlock([]));
    Assert.That(Problems(Returning(IrType.I32, [], new IrReturn(new IrInvoke(IrType.I32, lambda, [])))), Is.Empty);
  }

  [Test]
  public void UnusedDeclarations_RemovesAHelperTypeNothingDeclares_AndKeepsOneThatIsDeclared() {
    var words = new PbRecord("PlyWords", false, [new("lo", new("DWORD"))]) { IsHelper = true };
    var unused = new PbRecord("PlyQuad", true, [new("w", new("PlyWords"))]) { IsHelper = true };
    var own = new PbRecord("Point", false, [new("x", new("LONG"))]);
    var main = new PbMain([new PbLocal([new("p", new("Point"))])]);
    var applied = new List<string>();
    var module = new PbModule("M", [], [words, unused, own, main]);
    var result = new PowerBasicUnusedDeclarations().Run(module, PowerBasicProfile.Default, applied.Add);
    Assert.That(result.Declarations, Is.EqualTo(new PbDeclaration[] { own, main }));
    Assert.That(applied, Is.EqualTo(new[] { "removed the helper type PlyQuad, which nothing declares", "removed the helper type PlyWords, which nothing declares" }));
  }

  [Test]
  public void UnusedDeclarations_CountsTheTypesOfParametersAndSharedVariables() {
    var parameterType = new PbRecord("A", false, [new("x", new("LONG"))]) { IsHelper = true };
    var sharedType = new PbRecord("B", false, [new("x", new("LONG"))]) { IsHelper = true };
    var procedure = new PbProcedure("S", [new(false, "a", new("A"))], null, []);
    var shared = new PbShared(new("b", new("B")));
    var module = new PbModule("M", [], [parameterType, sharedType, procedure, shared]);
    Assert.That(new PowerBasicUnusedDeclarations().Run(module, PowerBasicProfile.Default, _ => { }), Is.SameAs(module));
  }

  [Test]
  public void Records_ArePrintedAheadOfTheDeclareLines_AndReadBack() {
    const string text = "' M\n\nTYPE P\n  x AS LONG\n  y AS QUAD\nEND TYPE\n\nUNION U\n  p AS P\n  d AS DOUBLE\nEND UNION\n\nDECLARE SUB S()\n\nSUB S()\n  LOCAL u AS U\n  u.p.x = 1\nEND SUB\n";
    var module = PbSyntaxReader.Module("M", text);
    Assert.That(module.Declarations.OfType<PbRecord>().Select(record => (record.Name, record.IsUnion, record.Fields.Count)), Is.EqualTo(new[] { ("P", false, 2), ("U", true, 2) }));
    Assert.That(PbPrinter.Print(module), Is.EqualTo(text));
  }

  [Test]
  public void Declarations_ReadTypesAndProcedures() {
    var declarations = PbSyntaxReader.Declarations("TYPE P\n  x AS LONG\nEND TYPE\n\nSUB S()\nEND SUB\n");
    Assert.That(declarations.Select(declaration => declaration.GetType()), Is.EqualTo(new[] { typeof(PbRecord), typeof(PbProcedure) }));
    Assert.That(() => PbSyntaxReader.Declarations(null!), Throws.ArgumentNullException);
  }

  [TestCase("TYPE P\n  x AS LONG\n", "END TYPE")]
  [TestCase("UNION U\n  x AS LONG\n", "END UNION")]
  [TestCase("TYPE P\n  x AS LONG", "END TYPE")]
  [TestCase("TYPE P Q\nEND TYPE\n", "the end of the line")]
  [TestCase("TYPE P\n  x LONG\nEND TYPE\n", "expected 'AS'")]
  [TestCase("TYPE P\n  x AS LONG y\nEND TYPE\n", "the end of the line")]
  [TestCase("TYPE\nEND TYPE\n", "expected an operand after TYPE")]
  public void Records_RefuseWhatThePrinterDoesNotWrite(string text, string message)
    => Assert.That(() => PbSyntaxReader.Declarations(text), Throws.TypeOf<FormatException>().With.Message.Contains(message));

  [Test]
  public void Procedures_RefuseAType()
    => Assert.That(() => PbSyntaxReader.Procedures("TYPE P\n  x AS LONG\nEND TYPE\n"), Throws.TypeOf<FormatException>().With.Message.Contains("found the type 'P'"));

}
