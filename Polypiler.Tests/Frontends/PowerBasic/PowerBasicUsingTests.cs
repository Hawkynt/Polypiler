using NUnit.Framework;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// <c>PRINT USING</c> and <c>USING$</c> of the PowerBASIC frontend (#2354) on the IR interpreter. The
/// formats and their texts are those of FreeBASIC's test of its runtime
/// (freebasic/fbc@03b4c6d6ee37be65d153d41e52b5888cbedbe0d3, tests/string/print_using.bas and the
/// examples of doc/manual/cache/KeyPgPrintusing.wakka), whose PRINT USING the helpers are converted from.
/// </summary>
[TestFixture]
public sealed class PowerBasicUsingTests {

  private static readonly object[][] _fields = [
    ["_##_", "9", "#9_"],
    ["#_", "3; 1; 4", "3_1_4_"],
    ["&#&#.#&#^^^&&", "1; 2; 3; 4!; 5; 6!; 7; 8", "1234.056E+078"],
    ["$ #", "1", "$ 1"],
    ["* #", "1", "* 1"],
    ["*##", "1", "* 1"],
    ["*$ #", "1", "*$ 1"],
    ["$$", "1", "$1"],
    ["**", "1", "*1"],
    ["**####", "123", "***123"],
    ["**$", "1", "*$1"],
    ["**$####", "456", "***$456"],
    ["+**$####", "456", "***+$456"],
    ["$$$", "1", "$1$"],
    ["***", "1", "*1*"],
    ["***$", "1", "*1*$"],
    ["**$$", "1", "*$1$"],
    [",#####", "1234", ", 1234"],
    ["#,####", "1234", " 1,234"],
    ["#####,", "1234", " 1,234"],
    ["#####.,", "1234", " 1234.,"],
    ["#,###.^^^^", "1234", " 1234.E+00"],
    ["#.#,##", "1.2!; 34!", "1.2,34"],
    [".##$", ".01!", ".01$"],
    [".$$", "1!", ".$1"],
    [".#$", ".1!", ".1$"],
    [".##", ".01!", ".01"],
    [".##.", ".01!", ".01."],
    [".##.#", ".01!; .2!", ".01.2"],
    ["##$$", "1!; 2!", " 1$2"],
    ["#", "-.4!", "-"],
    ["##", "-.4!", "-0"],
    ["+#", "-.4!", "-0"],
    ["+#+", "-.4!", "-0+"],
    ["+#-", "-.4!", "-0-"],
    ["+#-", ".4!", "+0-"],
    ["-###", "42!", "- 42"],
    ["+###", "-42!", " -42"],
    ["+**#", "42!", "*+42"],
    ["+**$#", "-99!", "*-$99"],
    ["+**$##.##^^^^", "-1234.56E+12", "-$1234.56E+12"],
    ["**$##.##^^^^+", "-1234.56E+12", "$1234.56E+12-"],
    ["**$##.##^^^^-", "1234.56E+12", "$1234.56E+12 "],
    ["**$##.##+^^^^", "-1234.56!", "$1234.56-^^^^"],
    ["#-", "1!", "1 "],
    ["#^-", "1!", "1^-"],
    ["#^^-", "1!", "1^^-"],
    ["#^^^-", "1!", "1E+0 "],
    ["#^^^^-", "1!", "1E+00 "],
    ["#^^^^^-", "1!", "1E+000 "],
    ["#^^^^^^-", "1!", "1E+000^-"],
    ["&", "\"Test\"", "Test"],
    ["!", "\"Test\"", "T"],
    ["\\\\", "\"Test\"", "Te"],
    ["\\ \\", "\"Test\"", "Tes"],
    ["\\  \\", "\"Test\"", "Test"],
    ["\\   \\", "\"Test\"", "Test "],
    ["!", "\"\"", " "],
    ["\\\\", "\"\"", "  "],
    ["\\ \\", "\"\"", "   "],
    ["&", "0", "0"],
    ["&", "12345", "12345"],
    ["&", "-12345", "-12345"],
    ["&", "1!", "1"],
    ["&", ".1!", "0.1"],
    ["&", ".01!", "0.01"],
    ["&", ".001!", "0.001"],
    ["&", ".0001!", "1.E-4"],
    ["&", ".001234!", "0.001234"],
    ["&", ".0001234!", "1.234E-4"],
    ["&", "1E6", "1000000"],
    ["&", "1E7", "1.E+7"],
    ["&", "1D15", "1000000000000000"],
    ["&", "1D16", "1.E+16"],
    ["&", "1.234D16", "1.234E+16"],
    ["&", "1D-100", "1.E-100"],
    ["&", "1D100", "1.E+100"],
    ["#.##########, &", "2! ^ -10; 2! ^ -10", "0.0009765625, 9.765625E-4"],
    ["The value is #.## seconds", "1.019", "The value is 1.02 seconds"],
    ["The last day in the year is & \\ \\", "31; \"December\"", "The last day in the year is 31 Dec"],
    ["##.##", "1234", "%1234.00"],
  ];

