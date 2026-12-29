using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's <c>DIM x [AS type] = value</c> and <c>FUNCTION f(...) [AS type] = expression</c> (#4143), as PB-Compiler's
/// docs/PB36-LANGUAGE.md specifies them: an inferred variable takes the type PB-Compiler's binder gives its value. Every
/// expected value below is what <c>pbc --platform x64 --dialect pb36</c> (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e)
/// prints for the same program. pbc also takes a record and an ASCIIZ string as the value, which this frontend
/// still refuses.
/// </summary>
[TestFixture]
public sealed class PowerBasicInitializedDeclarationTests {

  private static PowerBasicImportResult Import(string source, string dialect)
    => PowerBasicFrontend.Import("T.BAS", source, new() { Dialect = dialect });

  private static string Run(string source, string dialect = "pb36") {
    var result = Import(source, dialect);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join("\n", result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    try {
      IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main", []);
    } catch (IrExitException) {
      // END ends the program.
    }

    return PowerBasicRun.Normalized(host.Output);
  }

  private const string Inferred = "DIM K% = 3, N& = 5, B$ = \"x\"\nDIM A = K%\nA = 2.6 : PRINT A\nDIM C = N&\nC = 2.6 : PRINT C\nDIM D = K% + 1\nD = 2.6 : PRINT D\n"
    + "DIM E = B$ + \"y\"\nPRINT E\nDIM F = -1\nF = 1 / 3 : PRINT F\nDIM G = 3000000000\nG = 2.6 : PRINT G\nDIM H = 1E3\nH = 1 / 3 : PRINT H\n"
    + "DIM I = &HFF\nI = 2.6 : PRINT I\nDIM J = 2147483647\nJ = 2.6 : PRINT J\nDIM L = 32768\nL = 2.6 : PRINT L\nDIM M = 1.5#\nM = 1 / 3 : PRINT M\n";

  [TestCase("DIM X = 42\nDIM Y AS LONG = 100000\nPRINT X; Y\n", " 42  100000")]
  [TestCase("DIM X = 42\nX = 2.6\nPRINT X\n", " 3")]
  [TestCase("DIM L = 100000\nL = 2.6\nPRINT L; L * 30000\n", " 3  90000")]
  [TestCase("DIM S = \"ab\"\nS = S + \"c\"\nPRINT S\n", "abc")]
  [TestCase("DIM D = 1.5\nD = 1 / 3\nPRINT D\n", " .3333333")]
  [TestCase("DIM Q = 3000000000\nPRINT Q * 2\n", " 6000000000")]
  [TestCase(Inferred, " 3\n 3\n 3\nxy\n 0\n 3\n .3333333\n 3\n 3\n 3\n .333333333333333")]
  [TestCase("DEFINT A-Z\nDIM P = 1.5\nP = 1 / 3 : PRINT P\nDIM R = K * 2\nR = 2.6 : PRINT R\nDIM S = 1.23456789012\nS = 1 / 3 : PRINT S\n", " .3333333\n 3\n .333333333333333")]
  [TestCase("DIM A = LEN(\"abc\")\nA = 2.6 : PRINT A\nDIM B = CINT(2.2)\nB = 2.6 : PRINT B\nDIM C = 7 \\ 2\nC = 2.6 : PRINT C\nDIM D = 7 = 7\nD = 2.6 : PRINT D\n", " 3\n 3\n 3\n 3")]
  [TestCase("DIM X = 40000\nX = 1.5\nPRINT X\nDIM Y = 32767\nY = 2.5\nPRINT Y\nDIM Z = -32768\nZ = 70000\nPRINT Z\n", " 2\n 2\n 4464")]
  [TestCase("DIM F = 2.5!\nDIM G = 2.5#\nF = 1 / 3 : G = 1 / 3\nPRINT F; G\nDIM H = -1\nH = 40000\nPRINT H\n", " .3333333  .333333333333333\n-25536")]
  [TestCase("DIM A% = 5\nDIM B AS STRING = \"hi\"\nDIM C AS DOUBLE = 1 / 3\nDIM E AS INTEGER = 7.5\nPRINT A%; B; C; E\n", " 5 hi .333333333333333  8")]
  [TestCase("DIM D AS DOUBLE\nD = 2.6\nPRINT D\nDIM N&\nN& = 9\nDIM M = N& * 2\nM = 1 / 3\nPRINT M\nM = 2.6\nPRINT M\nDIM K = (N& * 2)\nK = 1 / 3\nPRINT K\n", " 2.59999990463257\n 0\n 3\n 0")]
  [TestCase("DIM A = -40000\nA = 1 / 3\nPRINT A\nDIM K%\nK% = 2\nDIM B = -K%\nB = 1 / 3\nPRINT B\nDIM N&\nDIM C = -N&\nC = 1 / 3\nPRINT C\nDIM Q&&\nDIM E = -Q&&\nE = 2.6\nPRINT E\n", " 0\n 0\n 0\n 3")]
  [TestCase("DIM F AS STRING * 3\nF = \"abc\"\nDIM G = F\nG = \"abcdef\"\nPRINT G\n", "abc")]
  [TestCase("DIM X = Y\nY = 3\nPRINT X; Y\n", " 0  3")]
  [TestCase("DIM P = 1, Q = 2\nPRINT P; Q\n", " 1  2")]
  [TestCase("SUB S(BYVAL K%)\n  DIM T = K% * 3\n  DIM U AS STRING = \"k\"\n  PRINT T; U\nEND SUB\nCALL S(4)\nCALL S(5)\n", " 12 k\n 15 k")]
  [TestCase("DIM X\nX = 4\nPRINT X\n", " 4")]
  [TestCase("DECLARE FUNCTION Square%(BYVAL N%)\nPRINT Square%(7)\nFUNCTION Square%(BYVAL N%) = N% * N%\n", " 49")]
  [TestCase("PRINT Plus1&(41); Bang$(\"hi\"); Twice(1.25)\nFUNCTION Plus1&(BYVAL A AS LONG) AS LONG = A + 1\nFUNCTION Bang$(S$) = S$ + \"!\"\nFUNCTION Twice(BYVAL V AS DOUBLE) AS DOUBLE = V * 2\n", " 42 hi! 2.5")]
  [TestCase("PRINT Seven%; Fact&(10)\nFUNCTION Seven% = 7\nFUNCTION Fact&(BYVAL N&)\n  IF N& <= 1 THEN Fact& = 1 ELSE Fact& = N& * Fact&(N& - 1)\nEND FUNCTION\n", " 7  3628800")]
  [TestCase("PRINT Half(7)\nFUNCTION Half(BYVAL N%) = N% / 2\n", " 3.5")]
  [TestCase("DIM N& = 9\nDIM M = N& * 2\nM = 1 / 3\nPRINT M\nM = 2.6\nPRINT M\n", " 0\n 3")]
  [TestCase("DIM A% = 5\nDIM B AS STRING = \"hi\"\nDIM C AS DOUBLE = 1 / 3\nDIM E AS INTEGER = 7.5\nDIM N& = 9\nDIM M = N& * 2\nM = 2.6\nPRINT A%; B; C; E; M\n", " 5 hi .333333333333333  8  3")]
  public void AnInitializer_SetsTheDeclaration(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [Test]
  public void ADimWithoutInitializer_IsPb35Too()
    => Assert.That(Run("DIM X\nX = 4\nPRINT X\n", "pb35"), Is.EqualTo(" 4"));

  [TestCase("DIM A(3) = 5\nPRINT A(0)\n")]
  [TestCase("SUB S = 3\nPRINT 1\n")]
  [TestCase("TYPE P\n X AS INTEGER\nEND TYPE\nDIM Q AS P\nQ.X = 4\nDIM R = Q\nPRINT R.X\n")]
  [TestCase("DIM Z AS ASCIIZ * 4\nDIM W = Z\n")]
  public void AnUnsupportedInitializer_IsRefused(string program)
    => Assert.That(Import(program, "pb36").Module, Is.Null);

  [TestCase("DIM X = 42\n")]
  [TestCase("DIM Y AS LONG = 100000\n")]
  [TestCase("FUNCTION Square%(BYVAL N%) = N% * N%\n")]
  public void AnInitializer_IsPb36(string program) {
    var result = Import(program, "pb35");
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains("pb36")), Is.EqualTo(((IrModule?)null, true)));
  }
}
