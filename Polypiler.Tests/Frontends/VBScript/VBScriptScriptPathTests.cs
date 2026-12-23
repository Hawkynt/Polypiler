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
/// <c>WScript.ScriptFullName</c> and <c>WScript.ScriptName</c> (#1874): the full path of the program
/// that runs, on the IR's <see cref="IrHostOp.Program"/>, and its text after the last <c>\</c> or
/// <c>/</c>. Microsoft's cscript is the reference, which gives the script it runs; Wine's cscript gives
/// the same.
/// </summary>
[TestFixture]
public sealed class VBScriptScriptPathTests {

  /// <summary>The script, the path of the program, and the line the script echoes.</summary>
  private static readonly object[] _paths = [
    // A Windows path, a Unix one, one with both separators, none, and one that ends in a separator.
    new object[] { "WScript.Echo WScript.ScriptFullName & \"|\" & WScript.ScriptName\n", @"C:\work\t.vbs", @"C:\work\t.vbs|t.vbs" },
    new object[] { "WScript.Echo WScript.ScriptFullName & \"|\" & WScript.ScriptName\n", "/home/u/run.js", "/home/u/run.js|run.js" },
    new object[] { "WScript.Echo WScript.ScriptName\n", @"C:\a/b\c/d.vbs", "d.vbs" },
    new object[] { "WScript.Echo \"[\" & WScript.ScriptName & \"]\"\n", "t.vbs", "[t.vbs]" },
    new object[] { "WScript.Echo \"[\" & WScript.ScriptName & \"]\"\n", @"C:\work\", "[]" },
    new object[] { "WScript.Echo \"[\" & WScript.ScriptName & \"]\" & Len(WScript.ScriptFullName)\n", "", "[]0" },
    // In a procedure, under Option Explicit, in any letter case.
    new object[] { "Option Explicit\nFunction Folder()\n  Folder = Left(WScript.ScriptFullName, Len(WScript.ScriptFullName) - Len(WScript.ScriptName))\nEnd Function\nWScript.Echo Folder() & \"in.txt\"\n", @"C:\work\t.vbs", @"C:\work\in.txt" },
    new object[] { "Dim s\ns = wscript.scriptfullname\nWScript.Echo s & \"|\" & WSCRIPT.SCRIPTNAME & \"|\" & TypeName(s)\n", @"D:\x.vbs", @"D:\x.vbs|x.vbs|String" }
  ];

  [TestCaseSource(nameof(_paths))]
  public void TheMembers_GiveTheProgramsPath_InTheInterpreter(string script, string program, string expected) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>()) { Program = program };
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    Assert.That(host.Output, Is.EqualTo(expected + "\n"));
  }

  /// <summary>cscript gives the full path of the script it runs, on a drive, and its file name.</summary>
  [Test]
  [Category("EndToEnd")]
  public void CScript_GivesTheScriptsPathAndName() {
    const string script = "n = WScript.ScriptName\nf = WScript.ScriptFullName\nWScript.Echo Left(n, 9) & \"|\" & (Right(f, Len(n) + 1) = \"\\\" & n) & \"|\" & (Mid(f, 2, 2) = \":\\\")\n";
    Assert.That(CScriptHost.Lines(script, "vbs-path"), Is.EqualTo((0, "vbs-path-|True|True")));
  }

  /// <summary>The members are read only: cscript raises 438 for an assignment, which the frontend refuses.</summary>
  [TestCase("WScript.ScriptFullName = \"x\"\n")]
  [TestCase("WScript.ScriptName = \"x\"\n")]
  public void AnAssignment_IsRefused(string script)
    => Assert.That(VBScriptFrontend.Import("t.vbs", script).Diagnostics, Is.Not.Empty);

  /// <summary>Both backends that have a process take the members.</summary>
  [Test]
  public void TheMembers_TranslateToCSharpAndJavaScript() {
    var result = VBScriptFrontend.Import("t.vbs", "WScript.StdOut.Write WScript.ScriptFullName & WScript.ScriptName\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(Polypiler.Core.Backends.CSharp.CSharpEmitter.Check(result.Module!), Is.Empty);
    var profile = Polypiler.Core.Backends.JavaScript.JavaScriptProfile.Default;
    var legalized = Polypiler.Core.Backends.JavaScript.JavaScriptEmitter.Legalize(result.Module!, () => PrecomputedImplementations.Module, profile, FloatMode.Accurate);
    Assert.That(Polypiler.Core.Backends.JavaScript.JavaScriptEmitter.Check(legalized, profile), Is.Empty);
  }

  /// <summary>Another member of the host is still refused by name.</summary>
  [Test]
  public void AnotherMember_IsStillRefused()
    => Assert.That(VBScriptFrontend.Import("t.vbs", "Dim p\np = WScript.Path\n").Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("WScript.Path as a value"));

}
