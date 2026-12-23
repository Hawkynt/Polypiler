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
/// #1893: <c>except LookupError as e</c>, whose variable holds an index error, a key error, a
/// <c>LookupError</c> or a subclass of it. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonLookupErrorTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("IndexOfAList", "def f(n: int) -> str:\n    try:\n        return ['a'][n]\n    except LookupError as e:\n        return str(e)\n", 5L, "String list index out of range"),
  ("KeyOfADict", "def f(n: int) -> str:\n    d = {1: 'a'}\n    try:\n        return d[n]\n    except LookupError as e:\n        return str(e)\n", 7L, "String 7"),
  ("NoError", "def f(n: int) -> str:\n    try:\n        return ['a'][n]\n    except LookupError as e:\n        return str(e)\n", 0L, "String a"),
  ("RaisedKeyError", "def f(n: int) -> str:\n    try:\n        raise KeyError('k' + str(n))\n    except LookupError as e:\n        return str(e)\n", 3L, "String 'k3'"),
  ("RaisedIndexError", "def f(n: int) -> str:\n    try:\n        raise IndexError('i' + str(n))\n    except LookupError as e:\n        return str(e)\n", 3L, "String i3"),
  ("RaisedLookupError", "def f(n: int) -> str:\n    try:\n        raise LookupError('l' + str(n))\n    except LookupError as e:\n        return str(e)\n", 3L, "String l3"),
  ("IsInstance", "def f(n: int) -> int:\n    try:\n        if n > 0:\n            return [1][n]\n        return {1: 2}[n]\n    except LookupError as e:\n        return int(isinstance(e, IndexError)) * 100 + int(isinstance(e, KeyError)) * 10 + int(isinstance(e, LookupError))\n", 1L, "int 101"),
  ("IsInstanceKey", "def f(n: int) -> int:\n    try:\n        if n > 0:\n            return [1][n]\n        return {1: 2}[n]\n    except LookupError as e:\n        return int(isinstance(e, IndexError)) * 100 + int(isinstance(e, KeyError)) * 10 + int(isinstance(e, LookupError))\n", 0L, "int 11"),
  ("Reraised", "def g(n: int) -> int:\n    try:\n        return [1][n]\n    except LookupError as e:\n        raise e\n\ndef f(n: int) -> int:\n    try:\n        return g(n)\n    except IndexError:\n        return -1\n", 4L, "int -1"),
  ("InTuple", "def f(n: int) -> str:\n    try:\n        if n > 5:\n            raise ValueError('v')\n        return ['a'][n]\n    except (LookupError, ValueError) as e:\n        return str(e)\n", 3L, "String list index out of range"),
  ("Subclass", "class Missing(LookupError):\n    pass\n\ndef f(n: int) -> str:\n    try:\n        raise Missing('m' + str(n))\n    except LookupError as e:\n        return str(e)\n", 2L, "String m2"),
  ("StrKey", "def f(n: int) -> str:\n    d = {'a': 1}\n    try:\n        return str(d['b' * n])\n    except KeyError as e:\n        return str(e)\n", 2L, "String 'bb'"),
  ("BoolKey", "def f(n: int) -> str:\n    d = {True: 1}\n    try:\n        return str(d[n > 5])\n    except KeyError as e:\n        return str(e)\n", 2L, "String False"),
  ("PopMissing", "def f(n: int) -> str:\n    d = {1: 'a'}\n    try:\n        return d.pop(n)\n    except KeyError as e:\n        return str(e)\n", 9L, "String 9"),
  ("DelMissing", "def f(n: int) -> str:\n    d = {1: 'a'}\n    try:\n        del d[n]\n        return 'gone'\n    except KeyError as e:\n        return str(e)\n", 8L, "String 8"),
  ("SetRemoveMissing", "def f(n: int) -> str:\n    s = {'x'}\n    try:\n        s.remove('y' + str(n))\n        return 'gone'\n    except KeyError as e:\n        return str(e)\n", 4L, "String 'y4'")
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
    var work = Directory.CreateTempSubdirectory("polypiler-lookup-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "lookup" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./lookup{profile.Extension}\");\nconsole.log(String(m.f({argument}n)));\n");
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

}
