using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// <c>FIELD</c>, the bare <c>GET</c> and <c>PUT</c> that move a record through its windows, and <c>SETEOF</c>
/// (#2352) on the IR interpreter. <c>tests/fixtures/powerbasic/files/FIELDS.BAS</c> checks them against
/// PowerBASIC 3.50 PBC.EXE; these cases hold the boundaries, the scopes and the errors.
/// </summary>
[TestFixture]
public sealed class PowerBasicFieldTests {

  private static string Run(string program) {
    var module = PowerBasicRun.Module("T.BAS", program);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    return PowerBasicRun.Normalized(host.Output);
  }

  private const string Open = "OPEN \"F.DAT\" FOR RANDOM AS #1 LEN = 6\n";

  [Test]
  public void AnotherField_StartsAtTheBeginningOfTheRecord() {
    const string program = Open + "FIELD #1, 2 AS a$, 4 AS b$\nLSET a$ = \"ab\" : LSET b$ = \"cdef\"\nPUT #1, 1\nFIELD #1, 3 AS c$\nGET #1, 1\nPRINT c$\n";
    Assert.That(Run(program), Is.EqualTo("abc"));
  }

  [TestCase(5, "[abcde]")]
  [TestCase(6, "[abcdef]")]
  public void AWindow_HoldsItsWidthOfTheRecord(int width, string expected) {
    var program = Open + $"FIELD #1, {width} AS a$\nLSET a$ = \"abcdefgh\"\nPUT #1, 1\nLSET a$ = \"\"\nGET #1, 1\nPRINT \"[\"; a$; \"]\"\n";
    Assert.That(Run(program), Is.EqualTo(expected));
  }

  // PowerBASIC 3.50 PBC.EXE under DOSBox-X (#4103): a window past the end of the record is error 50
  // (Field overflow), and the windows before it in the statement are bound.
  [TestCase("LEN = 10", "FIELD #1, 10 AS a$", " 0  10  0")]
  [TestCase("LEN = 10", "FIELD #1, 4 AS a$, 6 AS b$", " 0  4  6")]
  [TestCase("LEN = 10", "FIELD #1, 11 AS a$", " 50  0  0")]
  [TestCase("LEN = 10", "FIELD #1, 5 AS a$, 6 AS b$", " 50  5  0")]
  [TestCase("LEN = 10", "FIELD #1, 0 AS a$", " 0  0  0")]
  [TestCase("", "FIELD #1, 128 AS a$", " 0  128  0")]
  [TestCase("", "FIELD #1, 129 AS a$", " 50  0  0")]
  public void AWindowPastTheEndOfTheRecord_IsError50(string length, string field, string expected) {
    var program = $"OPEN \"R.DAT\" FOR RANDOM AS #1 {length}\nON ERROR RESUME NEXT\n{field}\nPRINT ERR; LEN(a$); LEN(b$)\n";
    Assert.That(Run(program), Is.EqualTo(expected));
  }

  [Test]
  public void AWindowOfNothing_IsEmpty() {
    const string program = Open + "FIELD #1, 0 AS a$, 6 AS b$\nLSET b$ = \"xy\"\nPUT #1, 1\nGET #1, 1\nPRINT \"[\"; a$; \"][\"; b$; \"]\"\n";
    Assert.That(Run(program), Is.EqualTo("[][xy    ]"));
  }

  [Test]
  public void AFileNumberInAVariable_IsReadOnce() {
    const string program = "f% = 1\nOPEN \"F.DAT\" FOR RANDOM AS f% LEN = 2\nFIELD f%, 2 AS a$\nLSET a$ = \"q\"\nPUT f%, 1\nGET f%, 1\nPRINT \"[\"; a$; \"]\"\n";
    Assert.That(Run(program), Is.EqualTo("[q ]"));
  }

  [Test]
  public void APutWithoutARecord_WritesWhereTheFileIs() {
    const string program = Open + "FIELD #1, 6 AS a$\nLSET a$ = \"one\"\nPUT #1\nLSET a$ = \"two\"\nPUT #1\nGET #1, 2\nPRINT a$; LOF(1)\n";
    Assert.That(Run(program), Is.EqualTo("two    12"));
  }

