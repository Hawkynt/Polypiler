using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>The test of a regular expression over one class and ECMA-262 <c>parseInt</c> in PowerBASIC (#3742).</summary>
[TestFixture]
public sealed class PowerBasicTextTests {

  private static PowerBasicTranslation Translate(Func<IrLocalRef, IrExpr> body, IrType result) {
    var s = new IrLocal("s", IrType.String);
    var function = new IrFunction("F", true, result, [s], [], new IrBlock([new IrReturn(body(new IrLocalRef(s)))]));
    return PowerBasicFixtures.Translate(new IrModule("Text", [function]));
  }

  private static string Emitted(Func<IrLocalRef, IrExpr> body, IrType result) {
    var translation = Translate(body, result);
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    var text = translation.Files!.Single().Content;
    Assert.That(PbPrinter.Print(PbSyntaxReader.Module("Text", text)), Is.EqualTo(text));
    return text;
  }

  [TestCase("^[0-9A-Fa-f]*$", "F% = PlyAllIn%(s, \"0123456789ABCDEFabcdef\", 0)")]
  [TestCase("^[a-c]+$", "F% = PlyAllIn%(s, \"abc\", 1)")]
  [TestCase("^[a-c]{2,}$", "F% = PlyAllIn%(s, \"abc\", 2)")]
  [TestCase("[a-c]", "F% = PlyAnyIn%(s, \"abc\")")]
  [TestCase("[a-c]+", "F% = PlyAnyIn%(s, \"abc\")")]
  [TestCase("[x\"]", "F% = PlyAnyIn%(s, \"x\" + CHR$(34))")]
  [TestCase("[\\t\\n]", "F% = PlyAnyIn%(s, CHR$(9, 10))")]
  public void RegexTest_OverOneClass_IsAHelperWithTheSetOfTheClass(string pattern, string expected)
    => Assert.That(Emitted(text => RegexOperations.Test(text, pattern, ""), IrType.Bool), Does.Contain(expected).And.Contain("FUNCTION " + expected[5..expected.IndexOf('(', StringComparison.Ordinal)]));

  [Test]
  public void RegexTest_IgnoringCase_TakesBothCases()
    => Assert.That(Emitted(text => RegexOperations.Test(text, "^[a-b]*$", "i"), IrType.Bool), Does.Contain("PlyAllIn%(s, \"ABab\", 0)"));

  [TestCase("ab|cd")]
  [TestCase("^[0-9]$")]
  [TestCase("^[a-c][d-f]*$")]
  [TestCase("[^a]")]
  public void RegexTest_OfAnyOtherPattern_IsRefused(string pattern)
    => Assert.That(Translate(text => RegexOperations.Test(text, pattern, ""), IrType.Bool).Problems,
      Has.Some.Contains($"PLY1251: 'RegexTest of /{pattern}/' cannot be expressed"));

  [Test]
  public void ParseInt_WithoutARadix_PassesZero()
    => Assert.That(Emitted(text => new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [text]), IrType.F64), Does.Contain("F# = PlyParseInt#(s, 0)").And.Contain("FUNCTION PlyParseInt#(s AS STRING, BYVAL radix AS LONG)"));

  [Test]
  public void ParseInt_WithARadix_PassesIt()
    => Assert.That(Emitted(text => new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [text, new IrConst(IrType.I32, 16)]), IrType.F64), Does.Contain("F# = PlyParseInt#(s, 16)"));

  [TestCase(2)]
  [TestCase(4)]
  [TestCase(8)]
  [TestCase(10)]
  [TestCase(32)]
  public void ParseInt_WithARadixReadExactly_NeedsNoDoubleArithmetic(int radix)
    => Assert.That(Emitted(text => new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [text, new IrConst(IrType.I32, radix)]), IrType.F64),
      Does.Contain($"F# = PlyParseInt#(s, {radix})").And.Contain("FUNCTION PlyDigits$(").And.Not.Contain("PlyParseRadix#").And.Not.Contain("PlyMulD#"));

  [TestCase(3)]
  [TestCase(36)]
  [TestCase(37)]
  public void ParseInt_WithAnyOtherRadix_RoundsEachStepToADouble(int radix)
    => Assert.That(Emitted(text => new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [text, new IrConst(IrType.I32, radix)]), IrType.F64),
      Does.Contain($"F# = PlyParseRadix#(s, {radix})").And.Contain("FUNCTION PlyParseInt#(").And.Contain("FUNCTION PlyMulD#(").And.Contain("FUNCTION PlyAddD#("));

  [Test]
  public void ParseInt_WithARadixOfAVariable_TakesAnyRadix() {
    var (s, r) = (new IrLocal("s", IrType.String), new IrLocal("r", IrType.I32));
    var function = new IrFunction("F", true, IrType.F64, [s, r], [], new IrBlock([
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [new IrLocalRef(s), new IrLocalRef(r)]))]));
    var translation = PowerBasicFixtures.Translate(new IrModule("Text", [function]));
    Assert.That(translation.Problems, Is.Empty);
    Assert.That(translation.Files!.Single().Content, Does.Contain("PlyParseRadix#(s, r)"));
  }

  /// <summary>PB-Compiler refuses a <c>CHR$</c> of more than 64 arguments: a set of more units that no literal holds is several.</summary>
  [TestCase("[\\x00-\\x1f\\x7f-\\x9e]", 1)]
  [TestCase("[\\x00-\\x1f\\x7f-\\x9f]", 2)]
  [TestCase("[\\x00-\\x1f\\x7f-\\xff]", 3)]
  public void RegexTest_OverUnitsNoLiteralHolds_WritesAtMost64ToACall(string pattern, int calls) {
    var text = Emitted(s => RegexOperations.Test(s, pattern, ""), IrType.Bool);
    var line = text.Split('\n').Single(candidate => candidate.Contains("F% = PlyAnyIn%(s, CHR$(", StringComparison.Ordinal));
    var lists = line.Split("CHR$(").Skip(1).Select(list => list[..list.IndexOf(')', StringComparison.Ordinal)].Split(',').Length).ToArray();
    Assert.That(lists, Has.Length.EqualTo(calls).And.All.LessThanOrEqualTo(64));
  }

  [TestCase("[\\x00-\\xc7]", true)]
  [TestCase("[\\x00-\\xc8]", false)]
  public void RegexTest_OverAClassOf200Units_IsTheLargestWritten(string pattern, bool written)
    => Assert.That(Translate(s => RegexOperations.Test(s, pattern, ""), IrType.Bool).Problems, written ? Is.Empty : Has.Some.Contains("PLY1251"));

  [TestCase("[^\\x00-\\xff]", "F% = PlyAnyIn%(s, \"\")")]
  [TestCase("^(?:[a-c])*?$", "F% = PlyAllIn%(s, \"abc\", 0)")]
  [TestCase("^[a-c][a-c]*$", "F% = PlyAllIn%(s, \"abc\", 1)")]
  public void RegexTest_OfAnEmptySetALazyRunOrAnAtomBeforeItsRun_IsTheSameTest(string pattern, string expected)
    => Assert.That(Emitted(text => RegexOperations.Test(text, pattern, ""), IrType.Bool), Does.Contain(expected));

  [TestCase("^$")]
  [TestCase("^[a-c]+")]
  [TestCase("[a-c]+$")]
  [TestCase("[a-c]*")]
  [TestCase("[a-c]{2}")]
  [TestCase("^[a-c]?$")]
  [TestCase("^(?:[a-c]*)+$")]
  [TestCase("a|b")]
  public void RegexTest_ThatIsNoWholeRunAndNoSingleUnit_IsRefused(string pattern)
    => Assert.That(Translate(text => RegexOperations.Test(text, pattern, ""), IrType.Bool).Problems, Has.Some.Contains("PLY1251: 'RegexTest of"));

}
