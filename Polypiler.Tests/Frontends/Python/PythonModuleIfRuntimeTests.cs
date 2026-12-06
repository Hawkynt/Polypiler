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
  ("ValuesChosenByThePlatform", "import sys\n\nif sys.platform in ('linux', 'win32', 'darwin'):\n    LIMIT = 10\n    NAME: str = 'desk'\nelse:\n    LIMIT = 2\n    NAME = 'tiny'\n\n\ndef f(n: int) -> str:\n    return NAME + str(min(n, LIMIT))\n", 12L, "String desk10"),
  ("ByAValueOfTheModule", "def pick() -> int:\n    return 3\n\n\nMODE = pick()\n\nif MODE > 2:\n    def scale(n: int) -> int:\n        return n * MODE\nelse:\n    def scale(n: int) -> int:\n        return n\n\n\ndef f(n: int) -> int:\n    return scale(n) + scale(1)\n", 2L, "int 9"),
  ("ElifChain_FunctionsAndValues", "def level() -> int:\n    return 2\n\n\nL = level()\n\nif L == 1:\n    def name() -> str:\n        return 'one'\n    K = 1\nelif L == 2:\n    def name() -> str:\n        return 'two'\n    K = 20\nelse:\n    def name() -> str:\n        return 'many'\n    K = 300\n\n\ndef f(n: int) -> str:\n    return name() + str(K + n)\n", 5L, "String two25"),
  ("WithoutElse_TheEarlierValueStays", "import sys\n\nWIDTH = 4\n\nif sys.platform == 'emscripten':\n    WIDTH = 1\n\n\ndef f(n: int) -> int:\n    return WIDTH * n\n", 3L, "int 12"),
  ("CalledFromMethods", "import sys\n\nif sys.platform != 'emscripten':\n    def norm(s: str) -> str:\n        return s.strip().lower()\nelse:\n    def norm(s: str) -> str:\n        return s\n\n\nclass Box:\n    def __init__(self, s: str) -> None:\n        self.s = norm(s)\n\n    def size(self) -> int:\n        return len(norm(self.s))\n\n\ndef f(n: int) -> int:\n    return Box('  AbC ' * n).size()\n", 2L, "int 9")
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Source, item.Argument, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheEmittedJavaScript_OnNode_RunsAsCPython));

  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_RunsAsCPython(string source, long argument, string expected)
    => Assert.That(PythonSnippet.Run(source, "f", argument), Is.EqualTo(expected));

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

  /// <summary>A branch that imports or defines a class, a name only some branch binds are refused by name.</summary>
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    import zz_windows_only\n\n\ndef f(n: int) -> int:\n    return n\n", "statement 'module-level if with import zz_windows_only")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    class W:\n        pass\n\n\ndef f(n: int) -> int:\n    return n\n", "statement 'module-level if with class W")]
  [TestCase("import sys\n\nif sys.platform == 'win32':\n    X = 1\n\n\ndef f(n: int) -> int:\n    return X + n\n", "the module variable X, which the branch not taken leaves unbound,")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
