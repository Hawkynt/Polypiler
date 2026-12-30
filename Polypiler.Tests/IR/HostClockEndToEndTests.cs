using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// The clock of #2067 run natively (#2068): the module of <see cref="HostClockTests"/> emitted for C#
/// and for node, started in the zone of Europe/Berlin where the platform takes the zone from
/// <c>TZ</c>, reads a wall clock within the time the test took, sleeps at least what it is asked, and
/// gives the offsets of the zone exactly at its transitions.
/// </summary>
[TestFixture, Category("EndToEnd")]
public sealed class HostClockEndToEndTests {

  private const long Second = 1_000_000_000;
  private const long Spring = 1774746000 * Second;
  private const long Autumn = 1792890000 * Second;
  private const long Sleep = 50_000_000;

  private static readonly long[] _instants = [Spring - 1, Spring, Autumn - 1, Autumn];

  private static long Now => (DateTime.UtcNow.Ticks - 621355968000000000L) * 100;

  /// <summary>The offsets the program must give: Europe/Berlin's where <c>TZ</c> sets the zone, else the zone of the machine (Windows).</summary>
  private static long[] Offsets => OperatingSystem.IsWindows()
    ? [.. _instants.Select(instant => (long)TimeZoneInfo.Local.GetUtcOffset(new DateTime(621355968000000000L + instant / 100, DateTimeKind.Utc)).TotalSeconds)]
    : [3600, 7200, 7200, 3600];

  /// <summary>Checks what a program printed: the wall clock, what a sleep advanced the monotonic clock, and the offset at each instant.</summary>
  private static void Check(string output, long before, long after, string text) {
    var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => long.Parse(line.Trim(), CultureInfo.InvariantCulture)).ToList();
    Assert.That(lines, Has.Count.EqualTo(2 + _instants.Length), output + text);
    // JavaScript's wall clock counts milliseconds: a reading may lie up to one before the test's.
    Assert.That(lines[0], Is.InRange(before - Second / 1000, after), text);
    Assert.That(lines[1], Is.GreaterThanOrEqualTo(Sleep), text);
    Assert.That(lines.Skip(2), Is.EqualTo(Offsets), text);
  }

  [Test]
  public void CSharp_ReadsTheClockOfTheProcess() {
    var text = CSharpEmitter.Emit(HostClockTests.Clock(), CSharpProfile.Net100).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-clock-").FullName;
    try {
      var program = Path.Combine(work, "clock.dll");
      var offsets = string.Join(" ", _instants.Select(instant => $"global::System.Console.WriteLine(HostClock.Offset({instant}L));"));
      Compile(text + $$"""

        public static class PolypilerEntry {
          public static void Main() {
            global::System.Console.WriteLine(HostClock.Wall());
            global::System.Console.WriteLine(HostClock.Slept({{Sleep}}L));
            {{offsets}}
          }
        }
        """, program);
      File.WriteAllText(Path.Combine(work, "clock.runtimeconfig.json"),
        $$"""{ "runtimeOptions": { "tfm": "net10.0", "framework": { "name": "Microsoft.NETCore.App", "version": "{{Environment.Version}}" } } }""");
      var before = Now;
      var output = Start("dotnet", work, [program]);
      Check(output, before, Now, text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  [TestCase("es2022", "esm")]
  [TestCase("es2017", "cjs")]
  [TestCase("es5", "cjs")]
  public void JavaScript_OnNode_ReadsTheClockOfTheProcess(string level, string format) {
    var profile = JavaScriptProfile.Parse(level, format);
    var text = LegalizedJavaScript.Emit(HostClockTests.Clock(), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-clock-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "clock" + profile.Extension), text);
      // A 64-bit integer crosses as a BigInt, or below ECMAScript 2020 as its pair of halves.
      File.WriteAllText(Path.Combine(work, "run.mjs"), $$"""
        const m = await import("./clock{{profile.Extension}}");
        const module = m.default ?? m;
        const call = (name, ...rest) => (module[name] ?? module[name[0].toLowerCase() + name.slice(1)])(...rest);
        const halves = typeof call("Wall") === "object";
        const read = v => halves ? BigInt.asIntN(64, (BigInt(v.hi) << 32n) | BigInt(v.lo)) : v;
        const give = v => halves ? { hi: Number(BigInt.asUintN(64, v) >> 32n), lo: Number(BigInt.asUintN(64, v) & 0xFFFFFFFFn) } : v;
        console.log(String(read(call("Wall"))));
        console.log(String(read(call("Slept", give({{Sleep}}n)))));
        for (const instant of [{{string.Join(", ", _instants.Select(instant => instant + "n"))}}]) console.log(String(read(call("Offset", give(instant)))));
        """);
      var before = Now;
      var output = Start("node", work, [Path.Combine(work, "run.mjs")]);
      Check(output, before, Now, text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>Compiles C# to a console program against the assemblies of the running framework.</summary>
  private static void Compile(string source, string path) {
    var assemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
      .Where(file => Path.GetFileName(file).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(file) is "netstandard.dll" or "mscorlib.dll")
      .Select(RuntimeReferences.Of);
    var compilation = CSharpCompilation.Create("clock", [CSharpSyntaxTree.ParseText(source)], assemblies,
      new CSharpCompilationOptions(OutputKind.ConsoleApplication, optimizationLevel: OptimizationLevel.Release));
    var result = compilation.Emit(path);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.ToString()), Is.Empty, source);
  }

  /// <summary>Starts a program in the zone of Europe/Berlin and gives what it wrote to standard output.</summary>
  private static string Start(string program, string directory, IEnumerable<string> arguments) {
    var start = new ProcessStartInfo(program, arguments) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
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
