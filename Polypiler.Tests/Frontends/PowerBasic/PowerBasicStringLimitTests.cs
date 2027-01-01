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

  /// <summary>A file of one line of a length and a second line, then a read of the first under <c>$STRING 1</c>, its variable kept on error 15 (#3993).</summary>
  private static string Read(int length, string statement, string separator = "", string meta = "$STRING 1\n")
    => Run($"{meta}OPEN \"F.TXT\" FOR OUTPUT AS #1\nPRINT #1, STRING$(1000, \"x\"); STRING$({length - 1000}, \"x\"){separator}\nPRINT #1, \"y\"\nCLOSE #1\nON ERROR GOTO T\na$ = \"old\"\nOPEN \"F.TXT\" FOR {(statement.StartsWith("GET$") ? "BINARY" : "INPUT")} AS #1\n{statement}\nPRINT \"kept\"; LEN(a$)\nEND\nT:\nPRINT ERR; LEN(a$)\nEND\n");

  /// <summary>
  /// A line or a field past the limit is error 15 (#3993): it is read, the next read takes what follows it, and
  /// the variable keeps its value, as PowerBASIC 3.50 PBC.EXE reads it under DOSBox-X.
  /// </summary>
  [TestCase(1006, "LINE INPUT #1, a$", "", "kept 1006")]
  [TestCase(1007, "LINE INPUT #1, a$", "", " 15  3")]
  [TestCase(1006, "INPUT #1, a$", "; \",z\"", "kept 1006")]
  [TestCase(1007, "INPUT #1, a$", "; \",z\"", " 15  3")]
  public void AReadOfALineOrAField_PastTheLimit_IsError15(int length, string statement, string separator, string expected)
    => Assert.That(Read(length, statement, separator), Is.EqualTo(expected));

  [Test]
  public void AfterError15_TheNextReadTakesWhatFollows()
    => Assert.That(Run("$STRING 1\nON ERROR RESUME NEXT\nOPEN \"F.TXT\" FOR OUTPUT AS #1\nPRINT #1, STRING$(1000, \"x\"); STRING$(7, \"x\")\nPRINT #1, \"y\"\nCLOSE #1\nOPEN \"F.TXT\" FOR INPUT AS #1\na$ = \"old\"\nLINE INPUT #1, a$\nPRINT ERR; a$\nLINE INPUT #1, a$\nPRINT a$\n"),
      Is.EqualTo(" 15 old\ny"));

  /// <summary>The keyboard keeps 252 characters of a line, so a line of it never reaches even the smallest limit.</summary>
  [Test]
  public void LineInputOfTheKeyboard_NeverReachesTheLimit()
    => Assert.That(PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", "$STRING 1\nON ERROR GOTO T\na$ = \"old\"\nLINE INPUT a$\nPRINT \"kept\"; LEN(a$)\nEND\nT:\nPRINT ERR; LEN(a$)\nEND\n", input: new string('x', 1007) + "\n")),
      Is.EqualTo("kept 252"));

  /// <summary>Boundary: <c>GET$</c> reads what it is asked for, so one byte past the limit is error 15, as PowerBASIC 3.50 PBC.EXE reads it.</summary>
  [TestCase(1006, "kept 1006")]
  [TestCase(1007, " 15  3")]
  public void GetBytes_PastTheLimit_IsError15(int count, string expected)
    => Assert.That(Read(2000, $"GET$ #1, {count}, a$"), Is.EqualTo(expected));

  /// <summary>Equivalence class: without <c>$STRING</c> the limit is 32750, for <c>GET$</c> as for the rest.</summary>
  [TestCase(32750, "kept 32750")]
  [TestCase(32751, " 15  3")]
  public void GetBytes_OfTheDefaultLimit_IsError15PastIt(int count, string expected)
    => Assert.That(Read(33000, $"GET$ #1, {count}, a$", meta: ""), Is.EqualTo(expected));

  [Test]
  public void WithoutAHandler_TheProgramEndsWithError15()
    => Assert.That(Run("$STRING 1\nPRINT \"a\"\na$ = SPACE$(2000)\nPRINT \"b\"\n"), Does.StartWith("a").And.Contain("15").And.Not.Contain("b"));
}
