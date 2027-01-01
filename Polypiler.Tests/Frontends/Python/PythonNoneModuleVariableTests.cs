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
/// #2011: a module variable that starts as None and that functions assign later is an optional of what they assign, or a variant where they assign several types. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonNoneModuleVariableTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("AnIntLaterNotYet", "cache = None\n\n\ndef f(n: int) -> str:\n    global cache\n    if n > 2:\n        cache = n\n    return repr(cache)\n", 1L, "String None"),
  ("AnIntLater", "cache = None\n\n\ndef f(n: int) -> str:\n    global cache\n    if n > 2:\n        cache = n\n    return repr(cache)\n", 3L, "String 3"),
  ("AnObjectLaterNotYet", "class Box:\n    def __init__(self, v: int):\n        self.v = v\n\n\nbox = None\n\n\ndef f(n: int) -> str:\n    global box\n    if n > 2:\n        box = Box(n)\n    if box is None:\n        return 'empty'\n    return str(box.v)\n", 0L, "String empty"),
  ("AnObjectLater", "class Box:\n    def __init__(self, v: int):\n        self.v = v\n\n\nbox = None\n\n\ndef f(n: int) -> str:\n    global box\n    if n > 2:\n        box = Box(n)\n    if box is None:\n        return 'empty'\n    return str(box.v)\n", 5L, "String 5"),
  ("SeveralTypesLaterNone", "last = None\n\n\ndef f(n: int) -> str:\n    global last\n    if n > 2:\n        last = n\n    elif n > 0:\n        last = 'small'\n    return repr(last)\n", 0L, "String None"),
  ("SeveralTypesLaterStr", "last = None\n\n\ndef f(n: int) -> str:\n    global last\n    if n > 2:\n        last = n\n    elif n > 0:\n        last = 'small'\n    return repr(last)\n", 1L, "String 'small'"),
  ("SeveralTypesLaterInt", "last = None\n\n\ndef f(n: int) -> str:\n    global last\n    if n > 2:\n        last = n\n    elif n > 0:\n        last = 'small'\n    return repr(last)\n", 4L, "String 4"),
  ("ResetToNone", "value = None\n\n\ndef f(n: int) -> str:\n    global value\n    value = n\n    shown = repr(value)\n    if n > 2:\n        value = None\n    return shown + ' ' + repr(value)\n", 3L, "String 3 None"),
  ("KeptAfterAssignment", "value = None\n\n\ndef f(n: int) -> str:\n    global value\n    value = n\n    shown = repr(value)\n    if n > 2:\n        value = None\n    return shown + ' ' + repr(value)\n", 1L, "String 1 1"),
  ("LazyInitialisationComputedOnce", "calls = 0\n_instance = None\n\n\ndef compute() -> int:\n    global calls\n    calls += 1\n    return 42\n\n\ndef get() -> int:\n    global _instance\n    if _instance is None:\n        _instance = compute()\n    return _instance\n\n\ndef f(n: int) -> str:\n    total = 0\n    for _ in range(n):\n        total += get()\n    return str(total) + ' ' + str(calls)\n", 3L, "String 126 1"),
  ("LazyInitialisationNeverAsked", "calls = 0\n_instance = None\n\n\ndef compute() -> int:\n    global calls\n    calls += 1\n    return 42\n\n\ndef get() -> int:\n    global _instance\n    if _instance is None:\n        _instance = compute()\n    return _instance\n\n\ndef f(n: int) -> str:\n    total = 0\n    for _ in range(n):\n        total += get()\n    return str(total) + ' ' + str(calls)\n", 0L, "String 0 0"),
  ("OnlyEverNone", "flag = None\n\n\ndef f(n: int) -> str:\n    global flag\n    if n > 2:\n        flag = None\n    return repr(flag) + ' ' + str(flag is None)\n", 3L, "String None True"),
  ("AStrLaterNotYet", "name = None\n\n\ndef f(n: int) -> str:\n    global name\n    if n > 2:\n        name = 'big'\n    return f'{name!r} {name}'\n", 1L, "String None None"),
  ("AStrLater", "name = None\n\n\ndef f(n: int) -> str:\n    global name\n    if n > 2:\n        name = 'big'\n    return f'{name!r} {name}'\n", 3L, "String 'big' big"),
  ("AFloatAndABoolLaterNotYet", "ratio = None\nready = None\n\n\ndef f(n: int) -> str:\n    global ratio, ready\n    if n > 2:\n        ratio = n / 4\n        ready = n > 3\n    return repr(ratio) + ' ' + repr(ready)\n", 1L, "String None None"),
  ("AFloatAndABoolLater", "ratio = None\nready = None\n\n\ndef f(n: int) -> str:\n    global ratio, ready\n    if n > 2:\n        ratio = n / 4\n        ready = n > 3\n    return repr(ratio) + ' ' + repr(ready)\n", 5L, "String 1.25 True")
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
    var work = Directory.CreateTempSubdirectory("polypiler-none-global-").FullName;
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

  /// <summary>The repr of an object or None is refused, as the repr of the object is.</summary>
  [TestCase("class Box:\n    def __init__(self, v: int):\n        self.v = v\n\n\nbox = None\n\n\ndef f(n: int) -> str:\n    global box\n    if n > 2:\n        box = Box(n)\n    if box is None:\n        return 'empty'\n    return repr(box)\n", "repr() of a value of the type Box | None")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
