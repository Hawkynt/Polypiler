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
/// #1899: a local alias of a bound method, a built-in or a function of the module - <c>append = out.append</c>,
/// <c>_len = len</c> - that is only ever called. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonFunctionAliasTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("ListAppend", "def f(n: int) -> int:\n    out: list[int] = []\n    append = out.append\n    for i in range(n):\n        append(i * i)\n    return sum(out)\n", 4L, "int 14"),
  ("ReceiverKept", "def f(n: int) -> int:\n    a = [1]\n    push = a.append\n    a = [5, 6]\n    push(n)\n    return len(a) * 10\n", 2L, "int 20"),
  ("ReceiverKeptAndSeen", "def f(n: int) -> int:\n    a = [1]\n    b = a\n    push = a.append\n    a = [5, 6]\n    push(n)\n    return len(b) * 100 + b[-1]\n", 7L, "int 207"),
  ("ParameterReceiver", "def fill(out: list[int], n: int) -> None:\n    add = out.append\n    for i in range(n):\n        add(i)\n\ndef f(n: int) -> int:\n    xs: list[int] = []\n    fill(xs, n)\n    return len(xs) * 100 + sum(xs)\n", 5L, "int 510"),
  ("SeveralMethods", "def f(n: int) -> int:\n    out: list[int] = []\n    push = out.append\n    pop = out.pop\n    push(n)\n    push(n + 1)\n    top = pop()\n    return top * 10 + len(out)\n", 3L, "int 41"),
  ("DictGet", "def f(n: int) -> int:\n    d = {1: 10, 2: 20}\n    get = d.get\n    return get(n, -1) + get(2, 0)\n", 1L, "int 30"),
  ("SetAdd", "def f(n: int) -> int:\n    seen: set[int] = set()\n    add = seen.add\n    for i in range(n):\n        add(i % 3)\n    return len(seen)\n", 7L, "int 3"),
  ("StrJoin", "def f(n: int) -> str:\n    join = ', '.join\n    return join([str(i) for i in range(n)])\n", 3L, "String 0, 1, 2"),
  ("Builtin", "def f(n: int) -> int:\n    _len = len\n    return _len([1] * n) + _len('ab')\n", 4L, "int 6"),
  ("ModuleFunction", "def square(x: int) -> int:\n    return x * x\n\ndef f(n: int) -> int:\n    sq = square\n    return sq(n) + sq(2)\n", 3L, "int 13"),
  ("InLoopBody", "def f(n: int) -> int:\n    total = 0\n    for i in range(n):\n        parts: list[int] = []\n        put = parts.append\n        put(i)\n        put(i)\n        total += len(parts)\n    return total\n", 3L, "int 6"),
  ("ObjectMethod", "class Box:\n    def __init__(self) -> None:\n        self.items: list[int] = []\n\n    def add(self, v: int) -> None:\n        self.items.append(v)\n\ndef f(n: int) -> int:\n    b = Box()\n    add = b.add\n    for i in range(n):\n        add(i)\n    return sum(b.items)\n", 4L, "int 6"),
  ("AttributeReceiver", "class Box:\n    def __init__(self) -> None:\n        self.items: list[int] = []\n\n    def fill(self, n: int) -> None:\n        put = self.items.append\n        for i in range(n):\n            put(i * 2)\n\ndef f(n: int) -> int:\n    b = Box()\n    b.fill(n)\n    return sum(b.items)\n", 3L, "int 6"),
  ("InHandler", "def f(n: int) -> int:\n    out: list[int] = []\n    try:\n        if n > 2:\n            raise ValueError('v')\n    except ValueError:\n        put = out.append\n        put(n)\n        put(n)\n    return len(out)\n", 3L, "int 2"),
  ("InMatchCase", "def f(n: int) -> int:\n    out: list[int] = []\n    match n:\n        case 1:\n            put = out.append\n            put(10)\n        case _:\n            pass\n    return sum(out)\n", 1L, "int 10"),
  ("InComprehension", "def f(n: int) -> int:\n    sq = abs\n    return sum([sq(i - 2) for i in range(n)])\n", 5L, "int 6"),
  ("ClosureReceiverRebound", "def f(n: int) -> int:\n    items = [1]\n    old = items\n\n    def swap() -> None:\n        nonlocal items\n        items = [7, 8, 9]\n\n    def g() -> None:\n        add = items.append\n        swap()\n        add(n)\n\n    g()\n    return len(items) * 100 + len(old) * 10 + old[-1]\n", 4L, "int 324"),
  ("ParameterReceiverRebound", "def g(xs: list[int], n: int) -> int:\n    add = xs.append\n    xs = [0]\n    add(n)\n    return len(xs)\n\ndef f(n: int) -> int:\n    ys = [1, 2]\n    k = g(ys, n)\n    return k * 100 + len(ys) * 10 + ys[-1]\n", 5L, "int 135"),
  ("ModuleClassAndTypeReceivers", "import math\n\n\nclass Util:\n    @staticmethod\n    def twice(x: int) -> int:\n        return 2 * x\n\n\ndef f(n: int) -> str:\n    root = math.isqrt\n    twice = Util.twice\n    decode = int.from_bytes\n    return str(root(n * n + 1)) + ' ' + str(twice(n)) + ' ' + str(decode(bytes([1, n]), 'big'))\n", 5L, "String 5 10 261"),
  ("ReceiverSeenByNested", "def f(n: int) -> int:\n    out: list[int] = []\n    add = out.append\n    add(n)\n\n    def size() -> int:\n        return len(out)\n\n    return size() * 10 + out[0]\n", 6L, "int 16")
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
    var work = Directory.CreateTempSubdirectory("polypiler-alias-").FullName;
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

  /// <summary>An alias that is no mere call - returned, passed, assigned twice, read in a nested function, used before it is set - stays a function value, refused; so does a method of a receiver that may be None, which CPython reads where the alias is made.</summary>
  [TestCase("def f(n: int) -> int:\n    out: list[int] = []\n    put = out.append\n    g = put\n    return n\n")]
  [TestCase("def g(h: int) -> int:\n    return h\n\ndef f(n: int) -> int:\n    _len = len\n    return g(_len)\n")]
  [TestCase("def f(n: int) -> int:\n    out: list[int] = []\n    put = out.append\n    put = out.append\n    put(n)\n    return len(out)\n")]
  [TestCase("def f(n: int) -> int:\n    out: list[int] = []\n    put = out.append\n\n    def inner() -> None:\n        put(n)\n\n    inner()\n    return len(out)\n")]
  [TestCase("def f(n: int) -> int:\n    out: list[int] = []\n    if n > 0:\n        put = out.append\n    put(n)\n    return len(out)\n")]
  [TestCase("def f(n: int) -> int:\n    len = 3\n    _len = len\n    return _len([n])\n")]
  [TestCase("def f(n: int) -> int:\n    global put\n    out: list[int] = []\n    put = out.append\n    put(n)\n    return len(out)\n")]
  [TestCase("def f(n: int) -> int:\n    out: list[int] = []\n    put = out.append\n    try:\n        put(n)\n    except ValueError as put:\n        pass\n    return len(out)\n")]
  [TestCase("def f(n: int) -> int:\n    out: list[int] = []\n    put = out.append\n    g = lambda: put(n)\n    g()\n    return len(out)\n")]
  [TestCase("def f(n: int) -> int:\n    out: list[int] = []\n    put = out.append\n    put(n)\n\n    def put() -> None:\n        pass\n\n    return len(out)\n")]
  [TestCase("def f(n: int) -> int:\n    out: list[int] = []\n    put = out.append\n    put(n)\n    match n:\n        case put:\n            pass\n    return len(out)\n")]
  [TestCase("def f(n: int) -> int:\n    import math as put\n    sq = put.sqrt\n    return int(sq(n))\n")]
  [TestCase("def f(put: list[int]) -> int:\n    put = put.append\n    put(1)\n    return 0\n")]
  [TestCase("class A:\n    def show(self) -> int:\n        return 1\n\ndef g(n: int):\n    if n > 0:\n        return A()\n    return None\n\ndef f(n: int) -> int:\n    x = g(n)\n    show = x.show\n    print('between')\n    return show()\n")]
  [TestCase("def f(n: int) -> int:\n    xs: list[int] | None = [n] if n > 0 else None\n    put = xs.append\n    put(n)\n    return n\n")]
  public void AnAliasThatEscapes_IsRefused(string source)
    => Assert.That(PythonSnippet.Refusals(source), Is.Not.Empty);

}
