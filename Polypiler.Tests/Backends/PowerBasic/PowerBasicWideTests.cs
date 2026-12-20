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
/// The 64-bit integers of the PowerBASIC backend: a <c>QUAD</c> in signatures and an <c>EXT</c> in the
/// locals of pb35, computed by the limb library on their 32-bit halves, which helpers split and join;
/// refused on pb36. And the <c>TYPE</c> and <c>UNION</c> declarations of the syntax tree.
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
  public void ALongLocal_IsAnExt() {
    var (a, x) = (new IrLocal("a", IrType.I64), new IrLocal("x", IrType.U64));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I64, [a], [x], new IrBlock([new IrDeclare(x, new IrConvert(IrType.U64, Ref(a), IrConversion.Wrap)), new IrReturn(new IrConvert(IrType.I64, Ref(x), IrConversion.Wrap))]))]);
    Assert.That(Emitted(module), Does.Contain("FUNCTION F&&(BYVAL a AS QUAD)\n  LOCAL x AS EXT\n  x = a\n"));
  }

  [Test]
  public void AChangedLongParameter_IsCopiedIntoAnExt_AndAnyOtherKeptAsItIs() {
    var (a, b) = (new IrLocal("a", IrType.I64), new IrLocal("b", IrType.I64));
    var module = Returning(IrType.I64, [a, b], new IrAssign(a, Ref(b)), new IrReturn(Ref(a)));
    Assert.That(Emitted(module), Does.Contain("FUNCTION F&&(BYVAL aIn AS QUAD, BYVAL b AS QUAD)\n  LOCAL a AS EXT\n  a = aIn\n  a = b\n"));
    var (n, m) = (new IrLocal("n", IrType.I32), new IrLocal("m", IrType.I32));
    Assert.That(Emitted(Returning(IrType.I32, [n, m], new IrAssign(n, Ref(m)), new IrReturn(Ref(n)))), Does.Contain("FUNCTION F&(BYVAL n AS LONG, BYVAL m AS LONG)\n  n = m\n"));
  }

  [Test]
  public void ALongParameter_OfABodyThatStoresALong_IsReadThroughTheQuadHelper() {
    var longs = IrType.Array(IrType.I64);
    var (data, value) = (new IrLocal("data", longs), new IrLocal("value", IrType.I64));
    var stored = Returning(IrType.Void, [data, value], new IrStore(Ref(data), new IrConst(IrType.I32, 0), Ref(value)));
    var expected = "SUB F(data_() AS QUAD, BYVAL valueIn AS QUAD)\n  LOCAL value AS EXT";
    Assert.That(Emitted(stored), Does.Contain(expected).And.Contain("  value = PlyQuad&&(valueIn)\n").And.Contain("FUNCTION PlyQuad&&("));
    var filled = Returning(IrType.Void, [data, value], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [Ref(data), Ref(value)])));
    Assert.That(Emitted(filled), Does.Contain("  value = PlyQuad&&(valueIn)\n"));
    var global = new IrGlobal("Last", IrType.I64, null);
    var kept = new IrModule("M", [new IrFunction("F", true, IrType.Void, [value], [], new IrBlock([new IrGlobalAssign(global, Ref(value))]))]) { Globals = [global] };
    Assert.That(Emitted(kept), Does.Contain("  value = PlyQuad&&(valueIn)\n"));
  }

  [Test]
  public void ALongParameter_OfABodyThatStoresNoLong_IsReadAsItIs() {
    var ints = IrType.Array(IrType.I32);
    var (data, value) = (new IrLocal("data", ints), new IrLocal("value", IrType.I64));
    var module = Returning(IrType.Void, [data, value], new IrStore(Ref(data), new IrConst(IrType.I32, 0), new IrConvert(IrType.I32, Ref(value), IrConversion.Wrap)));
    Assert.That(Emitted(module), Does.Contain("BYVAL value AS QUAD").And.Not.Contain("PlyQuad&&"));
  }

  [Test]
  public void ALong_IsRefusedOnPb36() {
    Assert.That(PowerBasicProfile.Pb35.CarriesQuad, Is.True);
    Assert.That(PowerBasicProfile.Pb36.CarriesQuad, Is.False);
    var a = new IrLocal("a", IrType.I64);
    var problems = PowerBasicEmitter.Check(Returning(IrType.I64, [a], new IrReturn(Ref(a))), PowerBasicProfile.Pb36).Select(problem => problem.ToString()).ToList();
    Assert.That(problems, Has.Some.Contains("type 'i64' has no PowerBASIC representation in profile 'powerbasic/pb36'").And.Some.Contains("Hawkynt/PB-Compiler#923"));
  }

  [TestCase(5L, "F&& = 5")]
  [TestCase(-2147483648L, "F&& = &H80000000&")]
  [TestCase(4294967296L, "F&& = PlyJoin&&(1, 0)")]
  [TestCase(-1L - 2147483648L, "F&& = PlyJoin&&(4294967295???, 2147483647)")]
  [TestCase(long.MinValue, "F&& = PlyJoin&&(2147483648???, 0)")]
  public void ALongLiteral_IsALongOrJoinedFromItsHalves(long value, string expected)
    => Assert.That(Emitted(Returning(IrType.I64, [], new IrReturn(new IrConst(IrType.I64, value)))), Does.Contain(expected));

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
  public void AThrowOfALibraryException_WithAComputedMessage_IsRefused() {
    var text = new IrLocal("text", IrType.String);
    var created = new IrNew(IrType.Object(IrExceptionClass.OverflowException), IrExceptionClass.Constructor(IrExceptionClass.OverflowException, 1), [new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [Ref(text), new IrStrConst("!")])]);
    Assert.That(Problems(Returning(IrType.Void, [text], new IrThrow(created))), Does.Contain("other than a new library exception with constant arguments"));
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
  public void ALambdaThatBranches_IsRefused() {
    var a = new IrLocal("a", IrType.I32);
    var lambda = new IrLambda(IrType.Function(IrType.I32), [a], [], [], new IrBlock([
      new IrIf(new IrConst(IrType.Bool, 1), new IrBlock([new IrAssign(a, new IrConst(IrType.I32, 1))]), null),
      new IrReturn(Ref(a))
    ]));
    Assert.That(Problems(Returning(IrType.I32, [a], new IrReturn(new IrInvoke(IrType.I32, lambda, [])))), Does.Contain("'Invoke' cannot be expressed"));
  }

  [Test]
  public void ALambdaReturningNothing_IsRefused() {
    var lambda = new IrLambda(IrType.Function(IrType.I32), [], [], [], new IrBlock([]));
    Assert.That(Problems(Returning(IrType.I32, [], new IrReturn(new IrInvoke(IrType.I32, lambda, [])))), Does.Contain("'Invoke' cannot be expressed"));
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
