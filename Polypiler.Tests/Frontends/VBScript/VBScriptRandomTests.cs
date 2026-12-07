using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>Rnd</c>, <c>Randomize</c> and <c>Timer</c> (#1885). The generator is Visual Basic's, so a seed gives
/// the numbers cscript gives; the expected lines are Wine's cscript, whose generator carries Microsoft's
/// constants. <c>Timer</c> reads the host's clock, which the fixed host holds still.
/// </summary>
[TestFixture]
public sealed class VBScriptRandomTests {

  /// <summary>The script and the lines it echoes.</summary>
  private static readonly object[] _scripts = [
    // The sequence from the start, 0 repeating the last value, and the type.
    new object[] { "WScript.Echo Rnd & \" \" & Rnd & \" \" & Rnd(0) & \" \" & TypeName(Rnd)\n", "0.7055475 0.533424 0.533424 Single" },
    // A negative argument seeds from its bits: the same number, the same value.
    new object[] { "WScript.Echo Rnd(-1) & \" \" & Rnd & \" \" & Rnd(-0.5) & \" \" & Rnd(-1)\n", "0.224007 3.584582E-02 0.724007 0.224007" },
    // Randomize mixes its number into the state, whose low byte stays.
    new object[] { "Randomize 1\nWScript.Echo Rnd & \" \" & Rnd\nRandomize 2.5\nWScript.Echo Rnd\nRandomize 0\nWScript.Echo Rnd\n", "0.7648737 0.1054455\n0.7733358\n0.8562281" },
    new object[] { "Randomize(1)\nWScript.Echo Rnd\n", "0.7648737" },
    // A positive argument steps like none; an expression as the argument.
    new object[] { "Dim x\nx = Rnd(1.5)\nWScript.Echo x & \" \" & Rnd(2 - 1)\n", "0.7055475 0.533424" },
    // Timer is a Single of the seconds since midnight, here of the fixed clock; WScript.Echo writes a Boolean as -1, as cscript does.
    new object[] { "WScript.Echo TypeName(Timer) & \" \" & Timer\n", "Single 11045.25" },
    new object[] { "Dim t\nt = Timer\nWScript.Echo (t >= 0 And t < 86400)\n", "-1" },
    // Randomize with no argument seeds from Timer; the value stays in range.
    new object[] { "Randomize\nDim r\nr = Rnd\nWScript.Echo (r >= 0 And r < 1)\n", "-1" },
    // In a procedure, under Option Explicit, in any letter case.
    new object[] { "Option Explicit\nFunction Roll()\n  Roll = Int(rnd * 6) + 1\nEnd Function\nRANDOMIZE 1\nWScript.Echo Roll() & Roll()\n", "51" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_EchoesWhatCScriptEchoes(string script, string expected) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    Assert.That(host.Output, Is.EqualTo(expected + "\n"));
  }

  /// <summary>
  /// Timer is the seconds of the local day: the wall clock moved by the zone's offset at that instant,
  /// wrapped at midnight, and before 1970 too.
  /// </summary>
  [TestCase(1767323045250000000L, 0L, "11045.25")]
  [TestCase(1767323045250000000L, 3600L, "14645.25")]
  [TestCase(1767310200000000000L, 3600L, "1800")]
  [TestCase(1767310200000000000L, -3600L, "81000")]
  [TestCase(-1000000000L, 0L, "86399")]
  public void Timer_IsTheSecondsOfTheLocalDay(long wall, long offset, string expected) {
    var result = VBScriptFrontend.Import("t.vbs", "WScript.Echo Timer\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>()) { WallClock = wall, Zone = [(long.MinValue, offset)] };
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    Assert.That(host.Output, Is.EqualTo(expected + "\n"));
  }

  /// <summary>A text that is no number raises 13, a type mismatch, as cscript does.</summary>
  [Test]
  public void AText_RaisesATypeMismatch() {
    var result = VBScriptFrontend.Import("t.vbs", "On Error Resume Next\nDim x\nx = Rnd(\"x\")\nWScript.Echo Err.Number\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    Assert.That(host.Output, Is.EqualTo("13\n"));
  }

  /// <summary>More than one argument is refused for both.</summary>
  [TestCase("WScript.Echo Rnd(1, 2)\n", "Rnd takes 0 or 1 arguments, not 2")]
  [TestCase("Randomize 1, 2\n", "Randomize takes 0 or 1 arguments, not 2")]
  [TestCase("WScript.Echo Timer(1)\n", "Timer takes 0 arguments, not 1")]
  public void TooManyArguments_AreRefused(string script, string message)
    => Assert.That(VBScriptFrontend.Import("t.vbs", script).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));

  /// <summary>A procedure of the script named Randomize is called instead.</summary>
  [Test]
  public void AProcedureNamedRandomize_IsCalled() {
    var result = VBScriptFrontend.Import("t.vbs", "Sub Randomize(n)\n  WScript.Echo \"own \" & n\nEnd Sub\nRandomize 4\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    Assert.That(host.Output, Is.EqualTo("own 4\n"));
  }

  /// <summary>Both backends that have a process take all three.</summary>
  [Test]
  public void TheFunctions_TranslateToCSharpAndJavaScript() {
    var result = VBScriptFrontend.Import("t.vbs", "Randomize\nWScript.StdOut.Write Rnd & Rnd(-1) & Rnd(0) & Timer\nRandomize 3\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(Polypiler.Core.Backends.CSharp.CSharpEmitter.Check(result.Module!), Is.Empty);
    var profile = Polypiler.Core.Backends.JavaScript.JavaScriptProfile.Default;
    var legalized = Polypiler.Core.Backends.JavaScript.JavaScriptEmitter.Legalize(result.Module!, () => PrecomputedImplementations.Module, profile, FloatMode.Accurate);
    Assert.That(Polypiler.Core.Backends.JavaScript.JavaScriptEmitter.Check(legalized, profile), Is.Empty);
  }

  /// <summary>C# and node give the sequence cscript gives, in their own 64-bit arithmetic, written as Microsoft's cscript writes a Single.</summary>
  [Test]
  [Category("EndToEnd")]
  public void CSharpAndNode_GiveTheSameSequence() {
    var result = VBScriptFrontend.Import("t.vbs", "WScript.StdOut.Write Rnd & \" \" & Rnd(-1) & \" \" & Rnd & \" \" & Rnd(0) & \" \" & Rnd(-1)\nRandomize 1\nWScript.StdOut.Write \" \" & Rnd & \" \" & TypeName(Timer) & (Timer >= 0 And Timer < 86400)\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    const string expected = "0.7055475 0.224007 3.584582E-02 3.584582E-02 0.224007 0.3335753 SingleTrue";
    Assert.That(VBScriptStdInTests.RunCSharp(result.Module!, ""), Is.EqualTo(expected));
    Assert.That(VBScriptStdInTests.RunNode(result.Module!, ""), Is.EqualTo(expected));
  }

  /// <summary>
  /// cscript gives the same sequence for the same seed. Microsoft's writes a Single that would need more
  /// than seven decimal places in the exponent form, Wine's as C's <c>%G</c> does.
  /// </summary>
  [Test]
  [Category("EndToEnd")]
  public void CScript_GivesTheSameSequence() {
    const string script = "WScript.Echo Rnd(-1) & \" \" & Rnd\nRandomize 1\nWScript.Echo Rnd\n";
    var second = OperatingSystem.IsWindows() ? "3.584582E-02" : "0.03584582";
    Assert.That(CScriptHost.Lines(script, "vbs-rnd"), Is.EqualTo((0, $"0.224007 {second}\n0.2414885")));
  }

}
