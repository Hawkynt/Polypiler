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
/// #2081: <c>collections.namedtuple</c> as the <c>NamedTuple</c> class it declares, its fields of the
/// types the module's calls give them - by an assignment to a name of the module and as the base of
/// a class, with its field names as a str or a list or tuple, <c>defaults=</c>, and the record protocol
/// of #2099. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonNamedTupleFunctionalTests {

  private static readonly (string Name, string Source, string Expected)[] Cases = [
  ("TwoFields", "from collections import namedtuple\n\nP = namedtuple('P', 'x y')\n\n\ndef f(n: int) -> str:\n    p = P(n, y=2)\n    return str(p) + ' ' + str(p.x + p[1]) + ' ' + f'{p}'\n",
    "String P(x=1, y=2) 3 P(x=1, y=2)"),
  ("ReplaceMakeAsDict", "import collections\n\nE = collections.namedtuple('E', ['a', 'b'], defaults=(7,))\n\n\ndef f(n: int) -> str:\n    e = E(n)\n    d = e._asdict()\n    out = ''\n    for k in d:\n        out += k + '=' + str(d[k]) + ';'\n    return repr(e._replace(a=5)) + ' ' + repr(E._make([3, 4])) + ' ' + out\n",
    "String E(a=5, b=7) E(a=3, b=4) a=1;b=7;"),
  ("ADerivedClass", "from collections import namedtuple\n\n\nclass R(namedtuple('R', 'url fragment')):\n    '''A split URL.'''\n    __slots__ = ()\n\n    def whole(self) -> str:\n        return self.url + '#' + self.fragment\n\n\ndef f(n: int) -> str:\n    return R('a', str(n)).whole() + ' ' + repr(R('a', 'b'))\n",
    "String a#1 R(url='a', fragment='b')"),
  ("FieldNamesAndImports", "import collections as c\nfrom collections import namedtuple as nt\n\nA = nt('A', 'x,y')\nB = nt('B', ('x', 'y'))\nC = c.namedtuple('C', 'x, y')\n\n\ndef f(n: int) -> str:\n    return repr(A(n, 2)) + repr(B(n, 2)) + repr(C(n, 2))\n",
    "String A(x=1, y=2)B(x=1, y=2)C(x=1, y=2)"),
  ("FieldsOfTwoTypes", "from collections import namedtuple\n\nM = namedtuple('M', 'name count')\n\n\ndef f(n: int) -> str:\n    m = M('a', n)\n    return repr(m) + ' ' + m.name + str(m.count + 1)\n",
    "String M(name='a', count=1) a2"),
  ("DefaultsEqualityLengthUnpacking", "from collections import namedtuple\n\nD = namedtuple('D', 'u v', defaults=[1, 2])\nP = namedtuple('P', 'x y')\n\n\ndef f(n: int) -> str:\n    x, y = P(n, 2)\n    return repr(D()) + repr(D(5)) + str(P(n, 2) == P(1, 2)) + str(len(P(n, 2))) + str(x + y)\n",
    "String D(u=1, v=2)D(u=5, v=2)True23"),
  ("NoFieldsAndKeywords", "from collections import namedtuple\n\nE = namedtuple('E', '')\nP = namedtuple(typename='P', field_names='x', defaults=None, rename=False)\n\n\nclass Z(namedtuple('Z', [])):\n    def k(self) -> int:\n        return 3\n\n\ndef f(n: int) -> str:\n    return repr(E()) + str(len(E())) + str(Z().k()) + repr(P(n))\n",
    "String E()03P(x=1)"),
  ("TypedByAFunctionsCalls", "from collections import namedtuple\n\nPoint = namedtuple('Point', ['x', 'y'])\n\n\ndef make(a, b):\n    return Point(a, b)\n\n\ndef f(n: int) -> str:\n    p = make(n, n + 1)\n    return repr(p) + ' ' + str(p.x * p.y)\n",
    "String Point(x=1, y=2) 2")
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
      Assert.That("String " + output.TrimEnd('\n', '\r'), Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  private const string Header = "from collections import namedtuple\nimport collections\n\n";

  /// <summary>A namedtuple CPython refuses at import, with its messages, and one beyond the subset, are refused by name.</summary>
  [TestCase("P = namedtuple('P', 'x _y')\n", "CPython raises ValueError(\"Field names cannot start with an underscore: '_y'\")")]
  [TestCase("P = namedtuple('P', 'x def')\n", "CPython raises ValueError(\"Type names and field names cannot be a keyword: 'def'\")")]
  [TestCase("P = namedtuple('P', ['x', 'x'])\n", "CPython raises ValueError(\"Encountered duplicate field name: 'x'\")")]
  [TestCase("P = namedtuple('P', 'x 1y')\n", "CPython raises ValueError(\"Type names and field names must be valid identifiers: '1y'\")")]
  [TestCase("P = namedtuple('P', 'x y', defaults=(1, 2, 3))\n", "CPython raises TypeError('Got more default values than field names')")]
  [TestCase("P = namedtuple('P', 'x y', rename=True)\n", "the keyword rename= of namedtuple")]
  [TestCase("P = collections.namedtuple('P', 'x', module='m')\n", "the keyword module= of namedtuple")]
  [TestCase("N = 'P'\nP = namedtuple(N, 'x')\n", "a typename that is not a constant str")]
  [TestCase("F = 'x'\nP = namedtuple('P', F)\n", "field names that are not a constant str")]
  [TestCase("P = namedtuple('P', 'x', defaults=D)\n", "defaults= that is not a list or tuple display")]
  [TestCase("P = namedtuple('P', 'x', 'y', 'z')\n", "namedtuple takes its typename and its field names")]
  [TestCase("Base = namedtuple('Point', 'x')\n", "a namedtuple named 'Point' bound to the name 'Base'")]
  [TestCase("P = namedtuple('P', 'x y')\n\n\ndef g(n: int) -> int:\n    return n\n", "the field 'x' of P has no one type")]
  [TestCase("P = namedtuple('P', 'x')\n\n\ndef g(n: int) -> str:\n    return repr(P(n)) + repr(P('a'))\n", "the field 'x' of P has no one type")]
  [TestCase("def g(n: int) -> int:\n    Q = namedtuple('Q', 'a')\n    return n\n", "a namedtuple is declared by an assignment to a name of the module or as the base of a class")]
  [TestCase("P = namedtuple('P', [\"a'b\"])\n", "CPython raises ValueError(\"Type names and field names must be valid identifiers: \"a'b\"\")")]
  [TestCase("P = namedtuple('P', ['1\U0001d465'])\n", "CPython raises ValueError(\"Type names and field names must be valid identifiers: '1\U0001d465'\")")]
  [TestCase("A = {'field_names': 'x'}\nP = namedtuple('P', **A)\n", "namedtuple takes its typename and its field names")]
  [TestCase("def d(c):\n    return c\n\n\n@d\nclass R(namedtuple('R', 'x')):\n    pass\n", "a namedtuple is declared by an assignment to a name of the module or as the base of a class")]
  [TestCase("P = namedtuple('P')\n", "field names that are not a constant str")]
  [TestCase("P = namedtuple('P', ['x', 1])\n", "field names that are not a constant str")]
  [TestCase("class R(namedtuple('R', 'x')):\n    ...\n    k = len('ab')\n", "the class attribute k = len('ab') of R")]
  public void BeyondTheSubset_IsRefused(string declaration, string named)
    => Assert.That(PythonSnippet.Refusals(Header + declaration + "\n\ndef f(n: int) -> int:\n    return n\n"), Has.Some.Contains("PLY1840").And.Some.Contains(named).And.None.Contains("PLY0001"));

  /// <summary>A namedtuple another module of the import declares is the same class there, of the types the importing module's calls give it.</summary>
  [Test]
  public void ANamedTupleOfAnotherModule_IsItsClass() {
    var options = new PythonImportOptions { Modules = name => name == "shapes" ? ("shapes.py", "from collections import namedtuple\n\nPair = namedtuple('Pair', 'a b')\n") : null };
    Assert.That(PythonOutcome.Interpreted(PythonSnippet.Module("from shapes import Pair\n\n\ndef f(n: int) -> str:\n    return repr(Pair(n, 'z'))\n", options), new PythonCall("f", [1L])), Is.EqualTo("String Pair(a=1, b='z')"));
  }

}
