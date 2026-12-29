using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Go;

/// <summary>Numbers read from text and written to it in Go (#3734).</summary>
[TestFixture]
public sealed class NumberTextTests {

  private static readonly IrLocal _s = GoIr.L("s", IrType.String);

  private static string Emitted(string member) => GoIr.Emit(PrototypeFixture.Import("S.cs", $"using System; public static class T {{ {member} }}"));

  [TestCase("sbyte", "return int8(plyParseInt(s, 8))")]
  [TestCase("byte", "return uint8(plyParseUint(s, 8))")]
  [TestCase("short", "return int16(plyParseInt(s, 16))")]
  [TestCase("ushort", "return uint16(plyParseUint(s, 16))")]
  [TestCase("int", "return int32(plyParseInt(s, 32))")]
  [TestCase("uint", "return uint32(plyParseUint(s, 32))")]
  [TestCase("long", "return plyParseInt(s, 64)")]
  [TestCase("ulong", "return plyParseUint(s, 64)")]
  [TestCase("float", "return float32(plyParseFloat(s, 32))")]
  [TestCase("double", "return plyParseFloat(s, 64)")]
  public void ANumber_IsReadByTheWidthOfItsType(string type, string expected) => Assert.That(Emitted($"public static {type} F(string s) => {type}.Parse(s);"), Does.Contain(expected));

  [TestCase("double", "return plyFormatDotNet(x, 64)")]
  [TestCase("float", "return plyFormatDotNet(float64(x), 32)")]
  public void ANumber_IsWrittenByTheWidthOfItsType(string type, string expected) => Assert.That(Emitted($"public static string F({type} x) => x.ToString();"), Does.Contain(expected));

  /// <summary>Only what a grammar needs is written: an integer has no names, and .NET's grammars nothing of ECMA-262's.</summary>
  [Test]
  public void AnInteger_BringsNoHelperOfAnotherGrammar()
    => Assert.That(Emitted("public static int F(string s) => int.Parse(s);"), Does.Contain("func plyDigits(").And.Contain("func plyTrimNumber(").And.Not.Contain("plyDecimalLen").And.Not.Contain("Infinity"));

  [TestCase(IrIntrinsicOp.ParseNumberEcma, "return plyParseNumberEcma(s)", "func plyParseIntEcma(")]
  [TestCase(IrIntrinsicOp.ParseFloatEcma, "return plyParseFloatEcma(s)", "func plyEcmaSpace(")]
  public void AGrammarOfEcma_IsAHelper(IrIntrinsicOp op, string expected, string helper)
    => Assert.That(GoIr.Emit(GoIr.Returning(IrType.F64, [_s], new IrIntrinsic(op, IrType.F64, [GoIr.R(_s)]))), Does.Contain(expected).And.Contain(helper).And.Contain("func plyDecimalLen("));

  /// <summary>A clause for the class of a trap asks for its text, but for that of an enum where none is read.</summary>
  [TestCase("FormatException", "[]string{\"invalid format\"}")]
  [TestCase("OverflowException", "[]string{\"integer overflow\", \"makeslice\"}")]
  [TestCase("ArgumentException", "[]string{\"duplicate key\", \"argument out of range\"}")]
  public void AClause_AsksForTheTextOfItsTrap(string type, string expected)
    => Assert.That(Emitted($"public static int F(string s) {{ try {{ return int.Parse(s); }} catch ({type}) {{ return -1; }} }}"), Does.Contain(expected));

  /// <summary>Reading a number touches no index, so an index of a list in the same body keeps its class.</summary>
  [Test]
  public void AParse_IsNoIndexOutOfRange()
    => Assert.That(GoIr.Problems(PrototypeFixture.Import("S.cs", "using System; using System.Collections.Generic; public static class T { public static int F(string s, int i) { var l = new List<int> { 1 }; try { return l[i] + int.Parse(s); } catch (ArgumentException) { return -1; } } }")), Is.Empty);

  [TestCase("go1.18"), TestCase("go1.27")]
  public void TheCases_AreWritten(string profile)
    => Assert.That(GoFixtures.Translate(PrototypeFixture.Import("Numbers.cs", GoNumberTextCases.Source), GoProfile.Parse(profile)).Problems, Is.Empty);

}
