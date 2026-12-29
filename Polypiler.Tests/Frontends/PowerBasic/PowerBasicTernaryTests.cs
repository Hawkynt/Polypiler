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

  private static string Run(string source) {
    var result = Import(source, "pb36");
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

  [TestCase("PRINT IF(1, \"a\", 2)\n", "pb36", "ternary IF() branches must be both numeric or both string")]
  [TestCase("PRINT IF(1, 2)\n", "pb36", "")]
  [TestCase("X% = 0\nPRINT IF(X% = 0, 42, 100 \\ X%)\nX% = 4\nPRINT IF(X% = 0, 42, 100 \\ X%)\n", "pb35", "the ternary IF() needs the pb36 dialect")]
  [TestCase("A% = 0 : B% = 5\nPRINT (A% <> 0) ANDALSO (B% \\ A% = 0)\nPRINT (B% <> 0) ORELSE (B% \\ A% = 0)\n", "pb35", "ANDALSO needs the pb36 dialect")]
  [TestCase("PRINT 1 ORELSE 0\n", "pb35", "ORELSE needs the pb36 dialect")]
  public void AWrongTernary_IsRefused(string program, string dialect, string message)
    => AssertRefused(program, dialect, message);
}
