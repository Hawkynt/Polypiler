using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #2068: <c>time</c> on the clock of the IR. The clocks are read through the fixed host by the
/// interpreter, whose values are exact; a program whose outcome does not hang on the moment - a sleep
/// that lasts at least its length, the wall clock against its nanoseconds, a monotonic clock that
/// never goes back, and every check of <c>sleep</c> - runs in the interpreter, as C# and on node as
/// CPython 3.14 runs it.
/// </summary>
[TestFixture]
public sealed class PythonTimeTests {

  /// <summary>Measures a sleep and compares the clocks: 1111 for f(1000) where every property holds, as CPython 3.14 gives.</summary>
  private const string Measured = "import time\nfrom time import perf_counter as pc, sleep\n\n\ndef f(n: int) -> int:\n    t0 = time.monotonic_ns()\n    start = pc()\n    sleep(0.05)\n    time.sleep(0)\n    time.sleep(False)\n    waited = pc() - start\n    w = time.time_ns() // 1_000_000_000 - int(time.time())\n    return (1 if waited >= 0.05 else 0) + (10 if w in (0, -1) else 0) + (100 if time.monotonic_ns() >= t0 else 0) + n\n";

  /// <summary>Each check of <c>time.sleep</c> by its argument, as CPython 3.14's <c>pytime.c</c> makes it.</summary>
  private const string Checked = "import math\nimport time\n\n\ndef probe(x: float) -> str:\n    try:\n        time.sleep(x)\n    except ValueError as e:\n        return 'V ' + str(e)\n    except OverflowError as o:\n        return 'O ' + str(o)\n    except OSError as s:\n        return 'E ' + str(s.errno) + ' ' + s.strerror\n    return 'ok'\n\n\ndef probe_int(x: int) -> str:\n    try:\n        time.sleep(x)\n    except ValueError as e:\n        return 'V ' + str(e)\n    except OverflowError as o:\n        return 'O ' + str(o)\n    except OSError as s:\n        return 'E ' + str(s.errno) + ' ' + s.strerror\n    return 'ok'\n\n\ndef f(n: int) -> str:\n    floats = [-1.0, -0.5, -1e-10, math.nan, math.inf, -math.inf, 1e10, 9223372036.8547759, 0.0, -0.0, 1e-10, 9223372036.8]\n    ints = [-1, 10**10, -10**20, 9223372037, -9223372037, -9223372036, 0, 9223372036]\n    if n < len(floats):\n        return probe(floats[n])\n    if n < len(floats) + len(ints):\n        return probe_int(ints[n - len(floats)])\n    return probe_int(n > 100)\n";

  private static readonly (string Name, long Argument, string Expected)[] Sleeps = [
    ("NegativeOne", 0L, "V sleep length must be non-negative"),
    ("NegativeHalf", 1L, "V sleep length must be non-negative"),
    ("NegativeBelowOneNanosecond", 2L, "V sleep length must be non-negative"),
    ("NotANumber", 3L, "V Invalid value NaN (not a number)"),
    ("Infinity", 4L, "O timestamp out of range for C PyTime_t"),
    ("NegativeInfinity", 5L, "O timestamp out of range for C PyTime_t"),
    ("FloatBeyondPyTime", 6L, "O timestamp out of range for C PyTime_t"),
    ("FloatJustBeyondPyTime", 7L, "O timestamp out of range for C PyTime_t"),
    ("Zero", 8L, "ok"),
    ("NegativeZero", 9L, "ok"),
    ("BelowOneNanosecond", 10L, "ok"),
    ("FloatDeadlineBeyondPyTime", 11L, "E 22 Invalid argument"),
    ("NegativeInt", 12L, "V sleep length must be non-negative"),
    ("IntBeyondPyTime", 13L, "O timestamp out of range for C PyTime_t"),
    ("NegativeIntBeyondPyTime", 14L, "O timestamp out of range for C PyTime_t"),
    ("IntJustBeyondPyTime", 15L, "O timestamp out of range for C PyTime_t"),
    ("NegativeIntJustBeyondPyTime", 16L, "O timestamp out of range for C PyTime_t"),
    ("NegativeIntJustInsidePyTime", 17L, "V sleep length must be non-negative"),
    ("IntZero", 18L, "ok"),
    ("IntDeadlineBeyondPyTime", 19L, "E 22 Invalid argument"),
    ("Bool", 20L, "ok")
  ];

  /// <summary>A monotonic clock a second after boot, as a real machine's is at least: CPython's deadline counts from it.</summary>
  private const long Uptime = 1_000_000_000;

  private static object? Interpret(string source, long argument, FixedHost? host = null)
    => IrInterpreter.InstantiateHosted(PythonSnippet.Module(source), host ?? new FixedHost([], new Dictionary<string, string>())).Call("f", new BigInteger(argument));

