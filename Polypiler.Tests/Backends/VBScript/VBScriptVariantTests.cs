using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// The dynamic type of the IR as VBScript's own <c>Variant</c> (#1592): a value is its payload
/// through the conversion function of its tag, the tag is <c>VarType</c>, a payload of a tag not
/// tested is read after a test that throws the invalid cast; the tags VBScript has no subtype of are
/// refused. With them the conversions of Visual Basic's text and numbers that VBScript has itself.
/// </summary>
[TestFixture]
public sealed class VBScriptVariantTests {

  private static IrExpr Of(IrVariantTag tag, IrExpr? value = null) => new IrVariantOf(tag, value);

  private static IrModule Made(IrExpr value) => Returning(IrType.Variant, [], value);

  private static IReadOnlyList<Diagnostic> Problems(IrModule module) => VBScriptEmitter.Check(module);

  private static IEnumerable<TestCaseData> Payloads() {
    yield return new TestCaseData(IrVariantTag.I16, C(IrType.I16, 5), "CInt(5)");
    yield return new TestCaseData(IrVariantTag.I32, I(5), "CLng(5)");
    yield return new TestCaseData(IrVariantTag.F32, F32(1.5f), "CSng(1.5)");
    yield return new TestCaseData(IrVariantTag.F64, F64(1.5), "CDbl(1.5)");
    yield return new TestCaseData(IrVariantTag.Bool, B(true), "CBool(True)");
    yield return new TestCaseData(IrVariantTag.U8, C(IrType.U8, 7), "CByte(7)");
    yield return new TestCaseData(IrVariantTag.String, new IrStrConst("a"), "CStr(\"a\")");
    yield return new TestCaseData(IrVariantTag.Currency, C(IrType.I64, 12345), "CCur(CDbl(12345) / 10000)");
    yield return new TestCaseData(IrVariantTag.Date, F64(2.5), "CDate(2.5)");
  }

  [TestCaseSource(nameof(Payloads))]
  public void AValue_IsItsPayloadThroughTheConversionOfItsTag(IrVariantTag tag, IrExpr payload, string written)
    => Assert.That(Emit(Made(Of(tag, payload))), Does.Contain("f = " + written));

  [TestCase(IrVariantTag.Empty, "Empty")]
  [TestCase(IrVariantTag.Null, "Null")]
  public void EmptyAndNull_AreVBScripts(IrVariantTag tag, string written)
    => Assert.That(Emit(Made(Of(tag))), Does.Contain("f = " + written));

  [TestCase(IrVariantTag.I64)]
  [TestCase(IrVariantTag.U64)]
  [TestCase(IrVariantTag.Decimal)]
  [TestCase(IrVariantTag.Undefined)]
  [TestCase(IrVariantTag.BigInt)]
  public void ATagVBScriptHasNoSubtypeOf_IsRefused(IrVariantTag tag) {
    var payload = IrVariants.PayloadType(tag) is { } type ? new IrLocalRef(L("p", type)) : null;
    var parameters = payload is IrLocalRef { Local: var local } ? new[] { local } : [];
    var made = Problems(Returning(IrType.Variant, parameters, Of(tag, payload)));
    Assert.That(made.Select(problem => problem.Message), Has.Some.Contain($"a variant of the tag {tag}, which VBScript has no subtype of"));
    var v = L("v", IrType.Variant);
    if (IrVariants.PayloadType(tag) is { } read)
      Assert.That(Problems(Returning(read, [v], new IrVariantValue(new IrLocalRef(v), tag))), Is.Not.Empty);
  }

