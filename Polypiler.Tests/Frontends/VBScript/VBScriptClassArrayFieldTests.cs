using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>ReDim</c> of a dynamic array that is a field of a class, in a method of the class (#1890), which
/// the ArrayList's class keeps its elements in. Microsoft's cscript is the reference; Wine's cscript
/// gives the same for every row.
/// </summary>
[TestFixture]
public sealed class VBScriptClassArrayFieldTests {

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // ReDim in Class_Initialize, ReDim Preserve that grows, a ReDim that shrinks and drops the elements.
    new object[] { "Class Buf\n  Private items()\n  Private Sub Class_Initialize()\n    ReDim items(1)\n    items(1) = \"b\"\n  End Sub\n  Public Sub Grow(n)\n    ReDim Preserve items(n)\n    items(n) = \"z\"\n  End Sub\n  Public Function Show()\n    Show = UBound(items) & items(1) & items(UBound(items))\n  End Function\n  Public Sub Reset()\n    ReDim items(0)\n  End Sub\nEnd Class\nSet o = New Buf\nWScript.Echo o.Show()\no.Grow 4\nWScript.Echo o.Show()\no.Reset\nOn Error Resume Next\nWScript.Echo o.Show()\nWScript.Echo Err.Number\n", "1bb\n4bz\n9" },
    // A public field, resized by a method and read from outside.
    new object[] { "Class Buf\n  Public items()\n  Public Sub Make(n)\n    ReDim items(n)\n  End Sub\nEnd Class\nSet o = New Buf\no.Make 2\no.items(2) = 7\nWScript.Echo UBound(o.items) & o.items(2)\n", "27" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string expected) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    Assert.That(string.Join("\n", lines), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string expected)
    => Assert.That(CScriptHost.Lines(script, "vbs-class-array-field"), Is.EqualTo((0, expected)));

  /// <summary>A field with another lower bound than the array's is refused, as for a variable.</summary>
  [Test]
  public void AnotherLowerBound_IsRefused()
    => Assert.That(VBScriptFrontend.Import("t.vbs", "Class Buf\n  Private items()\n  Public Sub Make()\n    ReDim items(1 To 2)\n  End Sub\nEnd Class\n").Diagnostics, Is.Not.Empty);

}
