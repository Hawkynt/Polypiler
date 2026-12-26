using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Records the Go backend compares by value (#3614), with a field of every type a record holds, and calls of
/// functions that compare them: equal, unequal, <c>null</c>, one object twice, NaN and the two zeros.
/// </summary>
internal static class GoRecordCases {

  /// <summary>The source: C# the C# compiler builds as well, whose results are the expected ones.</summary>
  public const string Source = """
    public class Log {
      public static int Trace;
      public static int Add(int digit) { Trace = Trace * 10 + digit; return digit; }
    }

    public struct Pair { public int X; public int Y; public Pair(int x, int y) { this.X = x; this.Y = y; } }
    public struct Weight { public double Value; public Weight(double value) { this.Value = value; } }
    public sealed class Box { public int A; public Box(int a) { this.A = a; } }

    public sealed record Step(int Start, int Length);
    public sealed record Empty();
    public sealed record Real(double D, float F);
    public sealed record Cell(Pair At, bool Used);
    public sealed record Load(Weight Of, int Count);
    public sealed record Chain(int Value, Chain Next);
    public sealed record Holder(Box Box);
    public sealed record Table(int[] Values, int Bits);
    public sealed record Limit(int? Low, double? High);
    public sealed record Counted(int Start) { public int Twice() => this.Start * 2; }

    public static class Records {
      static Step Maybe(int a) => a == 0 ? null : new Step(a, 1);
      static Chain Links(int length, int last) { Chain chain = null; for (var i = 0; i < length; ++i) chain = new Chain(i == 0 ? last : i, chain); return chain; }
      static double Number(int kind) { var zero = 0.0; return kind == 0 ? zero : kind == 1 ? -zero : kind == 2 ? zero / zero : 1.5; }

      static int? Low(int a) => a == 0 ? null : a / 2;
      static double? High(int a) => a == 0 ? null : Number(a);

      public static bool Steps(int a, int b) => new Step(a, 1) == new Step(b, 1);
      public static bool Unlike(int a, int b) => new Step(1, a) != new Step(1, b);
      public static bool Equal(int a, int b) => new Step(a, b).Equals(new Step(b, a));
      public static bool Nulls(int a, int b) => Maybe(a) == Maybe(b);
      public static int Tested(int a) { var step = Maybe(a); return step == null ? 1 : step != null ? step.Start : 2; }
      public static bool Itself(int a) { var step = Maybe(a); var other = step; return step == other; }
      public static bool Written(int a) { var step = new Step(a, 2); var other = new Step(a, 2); return step == other && !ReferenceEquals(step, other); }
      public static bool Empties() => new Empty() == new Empty();
      public static bool Reals(int a, int b) => new Real(Number(a), 1f) == new Real(Number(b), 1f);
      public static bool Singles(int a, int b) => new Real(1, (float)Number(a)) == new Real(1, (float)Number(b));
      public static bool Cells(int a, int b) => new Cell(new Pair(1, a), true) == new Cell(new Pair(1, b), true);
      public static bool Loads(int a, int b) => new Load(new Weight(Number(a)), 1) == new Load(new Weight(Number(b)), 1);
      public static bool Chains(int length, int other, int last) => Links(length, 9) == Links(other, last);
      public static bool Boxes(int a, bool same) { var box = new Box(a); return new Holder(box) == new Holder(same ? box : new Box(a)); }
      public static bool Tables(int length, bool same) { var values = new int[length]; return new Table(values, 3) == new Table(same ? values : new int[length], 3); }
      public static bool NoTables() => new Table(null, 3) == new Table(null, 3);
      public static bool HalfTable(int length) => new Table(null, 3) == new Table(new int[length], 3);
      public static bool Lows(int a, int b) => new Limit(Low(a), null) == new Limit(Low(b), null);
      public static bool Highs(int a, int b) => new Limit(1, High(a)) == new Limit(1, High(b));
      public static bool Counts(int a, int b) => new Counted(a) == new Counted(b) && new Counted(a).Twice() == a * 2;
      public static int Order(int a) { Log.Trace = 0; var same = new Step(Log.Add(1), Log.Add(a)) == new Step(Log.Add(3), Log.Add(4)); return same ? -1 : Log.Trace; }
    }
    """;

  private static readonly int[] _few = [0, 1, 2, 3];

  /// <summary>Calls of the module.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. new[] { "Steps", "Unlike", "Equal", "Nulls", "Reals", "Singles", "Cells", "Loads", "Lows", "Highs", "Counts" }
      .SelectMany(method => _few.SelectMany(a => _few.Select(b => new PrototypeCall(method, [a, b])))),
    .. new[] { "Tested", "Itself", "Written", "Order", "HalfTable" }.SelectMany(method => _few.Select(a => new PrototypeCall(method, [a]))),
    .. _few.SelectMany(length => _few.SelectMany(other => new[] { 8, 9 }.Select(last => new PrototypeCall("Chains", [length, other, last])))),
    .. new[] { "Boxes", "Tables" }.SelectMany(method => new[] { 0, 1, 5 }.SelectMany(a => new[] { false, true }.Select(same => new PrototypeCall(method, [a, same])))),
    new("Empties", []), new("NoTables", [])
  ];

  /// <summary>Lists searched by the equality of their elements (#3646).</summary>
  public const string SearchSource = """
    using System.Collections.Generic;

    public struct Pair { public int X; public int Y; public Pair(int x, int y) { this.X = x; this.Y = y; } }
    public struct Weight { public double Value; public Weight(double value) { this.Value = value; } }
    public sealed class Box { public int A; public Box(int a) { this.A = a; } }
    public sealed class Mark { }
    public sealed record Step(int Start, int Length);
    public sealed record Table(int[] Values, int Bits);

    public static class Searches {
      static double Number(int kind) { var zero = 0.0; return kind == 0 ? zero : kind == 1 ? -zero : kind == 2 ? zero / zero : 1.5; }
      static Step Maybe(int a) => a == 0 ? null : new Step(a, 1);
      static int? Low(int a) => a == 0 ? null : a / 2;
      static double? High(int a) => a == 0 ? null : Number(a);
      static int Found(int at, bool there) => at * 10 + (there ? 1 : 0);

      static List<Step> Steps(int count) { var steps = new List<Step>(); for (var i = 0; i < count; ++i) steps.Add(Maybe(i % 3)); return steps; }
      static Step Added(List<Step> steps, int a) { var step = new Step(a, 7); steps.Add(step); return new Step(a, 7); }

      public static int Records(int count, int a) { var steps = Steps(count); return Found(steps.IndexOf(Maybe(a)), steps.Contains(Maybe(a))); }
      public static int Null(int count) { var steps = Steps(count); return Found(steps.IndexOf(null), steps.Contains(null)); }
      public static int Grown(int count) { var steps = Steps(count); return Found(steps.IndexOf(Added(steps, 5)), steps.Contains(Added(steps, 6))) * 100 + steps.Count; }
      public static int Pairs(int count, int a) { var pairs = new List<Pair>(); for (var i = 0; i < count; ++i) pairs.Add(new Pair(1, i)); return Found(pairs.IndexOf(new Pair(1, a)), pairs.Contains(new Pair(a, 0))); }
      public static int Weights(int first, int a) { var weights = new List<Weight>(); weights.Add(new Weight(7)); weights.Add(new Weight(Number(first))); return Found(weights.IndexOf(new Weight(Number(a))), weights.Contains(new Weight(Number(a)))); }
      public static int Wholes(int first, int a) { var wholes = new List<int?>(); wholes.Add(9); wholes.Add(Low(first)); return Found(wholes.IndexOf(Low(a)), wholes.Contains(Low(a))); }
      public static int Reals(int first, int a) { var reals = new List<double?>(); reals.Add(9); reals.Add(High(first)); return Found(reals.IndexOf(High(a)), reals.Contains(High(a))); }
      public static int NoWhole(int a) { var wholes = new List<int?>(); wholes.Add(9); wholes.Add(Low(a)); return Found(wholes.IndexOf(null), wholes.Contains(null)); }
      public static int Arrays(int length, int kind) { var array = new int[length]; var arrays = new List<int[]>(); arrays.Add(new int[length]); arrays.Add(array); arrays.Add(null); var sought = kind == 0 ? null : kind == 1 ? array : new int[length]; return Found(arrays.IndexOf(sought), arrays.Contains(sought)); }
      public static int NoArray(bool there) { var arrays = new List<int[]>(); arrays.Add(new int[2]); if (there) arrays.Add(null); return Found(arrays.IndexOf(null), arrays.Contains(null)); }
      public static int Tables(int length, bool same) { var values = new int[length]; var tables = new List<Table>(); tables.Add(new Table(values, 3)); var sought = new Table(same ? values : new int[length], 3); return Found(tables.IndexOf(sought), tables.Contains(sought)); }
      public static int Boxes(int a, bool same) { var box = new Box(a); var boxes = new List<Box>(); boxes.Add(new Box(a)); boxes.Add(box); var sought = same ? box : new Box(a); return Found(boxes.IndexOf(sought), boxes.Contains(sought)); }
      public static int Marks(bool same) { var mark = new Mark(); var marks = new List<Mark>(); marks.Add(new Mark()); marks.Add(mark); var sought = same ? mark : new Mark(); return Found(marks.IndexOf(sought), marks.Contains(sought)); }
    }
    """;

  private static readonly bool[] _either = [false, true];

  /// <summary>Calls of <see cref="SearchSource"/>.</summary>
  public static IReadOnlyList<PrototypeCall> SearchCalls { get; } = [
    .. new[] { "Records", "Pairs", "Weights", "Wholes", "Reals", "Arrays" }.SelectMany(method => _few.SelectMany(a => _few.Select(b => new PrototypeCall(method, [a, b])))),
    .. new[] { "Null", "Grown", "NoWhole" }.SelectMany(method => _few.Select(a => new PrototypeCall(method, [a]))),
    .. new[] { "Tables", "Boxes" }.SelectMany(method => _few.SelectMany(a => _either.Select(same => new PrototypeCall(method, [a, same])))),
    .. new[] { "NoArray", "Marks" }.SelectMany(method => _either.Select(same => new PrototypeCall(method, [same])))
  ];

  /// <summary>A function that searches a list of records with one field.</summary>
  /// <param name="type">The type of the field.</param>
  /// <returns>The module.</returns>
  public static IrModule Searching(IrType type) {
    var compared = Comparing(type);
    var record = compared.Functions[0].Parameters[0].Type;
    var (list, sought) = (new IrLocal("l", IrType.List(record)), new IrLocal("v", record));
    var search = new IrCollection(IrCollectionOp.ListContains, IrType.Bool, [new IrLocalRef(list), new IrLocalRef(sought)]);
    return compared with { Functions = [new IrFunction("has", true, IrType.Bool, [list, sought], [], new IrBlock([new IrReturn(search)]))] };
  }

  /// <summary>A function that compares two records with one field.</summary>
  /// <param name="type">The type of the field.</param>
  /// <param name="base">The class the record derives from.</param>
  /// <returns>The module.</returns>
  public static IrModule Comparing(IrType type, IrClassType? @base = null) {
    var record = new IrClassType("Note") { IsRecord = true };
    if (@base is not null)
      record.Inherit(@base, []);

    record.Define([new IrField("Value", type, false)]);
    record.DefineMembers([], [], [], []);
    var (a, b) = (new IrLocal("a", IrType.Object(record)), new IrLocal("b", IrType.Object(record)));
    var same = new IrFunction("same", true, IrType.Bool, [a, b], [], new IrBlock([new IrReturn(new IrStructEquals(new IrLocalRef(a), new IrLocalRef(b)))]));
    return new IrModule("M", [same]) { Types = @base is null ? [record] : [@base, record] };
  }

}
