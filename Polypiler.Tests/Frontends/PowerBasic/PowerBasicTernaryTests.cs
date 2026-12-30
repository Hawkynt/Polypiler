using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// pb36's ternary <c>IF(c, a, b)</c> and the short-circuit <c>ANDALSO</c> and <c>ORELSE</c> (#4198), as
/// PB-Compiler's docs/PB36-LANGUAGE.md ("Ternary IF()", "ANDALSO / ORELSE") specifies them: only the arm the
/// condition selects runs, of the arms' common type; <c>a ANDALSO b</c> is <c>IF(a, b &lt;&gt; 0, 0)</c> and
/// <c>a ORELSE b</c> <c>IF(a, -1, b &lt;&gt; 0)</c>. Every expected value and message below is what
/// <c>pbc --platform x64 --dialect pb36</c> (Hawkynt/PB-Compiler@5db87d643d1250588ca1315018218ce1c33f038e) prints
/// for the same program.
/// </summary>
[TestFixture]
public sealed class PowerBasicTernaryTests {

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

  private static void AssertRefused(string program, string dialect, string message) {
    var result = Import(program, dialect);
    Assert.That((result.Module, result.Diagnostics.Count > 0 && result.Diagnostics[0].Message.Contains(message)), Is.EqualTo(((IrModule?)null, true)), () => string.Join("\n", result.Diagnostics));
  }

