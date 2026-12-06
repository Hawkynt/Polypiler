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
/// #1933: single inheritance of ordinary classes: methods every class may redefine, called by the class of the object; <c>super()</c> and <c>Base.m(self)</c>; <c>__init__</c> defined, inherited or chained; class attributes shadowed below; an object of a class where its base is expected; <c>isinstance</c> and <c>type()</c> in a hierarchy. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonInheritanceTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("OverridesSuperAndBaseCall", "class Shape:\n    def __init__(self, name: str) -> None:\n        self.name = name\n\n    def area(self) -> int:\n        return 0\n\n    def describe(self) -> str:\n        return self.name + ' ' + str(self.area())\n\n\nclass Square(Shape):\n    def __init__(self, side: int) -> None:\n        super().__init__('square')\n        self.side = side\n\n    def area(self) -> int:\n        return self.side * self.side\n\n\nclass Unit(Square):\n    def describe(self) -> str:\n        return 'unit ' + Shape.describe(self)\n\n\ndef f(n: int) -> str:\n    shapes: list[Shape] = [Shape('dot'), Square(2), Unit(n)]\n    last = shapes[2]\n    return '|'.join([s.describe() for s in shapes]) + '|' + str(isinstance(last, Square)) + str(type(last) is Square)\n", 1L, "String dot 0|square 4|unit square 1|TrueFalse"),
  ("ClassAttributeShadowed", "class Base:\n    kind = 'base'\n    size = 1\n\n    def describe(self) -> str:\n        return self.kind + str(self.size)\n\n\nclass Child(Base):\n    kind = 'child'\n\n\nclass Grandchild(Child):\n    size = 3\n\n\ndef f(n: int) -> str:\n    items: list[Base] = [Base(), Child(), Grandchild()]\n    return ','.join([item.describe() for item in items]) + '|' + Base.kind + Child.kind + Grandchild.kind + str(Grandchild.size * n)\n", 2L, "String base1,child1,child3|basechildchild6"),
  ("AttributeOfTheBaseInit", "class Base:\n    def __init__(self, n: int) -> None:\n        self.n = n\n        self.items: list[int] = []\n\n\nclass Child(Base):\n    def double(self) -> int:\n        self.items.append(self.n)\n        return self.n * 2 + len(self.items)\n\n\ndef f(n: int) -> int:\n    c = Child(n)\n    c.double()\n    return c.double() * 100 + c.n\n", 7L, "int 1607"),
  ("OverrideCalledFromTheBase", "class Base:\n    def run(self, k: int) -> int:\n        return self.step(k) * 10 + self.fixed()\n\n    def step(self, k: int) -> int:\n        return k\n\n    def fixed(self) -> int:\n        return 1\n\n\nclass Child(Base):\n    def step(self, k: int) -> int:\n        return k * k\n\n\ndef f(n: int) -> int:\n    return Base().run(n) * 1000 + Child().run(n)\n", 3L, "int 31091"),
  ("IsInstanceOnTheBase", "class Animal:\n    def __init__(self, legs: int) -> None:\n        self.legs = legs\n\n\nclass Dog(Animal):\n    def __init__(self) -> None:\n        super().__init__(4)\n\n\nclass Bird(Animal):\n    def __init__(self) -> None:\n        super().__init__(2)\n\n\nclass Puppy(Dog):\n    pass\n\n\ndef f(n: int) -> int:\n    zoo: list[Animal] = [Animal(n), Dog(), Bird(), Puppy()]\n    total = 0\n    for a in zoo:\n        total = total * 10 + isinstance(a, Animal) + 2 * isinstance(a, Dog) + 4 * isinstance(a, (Bird, Puppy))\n    return total * 100 + sum(a.legs for a in zoo)\n", 6L, "int 135716"),
  ("SuperInAnOverriddenMethod", "class A:\n    def name(self) -> str:\n        return 'A'\n\n    def tag(self) -> str:\n        return '<' + self.name() + '>'\n\n\nclass B(A):\n    def name(self) -> str:\n        return 'B' + super().name()\n\n\nclass C(B):\n    def name(self) -> str:\n        return 'C' + super().name()\n\n\ndef f(n: int) -> str:\n    objects: list[A] = [A(), B(), C()]\n    return ' '.join([o.name() for o in objects]) + ' ' + ''.join([o.tag() for o in objects]) * n\n", 1L, "String A BA CBA <A><BA><CBA>"),
  ("BaseMethodCalledExplicitly", "class A:\n    def name(self) -> str:\n        return 'A'\n\n    def tag(self) -> str:\n        return '<' + self.name() + '>'\n\n\nclass B(A):\n    def name(self) -> str:\n        return 'B' + super().name()\n\n\nclass C(B):\n    def name(self) -> str:\n        return 'C' + super().name()\n\n\nclass D(C):\n    def name(self) -> str:\n        return 'D' + C.name(self)\n\n\ndef f(n: int) -> str:\n    return D().name() + A.tag(D()) * n\n", 1L, "String DCBA<DCBA>"),
  ("VirtualCallInInit", "class Base:\n    def __init__(self, n: int) -> None:\n        self.n = n\n        self.label = self.make()\n\n    def make(self) -> str:\n        return 'base' + str(self.n)\n\n\nclass Child(Base):\n    def __init__(self, n: int) -> None:\n        super().__init__(n + 1)\n        self.extra = n\n\n    def make(self) -> str:\n        return 'child' + str(self.n)\n\n\ndef f(n: int) -> str:\n    return Base(n).label + ' ' + Child(n).label + ' ' + str(Child(n).extra)\n", 5L, "String base5 child6 5"),
  ("InitChainedLastOrNot", "class Base:\n    def __init__(self) -> None:\n        self.a = 1\n        self.b = 2\n\n\nclass Last(Base):\n    def __init__(self, b: int) -> None:\n        self.c = b\n        super().__init__()\n\n\nclass Own(Base):\n    def __init__(self) -> None:\n        self.a = 5\n        self.b = 6\n\n\nclass Inherited(Last):\n    pass\n\n\ndef f(n: int) -> int:\n    x = Last(n)\n    y = Own()\n    z = Inherited(n + 1)\n    return x.a * 100000 + x.b * 10000 + x.c * 1000 + y.a * 100 + y.b * 10 + z.c\n", 3L, "int 123564"),
  ("Upcasts", "class Node:\n    def value(self) -> int:\n        return 1\n\n\nclass Leaf(Node):\n    def __init__(self, v: int) -> None:\n        self.v = v\n\n    def value(self) -> int:\n        return self.v\n\n\nclass Holder:\n    def __init__(self, node: Node) -> None:\n        self.node = node\n\n\ndef twice(node: Node) -> int:\n    return node.value() * 2\n\n\ndef pick(n: int) -> Node:\n    if n > 3:\n        return Leaf(n)\n    return Node()\n\n\ndef f(n: int) -> int:\n    chosen = Leaf(n) if n % 2 == 1 else Node()\n    table: dict[str, Node] = {'a': Node(), 'b': Leaf(n * 3)}\n    h = Holder(Leaf(9))\n    return twice(Leaf(n)) * 10000 + pick(n).value() * 1000 + chosen.value() * 100 + table['b'].value() + h.node.value() * 10\n", 5L, "int 105605"),
  ("TypeOfAnObjectHeldAsItsBase", "class A:\n    def name(self) -> str:\n        return 'A'\n\n    def tag(self) -> str:\n        return '<' + self.name() + '>'\n\n\nclass B(A):\n    def name(self) -> str:\n        return 'B' + super().name()\n\n\nclass C(B):\n    def name(self) -> str:\n        return 'C' + super().name()\n\n\ndef f(n: int) -> str:\n    objects: list[A] = [A(), B(), C()]\n    names = [type(o).__name__ for o in objects]\n    return ''.join(names) + str(sum(1 for o in objects if type(o) is B)) + str(sum(1 for o in objects if isinstance(o, B)) * n)\n", 1L, "String ABC12"),
  ("ThreeLevels", "class L1:\n    def f(self) -> int:\n        return 1\n\n    def g(self) -> int:\n        return self.f() * 10\n\n\nclass L2(L1):\n    def f(self) -> int:\n        return 2\n\n    def h(self) -> int:\n        return self.g() + 5\n\n\nclass L3(L2):\n    def g(self) -> int:\n        return super().g() + self.f()\n\n\ndef f(n: int) -> int:\n    a: L1 = L1()\n    b: L1 = L2()\n    c: L1 = L3()\n    m: L2 = L3()\n    return a.g() * 1000000 + b.g() * 10000 + c.g() * 100 + m.h() + n\n", 0L, "int 10202227"),
  ("StaticAndPropertyInherited", "class Base:\n    def __init__(self, n: int) -> None:\n        self.n = n\n\n    @staticmethod\n    def twice(k: int) -> int:\n        return k * 2\n\n    @property\n    def size(self) -> int:\n        return self.n + 1\n\n\nclass Child(Base):\n    pass\n\n\ndef f(n: int) -> int:\n    c = Child(n)\n    return Child.twice(n) * 100 + c.size\n", 4L, "int 805"),
  ("OverrideWithoutHints", "class A:\n    def m(self, j, k: int) -> int:\n        return j + k\n\n\nclass B(A):\n    def m(self, j: int, k) -> int:\n        return j * k\n\n\ndef f(n: int) -> int:\n    items: list[A] = [A(), B()]\n    return sum([item.m(n, 3) for item in items])\n", 4L, "int 19"),
  ("ClassAttributeAdded", "class A:\n    size: int = 2\n\n    def total(self) -> int:\n        return self.size\n\n\nclass B(A):\n    extra = -1\n\n    def total(self) -> int:\n        return self.size + self.extra\n\n\ndef f(n: int) -> int:\n    items: list[A] = [A(), B()]\n    return sum([item.total() for item in items]) * n + B.extra + A.size\n", 5L, "int 16"),
  ("SuperInitOfObject", "class A:\n    def get(self) -> int:\n        return 5\n\n\nclass B(A):\n    def __init__(self, n: int) -> None:\n        super().__init__()\n        self.n = n\n\n\ndef f(n: int) -> int:\n    b = B(n)\n    return b.n * 10 + b.get()\n", 3L, "int 35")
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
    var work = Directory.CreateTempSubdirectory("polypiler-inherit-").FullName;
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

  /// <summary>Several bases, a base of the standard library or a built-in type, a dataclass base, super with arguments, an override of another arity, an attribute of two types, a class attribute assigned, and an instance attribute shadowing a class attribute stay refused.</summary>
  [TestCase("class A:\n    pass\n\nclass B:\n    pass\n\nclass C(A, B):\n    pass\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("class D(dict):\n    pass\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("from dataclasses import dataclass\n\n@dataclass\nclass P:\n    x: int\n\nclass Q(P):\n    pass\n\ndef f(n: int) -> int:\n    return Q(n).x\n")]
  [TestCase("from dataclasses import dataclass\n\nclass P:\n    pass\n\n@dataclass\nclass Q(P):\n    x: int\n\ndef f(n: int) -> int:\n    return Q(n).x\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\nclass B(A):\n    def m(self) -> int:\n        return super(B, self).m()\n\ndef f(n: int) -> int:\n    return B().m()\n")]
  [TestCase("class A:\n    def m(self, k: int) -> int:\n        return k\n\nclass B(A):\n    def m(self) -> int:\n        return 2\n\ndef f(n: int) -> int:\n    x: A = B()\n    return x.m(n)\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\nclass B(A):\n    def m(self) -> str:\n        return 'b'\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("class A:\n    def __init__(self) -> None:\n        self.v = 1\n\nclass B(A):\n    def __init__(self) -> None:\n        self.v = 'x'\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("class A:\n    k = 1\n\ndef f(n: int) -> int:\n    A.k = n\n    return A.k\n")]
  [TestCase("class A:\n    k = 1\n\ndef f(n: int) -> int:\n    a = A()\n    a.k = n\n    return a.k\n")]
  [TestCase("class A:\n    k = 1\n\n    def __init__(self) -> None:\n        self.k = 2\n\ndef f(n: int) -> int:\n    return A().k\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\nclass B(A):\n    m = 2\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\ndef f(n: int) -> int:\n    return super().m()\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\nclass B(A):\n    def m(self) -> int:\n        s = super()\n        return s.m()\n\ndef f(n: int) -> int:\n    return B().m()\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\nclass B(A):\n    def m(self) -> int:\n        return 2\n\nclass C(B):\n    def m(self) -> int:\n        return A.m(self)\n\ndef f(n: int) -> int:\n    return C().m()\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\nclass B(A):\n    def m(self) -> int:\n        return 2\n\ndef f(n: int) -> int:\n    return A.m(B())\n")]
  [TestCase("class A:\n    @staticmethod\n    def m() -> int:\n        return 1\n\nclass B(A):\n    def m(self) -> int:\n        return 2\n\ndef f(n: int) -> int:\n    return B().m()\n")]
  [TestCase("class A:\n    k = 1\n\nclass B(A):\n    k = 'x'\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("class A:\n    k = 1\n\nclass B(A):\n    def k(self) -> int:\n        return 2\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\nclass B:\n    def m(self) -> int:\n        return 2\n\ndef f(n: int) -> int:\n    x = A() if n > 0 else B()\n    return x.m()\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\n    @staticmethod\n    def s() -> int:\n        return 2\n\n    @property\n    def p(self) -> int:\n        return 3\n\ndef f(n: int) -> int:\n    return A.m()\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\n    @staticmethod\n    def s() -> int:\n        return 2\n\n    @property\n    def p(self) -> int:\n        return 3\n\ndef f(n: int) -> int:\n    xs = [A()]\n    return A.m(*xs)\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\n    @staticmethod\n    def s() -> int:\n        return 2\n\n    @property\n    def p(self) -> int:\n        return 3\n\ndef f(n: int) -> int:\n    return A.m(n)\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\n    @staticmethod\n    def s() -> int:\n        return 2\n\n    @property\n    def p(self) -> int:\n        return 3\n\nclass C:\n    pass\n\ndef f(n: int) -> int:\n    return A.m(C())\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\n    @staticmethod\n    def s() -> int:\n        return 2\n\n    @property\n    def p(self) -> int:\n        return 3\n\ndef f(n: int) -> int:\n    return A.nope(A())\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\n    @staticmethod\n    def s() -> int:\n        return 2\n\n    @property\n    def p(self) -> int:\n        return 3\n\ndef f(n: int) -> int:\n    return A.p(A())\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\n    @staticmethod\n    def s() -> int:\n        return 2\n\n    @property\n    def p(self) -> int:\n        return 3\n\ndef f(n: int) -> int:\n    A.s\n    return n\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\n    @staticmethod\n    def s() -> int:\n        return 2\n\n    @property\n    def p(self) -> int:\n        return 3\n\nclass B(A):\n    def m(self) -> int:\n        return super().s()\n\ndef f(n: int) -> int:\n    return B().m()\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\n    @staticmethod\n    def s() -> int:\n        return 2\n\n    @property\n    def p(self) -> int:\n        return 3\n\nclass B(A):\n    def m(self) -> int:\n        return super().p()\n\ndef f(n: int) -> int:\n    return B().m()\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\n    @staticmethod\n    def s() -> int:\n        return 2\n\n    @property\n    def p(self) -> int:\n        return 3\n\nclass B(A):\n    def m(self) -> int:\n        return super().nope()\n\ndef f(n: int) -> int:\n    return B().m()\n")]
  [TestCase("class A:\n    def m(self) -> int:\n        return 1\n\n    @staticmethod\n    def s() -> int:\n        return 2\n\n    @property\n    def p(self) -> int:\n        return 3\n\nclass B(A):\n    def __init__(self) -> None:\n        super().__init__(1)\n\ndef f(n: int) -> int:\n    return B().m()\n")]
  [TestCase("class A:\n    k: int\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("class A:\n    k = +1\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("class A:\n    k = None\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("class A:\n    a, b = 1, 2\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("class A:\n    k = -True\n\ndef f(n: int) -> int:\n    return n\n")]
  public void BeyondTheSubset_IsRefused(string source)
    => Assert.That(PythonSnippet.Refusals(source), Is.Not.Empty.And.None.Contains("PLY0001"));

}
