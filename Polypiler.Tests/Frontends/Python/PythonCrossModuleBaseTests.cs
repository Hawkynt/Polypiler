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
/// #1955: classes derived from a class of another module of the import: named by from-import, alias or module attribute, in packages and over chains of modules, with dispatch, super(), exceptions and special methods across the boundary. Every expected value is what CPython 3.14 gives, running the same modules from a directory.
/// </summary>
[TestFixture]
public sealed class PythonCrossModuleBaseTests {

  private static readonly (string Name, string Main, string[] Modules, long Argument, string Expected)[] Cases = [
  ("Acceptance", "import shapes\nfrom shapes import Shape\n\n\nclass Square(Shape):\n    def __init__(self, side: int) -> None:\n        super().__init__('square')\n        self.side = side\n\n    def area(self) -> int:\n        return self.side * self.side\n\n\nclass Dot(shapes.Shape):\n    pass\n\n\ndef f(n: int) -> str:\n    xs: list[Shape] = [Square(n), Dot('dot'), Shape('s')]\n    return ','.join([x.describe() for x in xs])\n", ["shapes", "class Shape:\n    def __init__(self, name: str) -> None:\n        self.name = name\n\n    def area(self) -> int:\n        return 0\n\n    def describe(self) -> str:\n        return self.name + ' ' + str(self.area())\n\n\ndef total(xs: list[Shape]) -> int:\n    return sum([x.area() for x in xs])\n"], 3L, "String square 9,dot 0,s 0"),
  ("Aliases", "import shapes as sh\nfrom shapes import Shape as S, total\n\n\nclass Rect(S):\n    def __init__(self, w: int, h: int) -> None:\n        super().__init__('rect')\n        self.w = w\n        self.h = h\n\n    def area(self) -> int:\n        return self.w * self.h\n\n\nclass Tri(sh.Shape):\n    def __init__(self, b: int) -> None:\n        S.__init__(self, 'tri')\n        self.b = b\n\n    def area(self) -> int:\n        return self.b * 2 // 2\n\n\ndef f(n: int) -> str:\n    xs: list[S] = [Rect(n, 2), Tri(n)]\n    return str(total(xs)) + ' ' + xs[0].describe() + ' ' + str(isinstance(xs[1], sh.Shape)) + str(isinstance(xs[1], Rect))\n", ["shapes", "class Shape:\n    def __init__(self, name: str) -> None:\n        self.name = name\n\n    def area(self) -> int:\n        return 0\n\n    def describe(self) -> str:\n        return self.name + ' ' + str(self.area())\n\n\ndef total(xs: list[Shape]) -> int:\n    return sum([x.area() for x in xs])\n"], 4L, "String 12 rect 8 TrueFalse"),
  ("Package", "from geo import base\nfrom geo.kinds import Circle\n\n\nclass Ring(base.Base):\n    def kind(self) -> str:\n        return 'ring' + super().kind()\n\n\ndef f(n: int) -> str:\n    xs: list[base.Base] = [Circle(n), Ring(n), base.Base(n)]\n    return ' '.join([x.kind() + str(x.size) for x in xs])\n", ["geo", "", "geo.base", "class Base:\n    def __init__(self, size: int) -> None:\n        self.size = size\n\n    def kind(self) -> str:\n        return 'base'\n", "geo.kinds", "from .base import Base\n\n\nclass Circle(Base):\n    def kind(self) -> str:\n        return 'circle'\n"], 2L, "String circle2 ringbase2 base2"),
  ("ChainOverThreeModules", "from b import B\n\n\nclass C(B):\n    def step(self) -> str:\n        return 'C>' + super().step()\n\n    def leaf(self) -> str:\n        return 'c'\n\n\ndef f(n: int) -> str:\n    x = C(n)\n    return x.run() + ' ' + x.step() + ' ' + str(x.n) + ' ' + B(n).run()\n", ["a", "class A:\n    def __init__(self, n: int) -> None:\n        self.n = n\n\n    def step(self) -> str:\n        return 'A'\n\n    def leaf(self) -> str:\n        return 'a'\n\n    def run(self) -> str:\n        return self.step() + '/' + self.leaf()\n", "b", "from a import A\n\n\nclass B(A):\n    def __init__(self, n: int) -> None:\n        super().__init__(n * 10)\n\n    def step(self) -> str:\n        return 'B>' + super().step()\n"], 5L, "String C>B>A/c C>B>A 50 B>A/a"),
  ("FanOut", "from base import Base, total\nfrom left import Left\nfrom right import Right\n\n\ndef f(n: int) -> str:\n    xs: list[Base] = [Left(n), Right(n), Base(n), Right(1)]\n    return str(total(xs)) + ' ' + ','.join([type(x).__name__ for x in xs])\n", ["base", "class Base:\n    def __init__(self, v: int) -> None:\n        self.v = v\n\n    def value(self) -> int:\n        return self.v\n\n\ndef total(xs: list[Base]) -> int:\n    t = 0\n    for x in xs:\n        t += x.value()\n    return t\n", "left", "from base import Base\n\n\nclass Left(Base):\n    def value(self) -> int:\n        return -self.v\n", "right", "import base\n\n\nclass Right(base.Base):\n    def value(self) -> int:\n        return self.v * 100\n"], 3L, "String 400 Left,Right,Base,Right"),
  ("Exceptions", "import errors\nfrom errors import AppError, check\n\n\nclass Missing(AppError):\n    pass\n\n\ndef find(n: int) -> int:\n    if n < 0:\n        raise Missing('missing ' + str(n))\n    return check(n)\n\n\ndef f(n: int) -> str:\n    out = ''\n    for k in [n, -n, 100]:\n        try:\n            out += str(find(k)) + ' '\n        except Missing as m:\n            out += 'M:' + str(m) + ' '\n        except errors.TooBig:\n            out += 'T '\n        except AppError as a:\n            out += 'A:' + str(a) + ' '\n    try:\n        check(99)\n    except (Missing, errors.AppError) as b:\n        out += 'B:' + str(b)\n    return out\n", ["errors", "class AppError(Exception):\n    pass\n\n\nclass TooBig(AppError):\n    pass\n\n\ndef check(n: int) -> int:\n    if n > 50:\n        raise TooBig('big')\n    return n * 2\n"], 4L, "String 8 M:missing -4 T B:big"),
  ("OneNameForHandlersOfImportedClasses", "from errors import AppError, TooBig, check\n\n\nclass Missing(AppError):\n    pass\n\n\ndef g(n: int) -> str:\n    try:\n        if n < 0:\n            raise Missing('neg')\n        return str(check(n))\n    except Missing as e:\n        return 'M' + str(e)\n    except TooBig as e:\n        return 'T' + str(e)\n\n\ndef f(n: int) -> str:\n    return g(n) + g(-1) + g(60)\n", ["errors", "class AppError(Exception):\n    pass\n\n\nclass TooBig(AppError):\n    pass\n\n\ndef check(n: int) -> int:\n    if n > 50:\n        raise TooBig('big')\n    return n * 2\n"], 4L, "String 8MnegTbig"),
  ("SpecialMethods", "from values import Value\n\n\nclass Tagged(Value):\n    def __init__(self, n: int, tag: str) -> None:\n        super().__init__(n)\n        self.tag = tag\n\n    def __str__(self) -> str:\n        return self.tag + '=' + str(self.n)\n\n\ndef f(n: int) -> str:\n    xs: list[Value] = [Tagged(n, 'x'), Value(1), Tagged(2, 'y')]\n    return ','.join([str(x) for x in sorted(xs)]) + ' ' + repr(xs[0]) + ' ' + str(xs[0] == Value(n)) + str(Value(2) == xs[2]) + ' ' + str(sum(Value(n)))\n", ["values", "class Value:\n    def __init__(self, n: int) -> None:\n        self.n = n\n\n    def __repr__(self) -> str:\n        return 'Value(' + str(self.n) + ')'\n\n    def __eq__(self, other: object) -> bool:\n        if not isinstance(other, Value):\n            return NotImplemented\n        return self.n == other.n\n\n    def __lt__(self, other: 'Value') -> bool:\n        return self.n < other.n\n\n    def __iter__(self):\n        k = 0\n        while k < self.n:\n            yield k\n            k += 1\n"], 3L, "String Value(1),y=2,x=3 Value(3) TrueTrue 3")
  ];

