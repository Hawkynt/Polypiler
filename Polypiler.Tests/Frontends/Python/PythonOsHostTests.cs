using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #1931: the constants of <c>os</c> that belong to the platform the program runs on, read from the
/// host's platform where they are read, never folded where the program was translated; and the
/// environment through the host. The Linux values are what CPython 3.14 gives on Linux, the Windows
/// values those of <c>ntpath</c>, the macOS and other values those of <c>posixpath</c>.
/// </summary>
[TestFixture]
public sealed class PythonOsHostTests {

  private const string Constants = "import os\n\ndef f() -> str:\n    alt = str(os.altsep)\n"
    + "    return os.name + '|' + os.sep + '|' + os.pathsep + '|' + alt + '|' + os.linesep + '|' + os.devnull + '|' + os.curdir + os.pardir\n";

  private const string Posix = "posix|/|:|None|\n|/dev/null|...";

  private static readonly Dictionary<string, string> _environment = new() { ["HOME"] = "/home/a", ["EMPTY"] = "" };

  private static object? Run(string source, string platform = "linux")
    => IrInterpreter.InstantiateHosted(PythonSnippet.Module(source), new FixedHost([], _environment, platform)).Call("f", []);

  [TestCase("windows", "nt|\\|;|/|\r\n|nul|...")]
  [TestCase("linux", Posix)]
  [TestCase("darwin", Posix)]
  [TestCase("other", Posix)]
  public void TheConstants_AreThoseOfThePlatformItRunsOn(string platform, string expected)
    => Assert.That(Run(Constants, platform), Is.EqualTo(expected));

  [TestCase("windows", "\\;nt")]
  [TestCase("linux", "/:posix")]
  public void NamesImportedFromOs_AreThoseOfThePlatformItRunsOn(string platform, string expected)
    => Assert.That(Run("from os import sep, pathsep, name\n\ndef f() -> str:\n    return sep + pathsep + name\n", platform), Is.EqualTo(expected));

  [TestCase("windows", true)]
  [TestCase("linux", false)]
  public void AComparisonWithTheName_IsMadeWhereItRuns(string platform, bool expected)
    => Assert.That(Run("import os\n\ndef f() -> bool:\n    return os.name == 'nt'\n", platform), Is.EqualTo(expected));

  [TestCase("return str(os.environ.get('HOME'))", "/home/a")]
  [TestCase("return os.environ.get('NOPE', 'none')", "none")]
  [TestCase("return os.environ.get('EMPTY', 'none')", "")]
  [TestCase("return os.environ['HOME']", "/home/a")]
  [TestCase("return os.getenv('HOME', 'none') + os.getenv('NOPE', 'none')", "/home/anone")]
  [TestCase("return str(os.getenv('NOPE'))", "None")]
  [TestCase("return str('HOME' in os.environ) + str('NOPE' in os.environ) + str('NOPE' not in os.environ)", "TrueFalseTrue")]
  [TestCase("return str(os.environ.get('HOME', None)) + str(os.getenv('NOPE', None))", "/home/aNone")]
  [TestCase("return os.fspath('a/b')", "a/b")]
  [TestCase("return str(len(os.fspath(b'ab')))", "2")]
  public void TheEnvironment_IsTheHosts(string body, string expected)
    => Assert.That(Run("import os\n\ndef f() -> str:\n    " + body + "\n"), Is.EqualTo(expected));

  [Test]
  public void AVariableNotSet_RaisesKeyError()
    => Assert.That(Run("import os\n\ndef f() -> str:\n    try:\n        return os.environ['NOPE']\n    except KeyError as e:\n        return 'missing ' + str(e)\n"), Is.EqualTo("missing 'NOPE'"));

  [Test]
  public void TheEnvironmentImportedFromOs_IsTheHosts()
    => Assert.That(Run("from os import environ, getenv\n\ndef f() -> str:\n    return environ.get('HOME', '') + getenv('NOPE', '!')\n"), Is.EqualTo("/home/a!"));

  private const string OnTargets = "import os\n\ndef f() -> str:\n    alt = str(os.altsep)\n"
    + "    return os.name + '|' + os.sep + '|' + os.pathsep + '|' + alt + '|' + os.linesep + '|' + os.devnull + '|' + str('PATH' in os.environ) + '|' + os.environ.get('POLYPILER_UNSET_X', 'd')\n";

  // What CPython 3.14 gives on Linux, where the targets run.
  private const string OnLinux = "String posix|/|:|None|\n|/dev/null|True|d";

  [Test, Category("Slow")]
  public void TheEmittedCSharp_RunsAsCPythonOnLinux() {
    Assume.That(System.OperatingSystem.IsLinux(), "the expected values are those of Linux");
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(OnTargets)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [])), Is.EqualTo(OnLinux));
  }

  [Test, Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPythonOnLinux() {
    Assume.That(System.OperatingSystem.IsLinux(), "the expected values are those of Linux");
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(OnTargets), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-os-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "os" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./os{profile.Extension}\");\nprocess.stdout.write(String(m.f()));\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      Assert.That("String " + output, Is.EqualTo(OnLinux), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>The environment written, iterated, held or popped, and <c>sys.modules</c> and <c>sys.flags</c>, which no static answer gives exactly, stay refused.</summary>
  [TestCase("import os\n\ndef f() -> int:\n    os.environ['A'] = 'b'\n    return 0\n")]
  [TestCase("import os\n\ndef f() -> int:\n    n = 0\n    for k in os.environ:\n        n += 1\n    return n\n")]
  [TestCase("import os\n\ndef f() -> int:\n    e = os.environ\n    return 0\n")]
  [TestCase("import os\n\ndef f() -> str:\n    return os.environ.pop('A')\n")]
  [TestCase("import os\n\ndef f() -> str:\n    return os.environ.get(1)\n")]
  [TestCase("import os\n\ndef f() -> str:\n    return os.getenv('A', 1)\n")]
  [TestCase("import sys\n\ndef f() -> int:\n    return len(sys.modules)\n")]
  [TestCase("import sys\n\ndef f() -> int:\n    return sys.flags.optimize\n")]
  [TestCase("import os\n\ndef f() -> str:\n    return os.fspath(3)\n")]
  [TestCase("import os\n\ndef f() -> str:\n    return os.fspath()\n")]
  [TestCase("import os\n\ndef f() -> str:\n    return os.fspath('a', 'b')\n")]
  [TestCase("import os\n\ndef f() -> str:\n    return str(os.getenv())\n")]
  [TestCase("import os\n\ndef f() -> str:\n    return os.environ.get('A', 'b', 'c')\n")]
  public void TheSurfaceBeyondTheHost_IsRefused(string source)
    => Assert.That(PythonSnippet.Refusals(source), Is.Not.Empty.And.None.Contains("PLY0001"));

}
