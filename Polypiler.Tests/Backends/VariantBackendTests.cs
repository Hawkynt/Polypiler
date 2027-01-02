using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Batch;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Backends.Msil;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Backends.VisualBasic;
using Polypiler.Tests.Frontends.VisualBasic;

namespace Polypiler.Tests.Backends;

/// <summary>
/// The IR's dynamic type through the backends: Visual Basic writes a <c>Variant</c>, C# an
/// <c>object</c>, JavaScript and Perl a pair, Python a tuple, C++ a <c>std::variant</c> and the JVM an <c>Object</c>, each computing what the interpreter computes;
/// every other backend refuses it with its diagnostic instead of writing it wrongly.
/// </summary>
[TestFixture]
public sealed class VariantBackendTests {

  private static readonly string _classic = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "visualbasic", "classic");

  private static IrModule Fixture() => VisualBasicFrontend.Import("Variants.bas", File.ReadAllText(Path.Combine(_classic, "Variants.bas"))).Module!;

  private static readonly IrLocal V = new("v", IrType.Variant);

  /// <summary>A module of every node of the type: a function that boxes, reads the tag and unboxes with and without a test.</summary>
  private static IrModule Nodes(IrVariantTag tag = IrVariantTag.I16) {
    var payload = IrVariants.PayloadType(tag)!;
    var x = new IrLocal("x", payload);
    var y = new IrLocal("y", payload);
    var body = new IrBlock([
      new IrIf(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(new IrLocalRef(V)), new IrConst(IrType.I32, 0)),
        new IrBlock([new IrReturn(new IrVariantOf(tag, new IrLocalRef(x)))]), null),
      new IrIf(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(new IrLocalRef(V)), new IrConst(IrType.I32, 1)),
        new IrBlock([new IrReturn(new IrVariantOf(IrVariantTag.Null, null))]), null),
      new IrDeclare(y, new IrVariantValue(new IrLocalRef(V), tag)),
      new IrReturn(new IrVariantOf(tag, new IrVariantValue(new IrVariantOf(tag, new IrLocalRef(y)), tag) { IsTested = true }))
    ]);
    return new IrModule("Nodes", [new IrFunction("Pass", true, IrType.Variant, [V, x], [y], body)]);
  }

  [Test]
  public void VisualBasic_WritesVariants() {
    var translation = VisualBasicFixtures.Translate(Fixture());
    Assert.That(translation.Problems, Is.Empty);
    Assert.That(translation.Source, Does.Contain("Dim v As Variant").And.Contain("v = Empty").And.Contain("v = Null").And.Contain("VarType(").And.Contain("Public Function Identity(ByVal x As Variant) As Variant"));
    Assert.That(translation.Source, Does.Contain("Dim v As Long"), "the local of one type");
    var nodes = VisualBasicFixtures.Translate(Nodes());
    Assert.That(nodes.Problems, Is.Empty);
    Assert.That(nodes.Source, Does.Contain("If VarType(v) <> 2 Then").And.Contain("Err.Raise 13").And.Contain("CInt("));
  }

  [Test]
  public void VisualBasic_WritesError94ForInvalidOperation() {
    var module = VisualBasicFrontend.Import("T.bas", "Option Explicit\nPublic Sub S()\nError 94\nEnd Sub\n").Module!;
    Assert.That(VisualBasicFixtures.Translate(module).Source, Does.Contain("Err.Raise 94"));
  }

  [Test]
  public void VisualBasic_WritesCurrencyAndDate() {
    var date = VisualBasicFixtures.Translate(Nodes(IrVariantTag.Date), VisualBasicProfile.Vba7);
    Assert.That(date.Problems, Is.Empty);
    Assert.That(date.Source, Does.Contain("CDate(x)").And.Contain("CDbl("));
    var currency = VisualBasicFixtures.Translate(Nodes(IrVariantTag.Currency), VisualBasicProfile.Vba7x64);
    Assert.That(currency.Problems, Is.Empty);
    Assert.That(currency.Source, Does.Contain("CCur(CDec(x) / 10000)").And.Contain("CLngLng(CDec("));
    Assert.That(VisualBasicEmitter.Check(Nodes(IrVariantTag.Currency), VisualBasicProfile.Vba7).Select(problem => problem.Message), Has.Some.Contains("LongLong"));
  }

  [Test]
  public void VisualBasic_RefusesAnUnsigned64BitInteger_NamingTheTag()
    => Assert.That(VisualBasicEmitter.Check(Nodes(IrVariantTag.U64), VisualBasicProfile.Vba7x64).Select(problem => problem.Message), Has.Some.Contains("a variant of the tag U64"));


  [Test]
  public void CSharp_WritesObjects_AndComputesWhatTheInterpreterComputes() {
    var module = Fixture();
    var legalized = CSharpEmitter.Legalize(module, () => PrecomputedImplementations.Module, CSharpProfile.Default, FloatMode.Accurate);
    Assert.That(CSharpEmitter.Check(legalized, CSharpProfile.Default), Is.Empty);
    var text = CSharpEmitter.Emit(legalized, CSharpProfile.Default).Single().Content;
    Assert.That(text, Does.Contain("global::System.DBNull.Value").And.Contain("(object)null").And.Contain("VariantTag("));
    var nodes = CSharpEmitter.Emit(Nodes(), CSharpProfile.Default).Single().Content;
    Assert.That(nodes, Does.Contain("VariantPayload(v)").And.Contain("(object)(short)"));
    Assert.That(CSharpEmitter.Check(Nodes(IrVariantTag.Currency), CSharpProfile.Default), Is.Empty);
    Assert.That(CSharpEmitter.Emit(Nodes(IrVariantTag.Currency), CSharpProfile.Default).Single().Content, Does.Contain("(decimal)x / (decimal)10000").And.Contain("* (decimal)10000"));
    Assert.That(CSharpEmitter.Emit(Nodes(IrVariantTag.Date), CSharpProfile.Default).Single().Content, Does.Contain("new VariantDate(x)").And.Contain("public sealed class VariantDate").And.Contain(".Value"));
    Assert.That(CSharpEmitter.Check(Nodes(IrVariantTag.U64), CSharpProfile.Default), Is.Empty, "an unsigned 64-bit integer is a ulong");
    Assert.That(CSharpEmitter.Emit(Nodes(IrVariantTag.U64), CSharpProfile.Default).Single().Content, Does.Contain("(ulong)").And.Contain("return 21;"));
  }

  [Test, Category("Slow")]
  public void CSharp_RunsTheFixture() {
    var module = Fixture();
    var legalized = CSharpEmitter.Legalize(module, () => PrecomputedImplementations.Module, CSharpProfile.Default, FloatMode.Accurate);
    var build = GeneratedCSharp.Compile(CSharpEmitter.Emit(legalized, CSharpProfile.Default).Single().Content, false);
    foreach (var call in Calls())
      Assert.That(build.Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), call.Method);
    var nodes = GeneratedCSharp.Compile(CSharpEmitter.Emit(Nodes(), CSharpProfile.Default).Single().Content, false);
    Assert.That(nodes.Outcome(new PrototypeCall("Pass", [(object)(int)7, (short)1])), Does.Contain("InvalidCast").Or.Contain("cast"));
    var unsigned = GeneratedCSharp.Compile(CSharpEmitter.Emit(Nodes(IrVariantTag.U64), CSharpProfile.Default).Single().Content, false);
    Assert.That(unsigned.Outcome(new PrototypeCall("Pass", [(object)ulong.MaxValue, 1UL])), Does.Contain(ulong.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture)), "a ulong is the tag 21");
  }

  [TestCase("Locale.bas", "Locale.cases.txt", "en-US")]
  [TestCase("Locale.bas", "Locale.de-DE.cases.txt", "de-DE")]
  [TestCase("CurrencyDate.bas", "CurrencyDate.cases.txt", "en-US")]
  [TestCase("Bitwise.bas", "Bitwise.cases.txt", "en-US")]
  [TestCase("Inference.bas", "Inference.cases.txt", "en-US")]
  [Category("Slow")]
  public void CSharp_RunsTheCaseFixtures(string fixture, string cases, string locale) {
    VisualBasicLocale.TryParse(locale, out var parsed);
    var module = ClassicCases.Import(fixture, cases, parsed);
    var legalized = CSharpEmitter.Legalize(module, () => PrecomputedImplementations.Module, CSharpProfile.Default, FloatMode.Accurate);
    var text = CSharpEmitter.Emit(legalized, CSharpProfile.Default).Single().Content;
    var build = GeneratedCSharp.Compile(text, false);
    for (var index = 0; index < ClassicCases.Lines(cases).Count; ++index) {
      var call = new PrototypeCall(ClassicCases.Name(index), []);
      Assert.That(build.Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), call.Method);
    }
  }

  [TestCase("f64", IrBinaryOp.NotEqual, "double.IsNaN(x)")]
  [TestCase("f32", IrBinaryOp.NotEqual, "float.IsNaN(x)")]
  [TestCase("f64", IrBinaryOp.Equal, "!double.IsNaN(x)")]
  public void CSharp_WritesTheSelfComparisonOfAFloatAsANaNTest(string type, IrBinaryOp op, string expected) {
    var x = new IrLocal("x", type == "f32" ? IrType.F32 : IrType.F64);
    var y = new IrLocal("y", x.Type);
    var module = new IrModule("M", [
      new IrFunction("F", true, IrType.Bool, [x, y], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(op, new IrLocalRef(x), new IrLocalRef(x)), new IrBinary(op, new IrLocalRef(x), new IrLocalRef(y))))]))
    ]);
    var text = CSharpEmitter.Emit(module, CSharpProfile.Default).Single().Content;
    Assert.That(text, Does.Contain(expected).And.Contain(op == IrBinaryOp.Equal ? "x == y" : "x != y"));
  }

  /// <summary>
  /// A variant local declared with a variant made of its tag - undef, a wide tag that C# writes as
  /// <c>new VariantBox(…)</c>, and a narrow one - is an <c>object</c>, not <c>var</c>, so it takes any
  /// value later (#1795): before, <c>var</c> typed it as the box and the assignment of an object failed
  /// with CS0266.
  /// </summary>
  [TestCase(IrVariantTag.Undefined)]
  [TestCase(IrVariantTag.Null)]
  [TestCase(IrVariantTag.I64)]
  public void CSharp_AVariantLocalMadeOfItsTag_TakesAnyValueLater(IrVariantTag tag) {
    var (value, local) = (new IrLocal("value", IrType.Variant), new IrLocal("local", IrType.Variant));
    IrExpr made = tag == IrVariantTag.I64 ? new IrVariantOf(tag, new IrConst(IrType.I64, 1)) : new IrVariantOf(tag, null);
    var function = new IrFunction("F", true, IrType.Variant, [value], [local], new IrBlock([
      new IrDeclare(local, made),
      new IrAssign(local, new IrLocalRef(value)),
      new IrReturn(new IrLocalRef(local))
    ]));
    var text = CSharpEmitter.Emit(new IrModule("M", [function]), CSharpProfile.Default).Single().Content;
    Assert.That(text, Does.Contain("object local = "));
    Assert.That(GeneratedCSharp.CompileSource(text).Method("F").Invoke(null, ["x"]), Is.EqualTo("x"));
  }

  [Test, Category("Slow")]
  public void CSharpHelpers_AreCSharp2ForNetFramework20() {
    var text = $"public static class Helpers {{\n\n  {string.Join("\n  ", CSharpVariantHelpers.Tag.Lines("VariantTag"))}\n\n  {string.Join("\n  ", CSharpVariantHelpers.Payload.Lines("VariantPayload"))}\n\n{CSharpCollectionClasses.VariantDate}\n}}\n";
    Assert.That(GeneratedCSharp.ComplaintsFor(text, "net2.0", "2"), Is.Empty, text);
  }

  /// <summary>The calls of the fixture with arguments of plain types, whose results every runner prints alike.</summary>
  internal static IReadOnlyList<PrototypeCall> Calls() => [.. VisualBasicVariantTests.Calls()
    .Where(call => call.Function is not ("NullToInteger" or "Identity" or "KindOf"))
    .Select(call => new PrototypeCall(call.Function, call.Arguments))];

  [Test]
  public void JavaScript_WritesPairs() {
    var legalized = JavaScriptEmitter.Legalize(Fixture(), () => PrecomputedImplementations.Module, JavaScriptProfile.Default, FloatMode.Accurate);
    var text = JavaScriptEmitter.Emit(legalized, JavaScriptProfile.Default).Single().Content;
    Assert.That(text, Does.Contain("[0]").And.Contain("[1]").And.Contain("[tag, value]"));
    var nodes = JavaScriptEmitter.Emit(Nodes(), JavaScriptProfile.Default).Single().Content;
    Assert.That(nodes, Does.Contain("function $variant(value, tag)").And.Contain("$variant(v, 2)").And.Contain("[2, "));
    Assert.That(JavaScriptEmitter.Emit(Nodes(IrVariantTag.Date), JavaScriptProfile.Default).Single().Content, Does.Contain("[7, "));
    Assert.That(JavaScriptEmitter.Emit(Nodes(IrVariantTag.Currency), JavaScriptProfile.Default).Single().Content, Does.Contain("[6, ").And.Contain("$variant(v, 6)"), "the ten-thousandths as a BigInt");
    Assert.That(JavaScriptEmitter.Emit(Nodes(IrVariantTag.U64), JavaScriptProfile.Default).Single().Content, Does.Contain("[21, ").And.Contain("$variant(v, 21)"), "a BigInt payload");
    Assert.That(JavaScriptEmitter.Emit(Nodes(IrVariantTag.I64), JavaScriptProfile.Default).Single().Content, Does.Contain("[20, ").And.Contain("$variant(v, 20)"), "a BigInt payload");
    foreach (var tag in new[] { IrVariantTag.I64, IrVariantTag.U64, IrVariantTag.Currency })
      Assert.That(() => JavaScriptEmitter.Emit(Nodes(tag), JavaScriptProfile.Parse("es5")), Throws.ArgumentException.With.Message.Contains($"a variant of the tag {tag}"), "no BigInt");
  }

  [Test]
  public void Python_WritesTuples() {
    var legalized = PythonEmitter.Legalize(Fixture(), () => PrecomputedImplementations.Module, PythonProfile.Default, FloatMode.Accurate);
    var text = PythonEmitter.Emit(legalized, PythonProfile.Default).Single().Content;
    Assert.That(text, Does.Contain("(0,)").And.Contain("(1,)").And.Contain("-> tuple"));
    var nodes = PythonEmitter.Emit(Nodes(), PythonProfile.Default).Single().Content;
    Assert.That(nodes, Does.Contain("def _ply_variant(value: tuple, tag: int) -> object:").And.Contain("_ply_variant(v, 2)").And.Contain("[1]"));
    Assert.That(PythonEmitter.Emit(Nodes(IrVariantTag.Currency), PythonProfile.Default).Single().Content, Does.Contain("(6, "));
    Assert.That(PythonEmitter.Emit(Nodes(IrVariantTag.Date), PythonProfile.Default).Single().Content, Does.Contain("(7, "));
    Assert.That(PythonEmitter.Emit(Nodes(IrVariantTag.U64), PythonProfile.Default).Single().Content, Does.Contain("(21, "), "an int");
  }

  [Test]
  public void Perl_WritesArrayReferences() {
    Assert.That(PerlEmitter.Check(Nodes(), PerlProfile.Default), Is.Empty);
    var nodes = PerlEmitter.Emit(Nodes(), PerlProfile.Default).Single(file => file.Path.EndsWith(".pm", System.StringComparison.Ordinal)).Content;
    Assert.That(nodes, Does.Contain("[2, $x_]").And.Contain("$v->[0]").And.Contain("$_v->[0] == 2 ? $_v->[1] : die").And.Contain("[1]"));
    Assert.That(PerlEmitter.Check(Nodes(IrVariantTag.U64), PerlProfile.Default), Is.Empty, "a UV");
  }

  private static IEnumerable<TestCaseData> Others() {
    yield return new TestCaseData("rust", (System.Func<IrModule, IReadOnlyList<Diagnostic>>)(module => RustEmitter.Check(module, RustProfile.Default)));
    yield return new TestCaseData("cpp", (System.Func<IrModule, IReadOnlyList<Diagnostic>>)(module => CppEmitter.Check(module, CppProfile.Default)));
    yield return new TestCaseData("jvm", (System.Func<IrModule, IReadOnlyList<Diagnostic>>)(module => JvmEmitter.Check(module, JvmProfile.Default)));
    yield return new TestCaseData("msil", (System.Func<IrModule, IReadOnlyList<Diagnostic>>)(module => MsilEmitter.Check(module, MsilProfile.Default)));
    yield return new TestCaseData("batch", (System.Func<IrModule, IReadOnlyList<Diagnostic>>)(module => BatchEmitter.Check(module)));
  }

  private static IEnumerable<TestCaseData> OthersWithoutTheType()
    => Others().Where(data => (string)data.Arguments[0]! is not ("cpp" or "rust" or "jvm"));

  /// <summary>The JVM writes the type as an <c>Object</c> (#4881), whatever the kind.</summary>
  [Test]
  public void Jvm_WritesTheType()
    => Assert.That(IrVariants.Tags.Where(tag => IrVariants.PayloadType(tag) is not null && JvmEmitter.Check(Nodes(tag), JvmProfile.Default).Count > 0), Is.Empty);

  [TestCaseSource(nameof(OthersWithoutTheType))]
  public void BackendWithoutTheType_RefusesIt(string backend, System.Func<IrModule, IReadOnlyList<Diagnostic>> check)
    => Assert.That(check(Nodes()), Is.Not.Empty, backend);

  /// <summary>
  /// A reference of the root object, the payload of an object the dynamic type holds, which a late-bound
  /// call of VBScript casts to; the module declares no class of it (#1901).
  /// </summary>
  private static IrModule RootObject() {
    var o = new IrLocal("o", IrVariants.RootObjectType);
    return new IrModule("Root", [new IrFunction("F", true, IrVariants.RootObjectType, [o], [], new IrBlock([new IrReturn(new IrLocalRef(o))]))]);
  }

  /// <summary>No backend fails on it: the JVM and MSIL take it as their root object, and the others check it without an internal error.</summary>
  [TestCaseSource(nameof(Others))]
  public void BackendWithoutTheType_ChecksTheRootObject(string backend, System.Func<IrModule, IReadOnlyList<Diagnostic>> check)
    => Assert.That(() => check(RootObject()), Throws.Nothing, backend);

  /// <summary>C++ writes the type and the root object it holds (#4378), rather than failing on a class it never declared (#1901).</summary>
  [Test]
  public void Cpp_WritesTheTypeAndTheRootObject() {
    foreach (var tag in IrVariants.Tags.Where(tag => IrVariants.PayloadType(tag) is not null))
      Assert.That(CppEmitter.Check(Nodes(tag), CppProfile.Default), Is.Empty, $"{tag}");
    Assert.That(CppEmitter.Emit(RootObject(), CppProfile.Default)[0].Content, Does.Contain("std::shared_ptr<void> f(const std::shared_ptr<void>& o);"));
  }

  private static IEnumerable<TestCaseData> OthersWithoutVisualBasicText()
    => Others().Where(data => (string)data.Arguments[0]! is not ("batch" or "jvm"));

  /// <summary>A module that writes a Double as Visual Basic's CStr writes it.</summary>
  private static IrModule Formatted() {
    var x = new IrLocal("x", IrType.F64);
    return new IrModule("Text", [new IrFunction("F", true, IrType.String, [x], [], new IrBlock([new IrReturn(NumberTextOperations.VisualBasic(new IrLocalRef(x), ','))]))]);
  }

  [TestCaseSource(nameof(OthersWithoutVisualBasicText))]
  public void BackendWithoutVisualBasicText_RefusesIt(string backend, System.Func<IrModule, IReadOnlyList<Diagnostic>> check)
    => Assert.That(check(Formatted()), Is.Not.Empty, backend);

  [Test]
  public void Batch_TakesVisualBasicText()
    => Assert.That(BatchEmitter.Check(Formatted()), Is.Empty);

  [Test]
  public void Jvm_TakesVisualBasicText()
    => Assert.That(JvmEmitter.Check(Formatted()), Is.Empty);

  /// <summary>VBScript's Variant carries the tags it has a subtype of, and its own conversions write Visual Basic's text.</summary>
  [Test]
  public void VBScript_TakesTheTypeAndVisualBasicText() {
    Assert.That(VBScriptEmitter.Check(Nodes(), VBScriptProfile.Default), Is.Empty);
    Assert.That(VBScriptEmitter.Check(Formatted(), VBScriptProfile.Default), Is.Empty);
    Assert.That(VBScriptEmitter.Check(Nodes(IrVariantTag.I64), VBScriptProfile.Default), Is.Not.Empty);
    Assert.That(VBScriptEmitter.Check(Nodes(IrVariantTag.U64), VBScriptProfile.Default), Is.Not.Empty);
  }

}
