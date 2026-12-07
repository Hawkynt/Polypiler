using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// A variable named as a class, as cscript scopes the two (#1882): a name no declaration makes a
/// variable stays the class's, in any letter case, so an assignment to it is Microsoft's run-time error
/// 501 "Illegal assignment", which the frontend refuses; a local a procedure declares may take the name;
/// and a name the top level declares twice, by <c>Dim</c>, <c>Const</c>, a procedure or a class, is the
/// compile error "Name redefined". Microsoft's cscript is the reference.
/// </summary>
[TestFixture]
public sealed class VBScriptNameScopeTests {

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // A local a procedure declares, named as a class.
    new object[] { "Class P\nEnd Class\nSub S\n  Dim p\n  Set p = New P\n  WScript.Echo TypeName(p)\nEnd Sub\nS\n", "P" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript)
    => Assert.That(CScriptHost.Lines(script, "vbs-names", keepEmpty: true), Is.EqualTo((0, cscript)));

  /// <summary>An assignment to a name no declaration makes a variable, where a class has it, in any letter case.</summary>
  private static readonly string[] _assignedClasses = [
    "Class P\n  Public X\nEnd Class\nSet p = New P\nWScript.Echo TypeName(p)\n",
    "Class Box\n  Public X\nEnd Class\nSet box = New Box\nWScript.Echo TypeName(box)\n",
    "Class P\nEnd Class\nSub S\n  Set p = New P\n  WScript.Echo TypeName(p)\nEnd Sub\nS\n"
  ];

  /// <summary>The name stays the class's, so the frontend refuses the assignment.</summary>
  [TestCaseSource(nameof(_assignedClasses))]
  public void AnAssignmentToAClassName_IsRefused(string script)
    => Assert.That(VBScriptFrontend.Import("t.vbs", script).Diagnostics, Is.Not.Empty);

  /// <summary>Microsoft's cscript stops at it with run-time error 501, "Illegal assignment".</summary>
  [TestCaseSource(nameof(_assignedClasses))]
  [Category("EndToEnd")]
  public void CScript_StopsAtAnAssignmentToAClassName(string script) {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("Wine's cscript makes the variable; Microsoft's cscript on Windows is the reference.");
    // cscript reports a run-time error on its output and still exits with 0.
    Assert.That(CScriptHost.Lines(script, "vbs-names").Output, Does.Contain("Illegal assignment"));
  }

  /// <summary>A name declared twice at the top level is "Name redefined", at the class where there is one, at the second declaration otherwise.</summary>
  [TestCase("Class P\nEnd Class\nDim p\n", "t.vbs(1,1)", "p")]
  [TestCase("Dim p\nClass P\nEnd Class\n", "t.vbs(2,1)", "P")]
  [TestCase("Const p = 1\nClass P\nEnd Class\n", "t.vbs(2,1)", "P")]
  [TestCase("Sub P\nEnd Sub\nClass P\nEnd Class\n", "t.vbs(3,1)", "P")]
  [TestCase("Class P\nEnd Class\nClass p\nEnd Class\n", "t.vbs(3,1)", "p")]
  [TestCase("Dim x\nDim x\n", "t.vbs(2,5)", "x")]
  [TestCase("Dim a, b, A\n", "t.vbs(1,11)", "A")]
  [TestCase("Function F\nEnd Function\nDim f\n", "t.vbs(3,5)", "f")]
  public void ANameDeclaredTwice_IsNameRedefined(string script, string at, string name) {
    var diagnostics = VBScriptFrontend.Import("t.vbs", script).Diagnostics.Select(diagnostic => diagnostic.ToString()).ToList();
    Assert.That(diagnostics, Has.Some.EqualTo($"{at}: error PLY2600: VBScript syntax error: Name redefined: '{name}'"), string.Join("\n", diagnostics));
  }

  [Category("EndToEnd")]
  [TestCase("Class P\nEnd Class\nDim p\nWScript.Echo 1\n")]
  [TestCase("Dim x\nDim x\nWScript.Echo 1\n")]
  public void CScript_StopsAtANameDeclaredTwice(string script) {
    var (exit, output) = CScriptHost.Lines(script, "vbs-names");
    Assert.That(output, Does.Contain("Name redefined"));
    Assert.That(exit, Is.Not.Zero);
  }

  /// <summary>A local of a procedure may share a name with the top level's.</summary>
  [Test]
  public void ALocalNamedAsAVariableOfTheModule_IsNoRedefinition()
    => Assert.That(VBScriptFrontend.Import("t.vbs", "Dim x\nSub S\n  Dim x\nEnd Sub\n").Diagnostics, Is.Empty);

  /// <summary>The lines the script writes, run in the interpreter.</summary>
  private static string Run(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    return string.Join("\n", lines);
  }

}
