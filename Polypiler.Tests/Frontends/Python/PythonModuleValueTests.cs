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
/// #2028: a module variable whose value calls a function or a class of the module is given that value where the module is imported, in source order, and every function reads it. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonModuleValueTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("AnIntOfAFunction", "def days(y: int) -> int:\n    return y * 365 + y // 4\n\n\nD = days(4)\n\n\ndef f(n: int) -> int:\n    return D + n\n", 3L, "int 1464"),
  ("AnObjectOfAClass_SharedByEveryCall", "class Box:\n    def __init__(self, v: int):\n        self.v = v\n\n\nB = Box(3)\n\n\ndef bump(n: int) -> int:\n    B.v += n\n    return B.v\n\n\ndef f(n: int) -> int:\n    a = bump(n)\n    return a * 100 + bump(n + 1)\n", 2L, "int 508"),
  ("AStrOfACallWithKeywords", "def label(name: str, times: int = 1) -> str:\n    return name * times\n\n\nL = label('ab', times=3)\n\n\ndef f(n: int) -> str:\n    return L[:n]\n", 4L, "String abab"),
  ("AValueReadByLaterValues_AndAnnotated", "def base() -> int:\n    return 7\n\n\nA = base()\nB = A * 2 + 1\nC: int = A + B\n\n\ndef f(n: int) -> int:\n    return A + B + C + n\n", 1L, "int 45"),
  ("AListAMutationOfWhichEveryCallSees", "def make(k: int) -> list[int]:\n    made: list[int] = []\n    for i in range(k):\n        made.append(i * i)\n    return made\n\n\nSQUARES = make(5)\n\n\ndef f(n: int) -> int:\n    SQUARES.append(n)\n    return sum(SQUARES)\n", 3L, "int 33"),
  ("AFloat", "def ratio(a: float, b: float) -> float:\n    return a * 0.5 - b * 0.25\n\n\nR = ratio(1.0, 1.0)\n\n\ndef f(n: int) -> int:\n    return n if R < 0.5 else n * 10\n", 3L, "int 3"),
  ("ANameAssignedTwice", "def one() -> int:\n    return 1\n\n\ndef two(x: int) -> int:\n    return x + 2\n\n\nX = one()\nX = two(X)\n\n\ndef f(n: int) -> int:\n    return X * n\n", 5L, "int 15"),
  ("ReadByAMethod", "class Counter:\n    def __init__(self) -> None:\n        self.count = 0\n\n    def tick(self) -> int:\n        self.count += 1\n        return self.count\n\n\nSHARED = Counter()\n\n\nclass User:\n    def __init__(self, k: int):\n        self.k = k\n\n    def go(self) -> int:\n        return SHARED.tick() + self.k\n\n\ndef f(n: int) -> int:\n    return User(n).go() * 10 + User(n).go()\n", 2L, "int 34"),
  ("ACallThatReadsAnEarlierValue", "def first() -> int:\n    return 5\n\n\nP = first()\n\n\ndef second() -> int:\n    return P * 3\n\n\nQ = second()\n\n\ndef f(n: int) -> int:\n    return P + Q + n\n", 1L, "int 21"),
  ("BesideADefaultThatCallsCode", "def g() -> int:\n    return 4\n\n\nV = g()\n\n\ndef h(n: int, d: int = g()) -> int:\n    return n + d + V\n\n\ndef f(n: int) -> int:\n    return h(n)\n", 1L, "int 9"),
  ("AConstantAssignedAfterTheCall", "def g() -> int:\n    return 4\n\n\nX = g()\nY = X + 1\nX = 9\n\n\ndef f(n: int) -> int:\n    return X * 10 + Y + n\n", 1L, "int 96")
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
    var work = Directory.CreateTempSubdirectory("polypiler-module-value-").FullName;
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

  /// <summary>A module variable whose value raises at import, whose code reads a variable it cannot yet see or writes one, that a constant reassigned later would change, that is a tuple, or that a tuple target unpacks is refused by name.</summary>
  [TestCase("def g() -> int:\n    return 1 // 0\n\n\nX = g()\n\n\ndef f(n: int) -> int:\n    return X + n\n", "statement 'the module variable X, which raises ZeroDivisionError when the module is imported,'")]
  [TestCase("calls = 0\n\n\ndef g() -> int:\n    global calls\n    calls += 1\n    return calls\n\n\nX = g()\n\n\ndef f(n: int) -> int:\n    return X + n\n", "statement 'the module variable X, which calls code that reads or writes a variable of the module")]
  [TestCase("def g() -> int:\n    return Y + 1\n\n\ndef h() -> int:\n    return 3\n\n\nX = g()\nY = h()\n\n\ndef f(n: int) -> int:\n    return X + n\n", "statement 'the module variable X, which calls code that reads or writes a variable of the module")]
  [TestCase("K = 1\n\n\ndef g() -> int:\n    return K\n\n\nX = g()\nK = 2\n\n\ndef f(n: int) -> int:\n    return X + K + n\n", "statement 'module-level X = g(), after which the module assigns K again,'")]
  [TestCase("def g() -> tuple[int, int]:\n    return (1, 2)\n\n\nX = g()\n\n\ndef f(n: int) -> int:\n    return X[0] + n\n", "statement 'the module variable X of the type tuple[int, int], which calls code of the module,'")]
  [TestCase("def g() -> int:\n    return 1\n\n\nX, Y = g(), g()\n\n\ndef f(n: int) -> int:\n    return X + n\n", "statement 'module-level call of g, which runs code of the module when it is imported,'")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
