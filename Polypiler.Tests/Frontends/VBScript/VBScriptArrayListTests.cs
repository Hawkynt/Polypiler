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
/// <c>System.Collections.ArrayList</c> (#1890): the class a script creating one carries, with the
/// members .NET's <c>ArrayList</c> gives cscript through COM. Microsoft's cscript on Windows is the
/// reference; Wine's cannot create .NET objects, so the rows run under cscript on Windows alone. The
/// expected values follow .NET's documented behaviour: <c>Object.Equals</c> of the marshalled values,
/// <c>ArgumentOutOfRangeException</c> (-2146233086) for an index outside the list.
/// </summary>
[TestFixture]
public sealed class VBScriptArrayListTests {

  private const string Create = "Set a = CreateObject(\"System.Collections.ArrayList\")\n";

  /// <summary>The script and the lines cscript echoes.</summary>
  private static readonly object[] _scripts = [
    // The Stack and Queue examples: Add, Count, the default Item, IndexOf, LastIndexOf, RemoveAt, ToArray.
    new object[] { Create + "a.Add \"Apple\" : a.Add \"Pear\"\nWScript.Echo a.Count & \" \" & a.IndexOf(\"Pear\", 0) & \" \" & a(0) & \" \" & a.IndexOf(\"Pear\", 1) & \" \" & a.LastIndexOf(\"Apple\")\na.RemoveAt 0\nWScript.Echo Join(a.ToArray(), \", \") & \"|\" & TypeName(a)\n", "2 1 Apple 1 0\nPear|ArrayList" },
    // Add gives the index; Item read and written.
    new object[] { Create + "WScript.Echo a.Add(\"x\") & a.Add(\"y\")\na(1) = \"z\"\na.Item(0) = \"w\"\nWScript.Echo a.Item(0) & a(1)\n", "01\nwz" },
    // Insert at the front, in the middle and at the end; Remove of the first equal, and of one absent.
    new object[] { Create + "a.Add 2 : a.Add 4\na.Insert 0, 1\na.Insert 2, 3\na.Insert 4, 5\na.Remove 3\na.Remove 9\nWScript.Echo Join(a.ToArray(), \",\") & \" \" & a.Count\n", "1,2,4,5 4" },
    // Contains, LastIndexOf, Reverse, Clear.
    new object[] { Create + "a.Add \"p\" : a.Add \"q\" : a.Add \"p\"\nWScript.Echo a.Contains(\"q\") & a.Contains(\"Q\") & a.LastIndexOf(\"p\") & a.LastIndexOf(\"x\")\na.Reverse\nWScript.Echo Join(a.ToArray(), \"\")\na.Clear\nWScript.Echo a.Count & UBound(a.ToArray())\n", "TrueFalse2-1\npqp\n0-1" },
    // Equality is .NET's: an Integer is no Long, a string compares with case.
    new object[] { Create + "a.Add 5\nWScript.Echo a.IndexOf(5, 0) & a.IndexOf(CLng(5), 0) & a.IndexOf(\"5\", 0)\n", "0-1-1" },
    // Objects by identity, and Empty.
    new object[] { "Class P\nEnd Class\n" + Create + "Set o = New P\na.Add o\na.Add Empty\nWScript.Echo a.IndexOf(o, 0) & a.IndexOf(New P, 0) & a.IndexOf(Empty, 0) & TypeName(a(0))\n", "0-11P" },
    // Sort of numbers and of strings, lower case first on a tie.
    new object[] { Create + "a.Add 3 : a.Add 1 : a.Add 2\na.Sort\nWScript.Echo Join(a.ToArray(), \",\")\n", "1,2,3" },
    new object[] { Create + "a.Add \"b\" : a.Add \"B\" : a.Add \"a\"\na.Sort\nWScript.Echo Join(a.ToArray(), \",\")\n", "a,b,B" },
    // For Each walks the elements.
    new object[] { Create + "a.Add 1 : a.Add 2\nFor Each x In a\n  s = s & x\nNext\nWScript.Echo s\n", "12" },
    // An index outside the list.
    new object[] { Create + "a.Add 1\nOn Error Resume Next\nx = a(1)\nWScript.Echo Err.Number\nErr.Clear\na.RemoveAt -1\nWScript.Echo Err.Number\nErr.Clear\na.Insert 2, 0\nWScript.Echo Err.Number\nErr.Clear\nx = a.IndexOf(1, 2)\nWScript.Echo Err.Number\nErr.Clear\nWScript.Echo a.IndexOf(1, 1)\n", "-2146233086\n-2146233086\n-2146233086\n-2146233086\n-1" },
    // IndexOf without its start raises 5: COM shows IndexOf(value, startIndex) alone.
    new object[] { Create + "a.Add 1\nOn Error Resume Next\nx = a.IndexOf(1)\nWScript.Echo Err.Number\n", "5" },
    // A Sort of elements that do not compare.
    new object[] { Create + "a.Add 1 : a.Add \"x\"\nOn Error Resume Next\na.Sort\nWScript.Echo Err.Number\n", "-2146233079" },
    // In a procedure, held in a module variable, and through a parameter.
    new object[] { "Dim list\nSet list = CreateObject(\"System.Collections.ArrayList\")\nSub Push(l, v)\n  l.Add v\nEnd Sub\nPush list, 7 : Push list, 8\nWScript.Echo list.Count & list(1)\n", "28" }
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
  public void TheScript_PrintsWhatCScriptPrints(string script, string expected) {
    if (!OperatingSystem.IsWindows())
      Assert.Ignore("Wine's cscript cannot create .NET objects; Microsoft's cscript on Windows is the reference.");
    Assert.That(CScriptHost.Lines(script, "vbs-arraylist"), Is.EqualTo((0, expected)));
  }

  /// <summary>An overload COM does not show raises 450 when it runs, as in Microsoft's cscript.</summary>
  [TestCase("x = a.LastIndexOf(1, 0)\n")]
  [TestCase("x = a.IndexOf(1, 0, 1)\n")]
  [TestCase("a.Reverse 0, 1\n")]
  public void AnOverloadCOMDoesNotShow_Raises450(string call) {
    var result = VBScriptFrontend.Import("t.vbs", Create + "On Error Resume Next\n" + call + "WScript.Echo Err.Number\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    Assert.That(lines, Is.EqualTo(new[] { "450" }));
  }

  /// <summary>A script that creates none carries no class of it.</summary>
  [Test]
  public void AScriptWithoutOne_CarriesNoClass() {
    var result = VBScriptFrontend.Import("t.vbs", "WScript.Echo 1\n");
    Assert.That(result.Module!.Types.OfType<IrClassType>(), Is.Empty);
  }

  /// <summary>The class takes another name where the script uses its own.</summary>
  [Test]
  public void TheClass_TakesAFreeName() {
    var result = VBScriptFrontend.Import("t.vbs", "Class PlyArrayList\nEnd Class\n" + Create + "a.Add 1\nWScript.Echo a.Count & TypeName(a)\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    Assert.That(lines, Is.EqualTo(new[] { "1ArrayList" }));
  }

  /// <summary>C# and JavaScript take the class.</summary>
  [Test]
  public void TheClass_TranslatesToCSharpAndJavaScript() {
    var result = VBScriptFrontend.Import("t.vbs", Create + "a.Add 1\na.Sort\n");
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(Polypiler.Core.Backends.CSharp.CSharpEmitter.Check(result.Module!), Is.Empty);
    var profile = Polypiler.Core.Backends.JavaScript.JavaScriptProfile.Default;
    var legalized = Polypiler.Core.Backends.JavaScript.JavaScriptEmitter.Legalize(result.Module!, () => PrecomputedImplementations.Module, profile, FloatMode.Accurate);
    Assert.That(Polypiler.Core.Backends.JavaScript.JavaScriptEmitter.Check(legalized, profile), Is.Empty);
  }

}
