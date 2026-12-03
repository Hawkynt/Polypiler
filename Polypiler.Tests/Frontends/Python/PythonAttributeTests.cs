using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// Attributes that hold a <c>str</c> or a <c>list</c> (#1759): a list stored is the list given, shared
/// as CPython shares it, and a dataclass compares such fields by value. Every value is the one
/// CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonAttributeTests {

  private const string PlainStr = "class C:\n    def __init__(self, s: str) -> None:\n        self.s = s\n\n    def grow(self) -> None:\n        self.s += \"b\"\n\n\n"
    + "def f(n: int) -> str:\n    c = C(\"a\" * n)\n    c.grow()\n    return c.s\n";

  private const string SharedList = "class Log:\n    def __init__(self, items: list[str]) -> None:\n        self.items = items\n\n    def add(self, text: str) -> None:\n        self.items.append(text)\n\n\n"
    + "def f(n: int) -> int:\n    log: list[str] = []\n    a = Log(log)\n    b = Log(log)\n    a.add(\"x\")\n    b.add(str(n))\n    return len(log) * 10 + len(a.items)\n";

  private const string OwnList = "class Bag:\n    def __init__(self) -> None:\n        self.items: list[int] = []\n\n    def put(self, n: int) -> None:\n        self.items.append(n)\n\n\n"
    + "def f(n: int) -> int:\n    a = Bag()\n    b = a\n    b.put(n)\n    a.put(1)\n    c = Bag()\n    return sum(a.items) * 10 + len(c.items)\n";

  private const string DataStr = "from dataclasses import dataclass\n\n\n@dataclass\nclass P:\n    name: str\n    n: int\n\n\n"
    + "def f(n: int) -> bool:\n    return P(\"a\" + str(n), 1) == P(\"a1\", 1)\n";

  private const string DataList = "from dataclasses import dataclass\n\n\n@dataclass\nclass P:\n    values: list[int]\n\n\n"
    + "def f(n: int) -> bool:\n    return P([1, n]) == P([1, 1])\n";

  private static readonly object[] _cases = [
    new object[] { PlainStr, 1L, "str 'ab'" },
    new object[] { PlainStr, 2L, "str 'aab'" },
    new object[] { SharedList, 1L, "int 22" },
    new object[] { SharedList, 2L, "int 22" },
    new object[] { OwnList, 1L, "int 20" },
    new object[] { OwnList, 2L, "int 30" },
    new object[] { DataStr, 1L, "bool True" },
    new object[] { DataStr, 2L, "bool False" },
    new object[] { DataList, 1L, "bool True" },
    new object[] { DataList, 2L, "bool False" }
  ];

  [TestCaseSource(nameof(_cases))]
  public void TheImport_DoesWhatCPythonDid(string source, long n, string expected)
    => Assert.That(PythonOutcome.Interpreted(PythonSnippet.Module(source), new PythonCall("f", [n]), PythonOutcome.ShowPython), Is.EqualTo(expected));

  [TestCaseSource(nameof(_cases)), Category("Slow")]
  public void TheEmittedCSharp_DoesWhatCPythonDid(string source, long n, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(source)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [n]), PythonOutcome.ShowPython), Is.EqualTo(expected));
  }

  [TestCase("class C:\n    def __init__(self, n: int) -> None:\n        self.t = (n, \"a\")\n\n\ndef f(n: int) -> int:\n    return C(n).t[0]\n", "tuple[int, str]")]
  [TestCase("class C:\n    def __init__(self, n: int) -> None:\n        self.s = None\n\n    def name(self) -> None:\n        self.s = \"a\"\n\n\ndef f(n: int) -> int:\n    return n\n", "None | bool | int | float | str")]
  public void OtherAttributes_AreStillRefused(string source, string type)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains($"error PLY1840: 'the attribute {(type.StartsWith("None", System.StringComparison.Ordinal) ? "s" : "t")} of C of the type {type}' is outside the first Python subset"));

}
