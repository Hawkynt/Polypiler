using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// A dynamic array that no <c>ReDim</c> has sized (#1892): its <c>UBound</c>, its <c>LBound</c> and an
/// element raise 9, where <c>ReDim a(-1)</c> sizes it with the upper bound -1. Each script runs in the
/// interpreter and under cscript, Microsoft's on Windows and Wine's elsewhere; Wine's output is the one
/// recorded here.
/// </summary>
[TestFixture]
public sealed class VBScriptUnsizedArrayTests {

  /// <summary>The script and the lines cscript writes.</summary>
  private static readonly object[] _scripts = [
    // A private field read inside the class: unsized, then sized empty by ReDim(-1), then sized.
    new object[] { "Class Buf\n  Private items()\n  Public Function U()\n    U = UBound(items)\n  End Function\n  Public Function L()\n    L = LBound(items)\n  End Function\n  Public Function E()\n    E = items(0)\n  End Function\n  Public Sub Size(n)\n    ReDim items(n)\n  End Sub\nEnd Class\nSet o = New Buf\nOn Error Resume Next\nx = o.U() : WScript.Echo Err.Number : Err.Clear\nx = o.L() : WScript.Echo Err.Number : Err.Clear\nx = o.E() : WScript.Echo Err.Number : Err.Clear\no.Size -1\nWScript.Echo o.U() & \" \" & o.L() & \" \" & Err.Number\no.Size 2\nWScript.Echo o.U()\n",
      "9\n9\n9\n-1 0 0\n2" },
    // A public field read outside the class, late-bound, and inside it.
    new object[] { "Class Buf\n  Public pub()\n  Public Sub Make(n)\n    ReDim pub(n)\n  End Sub\n  Public Function U()\n    U = UBound(pub)\n  End Function\nEnd Class\nSet o = New Buf\nOn Error Resume Next\nx = UBound(o.pub) : WScript.Echo Err.Number : Err.Clear\nx = LBound(o.pub) : WScript.Echo Err.Number : Err.Clear\nx = o.pub(0) : WScript.Echo Err.Number : Err.Clear\nx = o.U() : WScript.Echo Err.Number : Err.Clear\no.Make 1\nWScript.Echo UBound(o.pub) & \" \" & o.U() & \" \" & Err.Number\n",
      "9\n9\n9\n9\n1 1 0" },
    // A local, a dynamic array of the module nothing sizes, and one a procedure sizes.
    new object[] { "Dim g(), h()\nSub S()\n  ReDim h(3)\nEnd Sub\nSub T()\n  Dim a()\n  On Error Resume Next\n  x = UBound(a) : WScript.Echo Err.Number : Err.Clear\n  x = a(0) : WScript.Echo Err.Number : Err.Clear\n  ReDim a(-1)\n  WScript.Echo UBound(a) & \" \" & Err.Number\nEnd Sub\nT\nOn Error Resume Next\nx = UBound(g) : WScript.Echo Err.Number : Err.Clear\nx = UBound(h) : WScript.Echo Err.Number : Err.Clear\nS\nWScript.Echo UBound(h) & \" \" & Err.Number\n",
      "9\n9\n-1 0\n9\n9\n3 0" },
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(result.Module!, host).Call("Main");
    Assert.That(host.Output.TrimEnd('\n'), Is.EqualTo(cscript));
  }

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript)
    => Assert.That(CScriptHost.Lines(script, "vbs-unsized").Output, Is.EqualTo(cscript));

}
