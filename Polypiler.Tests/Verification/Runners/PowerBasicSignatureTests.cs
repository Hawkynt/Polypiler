using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Runners;

namespace Polypiler.Tests.Verification.Runners;

/// <summary>
/// <see cref="PowerBasicSignature"/> (#248): the type table, the trap table, the canonical <c>DECLARE</c>
/// reader and the rule that a caller's signature agrees with the line.
/// </summary>
[TestFixture]
public sealed class PowerBasicSignatureTests {

  private static CallSignature Signature(ImageType? result, params (string Name, string Type, ParameterMode Mode)[] parameters)
    => new([.. parameters.Select(parameter => new CallParameter(parameter.Name, ImageType.Parse(parameter.Type), parameter.Mode))], result);

  /// <summary>Test design 5: every row of the type table, by its name in any case and by its suffix.</summary>
  [TestCase("BYTE", "?", "u8", 1)]
  [TestCase("word", "??", "u16", 2)]
  [TestCase("Integer", "%", "i16", 2)]
  [TestCase("DWORD", "???", "u32", 4)]
  [TestCase("LONG", "&", "i32", 4)]
  [TestCase("QUAD", "&&", "i64", 8)]
  [TestCase("SINGLE", "!", "f32", 4)]
  [TestCase("DOUBLE", "#", "f64", 8)]
  [TestCase("EXT", "##", "record{significand:u64,signexp:u16}", 10)]
  [TestCase("STRING", "$", "bytes", 0)]
  public void TypeTable_HasEveryRow(string name, string suffix, string image, int size) {
    var row = PowerBasicSignature.Type(name)!;
    Assert.That((row.Type, row.Suffix, row.Image, row.Size), Is.EqualTo((name.ToUpperInvariant(), suffix, ImageType.Parse(image), size)));
  }

  [Test]
  public void TypeTable_HasNoRowOfAnotherType() {
    Assert.That(PowerBasicSignature.Type("CURRENCY"), Is.Null);
    Assert.That(PowerBasicSignature.Types, Has.Count.EqualTo(10));
    Assert.That(() => PowerBasicSignature.Type(null!), Throws.ArgumentNullException);
  }

  /// <summary>Test design 14: every row of the trap table, and any other number as other:n.</summary>
  [TestCase(5, "invalid-argument")]
  [TestCase(6, "overflow")]
  [TestCase(9, "bounds")]
  [TestCase(11, "divide-by-zero")]
  [TestCase(255, "unreachable")]
  [TestCase(7, "other:7")]
  [TestCase(0, "other:0")]
  public void TrapTable_ClassifiesTheErrorNumber(int error, string trap) => Assert.That(PowerBasicSignature.Trap(error).ToString(), Is.EqualTo(trap));

  [Test]
  public void Parse_ReadsAFunctionWithEveryKindOfParameter() {
    var declaration = PowerBasicSignature.Parse("  declare function Mix??(BYVAL a AS INTEGER, s AS STRING, v() AS ext)  ");

    Assert.That((declaration.Kind, declaration.Name, declaration.CallName, declaration.Result!.Type), Is.EqualTo((PowerBasicProcedure.Function, "Mix", "Mix??", "WORD")));
    Assert.That(declaration.Parameters.Select(parameter => (parameter.Name, parameter.Type.Type, parameter.ByValue, parameter.IsArray)),
      Is.EqualTo(new[] { ("a", "INTEGER", true, false), ("s", "STRING", false, false), ("v", "EXT", false, true) }));
    Assert.That(declaration.Parameters.Select(parameter => parameter.Image.ToString()), Is.EqualTo(new[] { "i16", "bytes", "seq<record{significand:u64,signexp:u16}>" }));
  }

  [Test]
  public void Parse_ReadsASubWithoutParameters() {
    var declaration = PowerBasicSignature.Parse("DECLARE SUB Tick()");
    Assert.That((declaration.Kind, declaration.CallName, declaration.Result, declaration.Parameters.Count), Is.EqualTo((PowerBasicProcedure.Sub, "Tick", (PowerBasicType?)null, 0)));
  }

  /// <summary>Test design 19: what a canonical line is not.</summary>
  [TestCase("DECLARE FUNCTION Loose%(a, b)", "the parameter 'a' of 'Loose' is no canonical")]
  [TestCase("DECLARE FUNCTION Bare(BYVAL a AS INTEGER)", "the FUNCTION 'Bare' has no type suffix")]
  [TestCase("DECLARE SUB Typed%(BYVAL a AS INTEGER)", "the SUB 'Typed' has the type suffix '%'")]
  [TestCase("DECLARE FUNCTION Money%(BYVAL a AS CURRENCY)", "the parameter 'a' of 'Money' has the type 'CURRENCY', which has no image type")]
  [TestCase("DECLARE SUB Fill(BYVAL v() AS INTEGER)", "the array parameter 'v' of 'Fill' cannot be BYVAL")]
  [TestCase("DECLARE FUNCTION NoList%", "is no canonical DECLARE")]
  [TestCase("FUNCTION Add%(BYVAL a AS INTEGER)", "is no canonical DECLARE")]
  public void Parse_RefusesALineThatIsNotCanonical(string line, string reason)
    => Assert.That(() => PowerBasicSignature.Parse(line), Throws.ArgumentException.With.Message.Contains(reason));

  [Test]
  public void Parse_RefusesNull() => Assert.That(() => PowerBasicSignature.Parse(null!), Throws.ArgumentNullException);