  [TestCaseSource(nameof(_fields))]
  public void Field_IsWhatFreeBasicsRuntimeWrites(string format, string values, string expected)
    => Assert.That(PowerBasicRun.Output("T.BAS", $"PRINT USING \"{format}\"; {values};\n"), Is.EqualTo(expected));

  private static readonly object[][] _programs = [
    // The line ends unless a separator ends the values.
    ["PRINT USING \"##\"; 1\nPRINT USING \"##\"; 2,\nPRINT \"x\"\n", " 1\n 2x\n"],
    // The format starts again for the values after its last field.
    ["PRINT USING \"<#>\"; 1; 2; 3\n", "<1><2><3>\n"],
    // Without values: the text up to the first field.
    ["PRINT USING \"abc#d\";\n", "abc\n"],
    // A real is rounded to the field's decimals half to even, as PB-Compiler's runtime rounds it.
    ["PRINT USING \"#.#\"; 2.25; 2.35#; .05\n", "2.22.40.1\n"],
    // Every integer type, and a negative QUAD.
    ["DIM b AS BYTE, w AS WORD, d AS DWORD, q AS QUAD\nb = 255: w = 65535: d = 4000000000: q = -9000000000000\nPRINT USING \"& & & &\"; b; w; d; q\n", "255 65535 4000000000 -9000000000000\n"],
    // USING$ with a format in a variable, twice in one expression, and inside PRINT USING.
    ["f$ = \"<#,###.##>\"\nPRINT USING$(f$, 9876.543) + USING$(\"[&]\", \"x\")\n", "<9,876.54>[x]\n"],
    ["PRINT USING \"& &\"; USING$(\"##\", 5); \"y\"\n", " 5 y\n"],
    // PRINT #, USING writes to the file.
    ["OPEN \"F\" FOR OUTPUT AS #1\nPRINT #1, USING \"##.#\"; 1.5; 2\nPRINT #1, USING \"!\"; \"ab\";\nCLOSE #1\nOPEN \"F\" FOR INPUT AS #1\nLINE INPUT #1, a$\nLINE INPUT #1, b$\nPRINT a$; \"|\"; b$\n", " 1.5 2.0|a\n"],
    // A program that tracks the column counts what PRINT USING wrote.
    ["PRINT USING \"###\"; 1;\nPRINT , \"z\"\n", "  1           z\n"],
    // A string at a numeric field writes nothing and leaves the field to the next value.
    ["PRINT USING \"#\"; \"s\"; 7\n", "7\n"]
  ];

  [TestCaseSource(nameof(_programs))]
  public void Program_PrintsWhatPrintUsingWrites(string program, string expected)
    => Assert.That(PowerBasicRun.Output("T.BAS", program), Is.EqualTo(expected));

}
