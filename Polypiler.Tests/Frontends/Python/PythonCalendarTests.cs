using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #2069: the calendar of <c>time</c> on the clock of the IR. The cases of
/// <c>PythonCalendarTests.Cases.cs</c> run in order in one program - <c>mktime</c> keeps the offset of
/// its last call, as glibc does - in the interpreter on Europe/Berlin as its zone file gives it about
/// the instants of the cases, against CPython 3.14 on glibc with <c>TZ=Europe/Berlin</c>; and natively,
/// as C# and on node, in the zone of Europe/Berlin, or where <c>TZ</c> does not set the zone (Windows)
/// against the interpreter in the zone of the machine.
/// </summary>
[TestFixture]
public sealed partial class PythonCalendarTests {

  private const long Second = 1_000_000_000;

  /// <summary>
  /// Europe/Berlin about the instants of the cases (from CPython's <c>zoneinfo</c>): local mean time
  /// until 1893, then CET, and the changes of 2022 to 2027 and of 2045 and 2050, the years a time after
  /// 2262 takes its offset from.
  /// </summary>
  private static readonly (long From, long Offset)[] _berlin = [
    (long.MinValue, 3208), (-2422054408 * Second, 3600),
    (1648342800 * Second, 7200), (1667091600 * Second, 3600), (1679792400 * Second, 7200), (1698541200 * Second, 3600),
    (1711846800 * Second, 7200), (1729990800 * Second, 3600), (1743296400 * Second, 7200), (1761440400 * Second, 3600),
    (1774746000 * Second, 7200), (1792890000 * Second, 3600), (1806195600 * Second, 7200), (1824944400 * Second, 3600),
    (2374102800 * Second, 7200), (2392851600 * Second, 3600), (2531955600 * Second, 7200), (2550704400 * Second, 3600)
  ];

  /// <summary>The years whose offsets the cases read, at 1678 and 1970 to 2050.</summary>
  private static readonly int[] _years = [1969, 1970, 2022, 2023, 2024, 2025, 2026, 2027, 2045, 2050];

  private static FixedHost Host((long From, long Offset)[] zone) => new([], new Dictionary<string, string>()) { Zone = zone };

  private static string[] Expected => [.. Cases.Select(item => $"{item.Name}: {item.Expected}")];

  /// <summary>What the cases give run in order in the interpreter on a zone.</summary>
  private static string[] Interpreted((long From, long Offset)[] zone) {
    var instance = IrInterpreter.InstantiateHosted(PythonSnippet.Module(Source), Host(zone));
    return [.. Cases.Select((item, index) => $"{item.Name}: {instance.Call("f", new BigInteger(index))}")];
  }

  [Test]
  public void TheInterpreter_RunsAsCPython()
    => Assert.That(Interpreted(_berlin), Is.EqualTo(Expected));

  /// <summary>Without seconds or a time tuple, the clock's instant: 2026-01-02 03:04:05.25 UTC on the fixed host, 04:04:05 in Berlin.</summary>
  [TestCase("return time.ctime()", "Fri Jan  2 04:04:05 2026")]
  [TestCase("return time.asctime()", "Fri Jan  2 04:04:05 2026")]
  [TestCase("return time.strftime('%Y-%m-%d %H:%M:%S %z')", "2026-01-02 04:04:05 +0100")]
  [TestCase("return str(time.gmtime())", "time.struct_time(tm_year=2026, tm_mon=1, tm_mday=2, tm_hour=3, tm_min=4, tm_sec=5, tm_wday=4, tm_yday=2, tm_isdst=0)")]
  [TestCase("return str(time.gmtime(None))", "time.struct_time(tm_year=2026, tm_mon=1, tm_mday=2, tm_hour=3, tm_min=4, tm_sec=5, tm_wday=4, tm_yday=2, tm_isdst=0)")]
  [TestCase("t = time.localtime()\n    return str(t.tm_hour) + ' ' + str(t.tm_gmtoff) + ' ' + str(len(t))", "4 3600 9")]
  [TestCase("return strftime('%A', gmtime(0))", "Thursday")]
  public void TheClock_IsTheInstantOfNow(string body, string expected) {
    var source = $"import time\nfrom time import gmtime, strftime\n\n\ndef f(n: int) -> str:\n    {body}\n";
    var instance = IrInterpreter.InstantiateHosted(PythonSnippet.Module(source), Host(_berlin));
    Assert.That(instance.Call("f", new BigInteger(0)), Is.EqualTo(expected));
  }

  /// <summary>The offsets of mktime's cache start at 0 and are those of the call before; a fresh program starts again.</summary>
  [Test]
  public void TheCache_BelongsToTheProgram() {
    const string ambiguous = "import time\n\n\ndef f(n: int) -> float:\n    if n == 1:\n        time.mktime((2026, 7, 15, 12, 0, 0, 0, 0, -1))\n    return time.mktime((2026, 10, 25, 2, 30, 0, 0, 0, -1))\n";
    var module = PythonSnippet.Module(ambiguous);
    var first = IrInterpreter.InstantiateHosted(module, Host(_berlin));
    var second = IrInterpreter.InstantiateHosted(module, Host(_berlin));
    Assert.That((first.Call("f", new BigInteger(1)), second.Call("f", new BigInteger(0))), Is.EqualTo((1792888200.0, 1792891800.0)));
  }

