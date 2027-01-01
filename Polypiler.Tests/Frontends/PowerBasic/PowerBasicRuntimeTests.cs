using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// The run-time library's random numbers, clock, process and screen (#2357) on the IR interpreter. The
/// generator and the cursor are checked against PB-Compiler's x64 build by the fixtures under
/// <c>tests/fixtures/powerbasic/runtime</c>; the clock and the arguments are the host's, so these cases
/// give the host a fixed clock (2026-01-02T03:04:05.25Z unless they say otherwise), a zone and arguments.
/// </summary>
[TestFixture]
public sealed class PowerBasicRuntimeTests {

  private static string Run(string program, FixedHost host) {
    var module = PowerBasicRun.Module("T.BAS", program);
    IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    return PowerBasicRun.Normalized(host.Output);
  }

  private static FixedHost Host(long? clock = null, long offset = 0, params string[] arguments) {
    var zone = offset == 0 ? [] : new[] { new IrZoneType(long.MinValue, offset) };
    return clock is { } at ? new FixedHost(arguments, new Dictionary<string, string>()) { WallClock = at, Zone = zone }
      : new FixedHost(arguments, new Dictionary<string, string>()) { Zone = zone };
  }

  [Test]
  public void Clock_InUtc_IsTheHostsTime()
    => Assert.That(Run("PRINT TIMER; TIME$; \" \"; DATE$\n", Host()), Is.EqualTo(" 11045.25 03:04:05 01-02-2026"));

  [Test]
  public void Clock_InAZoneEastOfUtc_IsLocalTime()
    => Assert.That(Run("PRINT TIMER; TIME$\n", Host(offset: 3600)), Is.EqualTo(" 14645.25 04:04:05"));

  [Test]
  public void Clock_WestOfUtcJustAfterMidnight_IsTheDayBefore()
    => Assert.That(Run("PRINT DATE$; \" \"; TIME$\n", Host(1767225600_000000000 + 1800_000000000, -3600)), Is.EqualTo("12-31-2025 23:30:00"));

  [Test]
  public void Date_OnALeapDay_IsTheTwentyNinth()
    => Assert.That(Run("PRINT DATE$\n", Host(1709208000_000000000)), Is.EqualTo("02-29-2024"));

  [Test]
  public void Timer_IsASingle()
    => Assert.That(Run("t = TIMER\nPRINT LEN(t); t\n", Host(1767323045_123456789)), Is.EqualTo(" 4  11045.12"));

  [Test]
  public void Randomize_WithoutASeed_SeedsFromTheClock()
    // days 20455 * 8640000 XOR hundredths 1104525, in 32 bits
    => Assert.That(Run("RANDOMIZE\na = RND\nRANDOMIZE 638632077\nPRINT a = RND; a\n", Host()), Is.EqualTo("-1  .07699585"));

  [Test]
  public void Rnd_WithAnArgument_CallsTheArgumentAndDrawsTheNextNumber() {
    const string program = "FUNCTION F\nPRINT \"f\";\nF = 1\nEND FUNCTION\nRANDOMIZE 7\na = RND\nRANDOMIZE 7\nPRINT RND(F) = a\n";
    Assert.That(Run(program, Host()), Is.EqualTo("f-1"));
  }

  [Test]
  public void Command_IsTheArgumentsASpaceApart() {
    Assert.That(Run("PRINT \"[\"; COMMAND$; \"]\"\n", Host(null, 0, "a", "b c")), Is.EqualTo("[a b c]"));
    Assert.That(Run("PRINT \"[\"; COMMAND$; \"]\"\n", Host()), Is.EqualTo("[]"));
  }

  [TestCase("DELAY 0.5\n", new[] { 500_000_000L })]
  [TestCase("SLEEP 2\n", new[] { 2_000_000_000L })]
  [TestCase("DELAY 0.004\n", new long[0])]
  [TestCase("DELAY -1\nSLEEP -1\n", new long[0])]
  public void DelayAndSleep_WaitInHundredths(string program, long[] slept) {
    var host = Host();
    Run(program, host);
    Assert.That(host.Slept, Is.EqualTo(slept));
  }

  [Test]
  public void Delay_AdvancesTheClock()
    => Assert.That(Run("t! = TIMER\nDELAY 2\nPRINT TIMER - t!\n", Host()), Is.EqualTo(" 2"));

