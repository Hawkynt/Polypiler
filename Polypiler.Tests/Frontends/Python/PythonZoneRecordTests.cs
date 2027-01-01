using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #2077: the type record of the zone - <c>tm_isdst</c>, <c>tm_zone</c>, <c>%Z</c>, <c>mktime</c> settled
/// by the zone's DST flags, <c>tzname</c>, <c>daylight</c>, <c>timezone</c> and <c>altzone</c> - against
/// CPython 3.14 on glibc. The cases of <c>PythonZoneRecordTests.Cases.cs</c> run in order in one program
/// in the interpreter on each zone as glibc gives its types, and natively as C# with <c>TZ</c> set to
/// it, or where <c>TZ</c> does not set the zone (Windows) against the interpreter in the zone of the
/// machine. JavaScript has no zone record and refuses them by name.
/// </summary>
[TestFixture]
public sealed partial class PythonZoneRecordTests {

  private const long Second = 1_000_000_000;

  /// <summary>The clock of the cases: a day of the year whose zones CPython was asked for.</summary>
  private static readonly DateTimeOffset _recorded = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

  private static FixedHost Host(IReadOnlyList<IrZoneType> zone, DateTimeOffset? now = null)
    => new([], new Dictionary<string, string>()) { Zone = zone, WallClock = (now ?? _recorded).ToUnixTimeSeconds() * Second };

  private static string[] Lines(IEnumerable<string> results) => [.. results.Select((line, index) => $"{Names[index]}: {line}")];

  private static IEnumerable<TestCaseData> ZoneCases => Zones.Select(zone => new TestCaseData(zone.Name).SetName($"TheInterpreter_RunsAsCPython_In{zone.Name}"));

  /// <summary>The cases run in order in the interpreter on a zone.</summary>
  private static string[] Interpreted(IReadOnlyList<IrZoneType> zone, DateTimeOffset? now = null) {
    var instance = IrInterpreter.InstantiateHosted(PythonSnippet.Module(Source), Host(zone, now));
    return Lines(Names.Select((_, index) => (string)instance.Call("f", new BigInteger(index))!));
  }

  [TestCaseSource(nameof(ZoneCases))]
  public void TheInterpreter_RunsAsCPython(string name) {
    var zone = Zones.Single(item => item.Name == name);
    Assert.That(Interpreted(zone.Zone), Is.EqualTo(Lines(zone.Expected)));
  }

  /// <summary>
  /// <c>tzname</c>, <c>daylight</c>, <c>timezone</c> and <c>altzone</c> are those of the clock's year, which
  /// begins at 06:00 UTC in 2027: Morocco stays at +00 from September 2026 on (CPython 3.14 on glibc).
  /// </summary>
  [TestCase(5, "+01 +01 +01 +01", "0 -3600 -3600 -3600")]
  [TestCase(6, "+00 +00 +00 +00", "0 0 0 0")]
  public void TheZoneNames_AreThoseOfTheClocksYear(int hour, string names, string offsets)
    => Assert.That(Interpreted(_casablanca, new(2027, 1, 1, hour, 0, 0, TimeSpan.Zero))[^2..], Is.EqualTo(new[] { $"{Names[^2]}: {names}", $"{Names[^1]}: {offsets}" }));

  /// <summary>
  /// The rows of #2077: <c>mktime</c> of a time in a skipped hour with no flag, first in its process,
  /// settled by the zone's flags where daylight time is not the higher offset of the year (CPython 3.14
  /// on glibc 2.44).
  /// </summary>
  [TestCase("Dublin", 1980, 3, 16, 2, 0, 322016400.0)]
  [TestCase("Dublin", 1980, 3, 16, 2, 30, 322018200.0)]
  [TestCase("Moscow", 2011, 3, 27, 2, 0, 1301176800.0)]
  [TestCase("Moscow", 2011, 3, 27, 2, 30, 1301178600.0)]
  [TestCase("Casablanca", 2026, 3, 22, 2, 0, 1774141200.0)]
  [TestCase("Casablanca", 2026, 3, 22, 2, 30, 1774143000.0)]
  public void AGap_FirstInItsProcess_IsSettledByTheZonesFlags(string name, int year, int month, int day, int hour, int minute, double expected) {
    const string source = "import time\n\n\ndef f(y: int, mo: int, d: int, h: int, mi: int) -> float:\n    return time.mktime((y, mo, d, h, mi, 0, 0, 0, -1))\n";
    var instance = IrInterpreter.InstantiateHosted(PythonSnippet.Module(source), Host(Zones.Single(item => item.Name == name).Zone));
    Assert.That(instance.Call("f", new BigInteger(year), new BigInteger(month), new BigInteger(day), new BigInteger(hour), new BigInteger(minute)), Is.EqualTo(expected));
  }

