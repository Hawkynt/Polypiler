using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Runners;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.PowerBasic;

/// <summary>
/// The steps of <c>tests/features/lang/pb/be-pb-settled-operands.feature</c> (#4529): accesses of lists,
/// shared arrays and objects through calls that make the arrays behind them grow, under the pinned
/// PB-Compiler and DOSBox-X. The functions of a dialect run in one program.
/// </summary>
[Binding, Scope(Feature = "PowerBASIC runs a call before the access whose store it may move")]
public sealed class PowerBasicSettledOperandSteps : IDisposable {

  private const string Source = """
    #nullable disable
    using System;
    using System.Collections.Generic;
    namespace Settled;
    public class Node {
      public int X;
      public string S = "";
      public Node Next;
      public int[] Items;
      public List<int> Kids;
      public Node(int x) { this.X = x; if (x == 39) this.S = "xx"; }
    }
    public class Leaf : Node { public Leaf(int x) : base(x) { } }
    public class Twig : Leaf { public Twig(int x) : base(x) { } }
    public static class Demo {
      private static int calls;
      private static List<int> list = new List<int>();
      private static Node held;
      private static List<int> L(int k) { var l = new List<int>(); for (var i = 0; i < k; ++i) l.Add(i + k); return l; }
      private static List<string> W(int k) { var l = new List<string>(); for (var i = 0; i < k; ++i) l.Add(i == 3 ? "abc" : "z"); return l; }
      private static Node M(int n) { Node r = null; for (var i = 0; i < n; ++i) { var q = new Node(i); q.Next = r; r = q; } r.Kids = L(3); return r; }
      private static List<Node> Ns(int n) { var l = new List<Node>(); for (var i = 0; i < n; ++i) l.Add(new Node(i)); return l; }
      private static int[] A(int n) { var a = new int[n]; for (var i = 0; i < n; ++i) a[i] = i + n; var b = a; return b; }
      private static int I(int n, int v) { var l = L(n); var m = M(n); return v + l.Count - n + m.X - n + 1; }
      private static Node T(int n) { ++calls; M(n); return new Twig(n); }
      private static int Swap(int n) { list = L(n); return 0; }
      private static int Put(int n) { held.Items = A(n); return 0; }
      private static Node None() => null;
      public static int Element() => L(9)[2];
      public static int Text() => W(20)[3].Length;
      public static int Field() => M(20).X;
      public static int TextField() => M(40).S.Length;
      public static int Chained() => M(40).Next.X;
      public static int FieldsList() => M(20).Kids[1];
      public static int ListsObject() => Ns(40)[20].X;
      public static int Index() { var k = L(3); var first = k[I(40, 1)]; k[I(20, 2)] = I(45, 7); return first * 100 + k[2]; }
      public static int NewArray() { var e = new[] { I(20, 1), I(40, 2), I(70, 3) }; var f = e; return f[0] + f[1] * 10 + f[2] * 100; }
      public static int Through() { Func<int, int> f = n => I(n, 4); var k = L(4); return k[f(40) - 1]; }
      public static int Condition() { var i = 0; while (i < 5 && L(20)[i] < 23) ++i; var o = new Node(5); var both = o.X > 4 && M(40).X > 38 ? M(70).X : 0; return i * 100 + both; }
      public static int Replaced() { list = L(3); var first = list[Swap(40)]; held = new Node(1); held.Items = A(3); return first * 100 + held.Items[Put(60)] * 0 + held.Items[0]; }
      private static int[] Counted() { ++calls; A(40); return held.Items; }
      public static int Stepped() { calls = 0; held = new Node(1); held.Items = A(4); Counted()[1]++; var before = Counted()[2]++; return held.Items[1] * 10 + before * 10 + held.Items[2] * 5 + calls * 3; }
      public static int TypeTests() { calls = 0; var both = T(3) is Leaf && T(4) is Leaf; return both ? 10 + calls : calls; }
      public static int NoCall() { var k = L(4); var o = new Node(6); var i = 1; return k[i + 1] * 3 + o.X; }
      public static int Outside() => L(9)[9];
      public static int Missing() => None().X;
    }
    """;

  private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("polypiler-pbsettled-");
  private IrModule? _module;
  private Dictionary<string, string> _outcomes = [];

  public void Dispose() => this._workspace.Delete(true);

  [Given("^the C# class Demo, whose functions make lists and objects that outgrow their stores$")]
  public void TheClass() => this._module = PrototypeFixture.Import("Settled.cs", Source);

  [When("^it is translated to PowerBASIC (\\w+) and runs under PB-Compiler and DOSBox-X$")]
  public void TranslatedAndRun(string dialect) {
    var profile = PowerBasicProfile.Parse(PowerBasicProfile.Prefix + dialect);
    var translated = PowerBasicFixtures.Translate(this._module!, profile);
    Assert.That(translated.Problems, Is.Empty);
    var calls = this._module!.Functions.Where(function => function is { IsPublic: true, Parameters.Count: 0 } && translated.Names!.ContainsKey(function.Name))
      .Select(function => new PrototypeCall(function.Name, [])).ToList();
    var outcomes = PowerBasicDriver.Outcomes(PowerBasicRunnerCaseTests.Runner(this._workspace.FullName), translated.Files!, translated.Module!, translated.Names!, calls, profile.Name, TargetPassOptions.Default);
    this._outcomes = calls.Zip(outcomes).ToDictionary(pair => pair.First.Method, pair => pair.Second, StringComparer.Ordinal);
  }

  [Then("^its functions return$")]
  public void Return(DataTable table) => Assert.Multiple(() => {
    foreach (var row in table.Rows)
      Assert.That(this._outcomes[row["function"]], Is.EqualTo(row["value"]), $"{row["function"]}: {row["what it accesses"]}");
  });

  /// <summary>The errors are the traps of the IR, by the numbers the backend raises them with.</summary>
  [Then("^\"(\\w+)\" stops with error (\\d+)$")]
  public void Stops(string function, int error)
    => Assert.That(this._outcomes[function], Is.EqualTo(PowerBasicEmitter.ErrorNumbers.Where(pair => pair.Value == error).Select(pair => PrototypeFixture.Trap(pair.Key)).First()));

}
