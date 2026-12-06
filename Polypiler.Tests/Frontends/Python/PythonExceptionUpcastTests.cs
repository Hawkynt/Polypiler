using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #2116: an exception where one of a base exception class is held - a parameter, a result, a name
/// joined from two classes - as a plain class is (#1933). Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonExceptionUpcastTests {

  private const string Classes = "class MyErr(ValueError):\n    pass\n\n\nclass MyOs(OSError):\n    pass\n\n\n";

  private static string Passed(string raised, string @base)
    => Classes + $"def describe(e: {@base}) -> str:\n    return str(e)\n\n\ndef f(n: int) -> str:\n    try:\n        raise {raised}('x')\n    except {raised} as e:\n        return describe(e)\n";

  private const string OsErrorPassedUp = "def keep(e: OSError) -> bool:\n    return isinstance(e, FileNotFoundError)\n\n\ndef f(n: int) -> str:\n    try:\n        open('/polypiler-missing-2116')\n    except FileNotFoundError as e:\n        return str(keep(e))\n    return 'none'\n";

  private static readonly (string Name, string Source, string Expected)[] Cases = [
    ("UserToItsBuiltinBase", Passed("MyErr", "ValueError"), "String x"),
    ("BuiltinToException", Passed("ValueError", "Exception"), "String x"),
    ("TwoLevelsUp", Passed("MyErr", "Exception"), "String x"),
    ("OsSubclassToOSError", OsErrorPassedUp, "String True"),
    ("OSErrorToException", Passed("OSError", "Exception"), "String x"),
    ("UserOsSubclassToOSError", Passed("MyOs", "OSError"), "String x"),
    ("TheSameClass", Passed("ValueError", "ValueError"), "String x"),
    ("JoinedToTheNearestBase", Classes + "def pick(n: int) -> ValueError:\n    e = MyErr('a') if n > 0 else ValueError('b')\n    return e\n\n\ndef f(n: int) -> str:\n    return str(pick(n)) + str(pick(0)) + str(isinstance(pick(n), MyErr))\n", "String abTrue"),
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Source, item.Expected).SetName($"{method}({item.Name})"));

  // The interpreter runs the open of a file on a host: AnOsErrorPassedUp_KeepsItsKind gives it one.
  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython)).Where(data => !data.TestName!.Contains("(OsSubclassToOSError)", System.StringComparison.Ordinal));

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
    var work = Directory.CreateTempSubdirectory("polypiler-upcast-").FullName;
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

  /// <summary>An OS error passed up keeps its kind: <c>isinstance</c> of its subclass stays true in the function that takes an <c>OSError</c>.</summary>
  [Test]
  public void AnOsErrorPassedUp_KeepsItsKind() {
    var host = new FixedHost([], new Dictionary<string, string>());
    var instance = IrInterpreter.InstantiateHosted(PythonSnippet.Module(OsErrorPassedUp), host);
    Assert.That((string)instance.Call("f", new System.Numerics.BigInteger(1))!, Is.EqualTo("True"));
  }

  /// <summary>An unrelated exception class, and a base where a class below it is held, stay refused.</summary>
  [TestCase("def describe(e: KeyError) -> str:\n    return str(e)\n\n\ndef f(n: int) -> str:\n    try:\n        raise ValueError('x')\n    except ValueError as e:\n        return describe(e)\n")]
  [TestCase("def describe(e: ValueError) -> str:\n    return str(e)\n\n\ndef f(n: int) -> str:\n    try:\n        raise ValueError('x')\n    except Exception as e:\n        return describe(e)\n")]
  [TestCase("class A:\n    pass\n\n\ndef describe(e: ValueError) -> str:\n    return str(e)\n\n\ndef f(n: int) -> str:\n    return describe(A())\n")]
  public void BeyondTheSubset_IsRefused(string source)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains("PLY1803").And.Some.Contains("describe(").And.None.Contains("PLY0001"));

}
