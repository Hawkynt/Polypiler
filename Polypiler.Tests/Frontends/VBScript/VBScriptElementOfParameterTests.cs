using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// An element of a parameter in a script that declares a class (#1912): a value from outside may hold
/// an array or an object there, so <c>d(i)</c> and <c>d(i) = v</c> take the element where it holds an
/// array and the default member where it holds an object, decided when they run, and raise 13 where it
/// holds neither. Wine's cscript prints what each row expects.
/// </summary>
[TestFixture]
public sealed class VBScriptElementOfParameterTests {

  private const string Class = "Class K\n  Public Default Property Get Item(i)\n    Item = \"k\" & i\n  End Property\n  Public Property Let Item(i, v)\n    WScript.Echo \"let \" & i & v\n  End Property\n  Public Function Last(d)\n    d(UBound(d)) = \"m\"\n    Last = d(UBound(d)) & d(0)\n  End Function\nEnd Class\n";

  private const string Put = "Sub Put(d)\n  d(0) = \"z\"\n  WScript.Echo d(0)\nEnd Sub\n";

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // A sub stores and reads element 0 of the array it is passed; the caller sees the store.
    new object[] { Class + Put + "q = Array(\"p\", \"r\")\nPut q\nWScript.Echo q(0)\n", "z\nz" },
    // A method stores and reads the last element of the array it is passed.
    new object[] { Class + "Dim o\nSet o = New K\nq = Array(\"p\", \"r\")\nWScript.Echo o.Last(q) & q(1)\n", "mpm" },
    // An object passed: the default member's Let and Get.
    new object[] { Class + Put + "Dim o\nSet o = New K\nPut o\n", "let 0z\nk0" },
    // A scalar passed: error 13, the value kept.
    new object[] { Class + Put + "On Error Resume Next\ns = 3\nPut s\nWScript.Echo \"scalar \" & Err.Number & \"|\" & s\n", "scalar 13|3" }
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
    => Assert.That(CScriptHost.Lines(script, "vbs-element-of-parameter"), Is.EqualTo((0, expected)));

}
