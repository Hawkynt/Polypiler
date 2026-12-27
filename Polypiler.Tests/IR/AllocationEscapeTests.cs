using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// Which functions are regions (#3815): a call whose allocations - its own and its callees' - all die
/// when it returns. Anything that lets an allocation outlive the call, or that the analysis cannot
/// follow, rules the region out and names why.
/// </summary>
[TestFixture]
public sealed class AllocationEscapeTests {

  private static IrModule Imported(string source) {
    var result = CSharpFrontend.Import("Regions.cs", "using System;\nusing System.Collections.Generic;\nnamespace Regions;\n" + source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  private static readonly IrModule Module = Imported(Shapes);

  private static AllocationEscape Analysed(string source) => AllocationEscape.Of(ReferenceEquals(source, Shapes) ? Module : Imported(source));

  private const string Shapes = """
    public sealed class Table {
      public uint[] Entries = new uint[256];
      public List<int> Fed = new List<int>();
      public Table(uint seed) { for (var i = 0; i < 256; ++i) this.Entries[i] = seed + (uint)i; }
      public void Feed(int value) { this.Fed.Add(value); }
      public int Result() => (int)this.Entries[this.Fed.Count];
    }
    public sealed class Holder {
      public Table Kept;
      public Holder(Table kept) { this.Kept = kept; }
    }
    public static class Demo {
      private static List<List<int>> Log = new List<List<int>>();
      private static Table Shared = new Table(1);
      public static int Sum() { var a = new List<int> { 1, 2, 3, 4 }; var s = 0; foreach (var v in a) s += v; return s; }
      public static List<int> Make() { return new List<int> { 1, 2 }; }
      public static List<int> Pass() { var x = Demo.Make(); return x; }
      public static int Count() { var x = Demo.Make(); return x.Count; }
      public static void Remember() { var item = new List<int> { 9 }; Demo.Log.Add(item); }
      public static int Instance(uint seed) { var t = new Table(seed); t.Feed(3); return t.Result(); }
      public static int FeedShared() { Demo.Shared.Feed(1); return Demo.Shared.Result(); }
      public static void FeedGiven(Table given) { given.Feed(2); }
      public static int ThroughHolder(Table given) { var h = new Holder(given); h.Kept.Feed(4); return 0; }
      public static int Pure(int x) => x * 2 + 1;
      public static void Publish() { Demo.Shared = new Table(2); }
      public static int Captured() { var l = new List<int> { 5 }; Func<int> f = () => l.Count; return f(); }
      public static int Deep(int n) { var t = new List<int> { n }; return n <= 0 ? t.Count : Demo.Deep(n - 1) + t.Count; }
      public static int Loop() { var total = 0; for (var i = 0; i < 60; ++i) total += Demo.Instance((uint)i); return total; }
    }
    """;

  [TestCase("Sum")]
  [TestCase("Count")]
  [TestCase("Instance")]
  [TestCase("Deep")]
  [TestCase("Loop")]
  public void AFunctionWhoseAllocationsDieWithTheCall_IsARegion(string function) {
    var analysis = Analysed(Shapes);
    Assert.That(analysis.Reason(Functions.Of(function)), Is.Null);
    Assert.That(analysis.IsRegion(Functions.Of(function)), Is.True);
  }

  [TestCase("Pass", "returns a reference")]
  [TestCase("Make", "returns a reference")]
  [TestCase("Remember", "grows a list older than the call")]
  [TestCase("FeedShared", "to 'Feed', which stores into it")]
  [TestCase("FeedGiven", "stores into an object reachable from parameter 'given'")]
  [TestCase("ThroughHolder", "to 'Feed', which stores into it")]
  [TestCase("Pure", "allocates nothing")]
  [TestCase("Publish", "stores a reference into the global")]
  [TestCase("Captured", "function value")]
  [TestCase("Table.Feed", "stores into an object reachable from parameter")]
  public void AFunctionThatLetsAnAllocationOutliveTheCall_IsNoRegion_AndSaysWhy(string function, string reason) {
    var analysis = Analysed(Shapes);
    Assert.That(analysis.IsRegion(Functions.Of(function)), Is.False);
    Assert.That(analysis.Reason(Functions.Of(function)), Does.Contain(reason));
  }

  private const string Edges = """
    public abstract class Shape {
      public abstract int Area();
    }
    public sealed class Square : Shape {
      public List<int> Sides;
      public Square() { this.Sides = new List<int>(); }
      public override int Area() { this.Sides.Add(1); return this.Sides.Count; }
    }
    public sealed class Circle : Shape {
      public override int Area() => 3;
    }
    public interface IArea {
      int Size();
    }
    public sealed class Patch : IArea {
      public int Size() => 2;
    }
    public static class Edge {
      public static int Interface() { IArea a = new Patch(); var l = new List<int> { a.Size() }; return l.Count; }
      public static int Named() { var l = new List<int> { 1 }; try { return l[3]; } catch (ArgumentOutOfRangeException e) { return e.Message.Length; } }
      public static int Keys() { var d = new Dictionary<int, int>(); d[1] = 2; var s = 0; foreach (var pair in d) s += pair.Value; return s; }
      public static int Chosen(bool b) { var l = b ? new List<int>() : new List<int>(); l.Add(1); return l.Count; }
      private static int[][] Kept = new int[][] { new int[1], new int[1] };
      public static int Virtual() { Shape s = new Square(); return s.Area(); }
      public static void Element(int[][] given) { given[0] = new int[2]; }
      public static void GlobalElement() { Edge.Kept[0] = new int[2]; }
      public static void Replace(List<Square> given) { given[0] = new Square(); }
      public static void Put(Dictionary<int, int> given) { given[1] = 2; }
      public static void Through(ref Square given) { given = new Square(); }
      public static int Swapped() { var a = new Square(); Edge.Through(ref a); return a.Sides.Count; }
      public static int Peek(ref List<int> given) => given.Count;
      public static int Peeked() { var l = new List<int>(); return Edge.Peek(ref l); }
      public static int Inner() { var l = new List<int> { 1 }; throw new InvalidOperationException("x", new Exception("y")); }
      public static int Plain() { var l = new List<int> { 1 }; if (l.Count > 0) throw new InvalidOperationException("x"); return 0; }
      public static int Caught() { var l = new List<int> { 1 }; try { return l[3]; } catch (ArgumentOutOfRangeException) { return -1; } }
      public static IEnumerable<int> Numbers() { var l = new List<int> { 1 }; yield return l.Count; }
      public static int Mutual(int n) { var l = new List<int> { 1 }; return n <= 0 ? l.Count : Edge.Other(n - 1); }
      public static int Other(int n) => Edge.Mutual(n - 1) + 1;
    }
    """;

  [TestCase("Virtual")]
  [TestCase("Interface")]
  [TestCase("Named")]
  [TestCase("Keys")]
  [TestCase("Chosen")]
  [TestCase("Plain")]
  [TestCase("Caught")]
  [TestCase("Mutual")]
  [TestCase("Other")]
  public void AnEdgeWhoseAllocationsDieWithTheCall_IsARegion(string function)
    => Assert.That(Analysed(Edges).Reason(function), Is.Null);

  [TestCase("Element", "stores into an object reachable from parameter 'given'")]
  [TestCase("GlobalElement", "stores a reference into an array older than the call")]
  [TestCase("Replace", "stores into an object reachable from parameter 'given'")]
  [TestCase("Put", "stores into an object reachable from parameter 'given'")]
  [TestCase("Through", "stores a reference through a reference parameter")]
  [TestCase("Swapped", "calls 'Through', which stores a reference through a reference parameter")]
  [TestCase("Peeked", "takes a reference to a variable that holds a reference")]
  [TestCase("Square.Area", "stores into an object reachable from parameter")]
  [TestCase("Inner", "throws an exception that carries a reference")]
  [TestCase("Numbers", "is a generator")]
  public void AnEdgeThatLetsAnAllocationOutliveTheCall_IsNoRegion_AndSaysWhy(string function, string reason)
    => Assert.That(Analysed(Edges).Reason(function), Does.Contain(reason));

  [Test]
  public void AFunctionNotOfTheModule_IsNoRegion()
    => Assert.That(Analysed(Shapes).Reason("Nowhere"), Is.EqualTo("not a function of the module"));

  [Test]
  public void NothingATruthValueANumberAndAString_CarryNoReference_AnArrayDoes() {
    Assert.That(new[] { IrType.Void, IrType.Bool, IrType.I32, IrType.F64, IrType.String }.Select(AllocationEscape.Carries), Is.All.False);
    Assert.That(AllocationEscape.Carries(IrType.Array(IrType.I32)), Is.True);
  }

  /// <summary>The IR name of a C# method of <see cref="Shapes"/>: a static one's own name, an instance one's as Class.Method.</summary>
  private static class Functions {
    public static string Of(string method) {
      var names = Module.Functions.Select(function => function.Name).ToList();
      return names.SingleOrDefault(name => name == method) ?? throw new AssertionException($"no function {method} among {string.Join(", ", names)}");
    }
  }

}
