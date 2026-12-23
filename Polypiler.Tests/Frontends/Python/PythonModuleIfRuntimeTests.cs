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
/// #2039: a module-level if whose condition only the running program knows: the initializer evaluates it when the module is imported, gives every name the branch taken assigns its value and calls every function the branch defines through a variable of the module. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonModuleIfRuntimeTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("AFunctionChosenByThePlatform", "import sys\n\nif sys.platform != 'emscripten':\n    def sep() -> str:\n        return '/'\nelse:\n    def sep() -> str:\n        return '|'\n\n\ndef f(n: int) -> str:\n    return sep() * n\n", 3L, "String ///"),
  ("ValuesChosenByThePlatform", "import sys\n\nLIMIT = 0\n\n\ndef limit() -> int:\n    return LIMIT\n\n\nif sys.platform in ('linux', 'win32', 'darwin'):\n    LIMIT = 10\n    NAME: str = 'desk'\nelse:\n    LIMIT = 2\n    NAME = 'tiny'\n\n\ndef f(n: int) -> str:\n    return NAME + str(min(n, limit()))\n", 12L, "String desk10"),
  ("ByAValueOfTheModule", "def pick() -> int:\n    return 3\n\n\nMODE = pick()\n\nif MODE > 2:\n    def scale(n: int) -> int:\n        return n * MODE\nelse:\n    def scale(n: int) -> int:\n        return n\n\n\ndef f(n: int) -> int:\n    return scale(n) + scale(1)\n", 2L, "int 9"),
  ("ElifChain_FunctionsAndValues", "def level() -> int:\n    return 2\n\n\nL = level()\n\nif L == 1:\n    def name() -> str:\n        return 'one'\n    K = 1\nelif L == 2:\n    def name() -> str:\n        return 'two'\n    K = 20\nelse:\n    def name() -> str:\n        return 'many'\n    K = 300\n\n\ndef f(n: int) -> str:\n    return name() + str(K + n)\n", 5L, "String two25"),
  ("WithoutElse_TheEarlierValueStays", "import sys\n\nWIDTH: int = 4\n\nif sys.platform == 'emscripten':\n    WIDTH = 1\n\n\ndef f(n: int) -> int:\n    return WIDTH * n\n", 3L, "int 12"),
  ("CalledFromMethods", "import sys\n\nif sys.platform != 'emscripten':\n    def norm(s: str) -> str:\n        return s.strip().lower()\nelse:\n    def norm(s: str) -> str:\n        return s\n\n\nclass Box:\n    def __init__(self, s: str) -> None:\n        self.s = norm(s)\n\n    def size(self) -> int:\n        return len(norm(self.s))\n\n\ndef f(n: int) -> int:\n    return Box('  AbC ' * n).size()\n", 2L, "int 9"),
  ("ResultsOfOtherTypes_AVariant", "import sys\n\nif sys.platform != 'emscripten':\n    def conv(n: int) -> str:\n        return str(n) + '!'\nelse:\n    def conv(n: int) -> int:\n        return n\n\n\ndef f(n: int) -> str:\n    return str(conv(n)) * 2\n", 3L, "String 3!3!"),
  ("AValueAfterTheIf_CallsTheChosenFunction", "import sys\n\nif sys.platform != 'emscripten':\n    def unit() -> int:\n        return 7\nelse:\n    def unit() -> int:\n        return 1\n\n\nSIZE = unit() * 3\n\n\ndef f(n: int) -> int:\n    return SIZE + n\n", 1L, "int 22"),
  ("PassedAsAValue", "import sys\n\nif sys.platform != 'emscripten':\n    def twice(n: int) -> int:\n        return n * 2\nelse:\n    def twice(n: int) -> int:\n        return n\n\n\ndef f(n: int) -> int:\n    return sum(map(twice, [n, 1]))\n", 4L, "int 10"),
  ("NamesTheModuleUses_StayItsOwn", "import sys\n\n_branch_1 = 5\n\nif sys.platform not in ('emscripten', 'wasi'):\n    \"\"\"The usual hosts.\"\"\"\n    def _sep():\n        def inner() -> str:\n            return '/'\n        return inner()\nelse:\n    pass\n    def _sep():\n        return '|'\n\n_sep_0 = 2\n\n\ndef f(n: int) -> str:\n    return _sep() * (n + _branch_1 + _sep_0)\n", 1L, "String ////////"),
  ("MembershipInADisplayOfStrs", "def f(n: int) -> int:\n    s = str(n)\n    d = str(n * 2)\n    return 1 if s in () or (d not in ('1', '2') and s in ('3', '4') and n in (3, 4) and n in (n, 5)) else 0\n", 3L, "int 1"),
  ("NestedIfs_ConstantAndRuntime", "import sys\n\nif sys.platform != 'emscripten':\n    LEVEL = 0\n    if sys.maxsize > 2 ** 40:\n        def word() -> int:\n            return 64\n        BITS = 'wide'\n        LEVEL = 2\n    else:\n        def word() -> int:\n            return 32\n        BITS = 'narrow'\nelse:\n    def word() -> int:\n        return 16\n    if True:\n        BITS = 'tiny'\n    if False:\n        LEVEL = 9\n    LEVEL = 1\n\n\ndef f(n: int) -> str:\n    return BITS + str(word() + n + LEVEL)\n", 1L, "String wide67")
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Source, item.Argument, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheEmittedJavaScript_OnNode_RunsAsCPython));

  /// <summary>The initializer runs against a host of each platform CI runs on; every condition has the same truth on them.</summary>
  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_RunsAsCPython(string source, long argument, string expected) {
    var module = PythonSnippet.Module(source);
    foreach (var platform in new[] { "linux", "windows", "darwin" })
      Assert.That(PythonOutcome.Hosted(module, new PythonCall("f", [argument]), platform), Is.EqualTo(expected), platform);
  }

  [TestCaseSource(nameof(CSharp)), Category("Slow")]
  public void TheEmittedCSharp_RunsAsCPython(string source, long argument, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(source)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [argument])), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(JavaScript)), Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPython(string source, long argument, string expected) {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(source), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-module-if-runtime-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "snippet" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./snippet{profile.Extension}\");\nconsole.log(String(m.f({argument}n)));\n");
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

  /// <summary>A branch that imports, defines a class or nests an if, a name only some branch binds, a name the module binds otherwise, and defs of one name whose parameters differ or have defaults are refused by name.</summary>
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    import zz_windows_only\n\n\ndef f(n: int) -> int:\n    return n\n", "statement 'module-level if with import zz_windows_only")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    class W:\n        pass\n\n\ndef f(n: int) -> int:\n    return n\n", "statement 'module-level if with class W")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    X = 1\n\n\ndef f(n: int) -> int:\n    return X + n\n", "the module variable X, which the branch not taken leaves unbound,")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    def g(n: int) -> int:\n        return n\n\n\ndef f(n: int) -> int:\n    return n\n", "the function g, which the branch not taken leaves unbound,")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    def g(n: int, m: int = 1) -> int:\n        return n\nelse:\n    def g(n: int, m: int = 2) -> int:\n        return m\n\n\ndef f(n: int) -> int:\n    return n\n", "a default of g, which a module-level if defines")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    def g(n: int, *, m: int) -> int:\n        return n\nelse:\n    def g(n: int, *, m: int) -> int:\n        return m\n\n\ndef f(n: int) -> int:\n    return n\n", "a positional-only or keyword-only parameter of g")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    def g(n: int):\n        yield n\nelse:\n    def g(n: int):\n        yield 0\n\n\ndef f(n: int) -> int:\n    return n\n", "the generator g, which a module-level if defines")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    @staticmethod\n    def g(n: int) -> int:\n        return n\nelse:\n    def g(n: int) -> int:\n        return n\n\n\ndef f(n: int) -> int:\n    return n\n", "a decorator of g")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    def g(n: int) -> int:\n        return n\nelse:\n    def g(m: int) -> int:\n        return m\n\n\ndef f(n: int) -> int:\n    return n\n", "module-level if whose branches define g with other parameters")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    def g() -> int:\n        return 1\n    def g() -> int:\n        return 2\nelse:\n    def g() -> int:\n        return 3\n\n\ndef f(n: int) -> int:\n    return n\n", "module-level if whose branch defines g twice")]
  [TestCase("g = 1\nimport sys\n\nif sys.platform == 'win32':\n    def g() -> int:\n        return 1\nelse:\n    def g() -> int:\n        return 3\n\n\ndef f(n: int) -> int:\n    return n\n", "module-level if that binds g again")]
  [TestCase("from math import pi\nimport sys\n\nif sys.platform == 'win32':\n    pi = 3.0\nelse:\n    pi = 3.1\n\n\ndef f(n: int) -> int:\n    return n\n", "module-level if that binds pi again")]
  [TestCase("def g() -> int:\n    return 0\n\n\nimport sys\n\nif sys.platform == 'win32':\n    def g() -> int:\n        return 1\nelse:\n    def g() -> int:\n        return 3\n\n\ndef f(n: int) -> int:\n    return n\n", "module-level if that binds g again")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    def g() -> int:\n        return 1\nelse:\n    g = 3\n\n\ndef f(n: int) -> int:\n    return n\n", "module-level if that binds g again")]
  [TestCase("class K:\n    pass\n\n\nimport sys\n\nif sys.platform == 'win32':\n    K = 1\nelse:\n    K = 2\n\n\ndef f(n: int) -> int:\n    return n\n", "module-level if that binds K again")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    if sys.maxsize > 5:\n        X = 1\nelse:\n    X = 2\n\n\ndef f(n: int) -> int:\n    return n\n", "the module variable X, which the branch not taken leaves unbound,")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    if sys.maxsize > 5:\n        def g() -> int:\n            return 1\nelse:\n    def g() -> int:\n        return 2\n\n\ndef f(n: int) -> int:\n    return n\n", "the function g, which the branch not taken leaves unbound,")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    def g() -> int:\n        return 0\n    if sys.maxsize > 5:\n        def g() -> int:\n            return 1\n    else:\n        def g() -> int:\n            return 3\nelse:\n    def g() -> int:\n        return 2\n\n\ndef f(n: int) -> int:\n    return n\n", "module-level if whose branch defines g twice")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    if sys.maxsize > 5:\n        import zz_deep\n\n\ndef f(n: int) -> int:\n    return n\n", "statement 'module-level if with import zz_deep")]
  [TestCase("A = 1\nA += 1\nimport sys\n\nif sys.platform == 'win32':\n    A = 3\n\n\ndef f(n: int) -> int:\n    return n\n", "whose name a module-level if assigns again")]
  [TestCase("A = B = 1\nimport sys\n\nif sys.platform == 'win32':\n    A = 3\n\n\ndef f(n: int) -> int:\n    return n\n", "whose name a module-level if assigns again")]
  [TestCase("A, B = 1, 2\nimport sys\n\nif sys.platform == 'win32':\n    A = 3\n\n\ndef f(n: int) -> int:\n    return n\n", "whose name a module-level if assigns again")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
