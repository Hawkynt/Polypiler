using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #2097: the text of an OS error, as CPython's <c>OSError_str</c> and <c>BaseException_repr</c> make
/// it: <c>[Errno n] strerror: 'filename'</c> for an error of the host and the bare argument for one the
/// program raises; one made with a number and a text stays refused. Every expected value is what
/// CPython 3.14 gives on Linux.
/// </summary>
[TestFixture]
public sealed class PythonOsErrorTextTests {

  private const string Probe = "import os\n\n\ndef text(e: OSError) -> str:\n    return str(e) + '|' + repr(e) + '|' + f'{e}'\n\n\n";

  private static readonly (string Name, string Source, string Expected)[] Cases = [
  ("RemoveOfAMissingFile", "def f(n: int) -> str:\n    try:\n        os.remove('/polypiler-missing-2097')\n    except OSError as e:\n        return text(e)\n    return 'none'\n",
    "String [Errno 2] No such file or directory: '/polypiler-missing-2097'|FileNotFoundError(2, 'No such file or directory')|[Errno 2] No such file or directory: '/polypiler-missing-2097'"),
  ("OpenInAMissingDirectory", "def f(n: int) -> str:\n    try:\n        open('/polypiler-missing-2097/x')\n    except FileNotFoundError as e:\n        return str(e) + '|' + e.strerror + '|' + str(e.errno)\n    return 'none'\n",
    "String [Errno 2] No such file or directory: '/polypiler-missing-2097/x'|No such file or directory|2"),
  ("OpenOfADirectory", "def f(n: int) -> str:\n    try:\n        open('/')\n    except OSError as e:\n        return str(e) + '|' + repr(e)\n    return 'none'\n",
    "String [Errno 21] Is a directory: '/'|IsADirectoryError(21, 'Is a directory')"),
  ("RaisedWithAText", "def f(n: int) -> str:\n    try:\n        raise OSError('plain')\n    except OSError as e:\n        return text(e)\n",
    "String plain|OSError('plain')|plain"),
  ("ASubclassRaisedWithAText", "def f(n: int) -> str:\n    try:\n        raise FileNotFoundError('x')\n    except OSError as e:\n        return text(e)\n",
    "String x|FileNotFoundError('x')|x"),
  ("ASubclassRaisedIsCaughtByItsClass", "def f(n: int) -> str:\n    try:\n        raise PermissionError('denied')\n    except FileNotFoundError:\n        return 'missing'\n    except PermissionError as e:\n        return str(e) + '|' + repr(e) + '|' + f'{e}'\n",
    "String denied|PermissionError('denied')|denied"),
  ("AnOptionalError", "def f(n: int) -> str:\n    err = None\n    try:\n        os.remove('/polypiler-missing-2083')\n    except OSError as e:\n        err = e\n    return str(err)\n",
    "String [Errno 2] No such file or directory: '/polypiler-missing-2083'"),
  ("AnOptionalErrorThatIsNone", "def f(n: int) -> str:\n    err = None\n    try:\n        n = n + 1\n    except OSError as e:\n        err = e\n    return str(err)\n",
    "String None"),
  ("AnOverflowOfTheCalendar", "import time\n\n\ndef f(n: int) -> str:\n    try:\n        time.gmtime(2 ** 62)\n    except OSError as e:\n        return text(e)\n    return 'none'\n",
    "String [Errno 75] Value too large for defined data type|OSError(75, 'Value too large for defined data type')|[Errno 75] Value too large for defined data type"),
  ("ATextWithAQuote", "def f(n: int) -> str:\n    try:\n        os.remove(\"/polypiler-missing-2097'q\")\n    except OSError as e:\n        return str(e)\n    return 'none'\n",
    "String [Errno 2] No such file or directory: \"/polypiler-missing-2097'q\""),
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(Probe + item.Source, item.Expected).SetName($"{method}({item.Name})"));

  /// <summary>The interpreter runs on an empty file system of its own, where no directory is there to open.</summary>
  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython)).Where(data => !data.TestName!.Contains("OpenOfADirectory", System.StringComparison.Ordinal));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheEmittedJavaScript_OnNode_RunsAsCPython));

  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_RunsAsCPython(string source, string expected) {
    var host = new FixedHost([], new Dictionary<string, string>());
    var instance = IrInterpreter.InstantiateHosted(PythonSnippet.Module(source), host);
    Assert.That("String " + (string)instance.Call("f", new System.Numerics.BigInteger(1))!, Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(CSharp)), Category("Slow")]
  public void TheEmittedCSharp_RunsAsCPython(string source, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(source)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [1L])), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(JavaScript)), Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPython(string source, string expected) {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(source), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-oserror-").FullName;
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


  /// <summary><c>print(e)</c> of an OS error writes CPython's text (#2083); <c>print</c> of another exception its message.</summary>
  [Test]
  public void Print_WritesTheText() {
    var host = new FixedHost([], new Dictionary<string, string>());
    var source = "import os\n\n\ndef f(n: int) -> int:\n    try:\n        os.remove('/polypiler-missing-2083')\n    except OSError as e:\n        print(e)\n        print(e, 'x')\n    try:\n        raise ValueError('v')\n    except ValueError as e:\n        print(e)\n    return 0\n";
    IrInterpreter.InstantiateHosted(PythonSnippet.Module(source), host).Call("f", new System.Numerics.BigInteger(1));
    Assert.That(host.Output, Is.EqualTo("[Errno 2] No such file or directory: '/polypiler-missing-2083'\n[Errno 2] No such file or directory: '/polypiler-missing-2083' x\nv\n"));
  }

  /// <summary>An OS error made with a number and a text, which CPython turns into the subclass of the number with that text as its strerror, stays refused by name.</summary>
  [Test]
  public void AnErrorMadeWithANumber_IsRefused()
    => Assert.That(PythonSnippet.Refusals("def f(n: int) -> str:\n    try:\n        raise OSError(22, 'bad')\n    except OSError as e:\n        return str(e)\n"),
      Has.Some.Contains("an exception made with other arguments than a message: OSError(22, 'bad')"));

}