  [TestCase("def f(n: int) -> int:\n    return time.localtime(n).tm_isdst\n", "error PLY1833: 'time.localtime(...).tm_isdst' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    return time.localtime(n).tm_zone\n", "error PLY1833: 'time.localtime(...).tm_zone' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> int:\n    return time.localtime(n)[8]\n", "error PLY1833: 'time.localtime(...).tm_isdst' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> int:\n    return time.localtime(n)[-1]\n", "error PLY1833: 'time.localtime(...).tm_isdst' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    return str(time.localtime(n))\n", "error PLY1833: 'time.localtime(...).tm_isdst' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    return f'{time.localtime(n)!r}'\n", "error PLY1833: 'time.localtime(...).tm_isdst' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> float:\n    return time.mktime(time.localtime(n))\n", "error PLY1833: 'time.mktime' of a tm_isdst other than the constant -1 is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> float:\n    return time.mktime((2026, 7, 15, 12, 0, 0, 0, 0, 0))\n", "error PLY1833: 'time.mktime' of a tm_isdst other than the constant -1")]
  [TestCase("def f(n: int) -> float:\n    return time.mktime((2026, 7, 15, 12, 0, 0, 0, 0, n))\n", "error PLY1833: 'time.mktime' of a tm_isdst other than the constant -1")]
  [TestCase("def f(n: int) -> float:\n    return time.mktime(time.struct_time((2026, 7, 15, 12, 0, 0, 0, 0, 1)))\n", "error PLY1833: 'time.mktime' of a tm_isdst other than the constant -1")]
  [TestCase("def f(n: int) -> str:\n    return time.strftime('%Z')\n", "error PLY1833: ''%Z' in time.strftime' is neither part of this import nor in the Python call map: it names the zone (#2077)")]
  [TestCase("def f(n: int) -> str:\n    return time.strftime('%c')\n", "error PLY1833: ''%c' in time.strftime' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    return time.strftime('%-d')\n", "error PLY1833: ''%-' in time.strftime' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    return time.strftime('100%')\n", "error PLY1833: ''%' in time.strftime' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    return time.strftime('%\U0001F600')\n", "error PLY1833: ''%\U0001F600' in time.strftime' is neither part of this import nor in the Python call map")]
  [TestCase("def f(s: str) -> str:\n    return time.strftime(s)\n", "error PLY1833: 'time.strftime' of a format other than a str constant is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    return str(time.tzname)\n", "error PLY1833: 'time.tzname' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> int:\n    return time.timezone\n", "error PLY1833: 'time.timezone' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    return str(time.strptime('2026', '%Y'))\n", "error PLY1833: 'time.strptime' is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    return time.ctime(secs=n)\n", "error PLY1802: 'time.ctime(secs=n), which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> str:\n    return str(time.gmtime(n, n))\n", "error PLY1802: 'time.gmtime(n, n), which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> float:\n    return time.mktime()\n", "error PLY1802: 'time.mktime(), which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> str:\n    return str(time.gmtime('0'))\n", "error PLY1802: 'time.gmtime('0') of a value of the type str, which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> str:\n    return time.asctime((2026, 7, 15))\n", "error PLY1802: 'time.asctime((2026, 7, 15)) of a value of the type tuple[int, int, int], which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> str:\n    return time.asctime((2026, 7, 15, 0, 0, 0, 0, 1, 0.5))\n", "which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> int:\n    return time.gmtime(n)[n]\n", "error PLY1802: 'the index n of a time.struct_time; a struct_time is indexed by a constant within it' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> int:\n    return time.gmtime(n)[9]\n", "error PLY1802: 'the index 9 of a time.struct_time; a struct_time is indexed by a constant within it' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> int:\n    return time.gmtime(n).tm_year_\n", "error PLY1802: 'the attribute tm_year_ of a value of the type time.struct_time, which raises AttributeError,' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> str:\n    return str(time.struct_time((2026, 7, 15, 12, 0, 0, 2, 196, 0)).tm_gmtoff)\n", "error PLY1802: 'the value None of time.struct_time((2026, 7, 15, 12, 0, 0, 2, 196, 0)).tm_gmtoff' is not supported by the Python frontend")]
  public void Uses_OutsideTheSubset_AreRefusedByName(string source, string named)
    => Assert.That(string.Join("\n", PythonSnippet.Refusals("import time\n\n\n" + source)), Does.Contain(named));

