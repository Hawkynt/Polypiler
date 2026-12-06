using System;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Frontends.VBScript;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// A variant that holds an array, the tag <c>Sequence</c>, as the VBScript array itself (#1839): the
/// scripts of #1822, whose <c>Variant</c>s carry arrays between procedures, translated from VBScript
/// back to VBScript print what the source prints under cscript.
/// </summary>
[TestFixture]
public sealed class VBScriptSequenceVariantTests {

  private static readonly IrType _array = IrType.Array(IrType.Variant);

  /// <summary>Scripts beyond #1822's: the boundaries of the array's length, and stores through a parameter shared with its caller.</summary>
  private static readonly object[] _more = [
    new object[] { "Function Size(a)\n  Size = UBound(a) - LBound(a) + 1\nEnd Function\nWScript.Echo Size(Split(\"\")) & Size(Array(9)) & Size(Split(\"a b\", \" \"))\n", "012" },
    new object[] { "Sub Twice(a, b)\n  a(0) = 1\n  b(0) = 2\nEnd Sub\nDim x\nx = Array(0)\nTwice x, x\nWScript.Echo x(0)\n", "2" },
    new object[] { "Function Swap(a)\n  Dim t\n  t = a(0) : a(0) = a(1) : a(1) = t\n  Swap = a\nEnd Function\nDim x, y\nx = Array(1, 2)\ny = Swap(x)\ny(0) = 5\nWScript.Echo x(0) & x(1) & y(0)\n", "215" },
    new object[] { "Sub SetFirst(a)\n  a(0) = 9\nEnd Sub\nFunction F()\n  Dim x\n  x = Array(1, 2)\n  SetFirst x\n  F = x(0)\nEnd Function\nWScript.Echo F()\n", "9" },
    // Under On Error Resume Next the failed test of a kind leaves the statement: no native error of the rest replaces its 13, and r keeps Empty.
    new object[] { "Function Ops(a)\n  On Error Resume Next\n  Dim r, s\n  r = a + 1 : s = s & Err.Number : Err.Clear\n  r = -a : s = s & Err.Number & IsEmpty(r)\n  Ops = s\nEnd Function\nWScript.Echo Ops(Array(1))\n", "1313True" }
  ];

  /// <summary>A module that makes a variant of an array, with the functions given.</summary>
  private static IrModule WithSequences(params IrFunction[] functions) {
    var array = L("arr", _array);
    return new("M", [.. functions, Function("made", IrType.Variant, [array], new IrReturn(new IrVariantOf(IrVariantTag.Sequence, R(array))))]);
  }

  /// <summary>A procedure that stores into the array its variant parameter holds, and gives the parameter another value when asked.</summary>
  private static IrFunction Storing(bool assigns) {
    var a = L("a", IrType.Variant);
    var store = new IrStore(new IrVariantValue(R(a), IrVariantTag.Sequence), I(0), new IrVariantOf(IrVariantTag.I32, I(9)));
    return assigns ? Function("s", IrType.Void, [a], store, new IrAssign(a, new IrVariantOf(IrVariantTag.Empty, null))) : Function("s", IrType.Void, [a], store);
  }

  [Test]
  public void AVariantOfAnArray_IsTheArray()
    => Assert.That(Emit(WithSequences()), Does.Contain("made = arr"));

  [Test]
  public void ThePayloadOfAVariable_IsReadWhereItLies_AfterATestForAnArray() {
    var v = L("v", IrType.Variant);
    var written = Emit(WithSequences(Function("f", _array, [v], new IrReturn(new IrVariantValue(R(v), IrVariantTag.Sequence)))));
    Assert.That(written, Does.Contain("If Not IsArray(v) Then Err.Raise vbObjectError + 1006"));
    Assert.That(written, Does.Contain("f = v"));
    Assert.That(written, Does.Not.Contain("ply_v1"));
  }

  [Test]
  public void ThePayloadOfAnotherValue_IsHeldOnce_AndTestedForAnArray() {
    var written = Emit(WithSequences(
      Function("g", IrType.Variant, [], new IrReturn(new IrVariantOf(IrVariantTag.Empty, null))),
      Function("f", _array, [], new IrReturn(new IrVariantValue(new IrCall("g", IrType.Variant, []), IrVariantTag.Sequence)))));
    Assert.That(written, Does.Contain("If Not IsArray(ply_v1) Then Err.Raise vbObjectError + 1006"));
  }

  [Test]
  public void ATestedPayload_IsReadWithoutATest() {
    var v = L("v", IrType.Variant);
    var written = Emit(WithSequences(Function("f", _array, [v], new IrReturn(new IrVariantValue(R(v), IrVariantTag.Sequence) { IsTested = true }))));
    Assert.That(written, Does.Not.Contain("IsArray"));
  }

  [Test]
  public void TheTag_IsReadThroughTheHelper_WhereVariantsHoldArrays() {
    var v = L("v", IrType.Variant);
    var tag = Function("t", IrType.I32, [v], new IrReturn(new IrVariantTagOf(R(v))));
    var written = Emit(WithSequences(tag));
    Assert.That(written, Does.Contain("t = ply_vtag(v)"));
    Assert.That(written, Does.Contain("If IsArray(v) Then ply_vtag = 257 Else ply_vtag = VarType(v)"));
    Assert.That(Emit(new IrModule("M", [tag])), Does.Contain("t = VarType(v)").And.Not.Contain("ply_vtag"));
  }

  [Test]
  public void AParameterWhoseArrayIsStoredInto_IsByRef()
    => Assert.That(Emit(WithSequences(Storing(false))), Does.Contain("Sub s(ByRef a)"));

  [Test]
  public void AParameterGivenAnotherValue_StaysByVal()
    => Assert.That(Emit(WithSequences(Storing(true))), Does.Contain("Sub s(ByVal a)"));

  [Test]
  public void AParameterOfAModuleWithoutVariantsOfArrays_StaysByVal()
    => Assert.That(Emit(new IrModule("M", [Storing(false)])), Does.Contain("Sub s(ByVal a)"));

  [Test]
  public void AParameterNotAVariant_StaysByVal() {
    var n = L("n", IrType.I32);
    Assert.That(Emit(WithSequences(Function("h", IrType.I32, [n], new IrReturn(R(n))))), Does.Contain("Function h(ByVal n)"));
  }

  [TestCaseSource(nameof(_more))]
  public void TheMoreScripts_TranslateToVBScript(string script, string cscript)
    => Assert.That(VBScriptEmitter.Check(Imported(script)), Is.Empty);

  [TestCaseSource(nameof(_more))]
  [Category("EndToEnd")]
  public void TheMoreScripts_PrintWhatTheSourcePrints(string script, string cscript)
    => Assert.That(string.Join("\n", RunLines(LegalizedEmit(Imported(script)), "Main")), Is.EqualTo(cscript));

  private static IrModule Imported(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    return result.Module!;
  }

  [TestCaseSource(typeof(VBScriptVariantArraysOutsideTests), nameof(VBScriptVariantArraysOutsideTests.Scripts))]
  public void TheScript_TranslatesToVBScript(string script, string cscript, string? wine)
    => Assert.That(VBScriptEmitter.Check(Imported(script)), Is.Empty);

  [TestCaseSource(typeof(VBScriptVariantArraysOutsideTests), nameof(VBScriptVariantArraysOutsideTests.Scripts))]
  [Category("EndToEnd")]
  public void TheTranslation_PrintsWhatTheSourcePrints(string script, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {cscript}.");
    Assert.That(string.Join("\n", RunLines(LegalizedEmit(Imported(script)), "Main")), Is.EqualTo(cscript));
  }

}