  [Test]
  public void Find_ReadsTheDeclareLineOfTheExportInAnySourceAndCase() {
    var declaration = PowerBasicSignature.Find(["' nothing here\r\nDECLARE SUB Other()\r\n", "PRINT 1\n  DECLARE FUNCTION ADD16%(BYVAL a AS INTEGER, BYVAL b AS INTEGER)\n"], "add16");
    Assert.That(declaration.CallName, Is.EqualTo("ADD16%"));
  }

  [Test]
  public void Find_RefusesAnExportWithoutADeclareLine() {
    Assert.That(() => PowerBasicSignature.Find(["DECLARE SUB Other()\nFUNCTION Add16%(BYVAL a AS INTEGER)\n"], "Add16"), Throws.ArgumentException.With.Message.EqualTo("no source has a DECLARE line of 'Add16' (Parameter 'export')"));
    Assert.That(() => PowerBasicSignature.Find(null!, "x"), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicSignature.Find([], " "), Throws.ArgumentException);
  }

  private static readonly PowerBasicDeclaration _add = PowerBasicSignature.Parse("DECLARE FUNCTION Add16%(BYVAL a AS INTEGER, BYVAL b AS INTEGER)");

  private static readonly PowerBasicDeclaration _mixed = PowerBasicSignature.Parse("DECLARE SUB Mixed(x AS INTEGER, v() AS LONG)");

  [Test]
  public void Disagreement_IsNoneForAnAgreeingSignature() {
    Assert.That(PowerBasicSignature.Disagreement(_add, Signature(ImageType.I16, ("a", "i16", ParameterMode.In), ("b", "i16", ParameterMode.In))), Is.Null);
    Assert.That(PowerBasicSignature.Disagreement(_mixed, Signature(null, ("x", "i16", ParameterMode.InOut), ("v", "seq<i32>", ParameterMode.In))), Is.Null);
  }

  /// <summary>Test design 19: every way a signature can disagree.</summary>
  [TestCase("opt<i16>", "i16", ParameterMode.In, "i16", "parameter 'a' has the type opt<i16>; PowerBASIC has no absent value")]
  [TestCase("seq<opt<i16>>", "i16", ParameterMode.In, "i16", "parameter 'a' has the type seq<opt<i16>>; PowerBASIC has no absent value")]
  [TestCase("record{x:opt<i16>}", "i16", ParameterMode.In, "i16", "parameter 'a' has the type record{x:opt<i16>}; PowerBASIC has no absent value")]
  [TestCase("i16", "i16", ParameterMode.Out, "i16", "parameter 'b' is out; PowerBASIC has no write-only parameter")]
  [TestCase("i16", "i16", ParameterMode.In, "opt<i16>", "the result has the type opt<i16>; PowerBASIC has no absent value")]
  [TestCase("i32", "i16", ParameterMode.In, "i16", "parameter 'a' is i32 in the signature, and 'a' of 'Add16%' is BYVAL AS INTEGER, which is i16")]
  [TestCase("i16", "i16", ParameterMode.InOut, "i16", "parameter 'b' is inout, and 'b' of 'Add16%' is BYVAL, which is in")]
  [TestCase("i16", "i16", ParameterMode.In, "i32", "the result is i32 in the signature, and 'Add16%' returns i16")]
  public void Disagreement_NamesWhatDoesNotAgree(string a, string b, ParameterMode mode, string result, string reason)
    => Assert.That(PowerBasicSignature.Disagreement(_add, Signature(ImageType.Parse(result), ("a", a, ParameterMode.In), ("b", b, mode))), Is.EqualTo(reason));

  [Test]
  public void Disagreement_NamesACountOrAResultThatDoesNotFitTheProcedure() {
    Assert.That(PowerBasicSignature.Disagreement(_add, Signature(ImageType.I16, ("a", "i16", ParameterMode.In))), Is.EqualTo("the signature has 1 parameter(s), the DECLARE line of 'Add16%' 2"));
    Assert.That(PowerBasicSignature.Disagreement(_add, Signature(null, ("a", "i16", ParameterMode.In), ("b", "i16", ParameterMode.In))), Is.EqualTo("the result is void in the signature, and 'Add16%' returns i16"));
    Assert.That(PowerBasicSignature.Disagreement(_mixed, Signature(ImageType.I16, ("x", "i16", ParameterMode.In), ("v", "seq<i32>", ParameterMode.In))), Is.EqualTo("the result is i16 in the signature, and 'Mixed' is a SUB"));
    Assert.That(PowerBasicSignature.Disagreement(_mixed, Signature(null, ("x", "i16", ParameterMode.In), ("v", "i32", ParameterMode.In))), Is.EqualTo("parameter 'v' is i32 in the signature, and 'v' of 'Mixed' is () AS LONG, which is seq<i32>"));
    Assert.That(PowerBasicSignature.Disagreement(_mixed, Signature(null, ("x", "u16", ParameterMode.In), ("v", "seq<i32>", ParameterMode.In))), Is.EqualTo("parameter 'x' is u16 in the signature, and 'x' of 'Mixed' is AS INTEGER, which is i16"));
  }

  [Test]
  public void Disagreement_RefusesNull() {
    Assert.That(() => PowerBasicSignature.Disagreement(null!, Signature(null)), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicSignature.Disagreement(_add, null!), Throws.ArgumentNullException);
  }

}