  /// <summary>
  /// The zone the native programs run in, as the interpreter's fixed host: Europe/Berlin where
  /// <c>TZ</c> sets it, else the machine's, read from .NET about the years of the cases.
  /// </summary>
  private static (long From, long Offset)[] NativeZone() {
    if (!OperatingSystem.IsWindows())
      return _berlin;

    var zone = TimeZoneInfo.Local;
    long Offset(long seconds) => (long)zone.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime).TotalSeconds;
    var first = new DateTimeOffset(1678, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
    var changes = new List<(long From, long Offset)> { (long.MinValue, Offset(first)) };
    foreach (var year in _years) {
      var start = new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
      var end = new DateTimeOffset(year + 1, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
      for (var at = start; at < end; at += 900)
        if (Offset(at) != changes[^1].Offset)
          changes.Add((at * Second, Offset(at)));
    }

    return [.. changes];
  }

  private static string[] NativeExpected => Native(OperatingSystem.IsWindows() ? Interpreted(NativeZone()) : Expected);

  /// <summary>
  /// The lines a run on the host compares: all but the offset of local mean time, which glibc keeps to
  /// the second (Berlin before 1893: 3208) and .NET and node give in whole minutes (3240 and 3180).
  /// </summary>
  private static string[] Native(string[] lines) => [.. lines.Where(line => !line.StartsWith("LocaltimeFarPast: ", StringComparison.Ordinal))];

  [Test, Category("EndToEnd")]
  public void TheEmittedCSharp_RunsAsCPython() {
    var text = LegalizedCSharp.Emit(PythonSnippet.Module(Source), CSharpProfile.Net100).Single().Content;
    var type = Regex.Match(text, @"^(?:public |internal )?static (?:partial )?class (@?\w+)", RegexOptions.Multiline).Groups[1].Value;
    var work = Directory.CreateTempSubdirectory("polypiler-calendar-").FullName;
    try {
      var program = Path.Combine(work, "calendar.dll");
      Compile(text + $$"""

        public static class PolypilerEntry {
          public static void Main() {
            global::System.Console.OutputEncoding = new global::System.Text.UTF8Encoding(false);
            global::System.Console.Write({{type}}.everything());
          }
        }
        """, program);
      File.WriteAllText(Path.Combine(work, "calendar.runtimeconfig.json"),
        $$"""{ "runtimeOptions": { "tfm": "net10.0", "framework": { "name": "Microsoft.NETCore.App", "version": "{{Environment.Version}}" } } }""");
      Assert.That(Native(Named(Start("dotnet", work, [program]))), Is.EqualTo(NativeExpected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  [TestCase("es2022", "esm")]
  [TestCase("es2020", "cjs")]
  [Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPython(string level, string format) {
    var profile = JavaScriptProfile.Parse(level, format);
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(Source), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-calendar-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "calendar" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $$"""
        const m = await import("./calendar{{profile.Extension}}");
        process.stdout.write((m.default ?? m).everything());
        """);
      Assert.That(Native(Named(Start("node", work, [Path.Combine(work, "run.mjs")]))), Is.EqualTo(NativeExpected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>
  /// Every C# profile that holds a Python <c>int</c> compiles the calendar, legalized as <c>translate</c>
  /// legalizes it; the earlier ones refuse the module for its arbitrary-precision integers.
  /// </summary>
  private static IEnumerable<CSharpProfile> CSharpProfiles => CSharpProfile.All.Where(profile => CSharpCapabilities.Default.HasApi(CSharpCapabilities.BigIntegerApi, profile));

  [TestCaseSource(nameof(CSharpProfiles)), Category("Slow")]
  public void CSharp_EveryProfile_WritesTheCalendarItsCompilerAccepts(CSharpProfile profile) {
    var legalized = CSharpEmitter.Legalize(PythonSnippet.Module(Source), () => PrecomputedImplementations.Module, profile, FloatMode.Accurate);
    var text = CSharpEmitter.Emit(legalized, profile, FloatMode.Accurate).Single().Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
  }

  private static string[] Named(string output) {
    var lines = output.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
    if (lines.Count > 0 && lines[^1].Length == 0)
      lines.RemoveAt(lines.Count - 1);

    return [.. lines.Select((line, index) => $"{(index < Cases.Length ? Cases[index].Name : "extra")}: {line}")];
  }

  /// <summary>Compiles C# to a console program against the assemblies of the running framework.</summary>
  private static void Compile(string source, string path) {
    var assemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
      .Where(file => Path.GetFileName(file).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(file) is "netstandard.dll" or "mscorlib.dll")
      .Select(file => MetadataReference.CreateFromFile(file));
    var compilation = CSharpCompilation.Create("calendar", [CSharpSyntaxTree.ParseText(source)], assemblies,
      new CSharpCompilationOptions(OutputKind.ConsoleApplication, optimizationLevel: OptimizationLevel.Release));
    var result = compilation.Emit(path);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.ToString()), Is.Empty, source);
  }

  /// <summary>Starts a program in the zone of Europe/Berlin and gives what it wrote to standard output.</summary>
  private static string Start(string program, string directory, IEnumerable<string> arguments) {
    var start = new ProcessStartInfo(program, arguments) {
      WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = new UTF8Encoding(false)
    };
    if (!OperatingSystem.IsWindows())
      start.Environment["TZ"] = "Europe/Berlin";

    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error.Result);
    return output;
  }

}
