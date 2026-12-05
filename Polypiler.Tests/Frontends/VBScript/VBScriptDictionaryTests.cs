using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// <c>Scripting.Dictionary</c> on the IR's map (#1846). Microsoft's cscript is the reference; a row
/// Wine's cscript answers otherwise carries its value and runs under cscript on Windows alone.
/// </summary>
[TestFixture]
public sealed class VBScriptDictionaryTests {

  private const string New = "Dim d\nSet d = CreateObject(\"Scripting.Dictionary\")\n";

  /// <summary>The script, the lines cscript echoes, and what Wine's cscript echoes where it differs.</summary>
  private static readonly object?[] _scripts = [
    // Happy path: the counting script of the issue, every member, For Each and the default member.
    new object?[] { "Dim d, w, k\nSet d = CreateObject(\"Scripting.Dictionary\")\nFor Each w In Split(\"b a b c a b\")\n  d(w) = d(w) + 1\nNext\nFor Each k In d : WScript.Echo k & \"=\" & d(k) : Next\n", "b=3\na=2\nc=1", null },
    new object?[] { New + "d.Add \"x\", 1\nd.Add \"y\", 2\nWScript.Echo Join(d.Keys, \",\") & \"|\" & Join(d.Items, \",\")\n", "x,y|1,2", null },
    new object?[] { New + "d.Add 1, \"one\"\nd.Add \"a\", \"A\"\nd.Add 2, \"two\"\nd.Key(\"a\") = \"z\"\nDim k\nFor Each k In d : WScript.Echo k & \"=\" & d.Item(k) : Next\n", "1=one\nz=A\n2=two", null },
    new object?[] { New + "d.Add \"a\", 1\nd(\"b\") = 2\nd.Item(\"c\") = 3\nWScript.Echo d.Count & d.Exists(\"b\") & d.Exists(\"q\") & d.Count\nd.Remove \"b\"\nWScript.Echo d.Count & Join(d.Keys, \"\") & d.Exists(\"b\")\nd.RemoveAll\nWScript.Echo d.Count & UBound(d.Items)\n", "3TrueFalse3\n2acFalse\n0-1", null },
    new object?[] { New + "WScript.Echo TypeName(d) & \" \" & TypeName(d.Keys) & \" \" & VarType(d.Items) & \" \" & IsObject(d) & \" \" & d.CompareMode\nSet d = Nothing\nWScript.Echo TypeName(d)\n", "Dictionary Variant() 8204 True 0\nNothing", null },
    new object?[] { "Class Box\n  Public V\nEnd Class\n" + New + "Dim b\nSet b = New Box\nb.V = 7\nSet d(\"b\") = b\nd.Add \"c\", b\nWScript.Echo TypeName(d(\"b\")) & d(\"b\").V & d.Item(\"c\").V\nDim it\nit = d.Items\nWScript.Echo TypeName(it(1)) & it(1).V\n", "Box77\nBox7", null },
    // A missing key read is added with Empty; Exists adds nothing.
    new object?[] { New + "WScript.Echo \"[\" & d(\"m\") & \"]\" & d.Count & IsEmpty(d.Item(\"m\")) & d.Exists(\"n\") & d.Count\n", "[]1TrueFalse1", null },
    // A dictionary passed to a procedure and kept in a variable of the module: its members late-bound.
    new object?[] { "Dim g\nSub Fill(x)\n  x.Add \"k\", 1\n  x(\"j\") = x(\"k\") + 1\nEnd Sub\nSet g = CreateObject(\"scripting.dictionary\")\nFill g\nFunction Total(x)\n  Dim k\n  For Each k In x : Total = Total + x(k) : Next\nEnd Function\nWScript.Echo Total(g) & g.Count\n", "32", null },
    // A class of the script named as the frontend's own: the dictionary takes another name.
    new object?[] { "Class PlyDictionary\n  Public V\nEnd Class\nDim o, d\nSet o = New PlyDictionary\nSet d = CreateObject(\"Scripting.Dictionary\")\nd.Add 1, 2\nWScript.Echo TypeName(o) & \" \" & TypeName(d) & d(1)\n", "PlyDictionary Dictionary2", null },
    // Errors: a duplicate Add, Remove of a missing key, CompareMode on a filled dictionary, a member it does not have.
    new object?[] { New + "On Error Resume Next\nd.Add 1, \"a\"\nd.Add 1, \"b\"\nWScript.Echo Err.Number & d(1) : Err.Clear\nd.Remove \"nope\"\nWScript.Echo Err.Number & d.Count : Err.Clear\nd.CompareMode = 1\nWScript.Echo Err.Number & d.CompareMode : Err.Clear\nd.Foo\nWScript.Echo Err.Number : Err.Clear\n", "457a\n328111\n50\n438", null },
    new object?[] { New + "On Error Resume Next\nd.Add d, 1\nWScript.Echo Err.Number & \" \" & d.Count\n", "0 1", null },
    // An object is a key by identity: the same object finds its entry, another object is another key.
    new object?[] { "Class Box\n  Public V\nEnd Class\nDim a, b, k\nSet a = New Box\nSet b = New Box\n" + New + "d.Add a, 1\nd(b) = 2\nd(a) = d(a) + 10\nWScript.Echo d.Count & d(a) & d(b) & d.Exists(a) & d.Exists(New Box)\nFor Each k In d : WScript.Echo TypeName(k) & (k Is b) : Next\nd.Remove a\nWScript.Echo d.Count & d.Exists(a) & d.Exists(b)\n", "2112TrueFalse\nBoxFalse\nBoxTrue\n1FalseTrue", null },
    new object?[] { New + "On Error Resume Next\nd.Add \"a\", 1\nd.Add \"b\", 2\nd.Key(\"q\") = \"r\"\nWScript.Echo Err.Number : Err.Clear\nd.Key(\"a\") = \"b\"\nWScript.Echo Err.Number & Join(d.Keys, \"\") : Err.Clear\n", "32811\n457ab", null },
    new object?[] { New + "d.Add 1, 2\nd.Add 3, 4\nOn Error Resume Next\nd.Add 1, 5\nWScript.Echo Err.Description\n", "This key is already associated with an element of this collection", null },
    // Boundaries: an empty dictionary, one entry, RemoveAll then Add, a key removed and added again.
    new object?[] { New + "Dim k\nFor Each k In d : WScript.Echo \"never\" : Next\nWScript.Echo d.Count & UBound(d.Keys) & UBound(d.Items)\n", "0-1-1", null },
    new object?[] { New + "d.Add \"only\", 1\nWScript.Echo d.Count & Join(d.Keys) & UBound(d.Items)\n", "1only0", null },
    new object?[] { New + "d.Add \"a\", 1\nd.Add \"b\", 2\nd.RemoveAll\nd.CompareMode = 1\nd.Add \"C\", 3\nWScript.Echo d.Count & Join(d.Keys) & d.CompareMode & d.Exists(\"c\")\n", "1C1True", null },
    new object?[] { New + "d.RemoveAll\nd.CompareMode = 1\nd.Add \"c\", 3\nWScript.Echo d.Count & Join(d.Keys) & d.CompareMode\n", "1c1", null },
    new object?[] { New + "d.Add \"x\", 1\nd.Add \"y\", 2\nd.Add \"z\", 3\nd.Remove \"x\"\nd.Add \"x\", 4\nWScript.Echo Join(d.Keys, \",\") & \"|\" & Join(d.Items, \",\")\n", "y,z,x|2,3,4", null },
    // Equivalence: numbers of different subtypes are one key, "1" another; binary and text comparison; Empty and "".
    new object?[] { New + "d.Add CByte(1), \"b\"\nOn Error Resume Next\nd.Add CLng(1), \"l\"\nWScript.Echo Err.Number : Err.Clear\nd.Add 1.0, \"f\"\nWScript.Echo Err.Number : Err.Clear\nd.Add \"1\", \"s\"\nWScript.Echo Err.Number & d.Count & d(1) & d.Item(CInt(1)) & d(\"1\")\n", "457\n457\n02bbs", null },
    new object?[] { New + "d.Add True, \"t\"\nOn Error Resume Next\nd.Add -1, \"m\"\nWScript.Echo Err.Number & d.Count & d(CDate(-1))\n", "4571t", null },
    new object?[] { New + "d(0.1 + 0.2) = \"x\"\nd(0.3) = \"y\"\nd(CSng(1.5)) = \"s\"\nd(1.5) = \"t\"\nWScript.Echo d.Count & d(CSng(1.5))\n", "3t", "2t" },
    new object?[] { New + "d.Add CCur(2), \"c\"\nWScript.Echo d.Count\nWScript.Echo d(2)\n", "1\nc", "445" },
    new object?[] { New + "On Error Resume Next\nd.Add Empty, \"e\"\nd.Add \"\", \"s\"\nd.Add Null, \"n\"\nWScript.Echo d.Count & d(Empty) & d(\"\") & d(Null)\n", "2een", null },
    new object?[] { New + "d(\"Q\") = 1\nd(\"q\") = 2\nWScript.Echo d.Count & d(\"Q\") & d(\"q\")\nDim e\nSet e = CreateObject(\"Scripting.Dictionary\")\ne.CompareMode = 1\ne(\"Abc\") = 1\ne(\"aBC\") = 2\nWScript.Echo e.Count & Join(e.Keys) & e(\"ABC\") & e.Exists(\"abc\")\n", "212\n1Abc2True", null },
    new object?[] { New + "d(\"k\") = 5\nWScript.Echo d(\"k\") = d.Item(\"k\")\n", "-1", null },
    // A dictionary in a local, bound statically: Set of the default member, For Each, the members.
    new object?[] { "Class Box\n  Public V\nEnd Class\nSub T()\n  Dim d, b, k\n  Set d = CreateObject(\"Scripting.Dictionary\")\n  Set b = New Box\n  b.V = 3\n  Set d(\"x\") = b\n  d(\"y\") = 4\n  For Each k In d : WScript.Echo k & TypeName(d(k)) : Next\n  WScript.Echo d(\"x\").V + d(\"y\") & d.Count\n  Dim e, f\n  Set e = Pick(b)\n  Set f = d.Item(\"x\")\n  WScript.Echo \"\" & (e Is f) & (f Is b)\nEnd Sub\nFunction Pick(x)\n  Set Pick = x\nEnd Function\nT\n", "xBox\nyInteger\n72\nTrueTrue", null },
    // Option Explicit and a constant of the script beside the class of the dictionary.
    new object?[] { "Option Explicit\nConst K = 1\n" + New + "d(K) = 2\nWScript.Echo d.Count & d(1)\n", "12", null },
    // A parameter that may hold an array or an object: its element or its default member, decided when it runs.
    new object?[] { "Function First(a)\n  First = a(0)\nEnd Function\nSub SetFirst(a, v)\n  a(0) = v\nEnd Sub\nSub SetObj(a, o)\n  Set a(0) = o\nEnd Sub\n" + New + "Dim ks\nd.Add \"k\", 1\nks = d.Keys\nSetFirst ks, \"z\"\nWScript.Echo First(d.Keys) & First(ks)\nSetFirst d, 5\nWScript.Echo First(d) & d.Count\nSetObj ks, d\nWScript.Echo TypeName(ks(0))\nSetObj d, d\nWScript.Echo TypeName(d(0)) & d.Count\n", "kz\n52\nDictionary\nDictionary2", null },
  ];

