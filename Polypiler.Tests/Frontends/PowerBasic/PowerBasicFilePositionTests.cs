using NUnit.Framework;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// Where a file is: <c>SEEK</c> (#4102), <c>EOF</c> and <c>LOC</c> of a file written in sequence (#4104),
/// <c>LOC</c> and <c>SEEK</c> of a RANDOM file in records (#4105) and <c>INPUT$</c> of the files it does not
/// read (#4106), and the positions of <c>GET</c> and <c>PUT</c> (#4116). Every expected value below is PowerBASIC 3.50 PBC.EXE's own, captured under DOSBox-X.
/// </summary>
[TestFixture]
public sealed class PowerBasicFilePositionTests {

  private static string Run(string source) => PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", source));

  private const string Binary = "OPEN \"B.DAT\" FOR BINARY AS #1\nPUT$ #1, \"abcdef\"\nON ERROR RESUME NEXT\n";

  [TestCase(-2, " 63  6  6")]
  [TestCase(-1, " 63  6  6")]
  [TestCase(0, " 0  0  0")]
  [TestCase(1, " 0  1  1")]
  [TestCase(3, " 0  3  3")]
  [TestCase(9, " 0  9  9")]
  public void Seek_OfABinaryFile_BelowZero_IsError63AndTheFileStays(int position, string expected)
    => Assert.That(Run(Binary + $"SEEK #1, {position}\nPRINT ERR; SEEK(1); LOC(1)\n"), Is.EqualTo(expected));

  [Test]
  public void Seek_PastTheEndOfABinaryFile_LeavesItsLength()
    => Assert.That(Run(Binary + "SEEK #1, 100000\nPRINT ERR; SEEK(1); LOF(1)\n"), Is.EqualTo(" 0  100000  6"));

  [TestCase("RANDOM AS #1 LEN = 4", -1, " 63")]
  [TestCase("RANDOM AS #1 LEN = 4", 0, " 63")]
  [TestCase("RANDOM AS #1 LEN = 4", 1, " 0")]
  [TestCase("OUTPUT AS #1", -1, " 63")]
  [TestCase("OUTPUT AS #1", 0, " 0")]
  [TestCase("INPUT AS #1", -1, " 63")]
  [TestCase("INPUT AS #1", 0, " 0")]
  public void Seek_BelowTheFirstPosition_IsError63(string open, int position, string expected) {
    var program = "OPEN \"S.TXT\" FOR OUTPUT AS #1\nPRINT #1, \"hello\"\nCLOSE #1\nOPEN \"S.TXT\" FOR " + open
      + $"\nON ERROR RESUME NEXT\nSEEK #1, {position}\nPRINT ERR\n";
    Assert.That(Run(program), Is.EqualTo(expected));
  }

  private const string Written = "OPEN \"A.TXT\" FOR OUTPUT AS #1\nPRINT #1, \"abc\"\n";

  [TestCase("", " 54  0")]
  [TestCase("CLOSE #1\nOPEN \"A.TXT\" FOR APPEND AS #1\n", " 54  0")]
  [TestCase("CLOSE #1\nOPEN \"A.TXT\" FOR APPEND AS #1\nPRINT #1, \"de\"\n", " 54  0")]
  public void Eof_OfAFileWrittenInSequence_IsError54(string then, string expected)
    => Assert.That(Run(Written + then + "ON ERROR RESUME NEXT\nx% = EOF(1)\nPRINT ERR; x%\n"), Is.EqualTo(expected));

  // SEQ.BAS under PBC.EXE: the items before the one that raises the error are printed.
  [TestCase("CLOSE #1\nOPEN \"A.TXT\" FOR APPEND AS #1\nPRINT LOF(1); LOC(1); SEEK(1); EOF(1)\n", " 5  0  5 Error 54")]
  public void Print_WritesTheItemsBeforeAnError(string print, string expected)
    => Assert.That(Run(Written + print), Is.EqualTo(expected));