  private static readonly (string Main, string[] Modules)[] Refused = [
  ("import abc\n\n\nclass A(abc.ABC):\n    pass\n\n\ndef f(n: int) -> int:\n    return n\n", []),
  ("from shapes import Alias\n\n\nclass A(Alias):\n    pass\n\n\ndef f(n: int) -> int:\n    return n\n", ["shapes", "class Shape:\n    def __init__(self, name: str) -> None:\n        self.name = name\n\n    def area(self) -> int:\n        return 0\n\n    def describe(self) -> str:\n        return self.name + ' ' + str(self.area())\n\n\ndef total(xs: list[Shape]) -> int:\n    return sum([x.area() for x in xs])\n\n\nAlias = Shape\n"]),
  ("from shapes import total\n\n\nclass A(total):\n    pass\n\n\ndef f(n: int) -> int:\n    return n\n", ["shapes", "class Shape:\n    def __init__(self, name: str) -> None:\n        self.name = name\n\n    def area(self) -> int:\n        return 0\n\n    def describe(self) -> str:\n        return self.name + ' ' + str(self.area())\n\n\ndef total(xs: list[Shape]) -> int:\n    return sum([x.area() for x in xs])\n"]),
  ("from points import P\n\n\nclass Q(P):\n    pass\n\n\ndef f(n: int) -> int:\n    return Q(n).x\n", ["points", "from dataclasses import dataclass\n\n\n@dataclass\nclass P:\n    x: int\n"]),
  ("from dataclasses import dataclass\nfrom shapes import Shape\n\n\n@dataclass\nclass D(Shape):\n    k: int\n\n\ndef f(n: int) -> int:\n    return n\n", ["shapes", "class Shape:\n    def __init__(self, name: str) -> None:\n        self.name = name\n\n    def area(self) -> int:\n        return 0\n\n    def describe(self) -> str:\n        return self.name + ' ' + str(self.area())\n\n\ndef total(xs: list[Shape]) -> int:\n    return sum([x.area() for x in xs])\n"]),
  ("from shapes import Shape\n\n\nclass A(Shape):\n    @staticmethod\n    def area() -> int:\n        return 1\n\n\ndef f(n: int) -> int:\n    return n\n", ["shapes", "class Shape:\n    def __init__(self, name: str) -> None:\n        self.name = name\n\n    def area(self) -> int:\n        return 0\n\n    def describe(self) -> str:\n        return self.name + ' ' + str(self.area())\n\n\ndef total(xs: list[Shape]) -> int:\n    return sum([x.area() for x in xs])\n"]),
  ("import shapes\n\n\nclass A(shapes.Shape):\n    def __init__(self) -> None:\n        shapes.Shape.__init__(self, 'a')\n\n\ndef f(n: int) -> int:\n    return n\n", ["shapes", "class Shape:\n    def __init__(self, name: str) -> None:\n        self.name = name\n\n    def area(self) -> int:\n        return 0\n\n    def describe(self) -> str:\n        return self.name + ' ' + str(self.area())\n\n\ndef total(xs: list[Shape]) -> int:\n    return sum([x.area() for x in xs])\n"]),
  ("import shapes\n\n\nclass A(shapes.Missing):\n    pass\n\n\ndef f(n: int) -> int:\n    return n\n", ["shapes", "class Shape:\n    def __init__(self, name: str) -> None:\n        self.name = name\n\n    def area(self) -> int:\n        return 0\n\n    def describe(self) -> str:\n        return self.name + ' ' + str(self.area())\n\n\ndef total(xs: list[Shape]) -> int:\n    return sum([x.area() for x in xs])\n"]),
  ("import helper\n\n\ndef f(n: int) -> int:\n    try:\n        return n\n    except helper.Nope:\n        return 0\n", ["helper", "def g() -> int:\n    return 1\n\n\nclass Oops(Exception):\n    pass\n"]),
  ("import helper\n\n\ndef f(n: int) -> int:\n    try:\n        return n\n    except helper.g:\n        return 0\n", ["helper", "def g() -> int:\n    return 1\n\n\nclass Oops(Exception):\n    pass\n"]),
  ("import struct\n\n\ndef f(n: int) -> int:\n    try:\n        return n\n    except struct.error:\n        return 0\n", []),
  ("from helper import g\n\n\ndef f(n: int) -> int:\n    try:\n        return n\n    except g.x:\n        return 0\n", ["helper", "def g() -> int:\n    return 1\n\n\nclass Oops(Exception):\n    pass\n"]),
  ("import helper\n\n\ndef f(n: int) -> int:\n    try:\n        return n\n    except helper.Oops.x:\n        return 0\n", ["helper", "def g() -> int:\n    return 1\n\n\nclass Oops(Exception):\n    pass\n"]),
  ("def f(n: int) -> int:\n    try:\n        return n\n    except n.x:\n        return 0\n", []),
  ("def g() -> type:\n    return ValueError\n\n\ndef f(n: int) -> int:\n    try:\n        return n\n    except g():\n        return 0\n", [])
  ];