  /// <summary>
  /// An object in a variant (#1592) is the reference itself, which VBScript's <c>Variant</c> holds; in a
  /// module whose variants hold objects every store of a variant goes through <c>ply_let</c>, which sets
  /// an object and lets any other value, and into a member of an object through a temporary, as
  /// VBScript passes a member by value.
  /// </summary>
  [Test]
  public void AnObjectInAVariant_IsSetWhereItIsStored() {
    var nothing = new IrNull(IrVariants.RootObjectType);
    var returned = Emit(Made(Of(IrVariantTag.Object, nothing)));
    Assert.That(returned, Does.Contain("ply_let f, Nothing").And.Contain("Sub ply_let(ByRef d, ByVal s)"));
    var v = L("v", IrType.Variant);
    Assert.That(Emit(Returning(IrVariants.RootObjectType, [v], new IrVariantValue(new IrLocalRef(v), IrVariantTag.Object) { IsTested = true })), Does.Contain("Set f = v"));

    var type = new IrClassType("Box");
    type.Inherit(null, []);
    var field = new IrField("item", IrType.Variant, false);
    type.Define([field]);
    var constructor = new IrConstructor("Box..ctor");
    type.DefineMembers([constructor], [], [], []);
    var me = L("me", IrType.Object(type));
    var box = L("b", IrType.Object(type));
    var module = new IrModule("M", [
      Function("Box..ctor", IrType.Void, [me]),
      Function("f", IrType.Variant, [],
        new IrDeclare(box, new IrNew(IrType.Object(type), constructor, [])),
        new IrFieldStore(new IrLocalRef(box), field, Of(IrVariantTag.Object, new IrLocalRef(box))),
        new IrReturn(new IrFieldLoad(new IrLocalRef(box), field)))
    ]) { Types = [type] };
    Assert.That(Emit(module), Does.Contain("ply_let ply_v").And.Contain(".item = ply_v").And.Contain("If IsObject(ply_v"));
  }

  [Test]
  public void ATagVBScriptHasNoSubtypeOf_InAGlobal_IsRefusedInTheModule() {
    var global = new IrGlobal("g", IrType.Variant, Of(IrVariantTag.I64, C(IrType.I64, 1)));
    var problems = Problems(new IrModule("M", [Function("f", IrType.I32, [], new IrReturn(I(0)))]) { Globals = [global] });
    Assert.That(problems.Select(problem => problem.Cause), Has.Some.EqualTo("M"));
  }

  [Test]
  public void TheTag_IsVarType() {
    var v = L("v", IrType.Variant);
    Assert.That(Emit(Returning(IrType.I32, [v], new IrVariantTagOf(new IrLocalRef(v)))), Does.Contain("f = VarType(v)"));
  }

  [Test]
  public void APayloadOfATestedTag_IsItsConversion_AndOfAnUntestedOne_TestsTheTagFirst() {
    var v = L("v", IrType.Variant);
    var tested = Emit(Returning(IrType.I32, [v], new IrVariantValue(new IrLocalRef(v), IrVariantTag.I32) { IsTested = true }));
    Assert.That(tested, Does.Contain("f = CLng(v)").And.Not.Contain("VarType"));
    var untested = Emit(Returning(IrType.I32, [v], new IrVariantValue(new IrLocalRef(v), IrVariantTag.I32)));
    Assert.That(untested, Does.Contain("If VarType(ply_v1) <> 3 Then Err.Raise vbObjectError + 1006, \"InvalidCastException\""));
    Assert.That(Emit(Returning(IrType.I64.As(IrLogicalType.Currency), [v], new IrVariantValue(new IrLocalRef(v), IrVariantTag.Currency) { IsTested = true })), Does.Contain("Round(CDbl(v) * 10000)"));
    Assert.That(Emit(Returning(IrType.F64.As(IrLogicalType.Date), [v], new IrVariantValue(new IrLocalRef(v), IrVariantTag.Date) { IsTested = true })), Does.Contain("f = CDbl(v)"));
  }

  [Test]
  public void AVariantLocal_AndANewArrayOfThem_AreEmpty() {
    var local = L("x", IrType.Variant);
    var array = L("a", IrType.Array(IrType.Variant));
    var module = new IrModule("M", [Function("f", IrType.Variant, [],
      new IrDeclare(local, null),
      new IrDeclare(array, new IrNewArray(IrType.Array(IrType.Variant), I(2))),
      new IrReturn(new IrLocalRef(local)))]);
    Assert.That(Emit(module), Does.Contain("x = Empty").And.Contain(", Empty)"));
  }

