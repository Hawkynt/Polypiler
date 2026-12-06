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
/// #2120: a field of a record that holds a variant - a <c>collections.namedtuple</c> field the module's
/// calls give several types or none, and a field hinted with a union of <c>None</c>, <c>bool</c>,
/// <c>int</c>, <c>float</c> and <c>str</c> - with its text, equality, unpacking, a constant index and
/// <c>_replace</c>. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonNamedTupleVariantFieldTests {

  private static readonly (string Name, string Source, string Expected)[] Cases = [
  ("IntAndStr", "from collections import namedtuple\n\nP = namedtuple('P', 'x')\n\n\ndef f(n: int) -> str:\n    return repr(P(n)) + repr(P('a')) + str(P(n) == P(1)) + str(P(n) == P('1')) + str(P(n) == P(True))\n",
    "String P(x=1)P(x='a')TrueFalseTrue"),
  ("NeverConstructed", "from collections import namedtuple\n\nP = namedtuple('P', 'x y')\n\n\ndef f(n: int) -> str:\n    return str(n)\n",
    "String 1"),
  ("HintedUnion", "from typing import NamedTuple, Optional, Union\n\n\nclass Q(NamedTuple):\n    v: int | str\n\n\nclass U(NamedTuple):\n    v: Union[int, str]\n\n\nclass O(NamedTuple):\n    v: Optional[int | str]\n\n\ndef f(n: int) -> str:\n    a, = Q(n)\n    return str(a) + str(Q('b')[0]) + repr(U(n)) + repr(U('u')) + repr(O(None)) + repr(O('o'))\n",
    "String 1bU(v=1)U(v='u')O(v=None)O(v='o')"),
  ("Dataclass", "from dataclasses import dataclass\n\n\n@dataclass\nclass D:\n    x: int | float\n\n\ndef f(n: int) -> str:\n    return str(D(n).x) + str(D(2.5).x) + str(D(n) == D(1.0))\n",
    "String 12.5True"),
  ("NoneAndMixed", "from collections import namedtuple\n\nP = namedtuple('P', 'x y')\n\n\ndef f(n: int) -> str:\n    q = P('a', n)._replace(y=5)\n    a, b = P(2, 3)\n    return repr(q) + repr(P(None, n)) + str(a + b) + str(q.y + 1)\n",
    "String P(x='a', y=5)P(x=None, y=1)56")
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Source, item.Expected).SetName($"{method}({item.Name})"));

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
    var work = Directory.CreateTempSubdirectory("polypiler-variant-field-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "snippet" + profile.Extension), text);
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

  /// <summary>The hash of a record with a variant field, a union with a type other than the five, and <c>_make</c> over a variant field are refused by name.</summary>
  [TestCase("from typing import NamedTuple\n\n\nclass Q(NamedTuple):\n    v: int | str\n\n\ndef f(n: int) -> int:\n    return hash(Q(n))\n", "hash() of an object of Q, whose class or a class below it defines no __hash__")]
  [TestCase("from typing import NamedTuple\n\n\nclass Q(NamedTuple):\n    v: int | list[int]\n\n\ndef f(n: int) -> int:\n    return n\n", "the type hint 'int | list[int]' of the field 'v' of 'Q' is not supported")]
  [TestCase("from collections import namedtuple\n\nP = namedtuple('P', 'x')\n\n\ndef f(n: int) -> str:\n    return repr(P(n)) + repr(P('a')) + repr(P._make([n]))\n", "'P._make', of the fields of P, of the types None | bool | int | float | str, is not supported")]
  [TestCase("from typing import NamedTuple, Union\n\n\nclass Q(NamedTuple):\n    v: Union[int, list[int]]\n\n\ndef f(n: int) -> int:\n    return n\n", "the type hint 'Union[int, list[int]]' of the field 'v' of 'Q' is not supported")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
