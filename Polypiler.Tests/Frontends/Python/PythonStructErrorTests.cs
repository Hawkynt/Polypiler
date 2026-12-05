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
/// #2016: struct.error is caught as CPython catches it: by the attribute of the module, imported from it, in a tuple of handlers and with its message. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonStructErrorTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("AnAttributeOfTheModuleWithItsMessage", "import struct\n\n\ndef f(n: int) -> str:\n    try:\n        return str(struct.unpack('<i', bytes(n))[0])\n    except struct.error as e:\n        return 'error: ' + str(e)\n", 2L, "String error: unpack requires a buffer of 4 bytes"),
  ("AnAttributeOfTheModuleNotRaised", "import struct\n\n\ndef f(n: int) -> str:\n    try:\n        return str(struct.unpack('<i', bytes(n))[0])\n    except struct.error as e:\n        return 'error: ' + str(e)\n", 4L, "String 0"),
  ("ImportedFromTheModuleNotRaised", "from struct import error, pack\n\n\ndef f(n: int) -> str:\n    try:\n        return str(len(pack('<h', n)))\n    except error:\n        return 'out of range'\n", 100L, "String 2"),
  ("ImportedFromTheModule", "from struct import error, pack\n\n\ndef f(n: int) -> str:\n    try:\n        return str(len(pack('<h', n)))\n    except error:\n        return 'out of range'\n", 40000L, "String out of range"),
  ("InATupleOfHandlersTheOther", "import struct\n\n\ndef f(n: int) -> str:\n    try:\n        if n < 0:\n            raise ValueError('negative')\n        return str(struct.pack('<B', n)[0])\n    except (struct.error, ValueError) as e:\n        return 'caught: ' + str(e)\n", -1L, "String caught: negative"),
  ("InATupleOfHandlersNotRaised", "import struct\n\n\ndef f(n: int) -> str:\n    try:\n        if n < 0:\n            raise ValueError('negative')\n        return str(struct.pack('<B', n)[0])\n    except (struct.error, ValueError) as e:\n        return 'caught: ' + str(e)\n", 7L, "String 7"),
  ("InATupleOfHandlers", "import struct\n\n\ndef f(n: int) -> str:\n    try:\n        if n < 0:\n            raise ValueError('negative')\n        return str(struct.pack('<B', n)[0])\n    except (struct.error, ValueError) as e:\n        return 'caught: ' + str(e)\n", 300L, "String caught: 'B' format requires 0 <= number <= 255"),
  ("PropagatedToAnException", "import struct\n\n\ndef g(n: int) -> int:\n    return struct.unpack('<H', bytes(n))[0]\n\n\ndef f(n: int) -> str:\n    try:\n        return str(g(n))\n    except Exception as e:\n        return 'an Exception: ' + str(e)\n", 1L, "String an Exception: unpack requires a buffer of 2 bytes"),
  ("PropagatedToAnExceptionNotRaised", "import struct\n\n\ndef g(n: int) -> int:\n    return struct.unpack('<H', bytes(n))[0]\n\n\ndef f(n: int) -> str:\n    try:\n        return str(g(n))\n    except Exception as e:\n        return 'an Exception: ' + str(e)\n", 2L, "String 0"),
  ("RaisedByTheProgramNot", "import struct\n\n\ndef f(n: int) -> str:\n    try:\n        if n > 1:\n            raise struct.error('too big')\n        return 'small'\n    except struct.error as e:\n        return str(e)\n", 1L, "String small"),
  ("RaisedByTheProgram", "import struct\n\n\ndef f(n: int) -> str:\n    try:\n        if n > 1:\n            raise struct.error('too big')\n        return 'small'\n    except struct.error as e:\n        return str(e)\n", 2L, "String too big"),
  ("RaisedWithoutAMessage", "import struct\n\n\ndef f(n: int) -> str:\n    try:\n        if n > 1:\n            raise struct.error\n        return 'small'\n    except struct.error as e:\n        return 'bare ' + str(e)\n", 2L, "String bare "),
  ("OfAModuleImportedUnderAnotherName", "import struct as s\n\n\ndef f(n: int) -> str:\n    try:\n        return str(s.unpack('<b', bytes(n))[0])\n    except s.error:\n        return 'short'\n", 0L, "String short"),
  ("OfAModuleImportedUnderAnotherNameNotRaised", "import struct as s\n\n\ndef f(n: int) -> str:\n    try:\n        return str(s.unpack('<b', bytes(n))[0])\n    except s.error:\n        return 'short'\n", 1L, "String 0")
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
    var work = Directory.CreateTempSubdirectory("polypiler-struct-error-").FullName;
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

  /// <summary>A name in an except clause that is no struct.error and no other exception class is refused by name.</summary>
  [TestCase("import math\n\n\ndef f(n: int) -> int:\n    try:\n        return n\n    except math.pi:\n        return 0\n", "names no exception class")]
  [TestCase("import math\n\n\ndef f(n: int) -> int:\n    try:\n        return n\n    except math.error:\n        return 0\n", "names no exception class")]
  [TestCase("import struct\n\n\ndef f(n: int) -> int:\n    try:\n        return n\n    except struct.pack:\n        return 0\n", "names no exception class")]
  [TestCase("import struct\n\n\ndef f(n: int) -> int:\n    try:\n        return n\n    except n.error:\n        return 0\n", "names no exception class")]
  [TestCase("import struct\n\n\ndef f(n: int) -> int:\n    try:\n        return n\n    except struct.error.args:\n        return 0\n", "names no exception class")]
  [TestCase("from struct import pack\n\n\ndef f(n: int) -> int:\n    try:\n        return n\n    except pack:\n        return 0\n", "names no exception class")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
