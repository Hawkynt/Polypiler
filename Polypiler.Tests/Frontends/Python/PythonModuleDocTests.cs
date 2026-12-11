using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.Python;
using Polypiler.Core.Frontends.Python.Resolution;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #2082: <c>X.__doc__</c> of a function, a class or a field of a named tuple, as CPython gives it or as
/// a module-level assignment sets it; a read at module level sees the value in force there, one in a
/// function the value after the import. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonModuleDocTests {

  private const string Shapes = "def g() -> int:\n    '''Shape\n        doc.'''\n    return 1\n\n\ndef h() -> int:\n    return 2\n";

  private static readonly PythonImportOptions WithShapes = new() { Modules = name => name == "shapes" ? ("shapes.py", Shapes) : null };

  private static readonly (string Name, string Source, string Expected)[] Cases = [
  ("Replaced", "def g() -> int:\n    '''old'''\n    return 1\n\n\nbefore = g.__doc__\ng.__doc__ = 'new ' + 'doc'.upper()\n\n\ndef f(n: int) -> str:\n    return str(before) + ' ' + str(g.__doc__)\n",
    "String old new DOC"),
  ("NamedTupleFields", "from collections import namedtuple\n\nEvent = namedtuple('Event', 'time action')\nEvent.time.__doc__ = 'When it runs.'\n\n\ndef f(n: int) -> str:\n    e = Event(n, 'go')\n    return str(Event.time.__doc__) + ' | ' + str(Event.action.__doc__) + ' | ' + str(Event.__doc__) + ' | ' + e.action\n",
    "String When it runs. | Alias for field number 1 | Event(time, action) | go"),
  ("Format", "_T = 'Encode {encoding}.'\n\n\ndef b32encode(s: str) -> str:\n    return s\n\n\nb32encode.__doc__ = _T.format(encoding='base32')\n\n\ndef f(n: int) -> str:\n    return str(b32encode.__doc__)\n",
    "String Encode base32."),
  ("Indented", "def g() -> None:\n    '''First.\n\n        indented\n    second'''\n\n\ndef f(n: int) -> str:\n    return repr(g.__doc__)\n",
    "String 'First.\\n\\n    indented\\nsecond'"),
  ("Classes", "from typing import NamedTuple\nfrom collections import namedtuple\n\n\nclass C:\n    pass\n\n\nclass D:\n    '''Mine.'''\n\n\nclass N(NamedTuple):\n    a: int\n    b: str = 'x'\n\n\nclass R(namedtuple('R', 'url')):\n    pass\n\n\nclass S(namedtuple('S', 'url')):\n    '''Doc.'''\n\n\ndef e() -> None:\n    ''\n\n\ndef f(n: int) -> str:\n    r = R(str(n))\n    s = S('b')\n    return str(C.__doc__) + '|' + str(D.__doc__) + '|' + str(N.__doc__) + '|' + str(N.b.__doc__) + '|' + str(R.__doc__) + '|' + str(S.__doc__) + '|' + repr(e.__doc__) + '|' + r.url + s.url + str(N(n).a)\n",
    "String None|Mine.|N(a, b)|Alias for field number 1|None|Doc.|''|1b1"),
  ("Sequence", "def g() -> int:\n    return 1\n\n\na = str(g.__doc__)\ng.__doc__ = 'one'\nb = g.__doc__\ng.__doc__ = f'{b}, two'\nc = str(g.__doc__) + '!'\ng.__doc__ = None\nd = str(g.__doc__) + '?'\n\n\nclass K:\n    '''Kay.'''\n\n\nK.__doc__ = 'from ' + str(K.__doc__)\n\n\ndef f(n: int) -> str:\n    return a + ' ' + b + ' ' + c + ' ' + d + ' ' + str(g.__doc__) + ' ' + str(K.__doc__)\n",
    "String None one one, two! None? None from Kay."),
  ("Locals", "count: int = 0\ncount += 1\n\n\ndef g() -> int:\n    '''G.'''\n    return 1\n\n\ndef h(a: int, *, b: int) -> int:\n    return a + b\n\n\ndef other(n: int) -> str:\n    try:\n        raise ValueError('v')\n    except ValueError as g:\n        return str(g)\n\n\ndef f(n: int) -> str:\n    def inner(g: int) -> int:\n        return g * 2\n\n    xs = sorted([n, 2], key=lambda g: -g)\n    return str(g.__doc__) + str(xs[0]) + str(inner(n)) + other(n) + str(h(n, b=count))\n",
    "String G.22v2"),
  ("OtherModules", "import shapes\nimport shapes as sh\nfrom shapes import h as other\n\n\ndef f(n: int) -> str:\n    return repr(shapes.g.__doc__) + ' ' + str(other.__doc__) + ' ' + repr(sh.g.__doc__)\n",
    "String 'Shape\\ndoc.' None 'Shape\\ndoc.'")
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Source, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheEmittedJavaScript_OnNode_RunsAsCPython));

  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_RunsAsCPython(string source, string expected)
    => Assert.That(PythonOutcome.Interpreted(PythonSnippet.Module(source, WithShapes), new PythonCall("f", [1L])), Is.EqualTo(expected));

  [TestCaseSource(nameof(CSharp)), Category("Slow")]
  public void TheEmittedCSharp_RunsAsCPython(string source, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(source, WithShapes)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [1L])), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(JavaScript)), Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPython(string source, string expected) {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = string.Join("\n", LegalizedJavaScript.Emit(PythonSnippet.Module(source, WithShapes), profile).Select(file => file.Content));
    var work = Directory.CreateTempSubdirectory("polypiler-doc-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "snippet" + profile.Extension), LegalizedJavaScript.Emit(PythonSnippet.Module(source, WithShapes), profile).Single().Content);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./snippet{profile.Extension}\");\nconsole.log(String(m.f(1n)));\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      Assert.That("String " + output.TrimEnd('\n', '\r'), Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>Before 3.13 a docstring is the text as written; from 3.13 its indentation is removed.</summary>
  [TestCase(12, "'Shape\\n        doc.'")]
  [TestCase(13, "'Shape\\ndoc.'")]
  public void ADocstring_IsCleanedFrom313(int version, string expected) {
    var options = new PythonImportOptions { Version = version, Modules = WithShapes.Modules };
    Assert.That(PythonOutcome.Interpreted(PythonSnippet.Module("import shapes\n\n\ndef f(n: int) -> str:\n    return repr(shapes.g.__doc__)\n", options), new PythonCall("f", [1L])), Is.EqualTo("String " + expected));
  }

  /// <summary><c>_PyCompile_CleanDoc</c>: tabs expanded, the first line's leading spaces dropped, the least margin of the lines that are not blank removed.</summary>
  [TestCase("", "")]
  [TestCase("   one", "one")]
  [TestCase("a\n    b\n      c", "a\nb\n  c")]
  [TestCase("a\n\tb\n  \n    c", "a\n    b\n\nc")]
  [TestCase("a\n  b\n ", "a\nb\n")]
  [TestCase("a\n x\tb", "a\nx      b")]
  public void Clean_IsCPythons(string docstring, string expected) => Assert.That(DocAssignments.Clean(docstring), Is.EqualTo(expected));

  /// <summary>A value of another type, the <c>__doc__</c> CPython generates for a dataclass or an enum, and one of anything else, are refused by name.</summary>
  [TestCase("def g() -> None:\n    pass\n\n\ng.__doc__ = 5\n", "PLY1810", "a __doc__ of the type int")]
  [TestCase("from dataclasses import dataclass\n\n\n@dataclass\nclass D:\n    x: int\n\n\nT = str(D.__doc__)\n", "PLY1833", "the __doc__ CPython generates for the dataclass D")]
  [TestCase("from enum import Enum\n\n\nclass E(Enum):\n    A = 1\n\n\ndef g() -> str:\n    return str(E.__doc__)\n", "PLY1833", "the __doc__ CPython generates for the enum E")]
  [TestCase("import shapes\n\nshapes.g.__doc__ = 'x'\n", "PLY1810", "a __doc__ of a function or class of another module of the import")]
  [TestCase("len.__doc__ = 'x'\n", "PLY1810", "a __doc__ of something other than a function, a class or a field of a named tuple of the module")]
  [TestCase("import mixed\n\n\ndef g() -> str:\n    return str(mixed.k.__doc__)\n", "PLY1833", "the __doc__ of mixed.k, which that module assigns")]
  [TestCase("def g() -> None:\n    pass\n\n\ndef k(g: int) -> str:\n    return str(g.__doc__)\n", "PLY1802", "the attribute __doc__ of a value of the type int")]
  [TestCase("from dataclasses import dataclass\n\n\n@dataclass(frozen=True)\nclass D:\n    x: int\n\n\nT = str(D.__doc__)\n", "PLY1833", "the __doc__ CPython generates for the dataclass D")]
  [TestCase("import enum\n\n\nclass E(enum.Enum):\n    A = 1\n\n\ndef g() -> str:\n    return str(E.__doc__)\n", "PLY1833", "the __doc__ CPython generates for the enum E")]
  [TestCase("def g() -> None:\n    pass\n\n\ndef k(*g: int, **h: int) -> str:\n    return str(g.__doc__)\n", "PLY1830", "'*g of k' is not supported")]
  public void BeyondTheSubset_IsRefused(string source, string code, string named) {
    var options = new PythonImportOptions {
      Modules = name => name switch {
        "shapes" => ("shapes.py", Shapes),
        "mixed" => ("mixed.py", "def k() -> None:\n    pass\n\n\nk.__doc__ = 'K'\n"),
        _ => null
      }
    };
    Assert.That(PythonSnippet.Refusals(source + "\n\ndef f(n: int) -> int:\n    return n\n", options), Has.Some.Contains(code).And.Some.Contains(named).And.None.Contains("PLY0001"));
  }

}
