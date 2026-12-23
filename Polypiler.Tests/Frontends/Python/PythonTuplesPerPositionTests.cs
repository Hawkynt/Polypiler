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
/// #2107: tuples typed per position - strs, objects, lists and optional values beside numbers, in
/// displays, hints, attributes, constants, unpacking, loops, comparisons and the pairs of
/// <c>dict.items()</c>. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonTuplesPerPositionTests {

  private static readonly (string Name, string Source, string Expected)[] Cases = [
  ("PairsOfStrAndInt", "def f(n: int) -> str:\n    pairs = [('b', n), ('a', n + 1)]\n    pairs.sort()\n    name, count = pairs[0]\n    return name + str(count) + str(len(pairs[1])) + str(('x', 'y') == ('x', 'y'))\n", "String a22True"),
  ("AnObjectAndAListHeldByReference", "class Node:\n    def __init__(self, v: int) -> None:\n        self.v = v\n\n\ndef f(n: int) -> int:\n    t = (Node(n), [n])\n    t[1].append(5)\n    return t[0].v * 100 + len(t[1]) * 10 + t[1][1]\n", "int 325"),
  ("HintsAttributesAndConstants", "class C:\n    def __init__(self) -> None:\n        self.t = ('k', 2)\n\n\nT = ('m', 3)\n\n\ndef mk(s: str, n: int) -> tuple[str, int]:\n    return (s, n)\n\n\ndef f(n: int) -> str:\n    a, b = mk('z', n)\n    return a + str(b) + C().t[0] + str(C().t[1]) + T[0] + str(T[-1])\n", "String z1k2m3"),
  ("Boundaries", "def f(n: int) -> str:\n    t = ('a',)\n    u = ('p', 'q', n)\n    return str(len(t)) + t[0] + t[-1] + u[-3] + u[1] + str(u[2]) + str(u[-1] + 1)\n", "String 1aapq12"),
  ("ItemsOfADictWithStrKeys", "def f(n: int) -> str:\n    d = {'a': n, 'b': 2}\n    out = ''\n    for k, v in d.items():\n        out += k + str(v)\n    ps = list(d.items())\n    return out + ps[1][0] + str(ps[0][1])\n", "String a1b2b1"),
  ("Ordering", "def f(n: int) -> str:\n    return str(('a', n) < ('a', 2)) + str(('b', 0) > ('a', 9)) + max([('a', 3), ('b', n)])[0] + min([('a', 3), ('a', n)])[0] + str(('x', n) != ('x', n))\n", "String TrueTruebaFalse"),
  ("LoopsConcatenationAndIn", "def f(n: int) -> str:\n    out = ''\n    for name, k in [('a', n), ('b', 2)]:\n        out += name * k\n    return out + str(('s', 't') + ('u',) == ('s', 't', 'u')) + str('t' in ('s', 't'))\n", "String abbTrueTrue"),
  ("LenOfAnyTuple", "def g(n: int) -> tuple[int, int]:\n    return (n, 1)\n\n\ndef f(n: int) -> int:\n    return len(g(n)) * 100 + len((n, 1)) * 10 + len(tuple((1, 2)))\n", "int 222"),
  ("ItemsAsPairs", "def f(n: int) -> str:\n    d = {'a': n}\n    e = {1: [1]}\n    out = 0\n    for kv in e.items():\n        out += len(kv[1])\n    return str([kv[1] for kv in d.items()][0] + out) + str(len(list(d.items())))\n", "String 21"),
  ("AJoinOfTuplesHoldingLists", "def f(n: int) -> int:\n    t = (n, [1]) if n > 0 else (n, [])\n    return len(t[1])\n", "int 1"),
  ("AnAttributeOfIntAndStr", "class C:\n    def __init__(self, n: int) -> None:\n        self.t = (n, \"a\")\n\n\ndef f(n: int) -> str:\n    return str(C(n).t[0]) + C(n).t[1]\n", "String 1a"),
  ("OrderingByEveryOperator", "def f(n: int) -> str:\n    return str(('a', n) <= ('a', 1)) + str(('b', n) >= ('c', 0)) + str(('a', n) < ('a', 1)) + str(('a', n) >= ('a', 1)) + str(('a', n) > ('a', 1))\n", "String TrueFalseFalseTrueFalse"),
  ("AnOptionalTuple", "def g(n: int) -> tuple[str, int] | None:\n    return ('a', n) if n > 0 else None\n\n\ndef f(n: int) -> str:\n    out = ''\n    for k in [n, n - 1]:\n        t = g(k)\n        out += 'none' if t is None else 'some'\n    return out\n", "String somenone"),
  ("AVariantPosition", "def f(n: int) -> str:\n    x = n if n > 0 else 'neg'\n    t = (x, 'b')\n    return str(t[0]) + t[1]\n", "String 1b"),
  ("AnOptionalPosition", "def f(n: int) -> str:\n    t = ('a', None if n > 5 else n)\n    return t[0] + str(t[1])\n", "String a1")
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Source, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheEmittedJavaScript_OnNode_RunsAsCPython));

  private static long Argument(string source) => source.Contains("Node(n)", System.StringComparison.Ordinal) ? 3L : 1L;

  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_RunsAsCPython(string source, string expected)
    => Assert.That(PythonSnippet.Run(source, "f", Argument(source)), Is.EqualTo(expected));

  [TestCaseSource(nameof(CSharp)), Category("Slow")]
  public void TheEmittedCSharp_RunsAsCPython(string source, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(source)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [Argument(source)])), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(JavaScript)), Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPython(string source, string expected) {
    foreach (var version in new[] { "es2020", "es2022" }) {
      var profile = JavaScriptProfile.Parse(version, "esm");
      var text = LegalizedJavaScript.Emit(PythonSnippet.Module(source), profile).Single().Content;
      var work = Directory.CreateTempSubdirectory("polypiler-tuples-").FullName;
      try {
        File.WriteAllText(Path.Combine(work, "snippet" + profile.Extension), text);
        File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./snippet{profile.Extension}\");\nconsole.log(String(m.f({Argument(source)}n)));\n");
        var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, error + text);
        var shown = (expected.StartsWith("String ", System.StringComparison.Ordinal) ? "String " : "int ") + output.TrimEnd('\n', '\r');
        Assert.That(shown, Is.EqualTo(expected), version + "\n" + text);
      } finally {
        Directory.Delete(work, true);
      }
    }
  }

  /// <summary>The order of tuples holding a float, which a NaN leaves undecided, the hash of a tuple holding a str, which CPython randomises per run, and such a tuple as a key of a dict or an element of a set, are refused by name.</summary>
  [TestCase("def f(n: int) -> int:\n    return hash(('a', n))\n", "hash() of")]
  [TestCase("def f(n: int) -> bool:\n    return (1.5, 'a') < (2.5, 'b')\n", "< of the types tuple[float, str] and tuple[float, str]")]
  [TestCase("def f(n: int) -> int:\n    d = {('a', n): 1}\n    return len(d)\n", "tuple[str, int]")]
  [TestCase("def f(n: int) -> int:\n    s = {('a', n)}\n    return len(s)\n", "tuple[str, int]")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