  /// <summary>Moscow's gap after a call of 15 January 2011, which leaves glibc's offset at +03:00 (#2077).</summary>
  [Test]
  public void MoscowsGap_AfterAJanuaryCall_IsTheOtherSide() {
    const string source = "import time\n\n\ndef f(n: int) -> float:\n    time.mktime((2011, 1, 15, 12, 0, 0, 0, 0, -1))\n    return time.mktime((2011, 3, 27, 2, 0, 0, 0, 0, -1))\n";
    var instance = IrInterpreter.InstantiateHosted(PythonSnippet.Module(source), Host(_moscow));
    Assert.That(instance.Call("f", new BigInteger(0)), Is.EqualTo(1301180400.0));
  }

  /// <summary>Without a time, the zone of the clock's instant: 2026-01-02 03:04:05 UTC on the fixed host (CPython 3.14 on glibc).</summary>
  [TestCase("Berlin", "CET 0")]
  [TestCase("Dublin", "GMT 1")]
  [TestCase("Sydney", "AEDT 1")]
  [TestCase("Casablanca", "+01 0")]
  public void TheZoneOfNow_IsThatOfTheClocksInstant(string name, string expected) {
    const string source = "import time\n\n\ndef f(n: int) -> str:\n    return time.strftime('%Z') + ' ' + str(time.localtime().tm_isdst)\n";
    var instance = IrInterpreter.InstantiateHosted(PythonSnippet.Module(source), Host(Zones.Single(item => item.Name == name).Zone));
    Assert.That(instance.Call("f", new BigInteger(0)), Is.EqualTo(expected));
  }

  [Test]
  public void WithoutAZone_TheRecordIsUniversal() {
    const string source = "import time\n\n\ndef f(n: int) -> str:\n    t = time.localtime(n)\n    return t.tm_zone + ' ' + str(t.tm_isdst) + ' ' + time.tzname[0] + ' ' + str(time.daylight)\n";
    var instance = IrInterpreter.InstantiateHosted(PythonSnippet.Module(source), Host([]));
    Assert.That(instance.Call("f", new BigInteger(1784073600)), Is.EqualTo("UTC 0 UTC 0"));
  }

  [Test]
  public void JavaScript_RefusesTheRecordByName() {
    var problems = LegalizedJavaScript.Check(PythonSnippet.Module(Source), JavaScriptProfile.Parse("es2022", "esm")).Select(problem => problem.Message).Distinct();
    Assert.That(problems, Is.EquivalentTo(new[] { "HostLocalIsDst", "HostLocalAbbreviation" }.Select(name => $"host operation '{name}' cannot be expressed in profile 'es2022': it has no zone record")));
  }

  [TestCase("def f(n: int) -> str:\n    return time.strftime('%Z', (2026, 7, 15, 12, 0, 0, 0, 0, 1))\n", "''%Z' in time.strftime' of a time tuple is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    return time.strftime('%Z', time.struct_time((2026, 7, 15, 12, 0, 0, 0, 0, 1)))\n", "''%Z' in time.strftime' of a time tuple is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    t = time.tzname\n    return t[0]\n", "'time.tzname' as a value is neither part of this import nor in the Python call map")]
  [TestCase("def f(n: int) -> str:\n    return time.tzname[-3]\n", "'time.tzname' as a value is neither part of this import nor in the Python call map")]
  public void Uses_OutsideTheRecord_AreRefusedByName(string source, string named)
    => Assert.That(string.Join("\n", PythonSnippet.Refusals("import time\n\n\n" + source)), Does.Contain(named));

