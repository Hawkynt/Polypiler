using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;
using Polypiler.Tests.Frontends.VisualBasic;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>InStrRev</c> and <c>StrReverse</c> (#1875). <c>InStrRev(s, find[, start[, compare]])</c> is the
/// position of the last <c>find</c> in <c>s</c> that ends at or before <c>start</c>, the end of
/// <c>s</c> for -1, its default; <c>StrReverse</c> the text backwards. Microsoft's cscript is the
/// reference; a row Wine's cscript answers otherwise carries its value and runs under cscript on
/// Windows alone.
/// </summary>
[TestFixture]
public sealed class VBScriptInStrRevTests {

  /// <summary>The script, the line cscript echoes, and what Wine's cscript echoes where it differs.</summary>
  private static readonly object?[] _scripts = [
    // The last match, before a start, at the end, past it, and none.
    new object?[] { "s = \"a\\b\\c.vbs\"\nWScript.Echo InStrRev(s, \"\\\") & InStrRev(s, \"\\\", 3) & InStrRev(s, \"\\\", 2) & InStrRev(s, \"\\\", 1) & InStrRev(s, \"\\\", Len(s)) & InStrRev(s, \"\\\", Len(s) + 1)\n", "422040", null },
    new object?[] { "WScript.Echo InStrRev(\"abab\", \"ab\") & InStrRev(\"abab\", \"ab\", 3) & InStrRev(\"abab\", \"ab\", 4) & InStrRev(\"ab\", \"abc\") & InStrRev(\"abc\", \"x\")\n", "31300", null },
    // The folder of a path, as the scripts that read a file beside them take it.
    new object?[] { "Function Folder(p)\n  Folder = Left(p, InStrRev(p, \"\\\"))\nEnd Function\nWScript.Echo Folder(\"C:\\work\\t.vbs\") & \"in.txt\"\n", "C:\\work\\in.txt", null },
    // An empty string or an empty text to find.
    new object?[] { "WScript.Echo InStrRev(\"abcdefghi\", \"\") & \"|\" & InStrRev(\"abc\", \"\", 3) & \"|\" & InStrRev(\"\", \"a\") & InStrRev(\"\", \"\") & InStrRev(Empty, Empty)\n", "9|3|000", null },
    // A start 0 or below -1 raises 5; a start of text or of a fraction is converted.
    new object?[] { "On Error Resume Next\nx = 7 : x = InStrRev(\"abc\", \"b\", 0) : a = x & \"|\" & Err.Number : Err.Clear\nx = 7 : x = InStrRev(\"abc\", \"b\", -2) : WScript.Echo a & \"|\" & x & \"|\" & Err.Number\n", "7|5|7|5", null },
    new object?[] { "WScript.Echo InStrRev(\"abc\", \"b\", \"2\") & InStrRev(\"abc\", \"b\", 2.5) & InStrRev(1234, 3) & TypeName(InStrRev(\"a\", \"a\"))\n", "223Long", null },
    // Text comparison ignores case, binary comparison does not.
    new object?[] { "WScript.Echo InStrRev(\"ABab\", \"ab\", -1, 1) & InStrRev(\"ABab\", \"AB\", -1, 0) & InStrRev(\"aXbxc\", \"x\", -1, 1) & InStrRev(\"aXbxc\", \"X\", -1, 0)\n", "3142", null },
    // Null in the string or the text to find raises 94 (Microsoft's reference says Null; cscript does not).
    new object?[] { "On Error Resume Next\nx = 7 : x = InStrRev(Null, \"a\") : a = IsNull(x) & \"|\" & Err.Number : Err.Clear\nx = 7 : x = InStrRev(\"a\", Null) : WScript.Echo a & \"|\" & IsNull(x) & \"|\" & Err.Number\n", "False|94|False|94", null },
    // StrReverse of text, of the empty string, of a number and of Empty.
    new object?[] { "WScript.Echo StrReverse(\"abc\") & \"|\" & StrReverse(\"\") & \"|\" & StrReverse(12) & \"|\" & StrReverse(Empty) & \"|\" & TypeName(StrReverse(\"a\"))\n", "cba||21||String", null },
    // StrReverse of Null is an error; Wine's cscript raises 13.
    new object?[] { "On Error Resume Next\nx = 7 : x = StrReverse(Null)\nWScript.Echo x & \"|\" & Err.Number\n", "7|94", "7|13" }
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript, string? wine)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {cscript}.");
    Assert.That(CScriptHost.Lines(script, "vbs-instrrev", keepEmpty: true), Is.EqualTo((0, cscript)));
  }

  /// <summary>The wrong number of arguments, and a comparison that is no constant, are refused.</summary>
  [TestCase("x = InStrRev(\"a\")\n", "InStrRev takes 2 or 3 or 4 arguments, not 1")]
  [TestCase("x = StrReverse(\"a\", \"b\")\n", "StrReverse takes 1 arguments, not 2")]
  [TestCase("c = 1\nx = InStrRev(\"a\", \"a\", -1, c)\n", "InStrRev with a comparison other than the constant")]
  public void AWrongCall_IsRefused(string script, string message)
    => Assert.That(VBScriptFrontend.Import("t.vbs", script).Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message));

  /// <summary>VBA: the functions of typed strings.</summary>
  [Test]
  public void Vba_TakesTheFunctionsOfTypedStrings() {
    var module = VisualBasicFrontendTests.Import("Public Function F() As String\n    Dim p As String\n    p = \"C:\\a\\b.txt\"\n    F = Mid$(p, InStrRev(p, \"\\\") + 1) & \"|\" & StrReverse$(\"xyz\") & \"|\" & InStrRev(p, \"A\", -1, 1)\nEnd Function\n");
    Assert.That(VisualBasicFrontendTests.Run(module, "F"), Is.EqualTo("b.txt|zyx|4"));
  }

  /// <summary>The lines the script writes, run in the interpreter.</summary>
  private static string Run(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    IrInterpreter.Instantiate(result.Module!, lines.Add).Call("Main");
    return string.Join("\n", lines);
  }

}