  private static IrExpr Radix(IrExpr value, int radix, int digits, bool upper, RadixMode mode)
    => new IrIntrinsic(IrIntrinsicOp.FormatRadix, IrType.String, [value, I(radix), I(digits), B(upper), I((int)mode)]);

  [Test]
  public void TheConversionsOfText_AreVBScriptsOwn() {
    var x = L("x", IrType.F64);
    var s = L("s", IrType.String);
    Assert.That(Emit(Returning(IrType.String, [x], new IrIntrinsic(IrIntrinsicOp.FormatVisualBasic, IrType.String, [new IrLocalRef(x), I(44)]))), Does.Contain("ply_fmt_vb(CDbl(x), 44)"));
    var y = L("y", IrType.F32);
    var n = L("n", IrType.I32);
    var m = L("m", IrType.I16);
    Assert.That(Emit(Returning(IrType.String, [y], new IrIntrinsic(IrIntrinsicOp.FormatVisualBasic, IrType.String, [new IrLocalRef(y), I(46)]))), Does.Contain("ply_fmt_vb(CSng(y), 46)"));
    Assert.That(Emit(Returning(IrType.String, [n], Radix(new IrLocalRef(n), 16, 1, true, RadixMode.TwoComplement))), Does.Contain("ply_fmt_radix(n, 16, 1, True, True, 32)"));
    Assert.That(Emit(Returning(IrType.String, [m], Radix(new IrLocalRef(m), 10, 1, false, RadixMode.SignMagnitude))), Does.Contain("ply_fmt_radix(m, 10, 1, False, False, 16)"));
    Assert.That(Emit(Returning(IrType.F64, [s], new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.F64, [new IrLocalRef(s)]))), Does.Contain("f = ply_parse_num(s)"));
    Assert.That(Emit(Returning(IrType.F32, [s], new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.F32, [new IrLocalRef(s)]))), Does.Contain("CSng(ply_parse_num(s))"));
    Assert.That(Emit(Returning(IrType.F64, [x], new IrIntrinsic(IrIntrinsicOp.RoundDigits, IrType.F64, [new IrLocalRef(x), I(2), I(0)]))), Does.Contain("f = Round(CDbl(x), 2)"));
    Assert.That(Emit(Returning(IrType.F32, [y], new IrIntrinsic(IrIntrinsicOp.RoundDigits, IrType.F32, [new IrLocalRef(y), I(2), I(0)]))), Does.Contain("CSng(Round(CDbl(y), 2))"));
    Assert.That(LegalizedEmit(Returning(IrType.F64, [x], new IrIntrinsic(IrIntrinsicOp.Pow, IrType.F64, [new IrLocalRef(x), F64(2)]))), Does.Contain("(CDbl(x) ^ CDbl(2.0))"));
  }

  [Test]
  public void AConversionOfTextVBScriptHasNoneOf_IsRefused() {
    var n = L("n", IrType.I32);
    var s = L("s", IrType.String);
    var x = L("x", IrType.F64);
    Assert.That(Problems(Returning(IrType.String, [n], new IrIntrinsic(IrIntrinsicOp.FormatRadix, IrType.String, [new IrLocalRef(n), new IrLocalRef(n), I(1), B(true), I(0)]))), Is.Not.Empty, "a radix that is no constant");
    Assert.That(Problems(Returning(IrType.I32, [s], new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.I32, [new IrLocalRef(s)]))), Is.Not.Empty, "an integer read from text");
    Assert.That(Problems(Returning(IrType.F64, [x], new IrIntrinsic(IrIntrinsicOp.RoundDigits, IrType.F64, [new IrLocalRef(x), I(2), I(1)]))), Is.Not.Empty, "away from zero");
  }

  /// <summary>Windows Script Host computes what the IR does with every subtype, the tests of tags and the conversions of text.</summary>
  [Test, Category("EndToEnd")]
  public void TheVariantsAndConversions_RunLive() {
    var v = L("v", IrType.Variant);
    IrFunction Make(string name, IrVariantTag tag, IrExpr? payload) => Function(name, IrType.Variant, [], new IrReturn(Of(tag, payload)));
    IrFunction Text(string name, IrType type, IrExpr value) => Function(name, type, [], new IrReturn(value));
    var module = new IrModule("M", [
      Make("vi16", IrVariantTag.I16, C(IrType.I16, 5)), Make("vi32", IrVariantTag.I32, I(5)), Make("vf32", IrVariantTag.F32, F32(1.5f)),
      Make("vf64", IrVariantTag.F64, F64(1.5)), Make("vbool", IrVariantTag.Bool, B(true)), Make("vu8", IrVariantTag.U8, C(IrType.U8, 7)),
      Make("vstr", IrVariantTag.String, new IrStrConst("a")), Make("vcur", IrVariantTag.Currency, C(IrType.I64, 12345)),
      Make("vdate", IrVariantTag.Date, F64(2.5)), Make("vempty", IrVariantTag.Empty, null), Make("vnull", IrVariantTag.Null, null),
      Function("tag", IrType.I32, [v], new IrReturn(new IrVariantTagOf(new IrLocalRef(v)))),
      Function("aslong", IrType.I32, [v], new IrReturn(Bin(IrBinaryOp.Add, new IrVariantValue(new IrLocalRef(v), IrVariantTag.I32), I(1)))),
      Function("cents", IrType.I64.As(IrLogicalType.Currency), [v], new IrReturn(new IrVariantValue(new IrLocalRef(v), IrVariantTag.Currency) { IsTested = true })),
      Text("hexa", IrType.String, Radix(I(-1), 16, 1, true, RadixMode.TwoComplement)),
      Text("dec", IrType.String, Radix(I(-42), 10, 1, false, RadixMode.SignMagnitude)),
      Text("bin", IrType.String, Radix(I(5), 2, 8, false, RadixMode.SignMagnitude)),
      Text("hexzero", IrType.String, Radix(C(IrType.I16, 0), 16, 1, true, RadixMode.TwoComplement)),
      Text("dbl", IrType.String, new IrIntrinsic(IrIntrinsicOp.FormatVisualBasic, IrType.String, [F64(1.5), I(44)])),
      Text("sng", IrType.String, new IrIntrinsic(IrIntrinsicOp.FormatVisualBasic, IrType.String, [F32(0.1f), I(46)])),
      Text("parsed", IrType.F64, new IrIntrinsic(IrIntrinsicOp.ParseDotNet, IrType.F64, [new IrStrConst("1.25E+2")])),
      Text("rounded", IrType.F64, new IrIntrinsic(IrIntrinsicOp.RoundDigits, IrType.F64, [F64(1.25), I(1), I(0)])),
      Text("power", IrType.F64, new IrIntrinsic(IrIntrinsicOp.Pow, IrType.F64, [F64(2), F64(10)]))
    ]);
    var lines = RunLines(LegalizedEmit(module), """
      WScript.Echo TypeName(vi16()) & " " & TypeName(vi32()) & " " & TypeName(vf32()) & " " & TypeName(vf64()) & " " & TypeName(vbool()) & " " & TypeName(vu8())
      WScript.Echo TypeName(vstr()) & " " & TypeName(vcur()) & " " & TypeName(vdate()) & " " & TypeName(vempty()) & " " & TypeName(vnull())
      WScript.Echo tag(vcur()) & " " & aslong(CLng(5)) & " " & cents(vcur()) & " " & test_fmt(vcur())
      WScript.Echo hexa() & " " & dec() & " " & bin() & " " & hexzero() & " " & dbl() & " " & sng() & " " & test_fmt(parsed()) & " " & test_fmt(rounded()) & " " & test_fmt(power())
      On Error Resume Next
      Dim r
      r = aslong("x")
      WScript.Echo Err.Source
      """, "en_US.UTF-8");
    Assert.That(lines, Is.EqualTo(new[] {
      "Integer Long Single Double Boolean Byte",
      "String Currency Date Empty Null",
      "6 6 12345 1.2345",
      "FFFFFFFF -42 00000101 0 1,5 0.1 125 1.2 1024",
      "InvalidCastException"
    }));
  }

}