  [Test]
  public void AVariableTheGetCannotReach_StaysAsItWas() {
    const string program = "SUB S\nFIELD #1, 6 AS a$\nLSET a$ = \"in\"\nPUT #1, 1\nEND SUB\n" + Open + "a$ = \"main\"\nS\nGET #1, 1\nPRINT a$\n";
    Assert.That(Run(program), Is.EqualTo("main"));
  }

  [Test]
  public void AVariableOfAnotherFile_StaysAsItWas() {
    const string program = Open + "OPEN \"G.DAT\" FOR RANDOM AS #2 LEN = 6\nFIELD #2, 6 AS a$\nLSET a$ = \"g\"\nPUT #1, 1\nGET #1, 1\nPRINT \"[\"; a$; \"]\"\n";
    Assert.That(Run(program), Is.EqualTo("[g     ]"));
  }

  [Test]
  public void OpeningTheNumberAgain_DropsItsWindows() {
    const string program = Open + "FIELD #1, 6 AS a$\nLSET a$ = \"keep\"\nPUT #1, 1\nCLOSE #1\n" + Open + "a$ = \"own\"\nGET #1, 1\nPRINT a$\n";
    Assert.That(Run(program), Is.EqualTo("own"));
  }

  [Test]
  public void AFieldOfAProcedure_ReachesTheMainProgramsSharedVariable() {
    const string program = "SUB S\nSHARED a$\nFIELD #1, 6 AS a$\nEND SUB\n" + Open + "S\nLSET a$ = \"s\"\nPUT #1, 1\nLSET a$ = \"\"\nGET #1, 1\nPRINT \"[\"; a$; \"]\"\n";
    Assert.That(Run(program), Is.EqualTo("[s     ]"));
  }

  [Test]
  public void AGetInAProcedure_ReachesAFieldOfADimSharedVariable() {
    const string program = "SUB S\nGET #1, 1\nEND SUB\nDIM SHARED a$\n" + Open + "FIELD #1, 6 AS a$\nLSET a$ = \"d\"\nPUT #1, 1\nLSET a$ = \"\"\nS\nPRINT \"[\"; a$; \"]\"\n";
    Assert.That(Run(program), Is.EqualTo("[d     ]"));
  }

  [Test]
  public void AnElementAsAWindow_MovesInItsOwnScopeOnly() {
    const string program = "SUB S\nGET #1, 1\nEND SUB\nDIM w$(1)\n" + Open + "FIELD #1, 6 AS w$(1)\nLSET w$(1) = \"e\"\nPUT #1, 1\nLSET w$(1) = \"\"\nS\nPRINT \"[\"; w$(1); \"]\"\nGET #1, 1\nPRINT \"[\"; w$(1); \"]\"\n";
    Assert.That(Run(program), Is.EqualTo("[      ]\n[e     ]"));
  }

  [TestCase("FIELD #3, 2 AS a$", " 52")]
  [TestCase("FIELD #1, -1 AS a$", " 5")]
  [TestCase("FIELD #1, 32768 AS a$", " 5")]
  [TestCase("FIELD #1, 32767 AS a$", " 50")]
  [TestCase("SETEOF #3", " 52")]
  public void Errors_ArePowerBasics(string statement, string expected)
    => Assert.That(Run(Open + "ON ERROR RESUME NEXT\n" + statement + "\nPRINT ERR\n"), Is.EqualTo(expected));

  [TestCase("SEEK #1, 3", " 3")]
  [TestCase("SEEK #1, 0", " 0")]
  [TestCase("SEEK #1, 6", " 6")]
  [TestCase("SEEK #1, 9", " 9")]
  public void SetEof_EndsTheFileWhereItIs(string seek, string expected) {
    var program = "OPEN \"B.DAT\" FOR BINARY AS #1\nPUT$ #1, \"abcdef\"\n" + seek + "\nSETEOF #1\nPRINT LOF(1)\n";
    Assert.That(Run(program), Is.EqualTo(expected));
  }

  [Test]
  public void SetEof_OfASequentialFile_DoesNothing() {
    const string program = "OPEN \"S.TXT\" FOR OUTPUT AS #1\nPRINT #1, \"abc\"\nSETEOF #1\nCLOSE #1\nOPEN \"S.TXT\" FOR INPUT AS #1\nPRINT LOF(1)\n";
    Assert.That(Run(program), Is.EqualTo(" 5"));
  }
}