  /// <summary>Every C# profile that holds a Python <c>int</c> compiles the cases, legalized as <c>translate</c> legalizes them.</summary>
  private static IEnumerable<CSharpProfile> CSharpProfiles => CSharpProfile.All.Where(profile => CSharpCapabilities.Default.HasApi(CSharpCapabilities.BigIntegerApi, profile));

  [TestCaseSource(nameof(CSharpProfiles)), Category("Slow")]
  public void CSharp_EveryProfile_WritesTheRecordItsCompilerAccepts(CSharpProfile profile) {
    var legalized = CSharpEmitter.Legalize(PythonSnippet.Module(Source), () => PrecomputedImplementations.Module, profile, FloatMode.Accurate);
    var text = CSharpEmitter.Emit(legalized, profile, FloatMode.Accurate).Single().Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
  }

  /// <summary>
  /// The zone of the machine as the interpreter's fixed host where <c>TZ</c> does not set the zone
  /// (Windows): its types read from .NET about the years of the cases.
  /// </summary>
  private static IrZoneType[] MachineZone() {
    var zone = TimeZoneInfo.Local;
    IrZoneType Type(long seconds, long from) {
      var instant = DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
      var dst = zone.IsDaylightSavingTime(instant);
      return new(from, (long)zone.GetUtcOffset(instant).TotalSeconds, dst, dst ? zone.DaylightName : zone.StandardName);
    }

    var changes = new List<IrZoneType> { Type(new DateTimeOffset(2009, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(), long.MinValue) };
    foreach (var (first, last) in new[] { (2009, 2013), (2024, 2029) }) {
      var end = new DateTimeOffset(last, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
      for (var at = new DateTimeOffset(first, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(); at < end; at += 900)
        if (Type(at, 0) is var type && type with { From = changes[^1].From } != changes[^1])
          changes.Add(type with { From = at * Second });
    }

    return [.. changes];
  }

  private static IEnumerable<TestCaseData> NativeCases => OperatingSystem.IsWindows()
    ? [new TestCaseData("Machine").SetName("TheEmittedCSharp_RunsAsCPython_InTheMachinesZone")]
    : Zones.Select(zone => new TestCaseData(zone.Name).SetName($"TheEmittedCSharp_RunsAsCPython_In{zone.Name}"));

  [TestCaseSource(nameof(NativeCases)), Category("EndToEnd")]
  public void TheEmittedCSharp_RunsAsCPython(string name) {
    var text = LegalizedCSharp.Emit(PythonSnippet.Module(Source), CSharpProfile.Net100).Single().Content;
    var type = Regex.Match(text, @"^(?:public |internal )?static (?:partial )?class (@?\w+)", RegexOptions.Multiline).Groups[1].Value;
    var work = Directory.CreateTempSubdirectory("polypiler-zone-").FullName;
    try {
      var program = Path.Combine(work, "zone.dll");
      PythonCalendarTests.Compile(text + $$"""

        public static class PolypilerEntry {
          public static void Main() {
            global::System.Console.OutputEncoding = new global::System.Text.UTF8Encoding(false);
            global::System.Console.Write({{type}}.everything());
          }
        }
        """, program);
      File.WriteAllText(Path.Combine(work, "zone.runtimeconfig.json"),
        $$"""{ "runtimeOptions": { "tfm": "net10.0", "framework": { "name": "Microsoft.NETCore.App", "version": "{{Environment.Version}}" } } }""");
      var zone = Zones.SingleOrDefault(item => item.Name == name);
      // The last two cases are the zone's names and offsets this year, so they come from the interpreter at this moment.
      string[] expected = zone.Name is null ? Interpreted(MachineZone(), DateTimeOffset.UtcNow) : [.. Lines(zone.Expected)[..^2], .. Interpreted(zone.Zone, DateTimeOffset.UtcNow)[^2..]];
      var output = PythonCalendarTests.Start("dotnet", work, [program], zone.Tz ?? "").Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0);
      Assert.That(Lines(output), Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

}
