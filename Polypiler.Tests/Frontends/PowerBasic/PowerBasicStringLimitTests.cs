using NUnit.Framework;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// <c>$STRING</c> and the longest string (#3985), as PB-Compiler's run time holds it
/// (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, Ir/IrModule.cs <c>StringLengthLimitFor</c>):
/// 1006, 2030, 4078, 8174, 16366 or 32750 bytes for a granularity of 1, 2, 4, 8, 16 or 32 KB, 32750 without
/// the metastatement, and a string the program builds past it is error 15 before it is stored.
/// </summary>
[TestFixture]
public sealed class PowerBasicStringLimitTests {

  private static string Run(string source) => PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", source));

  private static string Trapped(string meta, string statement)
    => Run($"{meta}ON ERROR GOTO T\na$ = \"old\"\n{statement}\nPRINT \"kept\"; LEN(a$)\nEND\nT:\nPRINT ERR; LEN(a$)\nEND\n");

  [TestCase("$STRING 8\n", "a$ = STRING$(8174, \"x\")", "kept 8174")]
  [TestCase("$STRING 8\n", "a$ = STRING$(8175, \"x\")", " 15  3")]
  [TestCase("", "a$ = SPACE$(32750)", "kept 32750")]
  [TestCase("", "a$ = SPACE$(32751)", " 15  3")]
  [TestCase("$STRING 1\n", "a$ = SPACE$(1007)", " 15  3")]
  [TestCase("$STRING 1\n", "a$ = SPACE$(1006)", "kept 1006")]
  [TestCase("$STRING 2\n", "a$ = SPACE$(2031)", " 15  3")]
  [TestCase("$STRING 4\n", "a$ = SPACE$(4079)", " 15  3")]
  [TestCase("$STRING 16\n", "a$ = SPACE$(16367)", " 15  3")]
  [TestCase("$STRING 16\n", "a$ = SPACE$(16366)", "kept 16366")]
  [TestCase("$STRING 32\n", "a$ = SPACE$(32751)", " 15  3")]
  [TestCase("$STRING 5\n", "a$ = SPACE$(32751)", " 15  3")]
  public void TheLongestString_IsTheGranularitysAndOneMoreIsError15(string meta, string statement, string expected)
    => Assert.That(Trapped(meta, statement), Is.EqualTo(expected));

  [TestCase("a$ = SPACE$(1006)\na$ = a$ + \"x\"", " 15  1006")]
  [TestCase("a$ = SPACE$(1005)\na$ = a$ + \"x\"", "kept 1006")]
  [TestCase("a$ = SPACE$(1000) + SPACE$(6) + \"x\"", " 15  3")]
  [TestCase("a$ = REPEAT$(1007, \"x\")", " 15  3")]
  public void AConcatenationOrARepetitionPastTheLimit_IsError15(string statement, string expected)
    => Assert.That(Trapped("$STRING 1\n", statement), Is.EqualTo(expected));

  /// <summary><c>INPUT$</c> of a file opened for <c>INPUT</c>, one byte within and one past the limit, as PowerBASIC 3.50 PBC.EXE reads it under DOSBox-X.</summary>
  [TestCase(1006, " 1006")]
  [TestCase(1007, " 15")]
  public void ARead_PastTheLimit_IsError15(int count, string expected)
    => Assert.That(Run($"$STRING 1\nOPEN \"F.TXT\" FOR OUTPUT AS #1\nPRINT #1, SPACE$(1006); SPACE$(1006)\nCLOSE #1\nON ERROR GOTO T\nOPEN \"F.TXT\" FOR INPUT AS #1\na$ = INPUT$({count}, #1)\nPRINT LEN(a$)\nEND\nT:\nPRINT ERR\nEND\n"), Is.EqualTo(expected));

  [Test]
  public void WithoutAHandler_TheProgramEndsWithError15()
    => Assert.That(Run("$STRING 1\nPRINT \"a\"\na$ = SPACE$(2000)\nPRINT \"b\"\n"), Does.StartWith("a").And.Contain("15").And.Not.Contain("b"));
}