  // The error, SEEK and LOC are PowerBASIC 3.50 PBC.EXE's (#4102); LOF, and where the text after it goes, are
  // those of PB-Compiler's DOS build under DOSBox-X: over what is there, zeros up to a position past the end.
  [TestCase("OUTPUT", -1, " 63  7  0  7 [hello13 10 122 ]")]
  [TestCase("OUTPUT", 0, " 0  0  0  7 [zello13 10 ]")]
  [TestCase("OUTPUT", 1, " 0  1  0  7 [hzllo13 10 ]")]
  [TestCase("OUTPUT", 6, " 0  6  0  7 [hello13 122 ]")]
  [TestCase("OUTPUT", 7, " 0  7  0  7 [hello13 10 122 ]")]
  [TestCase("OUTPUT", 9, " 0  9  0  7 [hello13 10 0 0 122 ]")]
  [TestCase("APPEND", -1, " 63  14  0  14 [hello13 10 hello13 10 122 ]")]
  [TestCase("APPEND", 2, " 0  2  0  14 [hezlo13 10 hello13 10 ]")]
  [TestCase("APPEND", 14, " 0  14  0  14 [hello13 10 hello13 10 122 ]")]
  public void Seek_OfAFileWrittenInSequence_MovesIt(string mode, int position, string expected) {
    var program = "OPEN \"S.TXT\" FOR OUTPUT AS #1\nPRINT #1, \"hello\"\nCLOSE #1\nOPEN \"S.TXT\" FOR " + mode
      + $" AS #1\nPRINT #1, \"hello\"\nON ERROR RESUME NEXT\nSEEK #1, {position}\nPRINT ERR; SEEK(1); LOC(1); LOF(1);\nPRINT #1, \"z\";\nCLOSE #1\n"
      + "OPEN \"S.TXT\" FOR BINARY AS #1\nGET$ #1, 99, a$\nPRINT \"[\";\nFOR i% = 1 TO LEN(a$)\nc% = ASC(MID$(a$, i%, 1))\n"
      + "IF c% < 32 OR c% = 122 THEN PRINT LTRIM$(STR$(c%)); \" \"; ELSE PRINT CHR$(c%);\nNEXT\nPRINT \"]\"\n";
    Assert.That(Run(program), Is.EqualTo(expected.Replace("z", "122 ")));
  }

  [Test]
  public void Seek_OfAFileWrittenInSequence_ThatMovedBefore_MovesItAgain() {
    const string program = Written + "SEEK #1, 1\nPRINT #1, \"X\";\nPRINT SEEK(1); LOF(1)\nSEEK #1, 0\nPRINT #1, \"Y\";\nSEEK #1, 5\nPRINT #1, \"end\"\nPRINT SEEK(1); LOF(1)\nCLOSE #1\n"
      + "OPEN \"A.TXT\" FOR INPUT AS #1\nLINE INPUT #1, a$\nLINE INPUT #1, b$\nPRINT a$; b$\nSEEK #1, 1\nLINE INPUT #1, a$\nPRINT a$\n";
    Assert.That(Run(program), Is.EqualTo(" 2  5\n 10  10\nYXcend\nXc"));
  }

  private const string Items = "DIM v AS SHARED INTEGER\nv = 1\n";

  private const string Functions = "END\nFUNCTION T%(n%)\nn% = n% + 2\nT% = n%\nEND FUNCTION\nFUNCTION Bump%\nv = v + 1\nBump% = v\nEND FUNCTION\n";

  // The value an item passes by reference is made after the items before it are written, and before its own.
  [TestCase("PRINT TAB(T%(v + 1)); \"x\"", "   x")]
  [TestCase("PRINT \"a\"; TAB(T%(v + 1)); \"x\"", "a  x")]
  [TestCase("PRINT \"a\"; SPC(T%(v + 1)); \"x\"", "a    x")]
  [TestCase("PRINT v; TAB(Bump% + 6); v", " 1      2")]
  [TestCase("PRINT v; SPC(Bump%); v", " 1    2")]
  [TestCase("PRINT v; SPC(T%(Bump% + 0)); v", " 1      2")]
  [TestCase("PRINT T%(v + 1); T%(v + 2), v", " 4  5          1")]
  [TestCase("PRINT v; T%(Bump% + 0); v", " 1  4  2")]
  public void Print_EvaluatesItsItemsInTheirOrder(string print, string expected)
    => Assert.That(Run(Items + print + "\n" + Functions), Is.EqualTo(expected));