  [TestCase("X% = 0\nPRINT IF(X% = 0, 42, 100 \\ X%)\nX% = 4\nPRINT IF(X% = 0, 42, 100 \\ X%)\n", " 42\n 25")]
  [TestCase("a% = 1 : b& = 100000\nPRINT IF(a%, a%, b&) * 40000\nPRINT IF(a%, 1, -1) + 32767\n", " 40000\n 32768")]
  [TestCase("s$ = \"x\"\nPRINT IF(LEN(s$) > 0, s$ + \"y\", \"none\"); IF(1 = 2, \"a\", \"b\")\n", "xyb")]
  [TestCase("d# = 1 / 3\nPRINT IF(1, 1 / 3, d#)\nf! = 2\nPRINT IF(0, f!, d#)\n", " .333333333333333\n .333333333333333")]
  [TestCase("FUNCTION Hit%(n%)\n  PRINT \"hit\"; n%\n  Hit% = n%\nEND FUNCTION\nPRINT IF(Hit%(1), Hit%(2), Hit%(3))\nPRINT IF(Hit%(0), Hit%(2), Hit%(3))\n", "hit 1\nhit 2\n 2\nhit 0\nhit 3\n 3")]
  [TestCase("x% = 3\nIF IF(x% > 2, 1, 0) THEN PRINT \"big\"\nPRINT IF(x% > 5, \"a\", IF(x% > 2, \"b\", \"c\"))\n", "big\nb")]
  [TestCase("A% = 0 : B% = 5\nPRINT (A% <> 0) ANDALSO (B% \\ A% = 0)\nPRINT (B% <> 0) ORELSE (B% \\ A% = 0)\n", " 0\n-1")]
  [TestCase("FUNCTION Hit%(n%)\n  PRINT \"hit\"; n%\n  Hit% = n%\nEND FUNCTION\nPRINT Hit%(0) ANDALSO Hit%(1)\nPRINT Hit%(2) ANDALSO Hit%(5)\nPRINT Hit%(3) ORELSE Hit%(4)\nPRINT Hit%(0) ORELSE Hit%(0)\nPRINT 6 ANDALSO 1\n", "hit 0\n 0\nhit 2\nhit 5\n-1\nhit 3\n-1\nhit 0\nhit 0\n 0\n-1")]
  [TestCase("a% = 1 : b% = 0 : c% = 1\nPRINT a% ORELSE b% ANDALSO c%\nPRINT b% ANDALSO c% ORELSE a%\nPRINT 1 = 1 ANDALSO 2 = 2\nPRINT NOT 0 ANDALSO 3\nPRINT 5 ANDALSO 3 AND 1\n", "-1\n-1\n-1\n-1\n 1")]
  [TestCase("i% = 0\nDO WHILE i% < 3 ANDALSO i% <> 2\n  INCR i%\nLOOP\nPRINT i%\nIF i% = 2 ORELSE i% \\ 0 THEN PRINT \"ok\"\n", " 2\nok")]
  public void TheSelectedArm_IsTheOnlyOneThatRuns(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>An arm that passes a variable by reference needs a temporary first, which only its own side makes.</summary>
  [Test]
  public void AnArmWithATemporary_RunsOnlyOnItsSide()
    => Assert.That(Run("FUNCTION Twice%(n%)\n  PRINT \"twice\"; n%\n  n% = 0\n  Twice% = 2 * n% + 1\nEND FUNCTION\nDIM v%\nv% = 3\nPRINT IF(v% > 2, Twice%(v% + 1), Twice%((v%)))\nPRINT IF(v% > 5, Twice%(v% + 1), 7)\n"), Is.EqualTo("twice 4\n 1\n 7"));

  private const string Traced = "FUNCTION H%(BYVAL n%)\n  PRINT \"h\"; n%\n  H% = n%\nEND FUNCTION\nFUNCTION T%(n%)\n  PRINT \"t\"; n%\n  T% = n%\n  n% = 99\nEND FUNCTION\nv% = 3\n";

  /// <summary>What stands before an arm runs before it, also where the arm needs a temporary: T% writes its parameter, so its argument is one.</summary>
  [TestCase("PRINT H%(1) + IF(H%(2), T%(v% + 1), 0)\n", "h 1\nh 2\nt 4\n 5")]
  [TestCase("PRINT IF(H%(2), T%(v% + 1), 0) + H%(1)\n", "h 2\nt 4\nh 1\n 5")]
  [TestCase("PRINT IF(H%(1), T%(v% + 1), 0) + IF(H%(0), 0, T%(v% + 2))\n", "h 1\nt 4\nh 0\nt 5\n 9")]
  [TestCase("PRINT H%(1) = IF(H%(2), T%(v% + 1), 0)\n", "h 1\nh 2\nt 4\n 0")]
  [TestCase("SUB P(BYVAL a%, BYVAL b%, BYVAL c%)\n PRINT a%; b%; c%\nEND SUB\nP H%(1), IF(H%(2), T%(v% + 1), 0), H%(5)\n", "h 1\nh 2\nt 4\nh 5\n 1  4  5")]
  [TestCase("SUB P(a%, b%, c%)\n PRINT a%; b%; c%\nEND SUB\nP H%(1), IF(H%(2), T%(v% + 1), 0), H%(5)\n", "h 1\nh 2\nt 4\nh 5\n 1  4  5")]
  [TestCase("DIM a%(9)\na%(H%(1) + IF(H%(1), T%(v% + 1), 0)) = 7\nPRINT a%(5)\n", "h 1\nh 1\nt 4\n 7")]
  [TestCase("DIM a%(9)\na%(H%(1)) = IF(H%(1), T%(v% + 1), 0)\nPRINT a%(1)\n", "h 1\nh 1\nt 4\n 4")]
  [TestCase("PRINT IF(H%(1), H%(2) + IF(H%(3), T%(v% + 1), 0), 9)\n", "h 1\nh 2\nh 3\nt 4\n 6")]
  [TestCase("PRINT IF(H%(1) + T%(v% + 1), T%(v% + 2), T%(v% + 3))\n", "h 1\nt 4\nt 5\n 5")]
  [TestCase("IF H%(1) AND IF(H%(2), T%(v% + 1), 0) THEN PRINT \"y\" ELSE PRINT \"n\"\n", "h 1\nh 2\nt 4\nn")]
  [TestCase("PRINT H%(1) ANDALSO T%(v% + 1) ANDALSO T%(v% - 3) ANDALSO H%(8)\n", "h 1\nt 4\nt 0\n 0")]
  [TestCase("PRINT H%(0) ORELSE T%(v% - 3) ORELSE T%(v% + 1) ORELSE H%(8)\n", "h 0\nt 0\nt 4\n-1")]
  [TestCase("FOR i% = IF(H%(1), T%(v% - 2), 0) TO IF(H%(1), T%(v%), 0) STEP IF(H%(0), 5, T%(v% - 2))\n PRINT i%\nNEXT\n", "h 1\nt 1\nh 1\nt 3\nh 0\nt 97\n 1")]
  [TestCase("i% = 0\nWHILE i% < 3 ANDALSO T%(i% + 1)\n i% = i% + 1\nWEND\nPRINT i%\n", "t 1\nt 2\nt 3\n 3")]
  [TestCase("i% = 0\nDO\n i% = i% + 1\nLOOP UNTIL i% = 3 ORELSE T%(i% - 1) = 9\nPRINT i%\n", "t 0\nt 1\n 3")]
  [TestCase("IF v% = 1 ANDALSO T%(v% + 1) THEN\n PRINT 1\nELSEIF v% = 3 ANDALSO T%(v% + 2) THEN\n PRINT 2\nELSE\n PRINT 3\nEND IF\n", "t 5\n 2")]
  [TestCase("SELECT CASE v%\nCASE IF(H%(0), 3, T%(v% + 1))\n PRINT \"a\"\nCASE IF(H%(1), 3, T%(v% + 1))\n PRINT \"b\"\nEND SELECT\n", "h 0\nt 4\nh 1\nb")]
  [TestCase("SELECT CASE v%\nCASE H%(9), IF(H%(1), T%(v% + 0), 3)\n PRINT \"a\"\nEND SELECT\n", "h 9\nh 1\nt 3\na")]
  [TestCase("SELECT CASE H%(1) + IF(v%, T%(v% + 1), 0)\nCASE 4 TO IF(H%(1), T%(v% + 2), 0)\n PRINT \"a\"\nCASE ELSE\n PRINT \"b\"\nEND SELECT\n", "h 1\nt 4\nh 1\nt 5\na")]
  [TestCase("i% = 0\nDO\n i% = i% + 1\n IF i% = 2 THEN ITERATE DO\n PRINT i%\nLOOP UNTIL i% = 5 ORELSE T%(i% + 0) = 4\nPRINT \"e\"; i%\n", " 1\nt 1\nt 2\n 3\nt 3\n 4\nt 4\ne 4")]
  [TestCase("i% = 0\nDO WHILE i% < 5 ANDALSO T%(i% + 1) < 4\n i% = i% + 1\n IF i% = 2 THEN ITERATE DO\n PRINT i%\nLOOP\nPRINT \"e\"; i%\n", "t 1\n 1\nt 2\nt 3\n 3\nt 4\ne 3")]
  [TestCase("FOR i% = 1 TO 3\n IF i% = 2 ANDALSO T%(i% + 1) THEN ITERATE FOR\n IF i% = 3 ORELSE T%(i% + 5) = 9 THEN EXIT FOR\n PRINT i%\nNEXT\nPRINT i%\n", "t 6\n 1\nt 3\n 3")]
  [TestCase("i% = 0\nDO\n i% = i% + 1\n IF i% = 2 THEN ITERATE DO\n PRINT i%\nLOOP UNTIL T%(i% + 0) = 4\nPRINT \"e\"; i%\n", " 1\nt 1\nt 2\n 3\nt 3\n 4\nt 4\ne 4")]
  [TestCase("Top:\nv% = v% - 1\nIF H%(v%) + IF(v% > 0, T%(v% + 1), 0) > 1 THEN GOTO Top\nPRINT \"d\"; v%\n", "h 2\nt 3\nh 1\nt 2\nh 0\nd 0")]
  [TestCase("ON H%(1) + IF(v%, T%(v% - 2), 0) GOSUB X1, X2\nEND\nX1:\nPRINT 1\nRETURN\nX2:\nPRINT 2\nRETURN\n", "h 1\nt 1\n 2")]
  [TestCase("SUB P(a%, b%)\n a% = b%\nEND SUB\nDIM a%(5)\nP a%(H%(2)), IF(H%(1), T%(v% + 1), 0)\nPRINT a%(2)\n", "h 2\nh 1\nt 4\n 4")]
  [TestCase("ON ERROR GOTO Bad\nz% = 0\nPRINT H%(1) + IF(H%(2), T%(v% \\ z%), 0)\nPRINT \"after\"\nEND\nBad:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "h 1\nh 2\nerr 11\nafter")]
  [TestCase("ON ERROR GOTO Bad\nz% = 0\nPRINT H%(1) + IF(H%(2), T%(v% \\ z%), 0)\nPRINT \"after\"\nEND\nBad:\nPRINT \"err\"; ERR\nz% = 1\nRESUME\n", "h 1\nh 2\nerr 11\nh 1\nh 2\nt 3\n 4\nafter")]
  [TestCase("DIM a%(3)\nPRINT H%(1) + IF(v% > 3, a%(v%), T%(v% + 1))\nv% = 4\nPRINT IF(v% > 3, 1, a%(v%)); v% > 3 ORELSE a%(v%)\n", "h 1\nt 4\n 5\n 1 -1")]
  [TestCase("DO\n DO\n  v% = v% - 1\n  IF v% = 1 ANDALSO T%(v% + 1) THEN EXIT DO\n LOOP UNTIL v% < 0 ORELSE T%(v% + 0) = 9\n PRINT \"o\"; v%\nLOOP WHILE H%(1) = IF(v% > 1, T%(v% - 1), 0)\nPRINT v%\n", "t 2\nt 2\no 1\nh 1\n 1")]
  [TestCase("PRINT H%(1) / 4 + IF(H%(2), T%(v% + 1) / 8, .5#)\n", "h 1\nh 2\nt 4\n .75")]
  [TestCase("PRINT T%(H%(1) + IF(H%(2), T%(v% + 1), 0)) + H%(7)\n", "h 1\nh 2\nt 4\nt 5\nh 7\n 12")]
  public void AnArmWithATemporary_RunsInTheOrderOfTheSource(string program, string expected)
    => Assert.That(Run(Traced + program), Is.EqualTo(expected));

  [TestCase("a% = 1\nPRINT IF(a%, 7, 2) / 3; IF(a%, 7&, 2) / 3\n", " 2.333333  2.33333333333333")]
  [TestCase("DIM b AS BYTE, w AS WORD, d AS DWORD, q AS QUAD\nb = 200 : w = 60000 : d = 4000000000 : q = 5\na% = -1\nPRINT IF(a%, b, w); IF(a%, b, a%); IF(a%, a%, b); IF(a%, a%, w); IF(a%, d, a%); IF(a%, q, d); IF(a%, d, w)\nPRINT IF(a%, a%, d)\n", " 200  200 -1 -1  4000000000  5  4000000000\n 4294967295")]
  [TestCase("s! = .1 : d# = .1 : e## = .1\na% = 1\nPRINT IF(a%, s!, d#); IF(a%, d#, s!); IF(a%, e##, d#); IF(a%, 1, s!); IF(a%, a%, d#); IF(a%, s!, 1)\n", " .100000001490116  .100000001490116  .100000001490116  1  1  .100000001490116")]
  [TestCase("DIM q AS QUAD\nq = 9007199254740993\na% = 1\nPRINT IF(a%, q, 1); IF(a%, q, 1.5)\n", " 9007199254740993  9.00719925474099E+15")]
  [TestCase("DIM f AS STRING * 5, z AS ASCIIZ * 6\nf = \"ab\" : z = \"cd\"\na% = 1\nPRINT \"[\"; IF(a%, f, \"x\"); \"][\"; IF(a%, z, \"x\"); \"][\"; IF(a%, \"x\", f); \"]\"\n", "[ab   ][cd][x]")]
  [TestCase("a% = 1\nPRINT IF(a%, 1, -1) / 3; IF(a%, -32768, 1) / 3; IF(a%, 1, -32769) / 3; IF(a%, 1, 40000) / 3\n", " .3333333 -10922.67  .333333333333333  .333333333333333")]
  [TestCase("d# = .25\nPRINT IF(d#, 1, 2); IF(d# - .25, 1, 2); IF(.4, 1, 2)\n", " 1  2  1")]
  [TestCase("DIM q AS QUAD\nq = 4294967296\nPRINT IF(q, 1, 2)\n", " 1")]
  [TestCase("a% = 5 : b% = 2\nPRINT a% ANDALSO b%; a% AND b%; a% AND b% ANDALSO 1; 1 ANDALSO a% AND 4; a% OR b% ORELSE 0; 0 ORELSE a% OR 2\n", "-1  0  0  4 -1 -1")]
  [TestCase("a% = 5\nPRINT a% ANDALSO 0 XOR 1; 1 XOR a% ORELSE 0; a% EQV a% ANDALSO 1; 1 IMP 0 ORELSE 0\n", " 1 -2  5 -2")]
  [TestCase("a% = 5\nPRINT a% ANDALSO a% = 5; a% = 5 ANDALSO a%; 1 + 1 ANDALSO 1 - 1\n", "-1 -1  0")]
  [TestCase("d# = .25\nPRINT d# ANDALSO d#; 0 ORELSE d#; .3 ANDALSO .3\n", "-1 -1 -1")]
  [TestCase("DIM a%(3)\na%(3) = 9\ni% = 0\nWHILE i% <= 3 ANDALSO a%(i%) <> 9\n INCR i%\nWEND\nPRINT i%\ni% = 0\nWHILE i% <= 3 ANDALSO a%(i%) <> 8\n INCR i%\nWEND\nPRINT i%\n", " 3\n 4")]
  [TestCase("%N = IF(1, 3, 4)\nPRINT %N\n", " 3")]
  [TestCase("%N = IF(0, 3, 4)\nDIM a%(%N)\nPRINT UBOUND(a%); IF(%N = 4, 1, 100000) / 3\n", " 4  .333333333333333")]
  [TestCase("DIM a%(IF(1, 3, 4))\nPRINT UBOUND(a%)\n", " 3")]
  [TestCase("SUB P(a%)\n a% = a% + 1\n PRINT a%\nEND SUB\nx% = 4\nP IF(x%, x%, 1)\nPRINT x%\n", " 5\n 4")]
  [TestCase("ON ERROR GOTO Bad\na% = 0\nPRINT IF(a% = 0, 1 \\ a%, 2)\nPRINT \"after\"\nEND\nBad:\nPRINT \"err\"; ERR\nRESUME NEXT\n", "err 11\nafter")]
  [TestCase("a% = 1\nDIM x = IF(a%, 1, 2)\nx = 32767\nPRINT x + 1; x / 3\n", " 32768  10922.33")]
  [TestCase("a% = 7\nDIM x = IF(a%, a% \\ 2, 2)\nPRINT x / 7\n", " .4285714")]
  [TestCase("a% = 7\nDIM x = IF(a%, 1 / 3, 2)\nPRINT x\n", " .333333333333333")]
  [TestCase("a% = 7\nDIM x = IF(a%, 1 / 3, 2#)\nPRINT x\n", " .333333333333333")]
  [TestCase("a% = 7\nDIM x = IF(a%, \"ab\", \"c\")\nPRINT x\n", "ab")]
  [TestCase("DIM f AS STRING * 5\nf = \"ab\"\na% = 7\nDIM x = IF(a%, f, \"c\")\nPRINT \"[\"; x; \"]\"\n", "[ab   ]")]
  [TestCase("DIM f AS STRING * 5, g AS STRING * 5\nf = \"ab\"\na% = 7\nDIM x = IF(a%, f, g)\nPRINT \"[\"; x; \"]\"\nx = \"abcdefghij\"\nPRINT x\n", "[ab   ]\nabcdefghij")]
  [TestCase("a% = 7\nDIM x = a% ANDALSO 3\nPRINT x; x / 3\n", "-1 -.3333333")]
  [TestCase("a% = 7\nDIM x() = {IF(a%, 1, 2), 100000}\nPRINT x(0) / 3; x(1)\n", " .333333333333333  100000")]
  [TestCase("a% = 7\nDIM x = IF(a%, 1, 2) + 40000\nPRINT x / 3\n", " 13333.6666666667")]
  [TestCase("a% = 7\nDIM x = (IF(a%, 6 \\ 4, 2)) \\ 1\nPRINT x / 3\n", " .3333333")]
  [TestCase("FUNCTION Fac&(n&) = IF(n& < 2, 1, n& * Fac&(n& - 1))\nPRINT Fac&(10)\n", " 3628800")]
  public void TheTypeOfAChoice_IsTheWiderOfItsArms(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  /// <summary>pb35 has neither word: both are names there.</summary>
  [TestCase("andalso% = 3\nPRINT andalso%\n", " 3")]
  [TestCase("orelse = 3\nPRINT orelse\n", " 3")]
  public void TheWordsOfThePb36Operators_AreNamesInPb35(string program, string expected)
    => Assert.That(Run(program, "pb35"), Is.EqualTo(expected));

  [TestCase("PRINT IF(1, \"a\", 2)\n", "pb36", "ternary IF() branches must be both numeric or both string")]
  [TestCase("PRINT IF(1, 2)\n", "pb36", "")]
  [TestCase("X% = 0\nPRINT IF(X% = 0, 42, 100 \\ X%)\nX% = 4\nPRINT IF(X% = 0, 42, 100 \\ X%)\n", "pb35", "the ternary IF() needs the pb36 dialect")]
  [TestCase("A% = 0 : B% = 5\nPRINT (A% <> 0) ANDALSO (B% \\ A% = 0)\nPRINT (B% <> 0) ORELSE (B% \\ A% = 0)\n", "pb35", "ANDALSO needs the pb36 dialect")]
  [TestCase("PRINT 1 ORELSE 0\n", "pb35", "ORELSE needs the pb36 dialect")]
  public void AWrongTernary_IsRefused(string program, string dialect, string message)
    => AssertRefused(program, dialect, message);
}