  private static IEnumerable<TestCaseData> Named(string method)
    => Sleeps.Select(item => new TestCaseData(Checked, item.Argument, "String " + item.Expected).SetName($"{method}({item.Name})"))
      .Append(new TestCaseData(Measured, 1000L, "int 1111").SetName($"{method}(SleepIsMeasured)"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheEmittedJavaScript_OnNode_RunsAsCPython));

  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_RunsAsCPython(string source, long argument, string expected) {
    var result = Interpret(source, argument, new FixedHost([], new Dictionary<string, string>()) { MonotonicClock = Uptime });
    Assert.That((result is string ? "String " : "int ") + result, Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(CSharp)), Category("Slow")]
  public void TheEmittedCSharp_RunsAsCPython(string source, long argument, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(source)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [argument])), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(JavaScript)), Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPython(string source, long argument, string expected) {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(source), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-time-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "snippet" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./snippet{profile.Extension}\");\nconsole.log(String(m.f({argument}n)));\n");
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

  /// <summary>The fixed host's clocks, exactly: its wall clock as a float (CPython divides the nanoseconds as a double, so .25 is not exact), and the monotonic clock over a sleep.</summary>
  [TestCase("def f(n: int) -> float:\n    return time.time()\n", 1767323045.2499998)]
  [TestCase("def f(n: int) -> float:\n    a = time.monotonic()\n    time.sleep(0.5)\n    return time.monotonic() - a\n", 0.5)]
  [TestCase("def f(n: int) -> float:\n    a = time.perf_counter()\n    time.sleep(n)\n    return time.perf_counter() - a\n", 0.0)]
  public void TheFixedClock_IsReadAsAFloat(string source, double expected)
    => Assert.That(Interpret("import time\n\n\n" + source, 0), Is.EqualTo(expected));

  [TestCase("def f(n: int) -> int:\n    return time.time_ns()\n", "1767323045250000000")]
  [TestCase("def f(n: int) -> int:\n    a = time.perf_counter_ns()\n    time.sleep(n)\n    return time.perf_counter_ns() - a\n", "2000000000")]
  [TestCase("def f(n: int) -> int:\n    a = time.monotonic_ns()\n    time.sleep(True)\n    return time.monotonic_ns() - a\n", "1000000000")]
  public void TheFixedClock_IsReadAsNanoseconds(string source, string expected)
    => Assert.That(Interpret("import time\n\n\n" + source, 2), Is.EqualTo(BigInteger.Parse(expected)));

  /// <summary>A sleep gives None, as CPython 3.14's does.</summary>
  [Test]
  public void ASleep_GivesNone()
    => Assert.That(Interpret("import time\n\n\ndef f(n: int) -> None:\n    return time.sleep(0)\n", 0), Is.Null);

  /// <summary>
  /// A sleep whose deadline, the monotonic clock plus the length saturated at <c>PyTime_t</c>'s maximum,
  /// reaches that maximum is <c>OSError(22, 'Invalid argument')</c>, as CPython 3.14's on Linux, and sleeps
  /// nothing; one just below it sleeps.
  /// </summary>
  [TestCase(854_775_806L, "ok 1")]
  [TestCase(854_775_807L, "E 22 Invalid argument 0")]
  [TestCase(854_775_808L, "E 22 Invalid argument 0")]
  [TestCase(long.MaxValue - 1, "E 22 Invalid argument 0")]
  public void ASleep_WhoseDeadlineReachesTheLimit_IsInvalid(long clock, string expected) {
    var host = new FixedHost([], new Dictionary<string, string>()) { MonotonicClock = clock };
    var result = Interpret("import time\n\n\ndef f(n: int) -> str:\n    try:\n        time.sleep(9223372036)\n    except OSError as e:\n        return 'E ' + str(e.errno) + ' ' + e.strerror\n    return 'ok'\n", 0, host);
    Assert.That(result + " " + host.Slept.Count, Is.EqualTo(expected));
  }

  /// <summary>A sleep is rounded away from zero to whole nanoseconds, as <c>_PyTime_ROUND_TIMEOUT</c> rounds it.</summary>
  [TestCase("1e-10", 1L)]
  [TestCase("0.0000000015", 2L)]
  [TestCase("0.25", 250000000L)]
  [TestCase("9223372036", 9223372036000000000L)]
  public void ASleep_IsRoundedUpToNanoseconds(string seconds, long nanoseconds) {
    var host = new FixedHost([], new Dictionary<string, string>());
    Interpret($"import time\n\n\ndef f(n: int) -> None:\n    time.sleep({seconds})\n", 0, host);
    Assert.That(host.Slept, Is.EqualTo(new[] { nanoseconds }));
  }

  [TestCase("def f(n: int) -> None:\n    time.sleep(secs=1)\n", "error PLY1802: 'time.sleep(secs=1), which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> float:\n    return time.time(1)\n", "error PLY1802: 'time.time(1), which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> None:\n    time.sleep()\n", "error PLY1802: 'time.sleep(), which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> None:\n    time.sleep(None)\n", "error PLY1802: 'the value None of None' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> None:\n    time.sleep('1')\n", "error PLY1802: 'time.sleep('1') of a value of the type str, which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> str:\n    return str(time.strptime('2026', '%Y'))\n", "error PLY1833: 'time.strptime' is neither part of this import nor in the Python call map")]
  public void Uses_OutsideTheSubset_AreRefused(string source, string named)
    => Assert.That(string.Join("\n", PythonSnippet.Refusals("import time\n\n\n" + source)), Does.Contain(named));

}
