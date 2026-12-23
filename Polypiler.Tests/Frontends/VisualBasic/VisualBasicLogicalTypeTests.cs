using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.VisualBasic;

/// <summary>
/// The logical types of ADR 0011 that Visual Basic writes (#1996): a <c>Currency</c> is an
/// <c>i64'Currency</c> and a <c>Date</c> an <c>f64'Date</c> wherever the module stores one, so that a
/// variant, an array element and a function result keep what <c>VarType</c>, <c>TypeName</c> and
/// <c>CStr</c> observe; the arithmetic computes on the representation.
/// </summary>
[TestFixture]
public sealed class VisualBasicLogicalTypeTests {

  private static readonly IrType Currency = IrType.I64.As(IrLogicalType.Currency);

  private static readonly IrType Date = IrType.F64.As(IrLogicalType.Date);

  [TestCase(1)]
  [TestCase(2)]
  public void TheRows_AreVbas(short n) => Assert.That(VisualBasicBitwiseTests.Run(Import(ClassicCases.LogicalTypeRows), "Rows", n), Is.EqualTo(ClassicCases.LogicalTypeRowsPrinted[n - 1]));

  /// <summary>The rows in C#, compiled and called: a Currency boxed is its decimal, a Date its VariantDate.</summary>
  [Test, Category("Slow")]
  public void TheRows_InCSharp_AreVbas() {
    var module = Import(ClassicCases.LogicalTypeRows);
    var legalized = CSharpEmitter.Legalize(module, () => PrecomputedImplementations.Module, CSharpProfile.Default, FloatMode.Accurate);
    var method = GeneratedCSharp.Compile(CSharpEmitter.Emit(legalized, CSharpProfile.Default).Single().Content, false).Method("Rows");
    Assert.That(new short[] { 1, 2 }.Select(n => method.Invoke(null, [n])), Is.EqualTo(ClassicCases.LogicalTypeRowsPrinted));
  }

  /// <summary>
  /// A module of typed <c>Currency</c> places, an array and a function among them, and no variant:
  /// every backend writes the representation, as it did before the tag (ADR 0011 decision 5), the
  /// retagging reads included; the classic Visual Basic profile alone has no 64-bit integer for it.
  /// </summary>
  [TestCase("javascript"), TestCase("csharp"), TestCase("python"), TestCase("rust"), TestCase("perl"), TestCase("batch"), TestCase("msil")]
  [TestCase("jvm"), TestCase("cpp"), TestCase("vbscript"), TestCase("go"), TestCase("kotlin")]
  [Category("Slow")]
  public void TypedCurrencyPlaces_TranslateToEveryBackend(string target) {
    const string source = """
      Attribute VB_Name = "Typed"
      Option Explicit
      Private Function Twice(ByVal c As Currency) As Currency
          Twice = c + c
      End Function
      Public Function Sum(ByVal n As Long) As LongLong
          Dim a(3) As Currency, b(3) As LongLong, i As Long, t As Currency, s As LongLong
          For i = 0 To 3
              a(i) = i * n
              b(i) = i
              t = t + Twice(a(i))
              s = s + b(i)
          Next
          Sum = CLngLng(t) + s
      End Function
      """;
    var folder = Path.Combine(Path.GetTempPath(), "polypiler-logical-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try {
      var path = Path.Combine(folder, "Typed.bas");
      File.WriteAllText(path, source);
      using var printed = new StringWriter();
      using var error = new StringWriter();
      Assert.That(TranslateCommand.Run([path, "--from", "visualbasic", "--to", target, "--output", Path.Combine(folder, "out")], printed, error), Is.Zero, error.ToString());
    } finally {
      Directory.Delete(folder, true);
    }
  }

  private static IrModule Import(string source) {
    var imported = VisualBasicFrontend.Import("Test.bas", source);
    Assert.That(imported.Diagnostics, Is.Empty, string.Join("\n", imported.Diagnostics));
    Assert.That(IrVerifier.Verify(imported.Module!), Is.Empty);
    return imported.Module!;
  }

  private static string Result(string body, string head = "", short n = 0)
    => VisualBasicBitwiseTests.Run(Import(VisualBasicBitwiseTests.Function(body, head)), "F", n);

  /// <summary>The places of a <c>Currency</c> and a <c>Date</c>: a parameter, a result, a local, an array's elements and a record's field.</summary>
  [Test]
  public void EveryPlace_CarriesTheLogicalType() {
    var module = Import("""
      Option Explicit
      Private Type Price
          Amount As Currency
          Due As Date
      End Type
      Public Function Twice(ByVal c As Currency) As Currency
          Dim p As Price, a(1) As Date, d As Date
          p.Amount = c
          a(0) = d
          Twice = c + p.Amount
      End Function
      """);
    var twice = module.Functions.Single(function => function.Name == "Twice");
    Assert.That(twice.ReturnType, Is.EqualTo(Currency));
    Assert.That(twice.Parameters.Single().Type, Is.EqualTo(Currency));
    Assert.That(twice.Locals.Select(local => local.Type), Has.Member(Date).And.Member(IrType.Array(Date)));
    var price = twice.Locals.Single(local => local.Type.IsStruct).Type.StructType!;
    Assert.That(price.Fields.Select(field => field.Type), Is.EqualTo(new[] { Currency, Date }));
  }

