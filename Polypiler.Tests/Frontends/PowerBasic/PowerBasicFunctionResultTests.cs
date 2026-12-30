using NUnit.Framework;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// <c>FUNCTION = value</c>, the result assignment of a PowerBASIC 3.5 function beside <c>name = value</c> (#4151).
/// Every expected value below is what PowerBASIC 3.50's own PBC.EXE prints for the same program under DOSBox-X;
/// where it refuses one, PBC.EXE stops with "Error 446: FUNCTION expected".
/// </summary>
[TestFixture]
public sealed class PowerBasicFunctionResultTests {

  private static string Run(string program) => PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", program));

  /// <summary>Two assignments, none, EXIT FUNCTION between two, a string, both forms in both orders, a single-line IF and a division.</summary>
  private const string Functions = "DECLARE FUNCTION Twice%(N%)\nDECLARE FUNCTION Never%(N%)\nDECLARE FUNCTION Early%(N%)\nDECLARE FUNCTION Str1$(N%)\nDECLARE FUNCTION NeverS$(N%)\nDECLARE FUNCTION Mixed&(N&)\nDECLARE FUNCTION Mixed2&(N&)\nDECLARE FUNCTION Sign%(N%)\nDECLARE FUNCTION Half!(N%)\nPRINT Twice%(3); Never%(3); Early%(1); Early%(-1)\nPRINT Str1$(2); \"|\"; NeverS$(1); \"|\"\nPRINT Mixed&(5); Mixed2&(5); Sign%(4); Sign%(-4); Half!(7)\nEND\nFUNCTION Twice%(N%)\n  FUNCTION = N%\n  FUNCTION = N% * 10\nEND FUNCTION\nFUNCTION Never%(N%)\n  X% = N%\nEND FUNCTION\nFUNCTION Early%(N%)\n  FUNCTION = 1\n  IF N% < 0 THEN EXIT FUNCTION\n  FUNCTION = 2\nEND FUNCTION\nFUNCTION Str1$(N%)\n  FUNCTION = \"a\" + STR$(N%)\nEND FUNCTION\nFUNCTION NeverS$(N%)\nEND FUNCTION\nFUNCTION Mixed&(N&)\n  Mixed& = N&\n  FUNCTION = N& * 2\nEND FUNCTION\nFUNCTION Mixed2&(N&)\n  FUNCTION = 7\n  Mixed2& = 8\nEND FUNCTION\nFUNCTION Sign%(N%)\n  IF N% > 0 THEN FUNCTION = 1 ELSE FUNCTION = -1\nEND FUNCTION\nFUNCTION Half!(N%)\n  FUNCTION = N% / 2\nEND FUNCTION\n";

  [Test]
  public void FunctionEquals_SetsTheResult()
    => Assert.That(Run(Functions), Is.EqualTo(" 30  0  2  1\na 2||\n 10  8  1 -1  3.5"));

  [Test]
  public void FunctionEquals_StoresIntoTheFunctionsType()
    => Assert.That(Run("DECLARE FUNCTION F%(N%)\nPRINT F%(2)\nEND\nFUNCTION F%(N%)\n  FUNCTION = 40000\nEND FUNCTION\n"), Is.EqualTo("-25536"));

  [TestCase("SUB S\n  FUNCTION = 3\nEND SUB\nCALL S\nPRINT 1\n")]
  [TestCase("FUNCTION = 3\nPRINT 1\n")]
  [TestCase("DEF FNA%(N%)\n  FUNCTION = N% + 1\nEND DEF\nPRINT FNA%(2)\n")]
  public void FunctionEquals_OutsideAFunction_IsRefused(string program)
    => Assert.That(PowerBasicRun.Refused(program), Is.Not.Empty);
}
