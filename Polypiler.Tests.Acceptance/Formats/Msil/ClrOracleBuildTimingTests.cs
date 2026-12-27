using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Verification.Oracles.Msil;
using Polypiler.Core.Verification.Running;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support.Msil;

namespace Polypiler.Tests.Acceptance.Formats.Msil;

/// <summary>
/// The wall limit and the timing line of an oracle build (#3548): a build runs up to <see cref="ClrOracle.BuildLimits"/>, its line
/// says how long it ran, how it ended and how many builds ran beside it, and marks it slow past <see cref="MsilFixtureBuilder.TimedBuilds.Slow"/>.
/// The boundaries run the probe as the build step under a small limit and a small slow mark, so they take seconds.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("core")]
[RequiresToolchain(ClrOracle.Toolchain)]
public sealed class ClrOracleBuildTimingTests {

  private const string ProbeAssembly = "polypiler-probe.dll";

  private static readonly TimeSpan Limit = TimeSpan.FromSeconds(6);

  private static readonly IReadOnlyDictionary<string, ReadOnlyMemory<byte>> ProbeFiles = new[] { ProbeAssembly, "polypiler-probe.runtimeconfig.json" }
    .ToDictionary(name => name, name => (ReadOnlyMemory<byte>)File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, name)));

  private static ProcessSpec Probe(params string[] arguments) => new(ClrOracle.Toolchain, [ProbeAssembly, .. arguments]);

  /// <summary>A plan whose build step is the probe, under the small limit.</summary>
  private static RunResult Build(MsilFixtureBuilder.TimedBuilds runner, params string[] arguments) {
    var defaults = RunLimits.Default;
    var plan = new RunPlan(ProbeFiles, [Probe(arguments)], Probe("exit", "0"), new(Limit, defaults.MemoryBytes, defaults.OutputBytes, defaults.Processes), TrustLevel.Trusted);
    return runner.RunAsync(plan).GetAwaiter().GetResult();
  }

  /// <summary>Given a source, when the fixture runner builds it, then the build leaves a timing line naming its project, its time, its outcome and its neighbours.</summary>
  [Test]
  public void ABuild_LogsItsTimingLine() {
    var build = MsilFixtureBuilder.Build("TimedBuild", "public static class TimedBuild { public static int F() => 1; }");
    Assert.That(build.Succeeded, Is.True, string.Join("; ", build.Diagnostics));
    var line = MsilFixtureBuilder.Runner.Lines.LastOrDefault(text => text.StartsWith("clr build TimedBuild.csproj: ", StringComparison.Ordinal));
    Assert.That(line, Does.Match(@"^clr build TimedBuild\.csproj: ran \d+ ms, Completed; \d+ other builds running at its start, \d+ at its end; limit \d+ ms$"));
    Assert.That(line, Does.EndWith($"limit {ClrOracle.BuildWallTimeSeconds * 1000} ms"));
  }

  /// <summary>Given a build step just inside the limit, it completes, and its line marks it slow only past the slow mark.</summary>
  [TestCase(3000, 1000, true, TestName = "ABuildJustInsideTheLimit_PastTheSlowMark_IsSlow")]
  [TestCase(3000, 5500, false, TestName = "ABuildJustInsideTheLimit_InsideTheSlowMark_IsNotSlow")]
  public void ABuildInsideTheLimit_Completes(int sleepMs, int slowMs, bool slow) {
    var runner = MsilFixtureBuilder.Timed(TimeSpan.FromMilliseconds(slowMs));
    var result = Build(runner, "sleep", sleepMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
    Assert.That(result.Outcome, Is.EqualTo(RunOutcome.Completed), string.Join("; ", result.Diagnostics));
    var line = runner.Lines.Single();
    Assert.That(line, Does.StartWith("clr build dotnet-sdk: ran ").And.Contain(", Completed; ").And.Contain($"limit {(long)Limit.TotalMilliseconds} ms"));
    Assert.That(line.EndsWith($"; slow, over {slowMs} ms", StringComparison.Ordinal), Is.EqualTo(slow), line);
  }

  /// <summary>Given a build step that hangs, it ends just past the limit as PLY0031, with what it wrote to both streams, and its line marks it slow.</summary>
  [Test]
  public void ABuildThatHangs_EndsAtTheLimit_WithBothStreams() {
    var runner = MsilFixtureBuilder.Timed(TimeSpan.FromSeconds(1));
    var result = Build(runner, "stall", "7");
    Assert.That(result.Outcome, Is.EqualTo(RunOutcome.TimedOut));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Does.Contain("PLY0031"));
    Assert.That((Encoding.UTF8.GetString(result.Stdout.Span).Length, Encoding.UTF8.GetString(result.Stderr.Span).Length), Is.EqualTo((7, 7)));
    var line = runner.Lines.Single();
    Assert.That(line, Does.Contain(", TimedOut; ").And.EndWith("; slow, over 1000 ms"));
    var ran = long.Parse(line.Split(' ')[4], System.Globalization.CultureInfo.InvariantCulture);
    Assert.That(ran, Is.GreaterThanOrEqualTo((long)Limit.TotalMilliseconds).And.LessThan((long)Limit.TotalMilliseconds + 30_000));
  }

}