  [TestCase("PRINT \"a\"; SPC(LOF(9)); \"b\"", "aError 52")]
  [TestCase("PRINT \"a\"; TAB(LOF(9)); \"b\"", "aError 52")]
  [TestCase("PRINT \"a\"; LOF(9)", "aError 52")]
  public void Print_WritesTheItemsBeforeAnErrorOfAnyItem(string print, string expected)
    => Assert.That(Run(Items + print + "\n" + Functions), Is.EqualTo(expected));

  // The number of the file is evaluated once, before the items.
  [TestCase("PRINT #Bump% - 1, \"a\"; T%(1); T%(v + 1)", "[a 3  5 ][] 2")]
  [TestCase("PRINT #v, \"a\"; Bump%; \"b\"", "[a 2 b][] 2")]
  [TestCase("PRINT #v, \"a\"; TAB(Bump% + 2); \"b\"", "[a  b][] 2")]
  [TestCase("PRINT #T%(v - 2), \"a\"; T%(1); \"b\"", "[a 3 b][] 1")]
  public void PrintToAFile_EvaluatesItsNumberOnce(string print, string expected) {
    var program = Items + "OPEN \"1.TXT\" FOR OUTPUT AS #1\nOPEN \"2.TXT\" FOR OUTPUT AS #2\n" + print + "\nCLOSE\n"
      + "FOR i% = 1 TO 2\nOPEN \"\" + CHR$(48 + i%) + \".TXT\" FOR INPUT AS #1\na$ = \"\"\nIF LOF(1) THEN LINE INPUT #1, a$\nCLOSE #1\nPRINT \"[\"; a$; \"]\";\nNEXT\nPRINT v\n" + Functions;
    Assert.That(Run(program), Is.EqualTo(expected));
  }

  [TestCase("", " 0  5  5")]
  [TestCase("CLOSE #1\nOPEN \"A.TXT\" FOR APPEND AS #1\n", " 0  5  5")]
  [TestCase("CLOSE #1\nOPEN \"A.TXT\" FOR APPEND AS #1\nPRINT #1, \"de\"\n", " 0  9  9")]
  [TestCase("CLOSE #1\nOPEN \"E.TXT\" FOR APPEND AS #1\n", " 0  0  0")]
  public void Loc_OfAFileWrittenInSequence_IsZero_AndSeekItsEnd(string then, string expected)
    => Assert.That(Run(Written + then + "PRINT LOC(1); SEEK(1); LOF(1)\n"), Is.EqualTo(expected));

  [TestCase(5, " 0  5")]
  [TestCase(127, " 0  127")]
  [TestCase(128, " 1  128")]
  [TestCase(512, " 4  512")]
  [TestCase(600, " 4  600")]
  public void Loc_OfAFileReadInSequence_CountsBlocksOf128Bytes(int count, string expected) {
    var program = "OPEN \"F.TXT\" FOR OUTPUT AS #1\nPRINT #1, STRING$(600, \"x\");\nCLOSE #1\nOPEN \"F.TXT\" FOR INPUT AS #1\n"
      + $"a$ = INPUT$({count}, #1)\nPRINT LOC(1); SEEK(1)\n";
    Assert.That(Run(program), Is.EqualTo(expected));
  }

  private const string Random = "OPEN \"R.DAT\" FOR RANDOM AS #1 LEN = 4\nFIELD #1, 4 AS a$\n";

