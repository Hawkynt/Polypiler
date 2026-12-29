using NUnit.Framework;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// <c>CHAIN</c> to the program itself, which runs it again with the <c>COMMON</c> variables the pass before
/// left and every other variable as a program that starts has it. The program of DIFF21 of PB-Compiler's
/// differential battery is the first case; genuine PowerBASIC runs it as <c>T.EXE</c>.
/// </summary>
[TestFixture]
public sealed class PowerBasicChainTests {

  private const string Diff21 = "COMMON stage%, n&, d#, msg$\nIF stage% = 0 THEN\n  stage% = 1\n  n& = 123456\n  d# = 2.5\n  msg$ = \"hello chain\"\n  PRINT \"first pass\"\n  CHAIN \"T.EXE\"\n  PRINT \"not reached\"\nEND IF\nPRINT \"second pass\"\nPRINT stage%; n&; d#\nPRINT msg$\nEND\n";

  private static string Run(string source, string program = "/run/T.EXE")
    => PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", source, program: program));

  [Test]
  public void Chain_ToItself_KeepsTheCommonVariables()
    => Assert.That(Run(Diff21), Is.EqualTo("first pass\nsecond pass\n 1  123456  2.5\nhello chain"));

  [TestCase("/run/T.EXE", "CHAIN \"T.EXE\"")]
  [TestCase("/run/t.dll", "CHAIN \"C:\\\\DOS\\\\T.EXE\"")]
  [TestCase("T", "CHAIN \"t\"")]
  [TestCase("A:T.EXE", "CHAIN \"D:T\"")]
  public void Chain_NamesTheProgram_WithoutDirectoryAndExtension(string program, string chain)
    => Assert.That(Run($"COMMON k%\nk% = k% + 1\nPRINT k%\nIF k% < 3 THEN {chain}\n", program), Is.EqualTo(" 1\n 2\n 3"));

  [Test]
  public void Chain_StartsEveryOtherVariableAnew() {
    const string program = "COMMON k%\nDIM SHARED s%, b(2), t$\nk% = k% + 1 : s% = s% + 1 : x% = x% + 1 : b(1) = b(1) + 1 : t$ = t$ + \"x\"\nREAD r%\nPRINT k%; s%; x%; b(1); r%; t$\nIF k% < 2 THEN CHAIN \"T\"\nDATA 7, 8\n";
    Assert.That(Run(program), Is.EqualTo(" 1  1  1  1  7 x\n 2  1  1  1  7 x"));
  }

  [Test]
  public void Chain_KeepsACommonRecord_BesideCommonArrays() {
    const string program = "TYPE P\nx AS INTEGER\ny AS STRING * 2\nEND TYPE\nCOMMON k%, p AS P, a(), z()\nDIM a(2)\nk% = k% + 1\nIF k% = 1 THEN p.x = 5 : p.y = \"ab\" : CHAIN \"T\"\nPRINT k%; p.x; p.y\n";
    Assert.That(Run(program), Is.EqualTo(" 2  5 ab"));
  }

  [Test]
  public void Chain_KeepsThePrintColumn()
    => Assert.That(Run("COMMON k%\nk% = k% + 1\nPRINT k%;\nIF k% < 2 THEN CHAIN \"T\"\nPRINT TAB(9); \"x\"\n"), Is.EqualTo(" 1  2   x"));

  [Test]
  public void Chain_ToAnotherProgram_IsError53()
    => Assert.That(Run("ON ERROR GOTO T\nCHAIN \"OTHER.EXE\"\nPRINT \"back\"\nEND\nT:\nPRINT \"err\"; ERR\nRESUME NEXT\n"), Is.EqualTo("err 53\nback"));

  [Test]
  public void Chain_ClosesTheFiles() {
    const string program = "COMMON k%\nk% = k% + 1\nIF k% = 1 THEN OPEN \"R.TXT\" FOR OUTPUT AS #1 : PRINT #1, \"one\" : CHAIN \"T\"\nOPEN \"R.TXT\" FOR INPUT AS #1\nLINE INPUT #1, a$\nPRINT a$\n";
    Assert.That(Run(program), Is.EqualTo("one"));
  }

  [TestCase("SUB S\nCHAIN \"T\"\nEND SUB\n", "PLY1201", "CHAIN in a SUB or FUNCTION")]
  [TestCase("CHAIN\n", "PLY1202", "CHAIN takes the program to run")]
  [TestCase("CHAIN \"A\", \"B\"\n", "PLY1202", "CHAIN takes the program to run")]
  [TestCase("CHAIN 5\n", "PLY1202", "a string is expected")]
  public void Chain_Malformed_IsRefused(string program, string code, string message) {
    var exception = Assert.Catch(() => PowerBasicRun.Module("T.BAS", program))!;
    Assert.That(exception.Message, Does.Contain(code).And.Contain(message));
  }

}
