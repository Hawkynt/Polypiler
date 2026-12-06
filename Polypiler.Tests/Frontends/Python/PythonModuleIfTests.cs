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
/// #2039: a module-level if: a constant condition (False, True, typing.TYPE_CHECKING, __debug__, not of one) keeps the branch CPython runs and drops the other, which is never imported or defined. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonModuleIfTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("TypeChecking_DropsItsImports", "from typing import TYPE_CHECKING\n\nif TYPE_CHECKING:\n    import zz_not_installed\n    from zz_not_installed import Thing\n\n\ndef f(n: int) -> int:\n    return n * 2\n", 4L, "int 8"),
  ("False_TakesTheElse", "if False:\n    def g(n: int) -> int:\n        return eval('n')\nelse:\n    def g(n: int) -> int:\n        return n + 1\n\n\ndef f(n: int) -> int:\n    return g(n) * 10\n", 2L, "int 30"),
  ("True_KeepsItsValues", "if True:\n    K = 3\n    NAME: str = 'k'\n\n\ndef f(n: int) -> str:\n    return NAME * (K + n)\n", 1L, "String kkkk"),
  ("NotOfTypingModuleAttribute", "import typing\n\nif not typing.TYPE_CHECKING:\n    def g(n: int) -> int:\n        return n - 1\n\n\ndef f(n: int) -> int:\n    return g(n) + g(g(n))\n", 5L, "int 7"),
  ("Debug_IsTrue", "if __debug__:\n    LIMIT = 10\nelse:\n    LIMIT = 20\n\n\ndef f(n: int) -> int:\n    return min(n, LIMIT)\n", 12L, "int 10"),
  ("ElifChainAndNested", "if False:\n    X = 1\nelif 0:\n    X = 2\nelif True:\n    X = 3\n    if not False:\n        Y = 4\nelse:\n    X = 5\n\n\ndef f(n: int) -> int:\n    return X * 10 + Y + n\n", 1L, "int 35"),
  ("OnlyPass", "if False:\n    pass\n\nif True:\n    pass\n\n\ndef f(n: int) -> int:\n    return n\n", 7L, "int 7")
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
    var work = Directory.CreateTempSubdirectory("polypiler-module-if-").FullName;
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

  /// <summary>What the branch CPython runs holds is checked as module-level code is: a redefinition and an import that is missing are refused.</summary>
  [TestCase("if True:\n    def g(n: int) -> int:\n        return n\n\n\ndef g(n: int) -> int:\n    return n + 1\n\n\ndef f(n: int) -> int:\n    return g(n)\n", "'redefinition of g' is not supported")]
  [TestCase("from typing import TYPE_CHECKING\n\nif not TYPE_CHECKING:\n    import zz_not_installed\n\n\ndef f(n: int) -> int:\n    return n\n", "zz_not_installed")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