  /// <summary>The modules beside the snippet, as name and source pairs; a name that others extend is a package.</summary>
  private static PythonImportOptions Options(string[] modules) {
    var sources = Enumerable.Range(0, modules.Length / 2).ToDictionary(index => modules[2 * index], index => modules[2 * index + 1]);
    return new PythonImportOptions {
      Modules = name => {
        if (!sources.TryGetValue(name, out var source))
          return null;

        var package = sources.Keys.Any(other => other.StartsWith(name + ".", System.StringComparison.Ordinal));
        return (name.Replace('.', '/') + (package ? "/__init__.py" : ".py"), source);
      }
    };
  }

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Main, item.Modules, item.Argument, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheEmittedJavaScript_OnNode_RunsAsCPython));

  private static IEnumerable<TestCaseData> Refusals() => Refused.Select((item, index) => new TestCaseData(item.Main, item.Modules).SetName($"{nameof(BeyondTheSubset_IsRefused)}({index})"));

  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_RunsAsCPython(string main, string[] modules, long argument, string expected)
    => Assert.That(PythonOutcome.Interpreted(PythonSnippet.Module(main, Options(modules)), new PythonCall("f", [argument])), Is.EqualTo(expected));

  [TestCaseSource(nameof(CSharp)), Category("Slow")]
  public void TheEmittedCSharp_RunsAsCPython(string main, string[] modules, long argument, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(main, Options(modules))).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [argument])), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(JavaScript)), Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPython(string main, string[] modules, long argument, string expected) {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(main, Options(modules)), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-xmod-").FullName;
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

  /// <summary>A standard-library base, a module-level alias of an imported class, a function or a dataclass as the base, a dataclass derived from an imported class and a method redefined with another kind across modules stay refused.</summary>
  [TestCaseSource(nameof(Refusals))]
  public void BeyondTheSubset_IsRefused(string main, string[] modules)
    => Assert.That(PythonSnippet.Refusals(main, Options(modules)), Is.Not.Empty.And.None.Contains("PLY0001"));

}