  [TestCaseSource(nameof(_scripts))]
  public void TheScript_PrintsWhatCScriptPrints_InTheInterpreter(string script, string cscript, string? wine)
    => Assert.That(Run(script), Is.EqualTo(cscript));

  [TestCaseSource(nameof(_scripts))]
  [Category("EndToEnd")]
  public void TheScript_PrintsWhatCScriptPrints(string script, string cscript, string? wine) {
    if (!OperatingSystem.IsWindows() && wine is not null)
      Assert.Ignore($"Wine's VBScript gives {wine} where Microsoft's cscript, the reference, gives {cscript}.");
    Assert.That(CScript(script), Is.EqualTo((0, cscript)));
  }

  /// <summary>Another ProgID, or one that is no literal, is refused by name.</summary>
  [TestCase("Dim f\nSet f = CreateObject(\"Scripting.FileSystemObject\")\n", "CreateObject(\"Scripting.FileSystemObject\")")]
  [TestCase("Dim p, f\np = \"Scripting.Dictionary\"\nSet f = CreateObject(p)\n", "CreateObject of a ProgID that is no string literal")]
  [TestCase("Dim f\nSet f = CreateObject(\"Scripting.Dictionary\", \"server\")\n", "CreateObject of a ProgID that is no string literal")]
  [TestCase("Dim f, d\nSet d = CreateObject(\"Scripting.Dictionary\")\nSet f = CreateObject(\"WScript.Shell\")\n", "CreateObject(\"WScript.Shell\")")]
  public void AnotherProgId_IsRefusedByName(string script, string message) => Refused(script, VBScriptFrontend.UnsupportedConstructCode, message);

