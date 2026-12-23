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
/// #2128: a union hint of several of <c>None</c>, <c>bool</c>, <c>int</c>, <c>float</c> and <c>str</c> is a
/// variant, as a parameter nothing types is (ADR 0300): parameters, results, annotated locals and dataclass
/// fields, with <c>isinstance</c> testing the kind of the value a variant holds. Every expected value is what
/// CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonUnionHintTests {

  private static readonly (string Name, string Source, string Expected)[] Cases = [
  ("AParameter", "def show(n: int | str) -> str:\n    return str(n) + repr(n)\n\n\ndef f(n: int) -> str:\n    return show(n) + show('a')\n",
    "String 11a'a'"),
  ("TypingUnionResult", "from typing import Union\n\n\ndef twice(n: Union[int, str]) -> Union[int, str]:\n    return n * 2\n\n\ndef f(n: int) -> str:\n    return str(twice(n)) + str(twice('ab'))\n",
    "String 2abab"),
  ("WithNone", "def kind(n: int | str | None) -> str:\n    if n is None:\n        return 'none'\n    if isinstance(n, int):\n        return 'int' + str(n + 1)\n    return 'str' + str(n)\n\n\ndef f(n: int) -> str:\n    return kind(None) + kind(n) + kind('q')\n",
    "String noneint2strq"),
  ("AResult", "def pick(n: int) -> int | str:\n    if n > 0:\n        return n\n    return 'neg'\n\n\ndef f(n: int) -> str:\n    return str(pick(n)) + str(pick(-1)) + f'{pick(n)}' + str(pick(n) == 1)\n",
    "String 1neg1True"),
  ("IntAndFloat_KeepTheInt", "def num(x: int | float) -> str:\n    return str(x) + str(x == 1)\n\n\ndef f(n: int) -> str:\n    return num(n) + num(1.5)\n",
    "String 1True1.5False"),
  ("BoolAndInt", "def flag(b: bool | int) -> str:\n    return str(b) + str(isinstance(b, int)) + str(isinstance(b, bool)) + str(isinstance(b, str))\n\n\ndef f(n: int) -> str:\n    return flag(True) + flag(n + 1)\n",
    "String TrueTrueTrueFalse2TrueFalseFalse"),
  ("AnAnnotatedLocal", "def local(n: int) -> str:\n    x: int | str = n\n    x = 'a' if n > 5 else x\n    return str(x)\n\n\ndef f(n: int) -> str:\n    return local(n) + local(9)\n",
    "String 1a"),
  ("ThreeMembersAndATupleOfClasses", "from typing import Union\n\n\ndef num(x: Union[int, float, str]) -> str:\n    if isinstance(x, (int, float)):\n        return str(x + 0.5)\n    return 'S' + str(x)\n\n\ndef f(n: int) -> str:\n    return num(n) + num(2.0) + num('q')\n",
    "String 1.52.5Sq"),
  ("OptionalOfAUnion", "from typing import Optional, Union\n\n\ndef opt(x: Optional[Union[int, str]]) -> str:\n    return str(x is None) + str(x)\n\n\ndef f(n: int) -> str:\n    return opt(None) + opt(n) + opt('w')\n",
    "String TrueNoneFalse1Falsew"),
  ("AForwardReference", "def show(n: 'int | str') -> str:\n    return repr(n)\n\n\ndef f(n: int) -> str:\n    return show(n) + show('a')\n",
    "String 1'a'"),
  ("ADataclassField", "from dataclasses import dataclass\n\n\n@dataclass\nclass Cell:\n    v: int | str\n\n\ndef f(n: int) -> str:\n    return str(Cell(n).v) + str(Cell('z').v) + str(Cell(n) == Cell(1)) + str(Cell(n) == Cell('1'))\n",
    "String 1zTrueFalse"),
  ("AnUnhintedParameter_IsInstance", "def k(v) -> str:\n    return str(isinstance(v, int)) + str(isinstance(v, str)) + str(isinstance(v, float))\n\n\ndef f(n: int) -> str:\n    return k(n) + k('a') + k(2.5)\n",
    "String TrueFalseFalseFalseTrueFalseFalseFalseTrue"),
  ("NotAListOrATuple", "def k(v: int | str) -> str:\n    return str(isinstance(v, list)) + str(isinstance(v, tuple))\n\n\ndef f(n: int) -> str:\n    return k(n) + k('a')\n",
    "String FalseFalseFalseFalse"),
  ("OneTypeTwice", "def one(x: int | int) -> int:\n    return x + 1\n\n\ndef f(n: int) -> str:\n    return str(one(n))\n",
    "String 2")
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Source, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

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
    var work = Directory.CreateTempSubdirectory("polypiler-union-").FullName;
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

  /// <summary>A union with a container or a class, a method of a variant that several kinds have (#2133), and <c>isinstance</c> of a variant that has to be evaluated or against a class stay refused by name.</summary>
  [TestCase("def g(n: list[int] | str) -> int:\n    return 0\n", "PLY1801", "the type hint 'list[int] | str' of 'n'")]
  [TestCase("class A:\n    pass\n\n\nclass B:\n    pass\n\n\ndef g(n: A | B) -> int:\n    return 0\n", "PLY1801", "the type hint 'A | B' of 'n'")]
  [TestCase("from typing import Optional\n\n\ndef g(n: Optional[None]) -> int:\n    return 0\n", "PLY1801", "the type hint 'Optional[None]' of 'n'")]
  [TestCase("def g(n: int | str) -> int:\n    if isinstance(n, str):\n        return n.count('a')\n    return 0\n", "PLY1820", "'count' of a value of the type")]
  [TestCase("def h(n: int) -> int | str:\n    return n\n\n\ndef g(n: int) -> bool:\n    return isinstance(h(n), int)\n", "PLY1802", "isinstance of h(n), which has to be evaluated")]
  [TestCase("class A:\n    pass\n\n\ndef g(n: int | str) -> bool:\n    return isinstance(n, A)\n", "PLY1802", "isinstance of a value of the type")]
  public void BeyondTheSubset_IsRefused(string source, string code, string named)
    => Assert.That(PythonSnippet.Refusals(source + "\n\ndef f(n: int) -> int:\n    return n\n"), Has.Some.Contains(code).And.Some.Contains(named).And.None.Contains("PLY0001"));

}
