using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Verification.Oracles.Msil;
using Polypiler.Core.Verification.Running;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Support.Msil;

namespace Polypiler.Tests.Acceptance.Formats.Msil;

/// <summary>
/// The timing line of an oracle build (#3548): how long the <c>dotnet build</c> ran, how it ended and how many builds ran beside it,
/// the evidence for the builds on Windows runners that reach their 60 s limit.
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("core")]
[RequiresToolchain(ClrOracle.Toolchain)]
public sealed class ClrOracleBuildTimingTests {

  /// <summary>Given a source, when the fixture runner builds it, then the build leaves a timing line naming its project, its time, its outcome and its neighbours.</summary>
  [Test]
  public void ABuild_LogsItsTimingLine() {
    var build = MsilFixtureBuilder.Build("TimedBuild", "public static class TimedBuild { public static int F() => 1; }");
    Assert.That(build.Succeeded, Is.True, string.Join("; ", build.Diagnostics));
    var line = MsilFixtureBuilder.TimedBuilds.Lines.LastOrDefault(text => text.StartsWith("clr build TimedBuild.csproj: ", System.StringComparison.Ordinal));
    Assert.That(line, Does.Match(@"^clr build TimedBuild\.csproj: ran \d+ ms, Completed; \d+ other builds running at its start, \d+ at its end; limit \d+ ms$"));
    Assert.That(line, Does.EndWith($"limit {(long)RunLimits.Default.WallTime.TotalMilliseconds} ms"));
  }

}
