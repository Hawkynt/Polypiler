using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Tests.Acceptance.Kotlin;
using Polypiler.Tests.Acceptance.Prototype;
using Polypiler.Tests.Acceptance.Support;

namespace Polypiler.Tests.Acceptance;

/// <summary>Ends what the tests of the assembly share for the run: the node workers, the warm Kotlin compilers and the scenario workspaces.</summary>
[SetUpFixture]
public sealed class ToolchainRun {

  /// <summary>Stops every node worker and Kotlin compiler the tests started and checks that no scenario left its workspace behind.</summary>
  [OneTimeTearDown]
  public void EndTheRun() {
    Toolchain.StopWorkers();
    WarmKotlinc.StopWorkers();
    var left = ScenarioWorkspace.Created.Where(Directory.Exists).ToList();
    Assert.That(left, Is.Empty, $"{left.Count} scenario workspaces were left behind");
  }

}
