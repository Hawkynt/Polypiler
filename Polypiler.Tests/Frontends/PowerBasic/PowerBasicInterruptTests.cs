using NUnit.Framework;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// <c>REG</c> and <c>CALL INTERRUPT</c> (#2358) on the IR interpreter: the services of DOS and the BIOS a
/// program asks for most, answered without a machine.
/// <c>tests/fixtures/powerbasic/lowlevel/INTRPTS.BAS</c> checks them against PB-Compiler's x64 build.
/// </summary>
[TestFixture]
public sealed class PowerBasicInterruptTests {

  private static string Run(string program, string input = "")
    => PowerBasicRun.Normalized(PowerBasicRun.Output("T.BAS", program, null, input));

  private static void Refused(string program, string code, string message) {
    var diagnostics = PowerBasicRun.Refused(program);
    Assert.That(diagnostics[0].Code, Is.EqualTo(code));
    Assert.That(diagnostics[0].Message, Does.Contain(message));
  }

  [TestCase("REG 1, &H3000\nCALL INTERRUPT &H21\nPRINT REG(1); REG(0)\n", " 5  0")]
  [TestCase("REG 1, &H3000\nCALL INTERRUPT &H121\nPRINT REG(1)\n", " 5")]
  [TestCase("v% = &H21\nREG 1, &H3000\nCALL INTERRUPT v%\nPRINT REG(1)\n", " 5")]
  [TestCase("REG 1, &H0200\nREG 4, &H4141\nCALL INTERRUPT &H21\nPRINT POS(0)\n", "A 2")]
  [TestCase("REG 1, &H0E0A\nCALL INTERRUPT &H10\nPRINT CSRLIN\n", "\n 2")]
  [TestCase("REG 1, &H9900\nREG 2, 7\nCALL INTERRUPT &H21\nPRINT REG(0); REG(1); REG(2)\n", " 1 -26368  7")]
  [TestCase("REG 0, 1\nREG 1, &H3000\nCALL INTERRUPT &H21\nPRINT REG(0)\n", " 0")]
  [TestCase("v% = 9\nREG 1, &H3000\nCALL INTERRUPT v%\nPRINT REG(0); REG(1)\n", " 1  12288")]
  [TestCase("PRINT \"abc\";\nREG 1, &H0300\nCALL INTERRUPT &H10\nPRINT REG(4)\n", "abc 3")]
  [TestCase("REG 1, &H0200\nREG 4, &H0205\nCALL INTERRUPT &H10\nPRINT \"x\"; POS(0); CSRLIN\n", "x 7  3")]
  [TestCase("PRINT \"abc\"\nREG 1, &H0000\nCALL INTERRUPT &H10\nPRINT POS(0); CSRLIN\n", "abc\n 1  1")]
  [TestCase("REG 1, &H0000\nCALL INTERRUPT &H1A\nPRINT REG(2) >= 0; REG(1)\n", "-1  0")]
  [TestCase("REG 1, &H2A00\nCALL INTERRUPT &H21\nPRINT REG(3) >= 1970; (REG(4) AND 255) >= 1; (REG(1) AND 255) <= 6\n", "-1 -1 -1")]
  [TestCase("REG 1, &H2C00\nCALL INTERRUPT &H21\nPRINT (REG(3) \\ 256) <= 23; (REG(4) AND 255) <= 99\n", "-1 -1")]
  [TestCase("REG 3, &HFFFF\nREG 4, 70000\nPRINT REG(3); REG(4); REG(10); REG(-1)\n", "-1  4464  0  0")]
  [TestCase("REG 10, 5\nREG -1, 5\nPRINT REG(10); REG(-1)\n", " 0  0")]
  public void Interrupts_AnswerTheServices(string program, string expected)
    => Assert.That(Run(program), Is.EqualTo(expected));

  [TestCase("REG 1, &H0700\nCALL INTERRUPT &H21\nPRINT REG(1) AND 255\n", "k", " 107")]
  [TestCase("REG 1, &H0800\nCALL INTERRUPT &H21\nPRINT REG(1) AND 255\n", "k", " 107")]
  [TestCase("REG 1, &H0800\nCALL INTERRUPT &H21\nPRINT REG(1) AND 255\n", "", " 0")]
  [TestCase("REG 1, &H0100\nCALL INTERRUPT &H21\nPRINT REG(1) AND 255\n", "k", "k 107")]
  [TestCase("REG 1, &H0100\nCALL INTERRUPT &H21\nPRINT REG(1) AND 255\n", "", " 0")]
  [TestCase("REG 1, &H0B00\nCALL INTERRUPT &H21\nPRINT REG(1) AND 255\n", "k", " 255")]
  [TestCase("REG 1, &H0B00\nCALL INTERRUPT &H21\nPRINT REG(1) AND 255\n", "", " 0")]
  [TestCase("REG 1, &H0000\nCALL INTERRUPT &H16\nPRINT REG(1); INKEY$\n", "kl", " 107 l")]
  [TestCase("REG 1, &H0100\nCALL INTERRUPT &H16\nPRINT REG(1); REG(0) AND 64; INKEY$\n", "kl", " 107  0 k")]
  [TestCase("REG 1, &H0100\nCALL INTERRUPT &H16\nPRINT REG(1); REG(0) AND 64\n", "", " 256  64")]
  public void Keys_AreReadFromStandardInput(string program, string input, string expected)
    => Assert.That(Run(program, input), Is.EqualTo(expected));

  [Test]
  public void Service4Ch_EndsTheProgram()
    => Assert.That(Run("PRINT \"a\"\nREG 1, &H4C03\nCALL INTERRUPT &H21\nPRINT \"b\"\n"), Is.EqualTo("a"));

  [TestCase("CALL INTERRUPT &H13\n", "PLY1201", "'CALL INTERRUPT'")]
  [TestCase("CALL INTERRUPT &H33\n", "PLY1201", "'CALL INTERRUPT'")]
  [TestCase("CALL INTERRUPT &H113\n", "PLY1201", "'CALL INTERRUPT'")]
  [TestCase("CALL ABSOLUTE 0\n", "PLY1201", "CALL ABSOLUTE")]
  [TestCase("PRINT REG(1, 2)\n", "PLY1202", "REG takes 1 argument(s), not 2")]
  [TestCase("PRINT REG(\"a\")\n", "PLY1202", "type mismatch: REG takes a number")]
  [TestCase("REG \"a\", 1\n", "PLY1202", "type mismatch: REG takes a number")]
  [TestCase("CALL INTERRUPT \"a\"\n", "PLY1202", "type mismatch: INTERRUPT takes a number")]
  [TestCase("REG 1\n", "PLY1200", "")]
  [TestCase("CALL INTERRUPT\n", "PLY1200", "")]
  public void Wrong_OrHardware_IsRefused(string program, string code, string message)
    => Refused(program, code, message);

}
