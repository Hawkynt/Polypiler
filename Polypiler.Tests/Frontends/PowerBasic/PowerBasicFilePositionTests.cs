using NUnit.Framework;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// Where a file is: <c>SEEK</c> (#4102), <c>EOF</c> and <c>LOC</c> of a file written in sequence (#4104),
/// <c>LOC</c> and <c>SEEK</c> of a RANDOM file in records (#4105) and <c>INPUT$</c> of the files it does not
/// read (#4106). Every expected value below is PowerBASIC 3.50 PBC.EXE's own, captured under DOSBox-X.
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
}
