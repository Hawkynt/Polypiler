using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #2109: every member of a <c>typing.NamedTuple</c> whose fields have several types - <c>_fields</c>,
/// <c>_make</c> of a display, <c>_asdict</c>, an index that is not constant, iteration and <c>==</c> with a
/// tuple - the item of several types being the variant. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonNamedTupleMixedFieldsTests {

  private const string Classes = "from typing import NamedTuple\n\n\nclass P(NamedTuple):\n    x: int\n    y: str = 'b'\n\n\nclass Q(NamedTuple):\n    a: int\n    b: int\n\n\nclass R(NamedTuple):\n    a: int\n    f: float\n    s: str\n\n\n";

  private static readonly (string Name, string Body, string Expected)[] Cases = [
    ("Scenario", "def f(n: int) -> str:\n    p = P(n)\n    out = ''\n    for name in P._fields:\n        out += name\n    d = p._asdict()\n    return out + d['y'] + repr(P._make([3, 'c'])) + str(p == (n, 'b')) + str(len([v for v in p]))\n", "String xybP(x=3, y='c')True2"),
    ("Fields", "def f(n: int) -> str:\n    out = ''\n    for name in P(n)._fields:\n        out += name + ','\n    return out + str(len(Q._fields)) + str(P._fields == ('x', 'y')) + str(Q._fields[1] == 'b')\n", "String x,y,2TrueTrue"),
    ("MakeOfADisplay", "def f(n: int) -> str:\n    return repr(P._make((n, 'c'))) + repr(P._make([n + 1, 'd'])) + repr(Q._make([n, 2]))\n", "String P(x=1, y='c')P(x=2, y='d')Q(a=1, b=2)"),
    ("AsDict", "def f(n: int) -> str:\n    d = R(n, 2.5, 'z')._asdict()\n    out = ''\n    for k in d:\n        out += k + '=' + repr(d[k]) + ';'\n    return out\n", "String a=1;f=2.5;s='z';"),
    ("IndexBoundaries", "def f(n: int) -> str:\n    p = P(n)\n    out = ''\n    for i in [0, -1, -2, 1, 2, -3]:\n        try:\n            out += repr(p[i]) + ';'\n        except IndexError as e:\n            out += str(e) + ';'\n    return out\n", "String 1;'b';1;'b';tuple index out of range;tuple index out of range;"),
    ("Iteration", "def f(n: int) -> str:\n    out = ''\n    for v in R(n, 0.5, 'q'):\n        out += repr(v) + ' '\n    return out\n", "String 1 0.5 'q' "),
    ("Equality", "def f(n: int) -> str:\n    p = P(n)\n    return str(p == (n, 'b')) + str(p != (n, 'c')) + str((n, 'b') == p) + str(p == P(n, 'b'))\n", "String TrueTrueTrueTrue"),
    ("MakeOfTheWrongLength", "def f(n: int) -> str:\n    out = ''\n    try:\n        out += repr(P._make([n]))\n    except TypeError as e:\n        out += str(e) + '; '\n    try:\n        out += repr(P._make((n, 'a', 3)))\n    except TypeError as e:\n        out += str(e) + '; '\n    return out\n", "String Expected 2 arguments, got 1; Expected 2 arguments, got 3; ")
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(Classes + item.Body, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheEmittedJavaScript_OnNode_RunsAsCPython));

  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_RunsAsCPython(string source, string expected)
    => Assert.That(PythonSnippet.Run(source, "f", 1L), Is.EqualTo(expected));

  [TestCaseSource(nameof(CSharp)), Category("Slow")]
  public void TheEmittedCSharp_RunsAsCPython(string source, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(source)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [1L])), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(JavaScript)), Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPython(string source, string expected) {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(source), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-namedtuple-mixed-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "snippet" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./snippet{profile.Extension}\");\nconst r = m.f(1n);\nconsole.log(String(Array.isArray(r) ? r[1] : r));\n");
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

  /// <summary><c>hash</c> of a named tuple with a str field, which CPython hashes differently in every run, is refused by name.</summary>
  [Test]
  public void TheHashOfANamedTupleWithAStr_IsRefused()
    => Assert.That(PythonSnippet.Refusals(Classes + "def f(n: int) -> int:\n    return hash(P(n))\n"),
      Has.Some.Contains("PLY1802").And.Some.Contains("hash() of an object of P").And.None.Contains("PLY0001"));

  /// <summary><c>_make</c> of fields of several types given a list that is no display, whose items would be of no one type, is refused by name.</summary>
  [Test]
  public void TheMakeOfAListThatIsNoDisplay_IsRefused()
    => Assert.That(PythonSnippet.Refusals(Classes + "def f(n: int) -> str:\n    xs = [n, n]\n    return repr(P._make(xs))\n"),
      Has.Some.Contains("'P._make', of the fields of P, of the types int and str, of a list that is no display").And.None.Contains("PLY0001"));

}
