using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>With subject</c> … <c>End With</c> (#1881): the subject evaluated once, at the <c>With</c>, and a
/// member with nothing before it in the block a member of it, the innermost <c>With</c>'s. Microsoft's
/// cscript is the reference. Wine's cscript reads the subject's variable again where the block assigns
/// it; that row runs under cscript on Windows alone.
/// </summary>
[TestFixture]
public sealed class VBScriptWithTests {

  private const string Point = "Class Pt\n  Public X, Y\n  Public Function Sum()\n    Sum = X + Y\n  End Function\n  Public Sub Move(d)\n    X = X + d\n  End Sub\nEnd Class\n";

  /// <summary>The script, the lines cscript echoes, and what Wine's cscript echoes where it differs.</summary>
  private static readonly object?[] _scripts = [
    // Members read, assigned and called.
    new object?[] { Point + "Dim p\nSet p = New Pt\nWith p\n  .X = 1 : .Y = 2\n  .Move 10\n  WScript.Echo .X & \"|\" & .Y & \"|\" & .Sum() & \"|\" & .Sum\nEnd With\n", "11|2|13|13", null },
    // A subject of an expression is evaluated once.
    new object?[] { Point + "Dim n\nFunction Make()\n  n = n + 1\n  Set Make = New Pt\nEnd Function\nWith Make()\n  .X = 4 : .Y = .X * 2\n  WScript.Echo .Sum & \"|\" & n\nEnd With\n", "12|1", null },
    // The variable the subject was read from, assigned in the block, does not change the subject.
    new object?[] { Point + "Dim p\nSet p = New Pt\np.X = 1\nWith p\n  Set p = New Pt\n  p.X = 7\n  WScript.Echo .X & \"|\" & p.X\nEnd With\n", "1|7", "7|7" },
    // A nested With, whose subject is a member of the outer one; the outer one again after it.
    new object?[] { Point + "Class Box\n  Public Inner\nEnd Class\nDim b\nSet b = New Box\nSet b.Inner = New Pt\nWith b\n  With .Inner\n    .X = 5 : .Y = 6\n  End With\n  WScript.Echo .Inner.Sum & TypeName(.Inner)\nEnd With\n", "11Pt", null },
    // An empty block, and a block on one line.
    new object?[] { Point + "Dim p\nSet p = New Pt\nWith p\nEnd With\nWith p : .X = 3 : End With\nWScript.Echo p.X\n", "3", null },
    // In a procedure under Option Explicit, in a loop, and Exit out of the block.
    new object?[] { "Option Explicit\n" + Point + "Function F()\n  Dim p, i\n  Set p = New Pt\n  p.X = 0\n  For i = 1 To 10\n    With p\n      .Move i\n      If .X > 5 Then Exit For\n    End With\n  Next\n  F = p.X & \"|\" & i\nEnd Function\nWScript.Echo F()\n", "6|3", null },
    new object?[] { Point + "Function G(p)\n  With p\n    G = .X\n    Exit Function\n  End With\n  G = -1\nEnd Function\nDim q\nSet q = New Pt\nq.X = 9\nWScript.Echo G(q)\n", "9", null },
    // In a method of a class, a With of Me and of a field.
    new object?[] { "Class Ct\n  Public V, Other\n  Public Sub Go()\n    With Me\n      .V = 2\n    End With\n    Set Other = New Ct\n    With Other\n      .V = V * 3\n    End With\n  End Sub\nEnd Class\nDim c\nSet c = New Ct\nc.Go\nWScript.Echo c.V & \"|\" & c.Other.V\n", "2|6", null },
    // Err, which the frontend takes by name.
    new object?[] { "On Error Resume Next\nx = 1 / 0\nWith Err\n  WScript.Echo .Number\n  .Clear\n  WScript.Echo .Number\nEnd With\n", "11\n0", null },
    // A member the object lacks raises 438.
    new object?[] { Point + "On Error Resume Next\nDim p\nSet p = New Pt\nWith p\n  z = .Nope\nEnd With\nWScript.Echo Err.Number\n", "438", null }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript, string? wine)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {cscript}.");
    Assert.That(CScriptHost.Lines(script, "vbs-with", keepEmpty: true), Is.EqualTo((0, cscript)));
  }

  /// <summary>A member with nothing before it outside every With is refused, as cscript refuses it; a With without its End is a syntax error.</summary>
  [TestCase("x = .Count\n", "a member with no object before it outside a With block")]
  [TestCase("Dim x\nWith x\n  .Run\nEnd With\n.Run\n", "a member with no object before it outside a With block")]
  [TestCase("With x\n  .Run\n", "'With'")]
  public void AMisplacedMember_IsRefused(string script, string message)
    => Assert.That(VBScriptFrontend.Import("t.vbs", script).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));

  /// <summary>The lines the script writes, run in the interpreter.</summary>
  private static string Run(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    return string.Join("\n", lines);
  }

}
