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
/// #1946: special methods of plain classes and their overrides: text, rich comparisons with their reflected and NotImplemented fallbacks, hashing, ordering for sorted, min and max, truth, membership and iteration. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonSpecialMethodTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("Acceptance", "class V:\n    def __init__(self, n: int) -> None:\n        self.n = n\n\n    def __repr__(self) -> str:\n        return 'V(' + str(self.n) + ')'\n\n    def __eq__(self, other: object) -> bool:\n        if not isinstance(other, V):\n            return NotImplemented\n        return self.n == other.n\n\n    def __lt__(self, other: 'V') -> bool:\n        return self.n < other.n\n\n\nclass Vs:\n    def __init__(self, items: list[V]) -> None:\n        self.items = items\n\n    def __iter__(self):\n        return iter(self.items)\n\n    def __len__(self) -> int:\n        return len(self.items)\n\n\ndef f(n: int) -> str:\n    bag = Vs([V(3), V(n), V(2)])\n    return str(sorted(bag)[0]) + ' ' + repr(max(bag)) + ' ' + str(V(1) == V(1)) + str(V(1) != V(2)) + ' ' + str(bool(Vs([])))\n", 1L, "String V(1) V(3) TrueTrue False"),
  ("ReprServesStr", "class P:\n    def __init__(self, x: int) -> None:\n        self.x = x\n\n    def __repr__(self) -> str:\n        return f'P(x={self.x})'\n\n\ndef f(n: int) -> str:\n    p = P(n)\n    return str(p) + '|' + repr(p) + '|' + f'{p}' + '|' + f'{p!r}' + '|' + f'{p!s}' + '|' + p.__repr__()\n", 4L, "String P(x=4)|P(x=4)|P(x=4)|P(x=4)|P(x=4)|P(x=4)"),
  ("StrAndReprApart", "class Money:\n    def __init__(self, cents: int) -> None:\n        self.cents = cents\n\n    def __str__(self) -> str:\n        return str(self.cents // 100) + '.' + str(self.cents % 100).zfill(2) + ' EUR'\n\n    def __repr__(self) -> str:\n        return 'Money(' + repr(self.cents) + ')'\n\n\ndef f(n: int) -> str:\n    m = Money(n)\n    return str(m) + ' / ' + repr(m) + ' / ' + f'{m}' + ' / ' + f'{m!r}' + ' / ' + m.__str__()\n", 1205L, "String 12.05 EUR / Money(1205) / 12.05 EUR / Money(1205) / 12.05 EUR"),
  ("TextOverridden", "class A:\n    def __str__(self) -> str:\n        return 'A'\n\n    def __repr__(self) -> str:\n        return '<' + str(self) + '>'\n\n\nclass B(A):\n    def __str__(self) -> str:\n        return 'B' + super().__str__()\n\n\nclass C(B):\n    pass\n\n\ndef f(n: int) -> str:\n    items: list[A] = [A(), B(), C()]\n    return ','.join([str(x) for x in items]) + ' ' + ','.join([repr(x) for x in items]) + str(n)\n", 0L, "String A,BA,BA <A>,<BA>,<BA>0"),
  ("StrOfBaseCallsOverriddenRepr", "class A:\n    def __repr__(self) -> str:\n        return 'A'\n\n\nclass B(A):\n    def __repr__(self) -> str:\n        return 'B' + str(self.k)\n\n    def __init__(self, k: int) -> None:\n        self.k = k\n\n\ndef f(n: int) -> str:\n    x: A = B(n)\n    return str(x) + f'{x}' + str(A())\n", 7L, "String B7B7A"),
  ("EqualityWithNotImplemented", "class V:\n    def __init__(self, n: int) -> None:\n        self.n = n\n\n    def __repr__(self) -> str:\n        return 'V(' + str(self.n) + ')'\n\n    def __eq__(self, other: object) -> bool:\n        if not isinstance(other, V):\n            return NotImplemented\n        return self.n == other.n\n\n    def __lt__(self, other: 'V') -> bool:\n        return self.n < other.n\n\n\ndef f(n: int) -> str:\n    a = V(n)\n    b = V(n)\n    c = V(n + 1)\n    return str(a == b) + str(a == c) + str(a != b) + str(a != c) + str(a == a)\n", 3L, "String TrueFalseFalseTrueTrue"),
  ("BothDecline", "class Shy:\n    def __eq__(self, other: object) -> bool:\n        return NotImplemented\n\n\ndef f(n: int) -> str:\n    a = Shy()\n    b = Shy()\n    return str(a == a) + str(a == b) + str(a != a) + str(a != b) + str(n)\n", 1L, "String TrueFalseFalseTrue1"),
  ("SubclassAskedFirst", "class A:\n    def __eq__(self, other: object) -> bool:\n        return isinstance(self, B)\n\n\nclass B(A):\n    pass\n\n\nclass C(A):\n    def __eq__(self, other: object) -> bool:\n        return False\n\n\ndef f(n: int) -> str:\n    a = A()\n    b = B()\n    c = C()\n    x: A = c\n    return str(a == b) + str(b == a) + str(a == a) + str(a == c) + str(c == a) + str(x == b) + str(b == x) + str(n)\n", 2L, "String TrueTrueFalseFalseFalseFalseTrue2"),
  ("ExplicitNe", "class N:\n    def __init__(self, v: int) -> None:\n        self.v = v\n\n    def __eq__(self, other: 'N') -> bool:\n        return self.v == other.v\n\n    def __ne__(self, other: 'N') -> bool:\n        return True\n\n\ndef f(n: int) -> str:\n    a = N(n)\n    return str(a == N(n)) + str(a != N(n)) + str(a != a)\n", 5L, "String TrueTrueTrue"),
  ("NeDeclinesToIdentity", "class E:\n    def __eq__(self, other: object) -> bool:\n        return NotImplemented\n\n    def __ne__(self, other: object) -> bool:\n        return NotImplemented\n\n\ndef f(n: int) -> str:\n    a = E()\n    return str(a != a) + str(a != E()) + str(n)\n", 0L, "String FalseTrue0"),
  ("EqualityInLists", "class V:\n    def __init__(self, n: int) -> None:\n        self.n = n\n\n    def __repr__(self) -> str:\n        return 'V(' + str(self.n) + ')'\n\n    def __eq__(self, other: object) -> bool:\n        if not isinstance(other, V):\n            return NotImplemented\n        return self.n == other.n\n\n    def __lt__(self, other: 'V') -> bool:\n        return self.n < other.n\n\n\ndef f(n: int) -> str:\n    xs = [V(1), V(n)]\n    return str(V(n) in xs) + str(V(9) in xs) + str(xs == [V(1), V(n)]) + str(xs.count(V(1))) + str(xs.index(V(n)))\n", 4L, "String TrueFalseTrue11"),
  ("Hash", "class H:\n    def __init__(self, k: int) -> None:\n        self.k = k\n\n    def __eq__(self, other: 'H') -> bool:\n        return self.k == other.k\n\n    def __hash__(self) -> int:\n        return self.k\n\n\ndef f(n: int) -> str:\n    return str(hash(H(n))) + ' ' + str(hash(H(-1))) + ' ' + str(hash(H(2 ** 61))) + ' ' + str(hash(H(-(2 ** 64)))) + ' ' + str(hash(n)) + ' ' + str(hash(True))\n", 12L, "String 12 -2 2305843009213693952 -8 12 1"),
  ("HashOfTuple", "class Pt:\n    def __init__(self, x: int, y: int) -> None:\n        self.x = x\n        self.y = y\n\n    def __eq__(self, other: 'Pt') -> bool:\n        return (self.x, self.y) == (other.x, other.y)\n\n    def __hash__(self) -> int:\n        return hash((self.x, self.y))\n\n\ndef f(n: int) -> str:\n    return str(hash(Pt(n, 2))) + ' ' + str(hash(Pt(-1, -1))) + ' ' + str(hash((n, (1, 2), True))) + ' ' + str(hash(()))\n", 3L, "String 3863035679738500442 960947337673586213 8778073331679616524 5740354900026072187"),
  ("OrderingOperators", "class K:\n    def __init__(self, v: int) -> None:\n        self.v = v\n\n    def __lt__(self, other: 'K') -> bool:\n        return self.v < other.v\n\n    def __le__(self, other: 'K') -> bool:\n        return self.v <= other.v\n\n\ndef f(n: int) -> str:\n    a = K(1)\n    b = K(n)\n    return str(a < b) + str(a > b) + str(b > a) + str(a <= b) + str(a >= b) + str(b >= a) + str(a < b < K(n + 1)) + str(a < K(1) <= a)\n", 2L, "String TrueFalseTrueTrueFalseTrueTrueFalse"),
  ("SortedMinMax", "class K:\n    def __init__(self, v: int, tag: str) -> None:\n        self.v = v\n        self.tag = tag\n\n    def __lt__(self, other: 'K') -> bool:\n        return self.v < other.v\n\n\ndef f(n: int) -> str:\n    ks = [K(3, 'a'), K(n, 'b'), K(1, 'c'), K(n, 'd')]\n    s = ''.join([k.tag for k in sorted(ks)]) + ' ' + ''.join([k.tag for k in sorted(ks, reverse=True)])\n    ks.sort()\n    s += ' ' + ''.join([k.tag for k in ks])\n    return s + ' ' + min(ks).tag + max(ks).tag + min(K(5, 'x'), K(5, 'y')).tag + max(K(5, 'x'), K(5, 'y')).tag + max(ks, key=lambda k: -k.v).tag\n", 2L, "String cbda abdc cbda caxxc"),
  ("OnlyGreaterThan", "class G:\n    def __init__(self, v: int) -> None:\n        self.v = v\n\n    def __gt__(self, other: 'G') -> bool:\n        return self.v > other.v\n\n\ndef f(n: int) -> str:\n    gs = [G(3), G(n), G(2)]\n    return str(G(1) < G(2)) + str(G(2) > G(1)) + ' ' + ','.join([str(g.v) for g in sorted(gs)]) + ' ' + str(min(gs).v) + str(max(gs).v)\n", 1L, "String TrueTrue 1,2,3 13"),
  ("OrderingDeclined", "class D:\n    def __init__(self, v: int) -> None:\n        self.v = v\n\n    def __lt__(self, other: object) -> bool:\n        if not isinstance(other, D):\n            return NotImplemented\n        if self.v < 0:\n            return NotImplemented\n        return self.v < other.v\n\n\nclass E(D):\n    pass\n\n\ndef f(n: int) -> str:\n    try:\n        r = str(D(n) < D(2))\n        return r + str(D(-1) < E(2))\n    except TypeError as e:\n        return str(e)\n", 1L, "String '<' not supported between instances of 'D' and 'E'"),
  ("OrderingSubclassFirst", "class A:\n    def __init__(self, v: int) -> None:\n        self.v = v\n\n    def __lt__(self, other: 'A') -> bool:\n        return self.v < other.v\n\n    def __gt__(self, other: 'A') -> bool:\n        return self.v > other.v\n\n\nclass B(A):\n    def __gt__(self, other: 'A') -> bool:\n        return True\n\n\ndef f(n: int) -> str:\n    return str(A(n) < B(0)) + str(B(0) > A(n)) + str(A(0) < A(n)) + str(B(n) < A(0))\n", 5L, "String TrueTrueTrueFalse"),
  ("Truth", "class T:\n    def __init__(self, on: bool) -> None:\n        self.on = on\n\n    def __bool__(self) -> bool:\n        return self.on\n\n\nclass Never(T):\n    def __bool__(self) -> bool:\n        return False\n\n\nclass Plain:\n    pass\n\n\nclass Bag:\n    def __init__(self, items: list[int]) -> None:\n        self.items = items\n\n    def __iter__(self):\n        return iter(self.items)\n\n    def __len__(self) -> int:\n        return len(self.items)\n\n\ndef f(n: int) -> str:\n    t = T(True)\n    x: T = Never(True)\n    s = ''\n    if t:\n        s += 'a'\n    if not x:\n        s += 'b'\n    s += str(bool(t)) + str(bool(x)) + str(bool(Plain())) + str(bool(Bag([]))) + str(bool(Bag([n])))\n    s += 'c' if x else 'd'\n    s += ('e' if t and not x else 'f') + ('g' if x or t else 'h')\n    k = 0\n    while T(k < n):\n        k += 1\n    return s + str(k)\n", 3L, "String abTrueFalseTrueFalseTruedeg3"),
  ("Membership", "class Evens:\n    def __contains__(self, k: int) -> bool:\n        return k % 2 == 0\n\n\nclass Bag:\n    def __init__(self, items: list[int]) -> None:\n        self.items = items\n\n    def __iter__(self):\n        return iter(self.items)\n\n    def __len__(self) -> int:\n        return len(self.items)\n\n\ndef f(n: int) -> str:\n    e = Evens()\n    b = Bag([1, n])\n    return str(n in e) + str(3 in e) + str(n not in e) + str(n in b) + str(7 in b) + str(7 not in b)\n", 4L, "String TrueFalseFalseTrueFalseTrue"),
  ("IterationEverywhere", "class Span:\n    def __init__(self, lo: int, hi: int) -> None:\n        self.lo = lo\n        self.hi = hi\n\n    def __iter__(self):\n        k = self.lo\n        while k < self.hi:\n            yield k\n            k += 1\n\n\nclass Bag:\n    def __init__(self, items: list[int]) -> None:\n        self.items = items\n\n    def __iter__(self):\n        return iter(self.items)\n\n    def __len__(self) -> int:\n        return len(self.items)\n\n\ndef f(n: int) -> str:\n    s = Span(1, n)\n    total = 0\n    for k in s:\n        total += k\n    return str(total) + ' ' + str(list(s)) + ' ' + str([k * k for k in Bag([n, 2])]) + ' ' + str(sum(Bag([1, 2, n]))) + ' ' + str(sorted(Bag([3, n, 1]))) + ' ' + str(max(s)) + str(min(Bag([n, 9]))) + str(any(k > 3 for k in s)) + str(all(k > 0 for k in Bag([n]))) + ' ' + ','.join([str(k) for k in s])\n", 5L, "String 10 [1, 2, 3, 4] [25, 4] 8 [1, 3, 5] 45TrueTrue 1,2,3,4"),
  ("IterOverridden", "class Base:\n    def __init__(self, items: list[int]) -> None:\n        self.items = items\n\n    def __iter__(self):\n        return iter(self.items)\n\n    def __len__(self) -> int:\n        return len(self.items)\n\n    def __getitem__(self, i: int) -> int:\n        return self.items[i]\n\n\nclass Reversed(Base):\n    def __iter__(self):\n        k = len(self.items)\n        while k > 0:\n            k -= 1\n            yield self.items[k]\n\n    def __len__(self) -> int:\n        return 100\n\n    def __getitem__(self, i: int) -> int:\n        return -self.items[i]\n\n\ndef f(n: int) -> str:\n    xs: list[Base] = [Base([1, n]), Reversed([1, n])]\n    return ' '.join([str(list(x)) + str(len(x)) + str(x[1]) for x in xs])\n", 6L, "String [1, 6]26 [6, 1]100-6")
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
    var work = Directory.CreateTempSubdirectory("polypiler-special-").FullName;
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

  /// <summary>Arithmetic and other operator methods, hash() of a class that defines __eq__ alone, the default repr, a special method assigned in the class body or returning another type, a comparison that may return None, a format spec on an object, NotImplemented outside a comparison, comparisons across classes and iteration through __getitem__ alone stay refused.</summary>
  [TestCase("class A:\n    def __add__(self, other: 'A') -> 'A':\n        return self\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("class A:\n    def __call__(self) -> int:\n        return 1\n\ndef f(n: int) -> int:\n    return A()()\n")]
  [TestCase("class A:\n    def __eq__(self, other: 'A') -> bool:\n        return True\n\ndef f(n: int) -> int:\n    return hash(A())\n")]
  [TestCase("class A:\n    pass\n\ndef f(n: int) -> str:\n    return str(A())\n")]
  [TestCase("class A:\n    def __init__(self) -> None:\n        self.k = 1\n\ndef f(n: int) -> str:\n    return repr(A())\n")]
  [TestCase("class A:\n    __hash__ = None\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("class A:\n    def __str__(self) -> int:\n        return 1\n\ndef f(n: int) -> str:\n    return str(A())\n")]
  [TestCase("class A:\n    def __eq__(self, other: 'A') -> bool:\n        if other is self:\n            return True\n\ndef f(n: int) -> bool:\n    return A() == A()\n")]
  [TestCase("class A:\n    def __eq__(self, other: 'A') -> bool:\n        return None\n\ndef f(n: int) -> bool:\n    return A() == A()\n")]
  [TestCase("class A:\n    def __repr__(self) -> str:\n        return 'A'\n\ndef f(n: int) -> str:\n    return f'{A():>5}'\n")]
  [TestCase("class A:\n    def m(self) -> bool:\n        return NotImplemented\n\ndef f(n: int) -> bool:\n    return A().m()\n")]
  [TestCase("class A:\n    def __eq__(self, other: object) -> bool:\n        return True\n\ndef f(n: int) -> bool:\n    return A() == n\n")]
  [TestCase("class A:\n    pass\n\ndef f(n: int) -> bool:\n    return A() < A()\n")]
  [TestCase("class A:\n    def __getitem__(self, i: int) -> int:\n        if i > 2:\n            raise IndexError(i)\n        return i\n\ndef f(n: int) -> int:\n    t = 0\n    for k in A():\n        t += k\n    return t\n")]
  [TestCase("class A:\n    def __iter__(self) -> list[int]:\n        return [1, 2]\n\ndef f(n: int) -> int:\n    t = 0\n    for k in A():\n        t += k\n    return t\n")]
  [TestCase("class A:\n    def __bool__(self) -> int:\n        return 1\n\ndef f(n: int) -> bool:\n    return bool(A())\n")]
  [TestCase("class A:\n    def __len__(self) -> int:\n        return 1\n\nclass B(A):\n    def __len__(self) -> str:\n        return 'x'\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("def f(n: int) -> int:\n    return hash('text')\n")]
  public void BeyondTheSubset_IsRefused(string source)
    => Assert.That(PythonSnippet.Refusals(source), Is.Not.Empty.And.None.Contains("PLY0001"));

}
