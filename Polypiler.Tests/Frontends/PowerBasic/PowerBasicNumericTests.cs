using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// Numbers as the x87 computes them (#246) on the IR interpreter: <c>FIX</c> and <c>BCD</c>, the internal
/// variables, the real type of integer arithmetic and how <c>PRINT</c> shows it. Every expected output is what
/// PB-Compiler's x64 build prints for the same program.
/// </summary>
[TestFixture]
public sealed class PowerBasicNumericTests {

  private static string Run(string program) {
    var module = PowerBasicRun.Module("T.BAS", program);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    return PowerBasicRun.Normalized(host.Output);
  }

  [TestCase("f@ = 2.555 : PRINT f@; SIZEOF(f@)", " 2.56  8")]
  [TestCase("f@ = -2.555 : g@ = 10 : h@ = 3 : PRINT f@; g@ / h@; CFIX(2.7); CBCD(2.7)", "-2.56  3.33333333333333  2.7  2.70000004768372")]
  [TestCase("DIM x AS FIX : x = 1.005 : PRINT x; x * 2", " 1  2")]
  [TestCase("k@ = 100 : k@ = k@ + 1 : PRINT k@; -k@", " 101 -101")]
  [TestCase("f@ = .125 : PRINT f@; : f@ = .135 : PRINT f@; : f@ = 1.005# : PRINT f@", " .12  .14  1")]
  [TestCase("f@ = 123456789.125# : PRINT f@", " 123456789.12")]
  [TestCase("x# = 2.555 : f@ = x# : i% = f@ : PRINT f@; i%", " 2.56  3")]
  public void Fix_IsADecimalOfTwoDigits(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [Test]
  public void FixDigits_ScalesTheFixValuesStoredAfterIt()
    => Assert.That(Run("pbvFixDigits = 3 : f@ = 1 / 3 : PRINT f@; pbvFixDigits : f@ = 2.5555 : PRINT f@"), Is.EqualTo(" .333  3\n 2.556"));

  [Test]
  public void Bcd_IsAnExtOfTenBytes()
    => Assert.That(Run("b@@ = .1 : PRINT b@@ + .2; SIZEOF(b@@)"), Is.EqualTo(" .300000004470348  10"));

  // PB-Compiler holds a FIX as its scaled QUAD in memory (docs/QUIRKS.md); its x64 build has no VARSEG to show it.
  [Test]
  public void Fix_InMemory_IsItsScaledQuad()
    => Assert.That(Run("f@ = 1.25 : DEF SEG = VARSEG(f@) : PRINT PEEK(VARPTR(f@)); : POKE VARPTR(f@), 200 : PRINT f@"), Is.EqualTo(" 125  2"));

  [Test]
  public void InternalVariables_StartAsPowerBasicsScreen()
    => Assert.That(Run("PRINT pbvScrnCols; pbvScrnRows; pbvScrnBuff; pbvVTxtX2"), Is.EqualTo(" 80  25  47104  80"));

  [Test]
  public void InternalVariables_AreSharedWithProcedures()
    => Assert.That(Run("DECLARE SUB S ()\npbvSwitch = 7 : S\nSUB S\n PRINT pbvSwitch\nEND SUB"), Is.EqualTo(" 7"));

  [TestCase("a% = 30000 : PRINT a% * a%; a% + a%; 30000 * 30000; 1& / 3", " 9E+8  60000  9E+8  .3333333")]
  [TestCase("a% = 30000 : l& = 7 : PRINT l& / 3; l& * l&; (a% * a%) + (a% * a%); (a% * a%) + a%", " 2.33333333333333  49  1.8E+9  900030000")]
  [TestCase("x! = .1 : i% = 3 : l& = 3 : PRINT x! + 1; x! * i%; x! + l&; x! / l&; l& / x!", " 1.10000000149012  .300000004470348  3.10000000149012  .03333333  30")]
  [TestCase("h? = 200 : PRINT h? / 3; SQR(16); SIN(0)", " 66.66667  4  0")]
  [TestCase("a% = 181 : b% = 181 : c% = a% * b% : PRINT c%; a% * b%", " 32761  32761")]
  public void IntegerArithmetic_IsTheRealPowerBasicTypesIt(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("q&& = 1000000000000000 : PRINT q&&; STR$(q&&); q&& \\ 10", " 1E+15  1E+15 100000000000000")]
  [TestCase("q&& = 999999999999999 : PRINT q&&", " 999999999999999")]
  public void Quad_PrintsAsADouble(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("PRINT 1E50; 2E-39; .1234567; .12345678; 0.0001234567", " 1E+50  2E-39  .1234567  .12345678  .0001234567")]
  [TestCase("PRINT 3.4E38; 1.5E-38; 1E-50", " 3.4E+38  1.5E-38  1E-50")]
  public void FloatLiterals_AreSingleByDigitsAndMagnitude(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [Test]
  public void CaseIs_IsAVariableNamedIs()
    => Assert.That(Run("v% = 16 : SELECT CASE v% : CASE IS > 15 : PRINT \"a\" : CASE ELSE : PRINT \"-\" : END SELECT"), Is.EqualTo("-"));

}
