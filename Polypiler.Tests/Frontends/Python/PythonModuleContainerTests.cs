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
/// #2057: a module-level dict, or a list of other elements than ints, floats and members of an enum, is a variable of the module the initializer gives its value; functions read and change that one object, and a display of mixed elements holds variants. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonModuleContainerTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("DictOfStrToInt", "NAMES = {'a': 1, 'b': 2}\n\n\ndef f(n: int) -> int:\n    return NAMES.get('b', 0) + NAMES.get('z', n)\n", 5L, "int 7"),
  ("ListOfStr", "WORDS = ['x', 'yy', 'zzz']\n\n\ndef f(n: int) -> str:\n    return WORDS[n]\n", 2L, "String zzz"),
  ("ChangedByFunctions", "TABLE: dict[str, list[str]] = {'a': ['b']}\n\n\ndef add(k: str) -> int:\n    if k not in TABLE:\n        TABLE[k] = []\n    TABLE[k].append(k)\n    return len(TABLE)\n\n\ndef f(n: int) -> int:\n    add('c')\n    return add('a') + len(TABLE['a']) + n\n", 0L, "int 4"),
  ("MixedList", "MIXED = [1, 'two', 3.0]\n\n\ndef f(n: int) -> str:\n    return str(MIXED[n])\n", 1L, "String two"),
  ("DictComprehension", "SQUARES = {i: i * i for i in range(5)}\n\n\ndef f(n: int) -> int:\n    return SQUARES[n]\n", 4L, "int 16"),
  ("ListComprehension", "LABELS = ['n' + str(i) for i in range(3)]\n\n\ndef f(n: int) -> str:\n    return ','.join(LABELS) + LABELS[n]\n", 1L, "String n0,n1,n2n1"),
  ("DictCall", "BASE = {'b': 'y'}\nOPTIONS = dict(BASE)\nEMPTY = dict()\n\n\ndef f(n: int) -> str:\n    OPTIONS['b'] = 'z'\n    EMPTY['k'] = n\n    return BASE['b'] + OPTIONS['b'] * n + str(EMPTY['k'])\n", 2L, "String yzz2"),
  ("ListCall", "LETTERS = list('abc')\nCOPY = list(LETTERS)\n\n\ndef f(n: int) -> str:\n    COPY.append('d')\n    return ''.join(LETTERS) + ''.join(COPY)[n:]\n", 2L, "String abccd"),
  ("Alias", "NAMES = {'a': 1}\nALIAS = NAMES\n\n\ndef f(n: int) -> int:\n    ALIAS['z'] = n\n    return NAMES['z'] + len(NAMES)\n", 9L, "int 11"),
  ("EmptyTypedByUse", "SEEN = {}\n\n\ndef mark(k: str) -> None:\n    SEEN[k] = len(SEEN)\n\n\ndef f(n: int) -> int:\n    mark('a')\n    mark('b')\n    return SEEN['b'] + n\n", 3L, "int 4"),
  ("OneElement", "ONLY = ['a']\n\n\ndef f(n: int) -> str:\n    return ONLY[0] * n\n", 3L, "String aaa"),
  ("ListOfLists", "ROWS = [[1, 2], [3]]\n\n\ndef f(n: int) -> int:\n    ROWS[n].append(9)\n    return sum(ROWS[n]) + len(ROWS[0])\n", 1L, "int 14"),
  ("NumbersStayATable", "PRIMES = [2, 3, 5]\nNAMES = {'p': 'prime'}\n\n\ndef f(n: int) -> str:\n    return NAMES['p'] + str(PRIMES[n])\n", 2L, "String prime5"),
  ("FromACall", "WORDS = 'a b c'.split()\nBASE = {'k': 1}\nMORE = BASE.copy()\n\n\ndef f(n: int) -> int:\n    MORE['k'] = n\n    return len(WORDS) + BASE['k'] + MORE['k']\n", 5L, "int 9"),
  ("IndexPastTheEnd", "WORDS = ['x', 'yy', 'zzz']\n\n\ndef f(n: int) -> int:\n    try:\n        return len(WORDS[n])\n    except IndexError:\n        return -1\n", 3L, "int -1")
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
    var work = Directory.CreateTempSubdirectory("polypiler-module-container-").FullName;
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

  /// <summary>What stays refused: a value that raises where the module is imported, and a module with only a table.</summary>
  [TestCase("OPTIONS = dict(a='x')\n\n\ndef f(n: int) -> str:\n    return OPTIONS['a']\n", "the type of the module variable 'OPTIONS' is not known")]
  [TestCase("D = {'a': 1}['b']\n\n\ndef f(n: int) -> int:\n    return n\n", "raises KeyError when the module is imported")]
  [TestCase("NAMES = {'a': 1}\n", "a module without a function")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
