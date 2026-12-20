using NUnit.Framework;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// The keyboard of a PowerBASIC program (#2353) on the IR interpreter, read from standard input as
/// PB-Compiler's runtime reads it: <c>INPUT</c> a field at a time as <c>INPUT #</c> reads a file, so that a line
/// with too few fields goes on to the next, and the end of the input gives empty fields. The programs that
/// PB-Compiler's x64 build runs alike are fixtures under <c>tests/fixtures/powerbasic/input</c>; at the end of
/// the input its <c>INPUT$(n)</c> answers <c>n</c> characters of nothing, where these give the characters left.
/// </summary>
[TestFixture]
public sealed class PowerBasicInputTests {

  private static readonly object[][] _cases = [
    // Without a prompt INPUT asks with PowerBASIC's question mark; LINE INPUT asks nothing.
    ["INPUT a\nLINE INPUT b$\nPRINT a; b$\n", "7\nline\n", "?  7 line"],
    // A prompt and a comma stand alone, a prompt and a semicolon ask; LINE INPUT keeps the blanks.
    ["INPUT \"N\", a%\nLINE INPUT \"L\"; b$\nPRINT a%; \"[\"; b$; \"]\"\n", "3\n  x  \n", "NL?  3 [  x  ]"],
    // A line with too few fields: the next line gives the rest.
    ["INPUT a, b, c$\nPRINT a; b; c$\n", "1, 2\n\"q, r\"\n", "?  1  2 q, r"],
    // A number is truncated as a C cast truncates it, a fixed-length string padded.
    ["DIM f AS STRING * 3\nINPUT n%, f\nPRINT n%; \"[\"; f; \"]\"\n", "-2.75, z\n", "? -2 [z  ]"],
    // At the end of the input every field is empty, INKEY$ too, and INPUT$ gives what is left.
    ["INPUT a, s$\nLINE INPUT l$\nPRINT a; LEN(s$); LEN(l$); LEN(INKEY$); LEN(INPUT$(3))\n", "", "?  0  0  0  0  0"],
    ["k$ = INPUT$(5)\nPRINT \"[\"; k$; \"]\"; LEN(INPUT$(2))\n", "ab", "[ab] 0"],
    // INKEY$ takes the next character, the end of a line included.
    ["PRINT ASC(INKEY$); ASC(INKEY$); ASC(INKEY$)\n", "a\nb", " 97  10  98"],
  ];

  [TestCaseSource(nameof(_cases))]
  public void Program_ReadsStandardInput(string program, string input, string expected)
    => Assert.That(PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", program, null, input)), Is.EqualTo(expected));

}
