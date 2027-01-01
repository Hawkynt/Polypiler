using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Optimize.Target;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Runners;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.PowerBasic;

/// <summary>
/// The steps of <c>tests/features/lang/pb/be-pb-region-release.feature</c>: region release (#3815) under
/// the pinned PB-Compiler and DOSBox-X: a loop that makes a list of 256 DWORDs per call stays within
/// PowerBASIC's 64 KiB arrays only because each call's allocations are released when it returns, while
/// an allocation a function returns or adds to an older list stays readable. The expected values are
/// those of the C# source. The table is a list, not an array: an array field is filled from a
/// <c>LOCAL</c> array, which PB-Compiler does not release when its procedure returns (PB-Compiler#979).
/// </summary>
[Binding, Scope(Feature = "PowerBASIC region release of allocations that die with their call")]
public sealed class PowerBasicRegionScenarioSteps : IDisposable {

  private const string Source = """
    using System;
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
    public sealed class Counters {
      public uint[] Cells;
      public Counters(int count) { var cells = new uint[count]; this.Cells = cells; }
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
      public static int Counted(uint seed) { var c = new Counters(4); c.Cells[1] += seed; return (int)(c.Cells[1] + c.Cells[3]); }
      public static int CountedTwice() { var first = Snippet.Counted(5); return first * 100 + Snippet.Counted(5); }
      public static void Put(List<Item> given, int value) { if (value > 0) given = Snippet.Log; given.Add(new Item(value)); }
      public static int PutOne(int value) { var own = new List<Item>(); Snippet.Put(own, value); return own.Count; }
      public static int Redirected() {
        Snippet.PutOne(7); Snippet.PutOne(8); Snippet.PutOne(0);
        return Snippet.Log[0].Value * 100 + Snippet.Log[1].Value * 10 + Snippet.Log.Count;
      }
      private static int Apply(Func<int, int> f, int n) => f(n);
      public static int Applied(int n) {
        var l = new List<int> { n };
        Func<int, int> ten = y => { var t = new List<int> { y, n }; return t[0] * 10 + t.Count; };
        Func<int, int> last = y => { var t = new List<int> { y, y, n }; return t[2] + t.Count; };
        var x = Snippet.Apply(n > 3 ? last : ten, n + 1);
        l.Add(Snippet.Apply(n > 4 ? last : ten, 1));
        return x * 100 + l[0] * 10 + l[1];
      }
    }
    """;

  private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("polypiler-pbregion-");
  private string _call = "";
  private IReadOnlyList<string> _outcomes = [];
  private IReadOnlyList<string> _report = [];
  private Exception? _stopped;

  public void Dispose() => this._workspace.Delete(true);

  /// <summary>Translates the module for a dialect, runs the calls under the runner and keeps the outcomes and the region lines of the opt report.</summary>
  private void Run(string dialect, TargetPassOptions passes, params PrototypeCall[] calls) {
    var profile = PowerBasicProfile.Parse(PowerBasicProfile.Prefix + dialect);
    var translated = PowerBasicFixtures.Translate(PrototypeFixture.Import("Regions.cs", Source), profile, passes);
    Assert.That(translated.Problems, Is.Empty);
    this._report = [.. PowerBasicEmitter.Emit(translated.Module!, profile, passes).Applications.Where(application => application.Id == "O0503").Select(application => application.Detail)];
    this._outcomes = PowerBasicDriver.Outcomes(PowerBasicRunnerCaseTests.Runner(this._workspace.FullName), translated.Files!, translated.Module!, translated.Names!, calls, profile.Name, passes);
  }

  [Given("^a class whose instances hold a list of 256 DWORDs and a list of numbers$")]
  [Given("^\"Loop\\(n\\)\" that makes one instance per iteration and adds a number it reads from it$")]
  [Given("^the same module$")]
  public void TheModule() {
    // the module is Source; the steps only name what the scenario uses of it
  }

  [Given("^\"Make\\(\\)\" that returns a new list of 1 and 2, and \"Both\\(\\)\" that reads both elements of it$")]
  public void MakeAndBoth() => this._call = "Both";

  [Given("^a static list \"Log\" and \"Remember\\(\\)\" that adds a new object holding 9 to it$")]
  public void LogAndRemember() => this._call = "Remembered";

  [Given("^\"Counted\\(seed\\)\" that adds to one element of a new array of 4 DWORDs, and \"CountedTwice\\(\\)\" that calls it twice$")]
  public void CountedTwice() => this._call = "CountedTwice";

  [Given("^\"Put\\(given, value\\)\" that adds to the static list \"Log\" instead of the list it is given, and \"PutOne\\(value\\)\" that gives it a new one$")]
  public void PutOne() => this._call = "Redirected";

  [Given("^\"Applied\\(n\\)\" that keeps a list of its own while it calls two lambdas that each make one$")]
  public void Applied() => this._call = "Applied";

  [When("^Applied is called with (\\d+)$")]
  public void AppliedCalled(int value) => this.Run("pb35", TargetPassOptions.Default, new PrototypeCall(this._call, [value]));

  [When("^the module is translated to PowerBASIC (\\w+) and Loop is called with (\\d+) under PB-Compiler and DOSBox-X$")]
  public void LoopCalled(string dialect, int count) => this.Run(dialect, TargetPassOptions.Default, new PrototypeCall("Loop", [count]));

  [When("^(?:Both|CountedTwice) is called$")]
  [When("^\"Redirected\\(\\)\" calls PutOne with 7, 8 and 0 and reads Log$")]
  [When("^\"Remembered\\(\\)\" calls Remember three times and sums the values of Log$")]
  public void Called() => this.Run("pb35", TargetPassOptions.Default, new PrototypeCall(this._call, []));

  /// <summary>PB-Compiler ends the program on <c>OUT OF ARRAY SPACE</c> rather than raising a trappable error, so the call after the loop never prints.</summary>
  [When("^it is translated with \"--disable-opt O0503\" and Loop is called with (\\d+)$")]
  public void LoopCalledWithoutRelease(int count)
    => this._stopped = Assert.Throws<InvalidOperationException>(() => this.Run("pb35", new TargetPassOptions { Disabled = new HashSet<string> { "O0503" } }, new PrototypeCall("Loop", [count]), new("Loop", [1])));

  [Then("^the outcome is (\\S+)$")]
  public void Outcome(string expected) => Assert.That(this._outcomes, Is.EqualTo(new[] { expected }));

  [Then("^the opt report lists \"(.*)\"$")]
  public void Reported(string line) => Assert.That(this._report, Has.Some.StartsWith(line), string.Join("\n", this._report));

  [Then("^the program stops with \"(.*)\"$")]
  public void Stopped(string message) => Assert.That(this._stopped!.Message, Does.Contain(message));

}
