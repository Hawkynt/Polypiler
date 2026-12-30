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
/// #1927: <c>type(x)</c> where the static type answers it - the name of the class, an exact class test, the
/// text of the class and a new object of the receiver's class. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonTypeTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("NamesOfBuiltins", "def f(n: int) -> str:\n    return type(n).__name__ + type('a').__name__ + type(1.5).__name__ + type(n > 0).__name__ + type([n]).__name__ + type({n: 2}).__name__ + type((n, n)).__name__ + type(b'x').__name__ + type(bytearray(2)).__name__ + type({n}).__name__\n", 1L, "String intstrfloatboollistdicttuplebytesbytearrayset"),
  ("NameOfAClass", "class Box:\n    def __init__(self, v: int) -> None:\n        self.v = v\n\ndef f(n: int) -> str:\n    b = Box(n)\n    return type(b).__name__ + '/' + type(b).__qualname__\n", 1L, "String Box/Box"),
  ("NameInAHierarchy", "class A(Exception):\n    pass\n\nclass B(A):\n    pass\n\nclass C(B):\n    pass\n\nclass D(C):\n    pass\n\ndef throw(k: int) -> None:\n    if k == 0:\n        raise A()\n    if k == 1:\n        raise B()\n    raise C()\n\ndef f(n: int) -> str:\n    try:\n        throw(n)\n    except A as e:\n        return type(e).__name__ + type(e).__qualname__\n    return ''\n", 2L, "String CC"),
  ("ExactClassTest", "class A(Exception):\n    pass\n\nclass B(A):\n    pass\n\nclass C(B):\n    pass\n\nclass D(C):\n    pass\n\ndef throw(k: int) -> None:\n    if k == 0:\n        raise A()\n    if k == 1:\n        raise B()\n    raise C()\n\ndef f(n: int) -> int:\n    try:\n        throw(n)\n    except A as x:\n        return (type(x) is A) * 1 + (type(x) is not B) * 10 + (type(x) == C) * 100 + (type(x) != A) * 1000 + (type(x) in (B, C)) * 10000\n    return 0\n", 1L, "int 11000"),
  ("ExactClassTestOfEach", "class A(Exception):\n    pass\n\nclass B(A):\n    pass\n\nclass C(B):\n    pass\n\nclass D(C):\n    pass\n\ndef throw(k: int) -> None:\n    if k == 0:\n        raise A()\n    if k == 1:\n        raise B()\n    raise C()\n\ndef f(n: int) -> int:\n    total = 0\n    for k in [0, 1, 2, 1]:\n        try:\n            throw(k)\n        except A as x:\n            if type(x) is B:\n                total += n\n            if type(x) is A:\n                total += 100\n            if type(x) is int:\n                total += 1000\n            else:\n                total += 1\n            if type(x) is str:\n                total += 7\n    return total\n", 3L, "int 110"),
  ("BoolIsNoInt", "def f(n: int) -> int:\n    return (type(n > 0) is int) * 1 + (type(n) is int) * 10 + (type(n > 0) is bool) * 100 + (type(1.5) is not float) * 1000\n", 1L, "int 110"),
  ("InATuple", "def f(n: int) -> int:\n    return (type(n) in (int, float)) * 1 + (type('a') in (int, float)) * 10 + (type('a') not in (bytes, int)) * 100\n", 1L, "int 101"),
  ("TextOfABuiltin", "def f(n: int) -> str:\n    return f'{type(n)}' + str(type('a')) + format(type(1.5)) + repr(type([n]))\n", 1L, "String <class 'int'><class 'str'><class 'float'><class 'list'>"),
  ("TextOfAClass", "class A(Exception):\n    pass\n\nclass B(A):\n    pass\n\nclass C(B):\n    pass\n\nclass D(C):\n    pass\n\ndef throw(k: int) -> None:\n    if k == 0:\n        raise A()\n    if k == 1:\n        raise B()\n    raise C()\n\ndef f(n: int) -> str:\n    try:\n        throw(n)\n    except A as e:\n        return str(type(e)) + f'{type(e)!r}'\n    return ''\n", 1L, "String <class 'snippet.B'><class 'snippet.B'>"),
  ("NewOfTheReceiversClass", "class Point:\n    def __init__(self, x: int, y: int) -> None:\n        self.x = x\n        self.y = y\n\n    def moved(self, d: int) -> 'Point':\n        return type(self)(self.x + d, y=self.y)\n\ndef f(n: int) -> int:\n    p = Point(n, 2).moved(3)\n    return p.x * 10 + p.y\n", 4L, "int 72"),
  ("OperandEvaluated", "def bump(xs: list[int]) -> int:\n    xs.append(1)\n    return len(xs)\n\ndef f(n: int) -> int:\n    xs = [n]\n    name = type(bump(xs)).__name__\n    return len(xs) * 10 + len(name)\n", 7L, "int 23"),
  ("ExactTestOfAnExpression", "class A(Exception):\n    pass\n\nclass B(A):\n    pass\n\nclass C(B):\n    pass\n\nclass D(C):\n    pass\n\ndef make(n: int) -> A:\n    return A()\n\ndef f(n: int) -> int:\n    return (type(make(n)) is A) * 5\n", 0L, "int 5"),
  ("NameOfAnEnumMember", "from enum import Enum\n\nclass Color(Enum):\n    RED = 1\n    BLUE = 2\n\nclass Box:\n    def __init__(self, v: int) -> None:\n        self.v = v\n\ndef f(n: int) -> int:\n    boxed = type(Box(n)) is Color\n    return len(type(Color.BLUE).__name__) * 10 + (type(Color.RED) is Color) + boxed * 100\n", 1L, "int 51")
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
    var work = Directory.CreateTempSubdirectory("polypiler-type-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "alias" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./alias{profile.Extension}\");\nconsole.log(String(m.f({argument}n)));\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      var shown = (expected.StartsWith("String ", System.StringComparison.Ordinal) ? "String " : "int ") + output.TrimEnd('\n', '\r');
      Assert.That(shown, Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>The class held as a value, the three-argument form, other attributes of the class, a new object of a class with subclasses, and a class compared with a class stay refused.</summary>
  [TestCase("def f(n: int) -> int:\n    t = type(n)\n    return n\n")]
  [TestCase("def f(n: int) -> str:\n    return type('X', (), {}).__name__\n")]
  [TestCase("class A(Exception):\n    pass\n\nclass B(A):\n    pass\n\ndef f(n: int) -> int:\n    try:\n        raise B()\n    except A as e:\n        x = type(e)()\n    return n\n")]
  [TestCase("def f(n: int) -> str:\n    return type(n).__module__\n")]
  [TestCase("def f(n: int) -> int:\n    return type(n)(3)\n")]
  [TestCase("def f(n: int) -> int:\n    return n if type(n) is type(n + 1) else 0\n")]
  [TestCase("def f(n: int) -> int:\n    return (type(n) is int is int) * 1\n")]
  [TestCase("def f(n: int) -> int:\n    return (type(n) in int) * 1\n")]
  [TestCase("def f(n: int) -> int:\n    return (type(n) < int) * 1\n")]
  [TestCase("def f(n: int) -> str:\n    try:\n        raise ValueError('x')\n    except ValueError as e:\n        return type(e).__name__\n")]
  [TestCase("def gen(n: int):\n    yield n\n\ndef f(n: int) -> str:\n    return type(gen(n)).__name__\n")]
  [TestCase("def f(n: int) -> int:\n    return len(type(n))\n")]
  [TestCase("def make(n: int) -> int:\n    return n\n\ndef f(n: int) -> bool:\n    return n > 0 and type(make(n)).__name__ == 'int'\n")]
  [TestCase("def make(n: int) -> int:\n    return n\n\ndef f(n: int) -> int:\n    return make(n) + len(type(make(n)).__name__)\n")]
  public void ATypeBeyondTheSubset_IsRefused(string source)
    => Assert.That(PythonSnippet.Refusals(source), Is.Not.Empty.And.None.Contains("PLY0001"));

}