  [Test]
  public void SleepWithoutACountOrZero_UsesUpAKey() {
    var host = new FixedHost([], new Dictionary<string, string>()) { StandardInput = "abcd" };
    Assert.That(Run("SLEEP\nSLEEP 0\nPRINT INSTAT; INKEY$; INKEY$; INSTAT\n", host), Is.EqualTo("-1 cd 0"));
  }

  [Test]
  public void Instat_AtTheEndOfTheInput_IsZero()
    => Assert.That(Run("PRINT INSTAT\n", Host()), Is.EqualTo(" 0"));

  [Test]
  public void Statements_OfTheScreenAndTheSound_DoNothing()
    => Assert.That(Run("COLOR 14, 1\nCOLOR , 2\nWIDTH 80\nPALETTE 1, 2\nBEEP\nSOUND 440, 2\nCLS\nLOCATE 2, 3\nPRINT \"x\"\n", Host()), Is.EqualTo("x"));

  [Test]
  public void Statements_OfTheScreen_StillCallTheirArguments() {
    const string program = "FUNCTION F\nPRINT \"f\";\nF = 1\nEND FUNCTION\nCOLOR F, F\nCLS F\nLOCATE 1, 1, F\nPRINT POS(F)\n";
    Assert.That(Run(program, Host()), Is.EqualTo("fffff 2"));
  }

  [Test]
  public void Locate_WithoutColumnTracking_DoesNothing()
    => Assert.That(Run("LOCATE 3, 4\nPRINT \"x\"\n", Host()), Is.EqualTo("x"));

  [Test]
  public void Csrlin_InAProcedure_ReadsTheRowOfTheMainProgram()
    => Assert.That(Run("SUB S\nPRINT CSRLIN\nEND SUB\nPRINT \"a\"\nPRINT \"b\"\nS\n", Host()), Is.EqualTo("a\nb\n 3"));

  [Test]
  public void Len_OfAFunctionOfTheLibrary_IsTheLengthOfItsValue()
    => Assert.That(Run("PRINT LEN(TIME$); LEN(DATE$)\n", Host()), Is.EqualTo(" 8  10"));

  private static readonly object[] _refusals = [
    new object[] { "SCREEN 12\n", "PLY1201", "SCREEN" },
    new object[] { "WIDTH #1, 80\n", "PLY1201", "WIDTH" },
    new object[] { "CLS 1, 2\n", "PLY1202", "CLS takes at most 1 argument(s), not 2" },
    new object[] { "LOCATE 1, 2, 3, 4, 5, 6\n", "PLY1202", "LOCATE takes at most 5 argument(s), not 6" },
    new object[] { "RANDOMIZE 1, 2\n", "PLY1202", "RANDOMIZE takes at most 1 argument(s), not 2" },
    new object[] { "DELAY\n", "PLY1202", "DELAY takes 1 argument(s), not 0" },
    new object[] { "SOUND 440\n", "PLY1202", "SOUND takes 2 argument(s), not 1" },
    new object[] { "SOUND , 2\n", "PLY1202", "an argument of SOUND is left out" },
    new object[] { "COLOR \"red\"\n", "PLY1202", "type mismatch: COLOR takes a number, not a STRING" },
    new object[] { "PRINT RND(1, 2, 3)\n", "PLY1202", "RND takes 0 or 1 or 2 argument(s), not 3" },
    new object[] { "PRINT RND(\"a\")\n", "PLY1202", "type mismatch: RND takes a number" },
    new object[] { "PRINT TIMER(1)\n", "PLY1202", "TIMER takes 0 argument(s), not 1" },
    new object[] { "PRINT DATE$(1)\n", "PLY1202", "DATE$ takes 0 argument(s), not 1" },
    new object[] { "PRINT CSRLIN(1)\n", "PLY1202", "CSRLIN takes 0 argument(s), not 1" },
    new object[] { "PRINT POS\n", "PLY1202", "POS takes 1 argument(s), not 0" },
    new object[] { "TIME$ = \"12:00:00\"\n", "PLY1202", "the target is no variable" },
  ];

  [TestCaseSource(nameof(_refusals))]
  public void Program_IsRefused(string program, string code, string message) {
    var diagnostics = PowerBasicRun.Refused(program);
    Assert.That(diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), () => string.Join("\n", diagnostics));
    Assert.That(diagnostics.Any(diagnostic => diagnostic.Message.Contains(message, System.StringComparison.Ordinal)), () => string.Join("\n", diagnostics));
  }

}