  /// <summary>The built-ins of the dictionary's maps are no names of the script.</summary>
  [TestCase("Dim d\nSet d = CreateObject(\"Scripting.Dictionary\")\nPlyIrDictClear\n", "PlyIrDictClear")]
  [TestCase("Dim d, n\nSet d = CreateObject(\"Scripting.Dictionary\")\nn = PlyIrDictCount()\n", "PlyIrDictCount")]
  [TestCase("PlyIrDictRemove 1\n", "PlyIrDictRemove")]
  public void TheBuiltinsOfTheMaps_AreNoNamesOfTheScript(string script, string message) => Refused(script, VBScriptFrontend.UnresolvedSymbolCode, message);

  private static void Refused(string script, string code, string message) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.One.Matches<(string Code, string Message)>(
      diagnostic => diagnostic.Code == code && diagnostic.Message.Contains(message, StringComparison.Ordinal)));
  }

  /// <summary>A script that creates no dictionary carries no class of one.</summary>
  [Test]
  public void AScriptWithoutADictionary_CarriesNoClassOfOne() {
    var result = VBScriptFrontend.Import("t.vbs", "Dim f\nf = 1\nWScript.Echo f\n");
    Assert.That(result.Module!.Types.OfType<IrClassType>(), Is.Empty);
  }

  /// <summary>The lines the script writes, run in the interpreter.</summary>
  private static string Run(string script) {
    var result = VBScriptFrontend.Import("t.vbs", script);
    Assert.That(result.Diagnostics, Is.Empty, () => string.Join(Environment.NewLine, result.Diagnostics));
    var lines = new List<string>();
    var instance = IrInterpreter.Instantiate(result.Module!, lines.Add);
    instance.Call("Main");
    return string.Join("\n", lines);
  }

  /// <summary>cscript's exit code and its output, one line each, under en-US; ignored where no cscript runs.</summary>
  private static (int Exit, string Output) CScript(string source) => CScriptHost.Lines(source, "vbs-dictionary", keepEmpty: true);

}
