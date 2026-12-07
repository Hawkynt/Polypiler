using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.Python;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #2099: the record protocol of a <c>typing.NamedTuple</c> - its text, a constant index, its length,
/// unpacking, <c>_replace</c>, <c>_make</c>, an index, iteration and <c>_asdict</c> where the
/// fields share one type, and equality with a plain tuple. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonNamedTupleProtocolTests {

  private const string Classes = "from typing import NamedTuple\n\n\nclass P(NamedTuple):\n    x: int\n    y: str = 'b'\n\n\nclass Q(NamedTuple):\n    a: int\n    b: int\n\n\n";

  private static readonly (string Name, string Body, string Expected)[] Cases = [
  ("Text", "def f(n: int) -> str:\n    return str(P(n)) + '|' + repr(Q(n, 4)) + '|' + f'{P(n)}'\n", "String P(x=1, y='b')|Q(a=1, b=4)|P(x=1, y='b')"),
  ("ConstantIndex", "def f(n: int) -> str:\n    return str(P(n)[0]) + P(n)[-1]\n", "String 1b"),
  ("Length", "def f(n: int) -> int:\n    return len(P(n)) * 10 + len(Q(n, n))\n", "int 22"),
  ("Unpacking", "def f(n: int) -> str:\n    a, b = P(n)\n    return str(a) + b\n", "String 1b"),
  ("Replace", "def f(n: int) -> str:\n    return repr(P(n)._replace(x=5)) + repr(Q(n, 4)._replace(b=n, a=7))\n", "String P(x=5, y='b')Q(a=7, b=1)"),
  ("Make", "def f(n: int) -> str:\n    return repr(Q._make([3, n]))\n", "String Q(a=3, b=1)"),
  ("AsDict", "def f(n: int) -> str:\n    d = Q(n, 4)._asdict()\n    out = ''\n    for k in d:\n        out += k + '=' + str(d[k]) + ';'\n    return out\n", "String a=1;b=4;"),
  ("IndexOfOneType", "def f(n: int) -> int:\n    q = Q(n, 4)\n    return q[n] * 10 + q[n - 1]\n", "int 41"),
  ("IterationOfOneType", "def f(n: int) -> str:\n    q = Q(n, 4)\n    t = 0\n    for v in q:\n        t = t * 10 + v\n    return str(sum(q)) + ' ' + str(list(q)[1]) + ' ' + str(t)\n", "String 5 4 14"),
  ("EqualToATuple", "def f(n: int) -> str:\n    return str(Q(n, 4) == (n, 4)) + str((n, 5) == Q(n, 4)) + str(hash(Q(n, 4)) == hash((n, 4)))\n", "String TrueFalseTrue"),
  ("IndexBoundaries", "def f(n: int) -> str:\n    q = Q(n, 4)\n    out = str(q[-2]) + str(q[-1]) + str(q[0]) + str(q[1])\n    for i in [2, -3]:\n        try:\n            out += str(q[i])\n        except IndexError as e:\n            out += ' ' + str(e)\n    return out\n", "String 1414 tuple index out of range tuple index out of range"),
  ("ReplaceUnknownField", "def f(n: int) -> str:\n    try:\n        return repr(Q(n, 4)._replace(c=1))\n    except TypeError as e:\n        return str(e)\n", "String Got unexpected field names: ['c']"),
  ("NoFieldsAndAMemberOfItsOwn", "class E(NamedTuple):\n    pass\n\n\nclass R(NamedTuple):\n    a: int\n\n    def __repr__(self) -> str:\n        return 'R!'\n\n\ndef f(n: int) -> str:\n    return repr(E()) + str(len(E())) + repr(R(n)) + str(R(n)[0])\n", "String E()0R!1"),
  ("MakeOfTheWrongLength", "def f(n: int) -> str:\n    out = ''\n    for xs in [[1], [1, 2, 3]]:\n        try:\n            out += repr(Q._make(xs))\n        except TypeError as e:\n            out += str(e) + '; '\n    return out\n", "String Expected 2 arguments, got 1; Expected 2 arguments, got 3; ")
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
    var work = Directory.CreateTempSubdirectory("polypiler-namedtuple-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "snippet" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./snippet{profile.Extension}\");\nconsole.log(String(m.f(1n)));\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      var shown = (expected.StartsWith("String ", System.StringComparison.Ordinal) ? "String " : expected.StartsWith("bool ", System.StringComparison.Ordinal) ? "bool " : "int ") + output.TrimEnd('\n', '\r');
      Assert.That(shown, Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary><c>_fields</c>, a tuple of strs, an index that is not constant, iteration over fields of several types, <c>_asdict</c> and <c>_make</c> of them, and <c>_replace</c> with <c>**</c> or by position, are refused by name.</summary>
  [TestCase("def f(n: int) -> str:\n    return str(P(n)[n])\n", "of the fields of P, of the types int and str")]
  [TestCase("def f(n: int) -> int:\n    t = 0\n    for v in P(n):\n        t += 1\n    return t\n", "of the fields of P, of the types int and str")]
  [TestCase("def f(n: int) -> str:\n    d = {'x': 2}\n    return repr(P(n)._replace(**d))\n", "**kwargs in P(n)._replace(**d)")]
  [TestCase("def f(n: int) -> str:\n    return str(Q._fields)\n", "'Q._fields', a tuple of strs, is not supported")]
  [TestCase("def f(n: int) -> str:\n    return repr(P._make([n, n]))\n", "'P._make', of the fields of P, of the types int and str, is not supported")]
  [TestCase("def f(n: int) -> str:\n    return str(P(n)._asdict())\n", "'P(n)._asdict', of the fields of P, of the types int and str, is not supported")]
  [TestCase("def f(n: int) -> str:\n    return repr(Q(n, 4)._replace(a__b=1))\n", "_replace with keywords that are not constant")]
  [TestCase("class S(NamedTuple):\n    a: int\n\n    def _replace(self, a: int) -> int:\n        return a\n\n\ndef f(n: int) -> int:\n    return n\n", "Cannot overwrite NamedTuple attribute _replace")]
  [TestCase("def f(n: int) -> str:\n    return str(P(n)[2])\n", "the index 2 of P(n), of the fields of P, of the types int and str")]
  [TestCase("def f(n: int) -> str:\n    return repr(P(n)._replace(5))\n", "_replace with keywords that are not constant, with arguments by position")]
  public void BeyondTheSubset_IsRefused(string body, string named)
    => Assert.That(PythonSnippet.Refusals(Classes + body), Has.Some.Contains(named).And.None.Contains("PLY0001"));


  /// <summary>A <c>_replace</c> of a named tuple another module of the import declares has no method made for it there, and is refused by name.</summary>
  [Test]
  public void AReplaceOfANamedTupleOfAnotherModule_IsRefused() {
    var options = new PythonImportOptions { Modules = name => name == "shapes" ? ("shapes.py", Classes) : null };
    Assert.That(PythonSnippet.Refusals("from shapes import P\n\n\ndef f(n: int) -> str:\n    return repr(P(n)._replace(x=2))\n", options),
      Has.Some.Contains("outside the module of the named tuple").And.None.Contains("PLY0001"));
  }

}