  [TestCase("", " 0  1")]
  [TestCase("LSET a$ = \"aaaa\": PUT #1, 1", " 1  2")]
  [TestCase("PUT #1, 1: PUT #1", " 2  3")]
  [TestCase("PUT #1, 5", " 5  6")]
  [TestCase("PUT #1, 5: GET #1, 2", " 2  3")]
  [TestCase("PUT #1, 5: GET #1, 2: GET #1", " 3  4")]
  [TestCase("PUT #1, 5: GET #1, 2: GET #1: SEEK #1, 4", " 3  4")]
  public void Loc_OfARandomFile_IsTheLastRecord_AndSeekTheNext(string statements, string expected)
    => Assert.That(Run(Random + statements + "\nPRINT LOC(1); SEEK(1)\n"), Is.EqualTo(expected));

  [Test]
  public void PutAndGet_OfARandomFile_GoToTheRecordsTheyName() {
    const string program = Random + "LSET a$ = \"aaaa\": PUT #1, 1\nLSET a$ = \"bbbb\": PUT #1\nLSET a$ = \"dddd\": PUT #1, 5\nGET #1, 2\n"
      + "PRINT a$; LOF(1)\nSEEK #1, 1\nGET #1\nPRINT a$; LOC(1)\n";
    Assert.That(Run(program), Is.EqualTo("bbbb 20\naaaa 1"));
  }

  [Test]
  public void APutWithoutARecord_AfterAShorterValue_WritesTheNextRecord() {
    const string program = "OPEN \"R.DAT\" FOR RANDOM AS #1 LEN = 40\nx% = 1\nGET #1, 1, x%\nPUT #1, , x%\nPRINT LOF(1); LOC(1)\n";
    Assert.That(Run(program), Is.EqualTo(" 42  2"));
  }

  [Test]
  public void Loc_OfABinaryFile_IsItsPosition()
    => Assert.That(Run("OPEN \"B.DAT\" FOR BINARY AS #1\nPUT$ #1, \"xyz\"\nPRINT LOC(1); SEEK(1)\n"), Is.EqualTo(" 3  3"));

  private const string Long = "$STRING 1\nOPEN \"F.TXT\" FOR OUTPUT AS #1\nPRINT #1, STRING$(1000, \"x\"); STRING$(10, \"x\"); \"tail\"\nCLOSE #1\n"
    + "OPEN \"F.TXT\" FOR INPUT AS #1\nON ERROR GOTO T\n";

  private const string Trap = "END\nT:\ne% = ERR\nRESUME NEXT\n";

  [Test]
  public void InputOfAFile_PastTheLongestString_IsError15_AndReadsNothing() {
    const string program = Long + "a$ = INPUT$(1006, #1)\nPRINT e%; LEN(a$); LOC(1)\na$ = \"old\"\na$ = INPUT$(1007, #1)\nPRINT e%; a$; LOC(1)\n"
      + "e% = 0\na$ = INPUT$(4, #1)\nPRINT e%; a$; LOC(1)\n" + Trap;
    Assert.That(Run(program), Is.EqualTo(" 0  1006  7\n 15 old 7\n 0 xxxx 7"));
  }

  [Test]
  public void InputOfAFile_PastTheLongestString_First_LeavesTheFileAtItsStart() {
    const string program = Long + "a$ = \"old\"\na$ = INPUT$(1007, #1)\nPRINT e%; a$; LOC(1)\ne% = 0\na$ = INPUT$(4, #1)\nPRINT e%; a$; SEEK(1)\n" + Trap;
    Assert.That(Run(program), Is.EqualTo(" 15 old 0\n 0 xxxx 4"));
  }

  [TestCase("0", " 0  0")]
  [TestCase("-1", " 5  3")]
  [TestCase("1014", " 15  3")]
  public void InputOfAFile_OfACount_ChecksItFirst(string count, string expected)
    => Assert.That(Run(Long + $"a$ = \"old\"\na$ = INPUT$({count}, #1)\nPRINT e%; LEN(a$)\n" + Trap), Is.EqualTo(expected));

