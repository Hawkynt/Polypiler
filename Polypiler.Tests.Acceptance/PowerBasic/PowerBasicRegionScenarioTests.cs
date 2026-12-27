using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Optimize.Target;
using Polypiler.Core.Verification.Runners;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tests.Acceptance.Runners;

namespace Polypiler.Tests.Acceptance.PowerBasic;

/// <summary>
/// The steps of <c>tests/features/lang/pb/be-pb-region-release.feature</c>: region release (#3815) under
/// the pinned PB-Compiler and DOSBox-X: a loop that makes a list of 256 DWORDs per call stays within
/// PowerBASIC's 64 KiB arrays only because each call's allocations are released when it returns, while
/// an allocation a function returns or adds to an older list stays readable. The expected values are
/// those of the C# source. The table is a list, not an array: an array field is filled from a
/// <c>LOCAL</c> array, which PB-Compiler does not release when its procedure returns (PB-Compiler#979).
/// </summary>
[TestFixture, Category("Acceptance"), Category("EndToEnd"), Layer("basic")]
[RequiresToolchain(PowerBasicRunner.Compiler), RequiresToolchain(PowerBasicRunner.Emulator)]
public sealed class PowerBasicRegionScenarioTests {

  private const string Source = """
    using System.Collections.Generic;
    namespace Regions;
    public sealed class Table {
      public List<uint> Entries = new List<uint>();
      public List<int> Fed = new List<int>();
      public Table(uint seed) { for (var i = 0; i < 256; ++i) this.Entries.Add(seed + (uint)i); }
      public void Feed(int value) { this.Fed.Add(value); }
      public int Result() => (int)this.Entries[this.Fed.Count];
    }
    public sealed class Item {
      public int Value;
      public Item(int value) { this.Value = value; }
    }
    public static class Snippet {
      private static List<Item> Log = new List<Item>();
      public static int Instance(uint seed) { var t = new Table(seed); t.Feed(3); return t.Result(); }
      public static int Loop(int n) { var total = 0; for (var i = 0; i < n; ++i) total += Snippet.Instance((uint)i); return total; }
      public static List<int> Make() { var l = new List<int> { 1, 2 }; return l; }
      public static int Both() { var x = Snippet.Make(); return x[0] * 10 + x[1]; }
      public static void Remember() { var item = new Item(9); Snippet.Log.Add(item); }
      public static int Remembered() {
        Snippet.Remember(); Snippet.Remember(); Snippet.Remember();
        var sum = 0;
        foreach (var item in Snippet.Log) sum += item.Value;
        return sum * 10 + Snippet.Log.Count;
      }
    }
    """;

  private DirectoryInfo? _workspace;

  [SetUp]
  public void CreateWorkspace() => this._workspace = Directory.CreateTempSubdirectory("polypiler-pbregion-");

  [TearDown]
  public void DeleteWorkspace() => this._workspace?.Delete(true);

  private IReadOnlyList<string> Run(string dialect, TargetPassOptions passes, params PrototypeCall[] calls) {
    var profile = PowerBasicProfile.Parse(PowerBasicProfile.Prefix + dialect);
    var translated = PowerBasicFixtures.Translate(PrototypeFixture.Import("Regions.cs", Source), profile, passes);
    Assert.That(translated.Problems, Is.Empty);
    return PowerBasicDriver.Outcomes(PowerBasicRunnerCaseTests.Runner(this._workspace!.FullName), translated.Files!, translated.Module!, translated.Names!, calls, profile.Name, passes);
  }

  [TestCase("pb35")]
  [TestCase("pb36")]
  public void RegionsAreReleased_AndWhatEscapesStaysReadable(string dialect) {
    var outcomes = Run(dialect, TargetPassOptions.Default, new PrototypeCall("Loop", [1]), new("Loop", [60]), new("Loop", [400]), new("Both", []), new("Remembered", []));
    Assert.That(outcomes, Is.EqualTo(new[] { "1", "1830", "80200", "12", "273" }));
  }

  /// <summary>PB-Compiler ends the program on <c>OUT OF ARRAY SPACE</c> rather than raising a trappable error, so the call after the loop never prints.</summary>
  [Test]
  public void WithoutRegionRelease_TheSameLoopRunsOutOfArraySpace()
    => Assert.That(() => Run("pb35", new TargetPassOptions { Disabled = new HashSet<string> { "O0503" } }, new PrototypeCall("Loop", [400]), new("Loop", [1])),
      Throws.InvalidOperationException.With.Message.Contains("OUT OF ARRAY SPACE"));

}
