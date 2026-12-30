using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>Now</c>, <c>Date</c> and <c>Time</c> on the host's clock (#1936): the wall clock and the zone, which a
/// fixed host holds, so every row is deterministic. The parts are those Wine's cscript gives the same
/// moments made with <c>DateSerial</c> and <c>TimeSerial</c>; a row on the real clock checks the kinds and
/// how the three agree.
/// </summary>
[TestFixture]
public sealed class VBScriptClockTests {

  /// <summary>A function that writes a Date by its parts, since the text of a Date is refused.</summary>
  private const string Parts = "Function P(n)\n  P = Year(n) & \"-\" & Month(n) & \"-\" & Day(n) & \" \" & Hour(n) & \":\" & Minute(n) & \":\" & Second(n)\nEnd Function\n";

  /// <summary>The host's clock, the script, and the lines it prints.</summary>
  private static readonly object[] _moments = [
    // The fixed host's own moment, 2026-01-02 03:04:05.25 local time.
    new object[] { 1767323045250000000L, 0L, Parts + "WScript.Echo P(Now) & \"|\" & CDbl(Date) & \"|\" & Hour(Time) & \":\" & Minute(Time) & \":\" & Second(Time) & \"|\" & (CDbl(Time) > 0)\n", "2026-1-2 3:4:5|46024|3:4:5|True" },
    // Now keeps whole seconds: .75 of a second does not round up.
    new object[] { 1767323045750000000L, 0L, "WScript.Echo Second(Now) & \"|\" & Second(Time)\n", "5|5" },
    // The epoch: midnight is a Date without a time.
    new object[] { 0L, 0L, "WScript.Echo CDbl(Now) & \"|\" & CDbl(Time)\n", "25569|0" },
    // The last second of a day, just before midnight.
    new object[] { 86399900000000L, 0L, "WScript.Echo Day(Now) & \" \" & Hour(Now) & \":\" & Minute(Now) & \":\" & Second(Now) & \"|\" & CDbl(Date)\n", "1 23:59:59|25569" },
    // Before the epoch: a second before 1970 is the last of 1969.
    new object[] { -1000000000L, 0L, Parts + "WScript.Echo P(Now) & \"|\" & CDbl(Date) & \"|\" & Hour(Time) & \":\" & Minute(Time) & \":\" & Second(Time)\n", "1969-12-31 23:59:59|25568|23:59:59" },
    // The zone's offset at the instant: 23:30 UTC an hour east is 00:30 of the next day, an hour west 22:30 of the same.
    new object[] { 1767310200000000000L, 3600L, Parts + "WScript.Echo P(Now) & \"|\" & CDbl(Date)\n", "2026-1-2 0:30:0|46024" },
    new object[] { 1767310200000000000L, -3600L, Parts + "WScript.Echo P(Now) & \"|\" & CDbl(Date)\n", "2026-1-1 22:30:0|46023" },
    // The kinds, and a procedure of the script named Now is the script's own.
    new object[] { 0L, 0L, "WScript.Echo VarType(Now) & VarType(Date) & VarType(Time) & TypeName(Now)\n", "777Date" },
    new object[] { 0L, 0L, "Function Now()\n  Now = 5\nEnd Function\nWScript.Echo Now\n", "5" },
    // Empty parentheses are the call itself.
    new object[] { 0L, 0L, "WScript.Echo CDbl(Date()) & \"|\" & CDbl(Time())\n", "25569|0" }
  ];

  [TestCaseSource(nameof(_moments))]
  public void TheClock_GivesTheLocalTime(long wall, long offset, string script, string expected) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>()) { WallClock = wall, Zone = [(long.MinValue, offset)] };
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    Assert.That(host.Output.TrimEnd('\n'), Is.EqualTo(expected));
  }

  /// <summary>On any clock the three agree: Date is the day of Now, Time is less than a day, all three are Dates.</summary>
  private const string Agreement = "n = Now\nWScript.Echo VarType(n) & VarType(Date) & VarType(Time) & \"|\" & (CDbl(Date) = Int(CDbl(n))) & \"|\" & (CDbl(Time) < 1)\n";

  [Test]
  public void TheThree_Agree_InTheInterpreter() {
    var result = VBScriptFrontend.Import("t.vbs", Agreement);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    Assert.That(host.Output, Is.EqualTo("777|True|True\n"));
  }

  [Test]
  [Category("EndToEnd")]
  public void TheThree_Agree_InCScript()
    => Assert.That(CScriptHost.Lines(Agreement, "vbs-clock"), Is.EqualTo((0, "777|True|True")));

  /// <summary>An argument is refused by name, as cscript raises 450 where the call runs; the text of a Date stays refused.</summary>
  [TestCase("WScript.Echo Now\n")]
  [TestCase("x = Now(1)\n")]
  [TestCase("x = Date(1)\n")]
  [TestCase("x = Time(1)\n")]
  public void AnArgument_IsRefused(string script)
    => Assert.That(VBScriptFrontend.Import("t.vbs", script).Diagnostics, Is.Not.Empty);

  /// <summary>A standard module reads the same clock.</summary>
  [Test]
  public void AStandardModule_ReadsTheClock() {
    var result = VisualBasicFrontend.Import("Test.bas", "Public Function F() As Double\n    F = CDbl(Now) + CDbl(Date) + CDbl(Time)\nEnd Function\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>()) { WallClock = 0 };
    Assert.That(IrInterpreter.InstantiateHosted(result.Module!, host).Call("F"), Is.EqualTo(25569.0 * 2));
  }

}
