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
/// #2076: <c>del</c> of names at module level, where nothing reads them afterwards: a helper, a class, an
/// import or a variable the module deletes once it is built. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonModuleDelTests {

  private const string Helper = "def _helper() -> int:\n    return 2\n\n\nK = _helper() * 3\ndel _helper\n\n\ndef f(n: int) -> int:\n    return K + n\n";

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("AHelperDeletedAfterItMadeAConstant", Helper, 1L, "int 7"),
  ("AnImportDeletedAfterUse", "import math\n\nR = math.isqrt(16)\ndel math\n\n\ndef f(n: int) -> int:\n    return R * n\n", 3L, "int 12"),
  ("SeveralNamesInOneDel", "def _a() -> int:\n    return 1\n\n\ndef _b() -> int:\n    return 2\n\n\nS = _a() + _b()\ndel _a, _b\n\n\ndef f(n: int) -> int:\n    return S * 10 + n\n", 4L, "int 34"),
  ("ANameBoundAgainAfterItsDel", "X = 1\ndel X\nX = 5\n\n\ndef f(n: int) -> int:\n    return X + n\n", 2L, "int 7"),
  ("ARecursiveHelperDeleted", "def _fact(n: int) -> int:\n    return 1 if n <= 1 else n * _fact(n - 1)\n\n\nK = _fact(5)\ndel _fact\n\n\ndef f(n: int) -> int:\n    return K + n\n", 1L, "int 121"),
  ("AClassWhoseMethodNamesItDeleted", "class _C:\n    k = 3\n\n    def m(self) -> int:\n        return _C.k * 2\n\n\nK = _C().m()\ndel _C\n\n\ndef f(n: int) -> int:\n    return K + n\n", 1L, "int 7"),
  ("AClassDeletedAfterUse", "class _C:\n    def __init__(self) -> None:\n        self.v = 7\n\n\nK = _C().v\ndel _C\n\n\ndef f(n: int) -> int:\n    return K - n\n", 2L, "int 5")
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Source, item.Argument, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheEmittedJavaScript_OnNode_RunsAsCPython));

  /// <summary>The modules beside the snippet, as name and source pairs.</summary>
  private static PythonImportOptions Options(params string[] modules) {
    var sources = Enumerable.Range(0, modules.Length / 2).ToDictionary(index => modules[2 * index], index => modules[2 * index + 1]);
    return new PythonImportOptions { Modules = name => sources.TryGetValue(name, out var source) ? (name + ".py", source) : null };
  }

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
    var work = Directory.CreateTempSubdirectory("polypiler-module-del-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "snippet" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./snippet{profile.Extension}\");\nconsole.log(String(m.f({argument}n)));\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      Assert.That("int " + output.TrimEnd('\n', '\r'), Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>A deleted name is no export: the public function that made the constant stays, the helper does not.</summary>
  [Test]
  public void ADeletedFunction_IsNoExport() {
    var module = PythonSnippet.Module("def helper() -> int:\n    return 2\n\n\nK = helper()\ndel helper\n\n\ndef f(n: int) -> int:\n    return K + n\n");
    Assert.That(module.Functions.Where(function => function.IsPublic).Select(function => function.Name), Has.Member("f").And.No.Member("helper"));
  }

  /// <summary>A module of the import that deletes its helper, imported by the snippet.</summary>
  [Test]
  public void AModuleOfTheImport_DeletesItsHelper()
    => Assert.That(PythonOutcome.Interpreted(PythonSnippet.Module("from tables import TABLE\n\n\ndef f(n: int) -> int:\n    return TABLE + n\n", Options("tables", "def _make() -> int:\n    return 40\n\n\nTABLE = _make() + 1\ndel _make\n")), new PythonCall("f", [1L])), Is.EqualTo("int 42"));

  /// <summary>
  /// What CPython raises once the del has run - a NameError, an AttributeError or an ImportError -
  /// and what the subset leaves out stays refused, each by name.
  /// </summary>
  [TestCase("def _g() -> int:\n    return 1\n\n\nK = _g()\ndel _g\n\n\ndef f(n: int) -> int:\n    return _g() + n\n", "which f reads after it")]
  [TestCase("def _g() -> int:\n    return 1\n\n\ndel _g\nK = _g()\n\n\ndef f(n: int) -> int:\n    return K\n", "which the module reads after it")]
  [TestCase("X = 1\ndel X\nX = X + 1\n\n\ndef f(n: int) -> int:\n    return X\n", "which the module reads after it")]
  [TestCase("del _x\n\n\ndef f(n: int) -> int:\n    return n\n", "'module-level del _x', where _x is not bound,")]
  [TestCase("X = 1\ndel X\ndel X\n\n\ndef f(n: int) -> int:\n    return n\n", "'module-level del X', where X is not bound,")]
  [TestCase("X = 1\n\n\ndef f(n: int) -> int:\n    global X\n    X = n\n    return X\n\n\ndel X\n", "which f declares global")]
  [TestCase("__all__ = ['g', 'f']\n\n\ndef g() -> int:\n    return 1\n\n\ndel g\n\n\ndef f(n: int) -> int:\n    return n\n", "which __all__ names")]
  [TestCase("X = [1, 2]\ndel X[0]\n\n\ndef f(n: int) -> int:\n    return n\n", "'module-level del X[0]' is not supported")]
  [TestCase("def g() -> int:\n    return 1\n\n\nK = g()\ndel g\n\n\ndef g() -> int:\n    return 2\n\n\ndef f(n: int) -> int:\n    return g()\n", "'redefinition of g' is not supported")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

  /// <summary>Another module of the import that reads the deleted name, by <c>from m import</c> or by attribute, is refused as CPython's ImportError and AttributeError.</summary>
  [TestCase("from tables import _make\n\n\ndef f(n: int) -> int:\n    return _make() + n\n")]
  [TestCase("import tables\n\n\ndef f(n: int) -> int:\n    return tables._make() + n\n")]
  public void AnImporterThatReadsTheDeletedName_IsRefused(string source)
    => Assert.That(PythonSnippet.Refusals(source, Options("tables", "def _make() -> int:\n    return 40\n\n\nTABLE = _make() + 1\ndel _make\n")),
      Has.Some.Contains("which another module of the import reads").And.None.Contains("PLY0001"));

}