  /// <summary>The acceptance rows of ADR 0011: <c>VarType</c>, <c>TypeName</c> and the text of a <c>Currency</c> and a <c>Date</c> after a variant, an array element and a function return, as VBA prints them.</summary>
  [TestCase("Dim c As Currency, v\nc = 1.5\nv = c\nF = VarType(v) & \" \" & TypeName(v) & \" \" & CStr(v * 3)", "6 Currency 4.5")]
  [TestCase("Dim a(1) As Currency\na(0) = 1.5\nF = VarType(a(0)) & \" \" & TypeName(a(0)) & \" \" & CStr(a(0) * 3)", "6 Currency 4.5")]
  [TestCase("F = VarType(Ret(1.5)) & \" \" & TypeName(Ret(1.5)) & \" \" & CStr(Ret(1.5) * 3)", "6 Currency 4.5", "Private Function Ret(ByVal c As Currency) As Currency\nRet = c\nEnd Function\n")]
  [TestCase("Dim d As Date, v\nd = DateSerial(2000, 1, 2)\nv = d\nF = VarType(v) & \" \" & TypeName(v) & \" \" & CDbl(v)", "7 Date 36527")]
  [TestCase("Dim a(1) As Date\na(0) = DateSerial(2000, 1, 2)\nF = VarType(a(0)) & \" \" & TypeName(a(0)) & \" \" & CDbl(a(0))", "7 Date 36527")]
  [TestCase("F = VarType(Day2()) & \" \" & TypeName(Day2()) & \" \" & CDbl(Day2())", "7 Date 36527", "Private Function Day2() As Date\nDay2 = DateSerial(2000, 1, 2)\nEnd Function\n")]
  [TestCase("Dim v\nv = Ret(1.5)\nF = VarType(v) & \" \" & CStr(v)", "6 1.5", "Private Function Ret(ByVal c As Currency) As Variant\nRet = c\nEnd Function\n")]
  public void ACurrencyAndADate_KeepTheirType(string body, string expected, string head = "") => Assert.That(Result(body, head), Is.EqualTo(expected));

  /// <summary>A variant that holds a <c>Currency</c> on one path and a <c>Long</c> on the other keeps both apart (ADR 0011 decision 4).</summary>
  [TestCase(1, "6 1.5")]
  [TestCase(2, "3 5")]
  public void ACurrencyAndALong_NeverJoin(short n, string expected)
    => Assert.That(Result("Dim c As Currency, v\nc = 1.5\nIf n = 1 Then v = c Else v = 5&\nF = VarType(v) & \" \" & CStr(v)", "", n), Is.EqualTo(expected));

  /// <summary>The arithmetic of the logical types computes on the representation and stores the logical type again.</summary>
  [TestCase("Dim c As Currency, d As Currency\nc = 1.25\nd = c * c + c\nF = CStr(d) & \" \" & TypeName(d)", "2.8125 Currency")]
  [TestCase("Dim d As Date, e As Date\nd = #1/2/2000#\ne = d + 1\nF = CDbl(e - d) & \" \" & TypeName(e) & \" \" & CStr(e > d)", "1 Date True")]
  [TestCase("Dim c As Currency, l As Long, x As Double\nc = 2.5\nl = c\nx = c\nF = l & \" \" & x", "2 2.5")]
  public void TheArithmetic_ComputesOnTheRepresentation(string body, string expected) => Assert.That(Result(body), Is.EqualTo(expected));

  [Test]
  public void AVariantOfACurrency_HoldsTheLogicalType() {
    Assert.That(IrVariants.PayloadType(IrVariantTag.Currency), Is.EqualTo(Currency));
    Assert.That(IrVariants.PayloadType(IrVariantTag.Date), Is.EqualTo(Date));
    Assert.That(new IrVariantValue(new IrLocalRef(new IrLocal("v", IrType.Variant)), IrVariantTag.Currency).Type, Is.EqualTo(Currency));
  }

  [TestCase("i64'Currency", IrVariantTag.Currency)]
  [TestCase("f64'Date", IrVariantTag.Date)]
  [TestCase("i64", IrVariantTag.I64)]
  [TestCase("f64", IrVariantTag.F64)]
  [TestCase("u16'Char", null)]
  public void TheTagOfAType_IsItsLogicalType(string type, IrVariantTag? tag) => Assert.That(IrVariants.TagOf(Parse(type)), Is.EqualTo(tag));

  /// <summary>A value of the representation is a payload of the logical tag; one of a logical type is a payload of its own tag only.</summary>
  [TestCase(IrVariantTag.Currency, "i64'Currency", true)]
  [TestCase(IrVariantTag.Currency, "i64", true)]
  [TestCase(IrVariantTag.Currency, "f64'Date", false)]
  [TestCase(IrVariantTag.Currency, "i32", false)]
  [TestCase(IrVariantTag.Date, "f64", true)]
  [TestCase(IrVariantTag.I64, "i64'Currency", false)]
  [TestCase(IrVariantTag.F64, "f64'Date", false)]
  [TestCase(IrVariantTag.I64, "i64", true)]
  public void APayload_IsOfTheTagsLogicalType(IrVariantTag tag, string type, bool payload) => Assert.That(IrVariants.IsPayload(tag, Parse(type)), Is.EqualTo(payload));

  private static IrType Parse(string text) {
    var parts = text.Split('\'');
    var representation = parts[0] switch { "i64" => IrType.I64, "f64" => IrType.F64, "i32" => IrType.I32, _ => IrType.U16 };
    return parts.Length == 1 ? representation : representation.As(System.Enum.Parse<IrLogicalType>(parts[1]));
  }

}
