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
      public abstract List<int> Parts();
    }
    public sealed class Square : Shape {
      public List<int> Sides;
      public Square() { this.Sides = new List<int>(); }
      public override int Area() { this.Sides.Add(1); return this.Sides.Count; }
      public override List<int> Parts() { var l = new List<int>(); return l; }
      public List<int> Own() => this.Sides;
    }
    public sealed class Circle : Shape {
      public override int Area() => 3;
      public override List<int> Parts() { var l = new List<int>(); return l; }
    }
    public sealed class Ring : Shape {
      public override int Area() => 4;
      public override List<int> Parts() { var l = new List<int>(); return l; }
    }
    public interface IArea {
      int Size();
    }
    public sealed class Patch : IArea {
      public int Size() => 2;
    }
    public static class Edge {
      public static int Rounds() { Shape s = new Circle(); var l = s.Parts(); l.Add(1); return l.Count; }
      public static int Pieces() { var q = new Square(); var l = q.Own(); l.Add(1); return l.Count; }
      public static int Reassigned(List<int> given) { var x = new List<int>(); x = given; x.Add(1); return 0; }
      public static List<int> Pick(List<int> given) { var l = new List<int>(); return given.Count > 0 ? given : l; }
      public static int Picked() { var l = Edge.Pick(new List<int>()); l.Add(1); return l.Count; }
      public static int Either(bool b, List<int> given) { var l = b ? new List<int>() : given; l.Add(1); return l.Count; }
      public static int CastFeed(Shape given) { ((Square)given).Sides.Add(1); return 0; }
      public static int AsFeed(Shape given) { (given as Square)!.Sides.Add(1); return 0; }
      public static int Collections() {
        var d = new Dictionary<int, int>(); d.Add(1, 2); d.TryAdd(3, 4);
        var h = new HashSet<int>(); h.Add(1);
        var l = new List<int>(); l.Insert(0, 1);
        return d.Count + h.Count + l.Count;
      }
      public static int Walked() { var l = new List<int> { 1 }; var s = 0; foreach (var n in Edge.Numbers()) s += n; return s + l.Count; }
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
      private static List<int> Log = new List<int>();
      public static void Redirected(List<int> given, int v) { if (v > 0) given = Edge.Log; given.Add(v); }
      public static int Redirects(int v) { var l = new List<int>(); Edge.Redirected(l, v); return l.Count; }
      public static void Renewed(List<int> given, int v) { if (v > 0) given = new List<int>(); given.Add(v); }
      public static int Renews(int v) { var l = new List<int>(); Edge.Renewed(l, v); return l.Count; }
    }
    """;

  [TestCase("Virtual")]
  [TestCase("Rounds")]
  [TestCase("Collections")]
  [TestCase("Interface")]
  [TestCase("Named")]
  [TestCase("Keys")]
  [TestCase("Chosen")]
  [TestCase("Plain")]
  [TestCase("Caught")]
  [TestCase("Renews")]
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
  [TestCase("Pieces", "grows a list older than the call")]
  [TestCase("Reassigned", "grows a list older than the call")]
  [TestCase("Redirected", "grows a list older than the call")]
  [TestCase("Redirects", "calls 'Redirected', which grows a list older than the call")]
  [TestCase("Renewed", "stores into an object reachable from parameter 'given'")]
  [TestCase("Pick", "returns a reference")]
  [TestCase("Picked", "grows a list older than the call")]
  [TestCase("Either", "grows a list older than the call")]
  [TestCase("CastFeed", "stores into an object reachable from parameter 'given'")]
  [TestCase("AsFeed", "stores into an object reachable from parameter 'given'")]
  public void AnEdgeThatLetsAnAllocationOutliveTheCall_IsNoRegion_AndSaysWhy(string function, string reason)
    => Assert.That(Analysed(Edges).Reason(function), Does.Contain(reason));

  /// <summary>Calls and host operations a module built by hand can hold, which no frontend writes into a verified module.</summary>
  [Test]
  public void ACallOutsideTheModule_OrAHostOperationGivenAReference_IsNoRegion() {
    var list = new IrLocal("l", IrType.List(IrType.I32));
    IrFunction Function(string name, IrExpr use) => new(name, true, IrType.I32, [], [list], new IrBlock([
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [])),
      new IrExprStmt(use),
      new IrReturn(new IrConst(IrType.I32, 0))
    ]));
    var module = new IrModule("Hand", [
      Function("Outside", new IrCall("Missing", IrType.I32, [new IrLocalRef(list)])),
      Function("Hosted", new IrHost(IrHostOp.WriteOutput, IrType.Void, [new IrLocalRef(list)]))
    ]);
    var analysis = AllocationEscape.Of(module);
    Assert.That(analysis.Reason("Outside"), Is.EqualTo("calls 'Missing', which is not in the module"));
    Assert.That(analysis.Reason("Hosted"), Is.EqualTo("passes a reference to 'IrHost', whose effect on it is not known"));
  }

  /// <summary>
  /// A variable an expression assigns - by a bind, or in the statements of a block value - names what
  /// it was given: the global list here, whose growth outlives the call.
  /// </summary>
  [TestCase(true, false, "grows a list older than the call")]
  [TestCase(false, false, "grows a list older than the call")]
  [TestCase(true, true, null)]
  [TestCase(false, true, null)]
  public void AVariableAnExpressionAssigns_IsAsOldAsWhatItIsGiven(bool bind, bool fresh, string? reason) {
    var type = IrType.List(IrType.I32);
    var log = new IrGlobal("Log", type, new IrCollection(IrCollectionOp.ListNew, type, []));
    var list = new IrLocal("l", type);
    IrExpr given = fresh ? new IrCollection(IrCollectionOp.ListNew, type, []) : new IrGlobalRef(log);
    IrExpr assigned = bind ? new IrBind(list, given) : new IrBlockValue(new IrBlock([new IrAssign(list, given)]), new IrLocalRef(list));
    var module = new IrModule("Hand", [
      new("Grow", true, IrType.I32, [], [list], new IrBlock([
        new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, type, [])),
        new IrExprStmt(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [assigned])),
        new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), new IrConst(IrType.I32, 1)])),
        new IrReturn(new IrConst(IrType.I32, 0))
      ]))
    ]) { Globals = [log] };
    Assert.That(AllocationEscape.Of(module).Reason("Grow"), Is.EqualTo(reason));
  }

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