  [TestCase(9, " 0  0  10")]
  [TestCase(10, " 0  62  10")]
  [TestCase(11, " 62  62  10")]
  [TestCase(512, " 62  62  10")]
  [TestCase(1014, " 15  0  1")]
  public void InputOfAFile_PastItsEnd_IsError62_AndTheFileIsAtItsEnd(int count, string expected) {
    var program = "$STRING 1\nOPEN \"F.TXT\" FOR OUTPUT AS #1\nPRINT #1, STRING$(10, \"x\");\nCLOSE #1\nOPEN \"F.TXT\" FOR INPUT AS #1\nON ERROR GOTO T\n"
      + $"a$ = INPUT$({count}, #1)\nf% = e%\ne% = 0\na$ = INPUT$(1, #1)\nPRINT f%; e%; SEEK(1)\n" + Trap;
    Assert.That(Run(program), Is.EqualTo(expected));
  }

  [TestCase("BINARY", " 54 old")]
  [TestCase("RANDOM", " 62 old")]
  public void InputOfAFile_OfAnotherAccess_IsAnError(string mode, string expected) {
    var program = "OPEN \"B.DAT\" FOR OUTPUT AS #1\nPRINT #1, \"abcdef\"\nCLOSE #1\n"
      + $"OPEN \"B.DAT\" FOR {mode} AS #1\nSEEK #1, 1\nON ERROR GOTO T\na$ = \"old\"\na$ = INPUT$(2, #1)\nPRINT e%; a$\n" + Trap;
    Assert.That(Run(program), Is.EqualTo(expected));
  }

  private const string Digits = "OPEN \"B.DAT\" FOR BINARY AS #1\nPUT$ #1, \"0123456789\"\nON ERROR RESUME NEXT\n";

  [TestCase(-1, " 63 0")]
  [TestCase(0, " 0 3130 2")]
  [TestCase(1, " 0 3231 3")]
  [TestCase(2, " 0 3332 4")]
  public void GetOfABinaryFile_CountsBytesFromZero(int position, string expected) {
    var program = Digits + $"y% = 0\nGET #1, {position}, y%\nIF ERR THEN PRINT ERR; HEX$(y%) ELSE PRINT ERR; HEX$(y%); SEEK(1)\n";
    Assert.That(Run(program), Is.EqualTo(expected));
  }

  [Test]
  public void GetOfABinaryFile_WithoutAPosition_ReadsWhereTheFileIs()
    => Assert.That(Run(Digits + "SEEK #1, 5\nGET #1, , y%\nPRINT HEX$(y%); SEEK(1)\n"), Is.EqualTo("3635 7"));

  [Test]
  public void PutOfABinaryFile_AtZero_WritesTheFirstBytes()
    => Assert.That(Run(Digits + "x% = &H4141\nPUT #1, 0, x%\nPRINT SEEK(1)\nSEEK #1, 0\nGET$ #1, 10, s$\nPRINT s$\n"), Is.EqualTo(" 2\nAA23456789"));

  [TestCase("GET #1, -1, y%")]
  [TestCase("GET #1, 0, y%")]
  [TestCase("PUT #1, -1, x%")]
  [TestCase("PUT #1, 0, x%")]
  public void GetAndPutOfARandomFile_BelowRecord1_AreError63(string statement)
    => Assert.That(Run($"OPEN \"R.DAT\" FOR RANDOM AS #1 LEN = 2\nx% = 1\nON ERROR RESUME NEXT\n{statement}\nPRINT ERR\n"), Is.EqualTo(" 63"));

  [TestCase(-1, " 15 [old]")]
  [TestCase(0, " 0 []")]
  public void GetBytes_OfANegativeCount_IsError15(int count, string expected)
    => Assert.That(Run(Digits + $"SEEK #1, 0\ns$ = \"old\"\nGET$ #1, {count}, s$\nPRINT ERR; \"[\"; s$; \"]\"\n"), Is.EqualTo(expected));
}
