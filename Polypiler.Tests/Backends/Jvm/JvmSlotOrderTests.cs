using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The slots of a .NET dictionary and a hash set on the JVM (#3076), run by <c>java -Xverify:all</c> and compared with the
/// collections of the .NET that runs the tests; which types have slots, and which stay the JDK's.
/// </summary>
[TestFixture]
public sealed class JvmSlotOrderTests {

  /// <summary>A change of a dictionary or a set: a key put, a key removed, or everything cleared.</summary>
  private enum Change { Put, Remove, Clear }

  private static readonly JvmEmitOptions _class = new() { PackageFormat = JvmPackageFormat.Class };

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static string[] Classes(IrModule module) => [.. JvmEmitter.Emit(module, null, _class).Select(file => file.Path)];

  private static IEnumerable<TestCaseData> KindsAndProfiles()
    => new[] { true, false }.SelectMany(isMap => JvmProfile.Names.Select(name => new TestCaseData(isMap, JvmProfile.Parse(name)).SetArgDisplayNames(isMap ? "Map" : "Set", name)));

  private static IrStmt Changed(IrLocal table, Change change, int key, int value) {
    var isMap = table.Type.Kind == IrTypeKind.Map;
    return new IrExprStmt(change switch {
      Change.Put when isMap => Op(IrCollectionOp.MapPut, IrType.Void, R(table), I(key), I(value)),
      Change.Put => Op(IrCollectionOp.SetAdd, IrType.Bool, R(table), I(key)),
      Change.Remove => Op(isMap ? IrCollectionOp.MapRemove : IrCollectionOp.SetRemove, IrType.Bool, R(table), I(key)),
      _ => Op(isMap ? IrCollectionOp.MapClear : IrCollectionOp.SetClear, IrType.Void, R(table))
    });
  }

  /// <summary>A function that runs the changes and then gives a checksum of the keys, the values and their order.</summary>
  private static IrFunction Program(string name, bool isMap, IEnumerable<(Change Change, int Key, int Value)> changes) {
    var table = L("table", isMap ? IrType.Map(IrType.I32, IrType.I32, MapOrder.SlotReuse) : IrType.Set(IrType.I32, MapOrder.SlotReuse));
    var key = L("key", IrType.I32);
    var value = L("value", IrType.I32);
    var sum = L("sum", IrType.I32);
    IrStmt Mix(IrExpr item) => new IrAssign(sum, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(sum), I(31)), Bin(IrBinaryOp.Add, item, I(1))));
    return Function(name, IrType.I32, [], [
      new IrDeclare(table, Op(isMap ? IrCollectionOp.MapNew : IrCollectionOp.SetNew, table.Type)),
      new IrDeclare(sum, I(0)),
      .. changes.Select(change => Changed(table, change.Change, change.Key, change.Value)),
      new IrForEachCollection(R(table), EnumerationMode.Checked, key, isMap ? value : null, Block(isMap ? [Mix(R(key)), Mix(R(value))] : [Mix(R(key))])),
      Mix(Op(isMap ? IrCollectionOp.MapCount : IrCollectionOp.SetCount, IrType.I32, R(table))),
      new IrReturn(R(sum))
    ]);
  }

  /// <summary>What <see cref="Program"/> gives on .NET's own collections.</summary>
  private static int DotNet(bool isMap, IEnumerable<(Change Change, int Key, int Value)> changes) {
    var map = new Dictionary<int, int>();
    var set = new HashSet<int>();
    foreach (var (change, key, value) in changes)
      switch (change) {
        case Change.Put:
          map[key] = value;
          set.Add(key);
          break;
        case Change.Remove:
          map.Remove(key);
          set.Remove(key);
          break;
        default:
          map.Clear();
          set.Clear();
          break;
      }

    var walked = isMap ? map.SelectMany(entry => new[] { entry.Key, entry.Value }) : set;
    return unchecked(walked.Append(map.Count).Aggregate(0, (sum, item) => sum * 31 + item + 1));
  }

  private static void AgreesWithDotNet(bool isMap, JvmProfile profile, IReadOnlyList<(string Name, (Change, int, int)[] Changes)> programs) {
    var module = new IrModule("Slots", [.. programs.Select(program => Program(program.Name, isMap, program.Changes))]);
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    var calls = string.Concat(programs.Select(program => $"    System.out.println(Slots.{program.Name}());\n"));
    var printed = RunHarness(JvmEmitter.Emit(module, profile), $"public class Harness {{\n  public static void main(String[] args) {{\n{calls}  }}\n}}\n").Split('\n');
    Assert.That(printed, Is.EqualTo(programs.Select(program => DotNet(isMap, program.Changes).ToString(CultureInfo.InvariantCulture)).ToArray()));
    Assert.That(Classes(module), Is.EquivalentTo(new[] { "Slots.class", "Slots$SlotEntry.class", "Slots$SlotTable.class" }));
  }

  private static (Change, int, int) Put(int key) => (Change.Put, key, key * 7);

  private static (Change, int, int) Drop(int key) => (Change.Remove, key, 0);

  private static readonly (Change, int, int) _clear = (Change.Clear, 0, 0);

  [TestCaseSource(nameof(KindsAndProfiles))]
  public void Slots_AreWalkedAsDotNetWalksThem(bool isMap, JvmProfile profile) => AgreesWithDotNet(isMap, profile, [
    ("Empty", [Drop(1)]),
    ("LastFreedFirst", [Put(1), Put(2), Put(3), Drop(1), Drop(3), Put(4), Put(5), Put(6)]),
    ("OneFreed", [Put(1), Put(2), Drop(1), Put(3), Put(4)]),
    ("OnlyOneFreed", [Put(1), Drop(1), Put(2), Put(3)]),
    ("AllFreed", [Put(1), Put(2), Put(3), Drop(2), Drop(1), Drop(3), Put(4), Put(5), Put(6), Put(7)]),
    ("AllFreedAndNoneTaken", [Put(1), Put(2), Drop(2), Drop(1)]),
    ("FreedTwice", [Put(1), Put(2), Drop(1), Put(3), Drop(3), Put(4)]),
    ("SameKeyAgain", [Put(1), Put(2), Drop(1), Put(1)]),
    ("AbsentRemoved", [Put(1), Put(2), Drop(9), Put(3)]),
    ("ReplacedValueTakesNoSlot", [Put(1), Put(2), Put(3), Drop(1), (Change.Put, 2, 99), Put(4)]),
    ("ClearedWithFreedSlots", [Put(1), Put(2), Put(3), Drop(2), _clear, Put(5), Put(6)]),
    ("ClearedAndFilledFurther", [Put(1), Put(2), Drop(1), _clear, Put(3), Put(4), Put(5), Put(6)]),
    ("ClearedAndLeftShorter", [Put(1), Put(2), Put(3), Drop(3), _clear, Put(4)]),
    ("ClearedThenFreed", [Put(1), Put(2), Put(3), _clear, Put(4), Put(5), Drop(4), Put(6), Put(7), Put(8)]),
    ("ClearedEmpty", [_clear, Put(1), Drop(1), _clear, _clear, Put(2)])
  ]);

  /// <summary>200 programs of up to 40 random changes over ten keys, for a map and for a set.</summary>
  [TestCase(true, TestName = "RandomChanges_OfAMap")]
  [TestCase(false, TestName = "RandomChanges_OfASet")]
  public void RandomChanges(bool isMap) {
    var random = new Random(3076);
    (Change, int, int) Next() => random.Next(20) switch {
      0 => _clear,
      < 9 => Drop(random.Next(10)),
      _ => (Change.Put, random.Next(10), random.Next(100))
    };
    // The removal makes the type one of slots, whatever the random changes are.
    AgreesWithDotNet(isMap, JvmProfile.Default, [.. Enumerable.Range(0, 200)
      .Select(index => ($"F{index}", Enumerable.Range(0, random.Next(40)).Select(_ => Next()).Prepend(Drop(0)).ToArray()))]);
  }

  private const string Operations = """
    using System.Collections.Generic;
    public sealed class Box { public int N; public Box(int n) { this.N = n; } }
    public struct Point { public int X; public Point(int x) { this.X = x; } }
    public static class Slots {
      public static int Strings() {
        var d = new Dictionary<string, int> { { "a", 1 }, { "b", 2 }, { "c", 3 } };
        d.Remove("a"); d.Add("d", 4);
        if (d.TryAdd("d", 8)) d["b"] = 9;
        if (!d.TryAdd("e", 5) || d.ContainsKey("a")) d["b"] = 9;
        var s = 0; foreach (var kv in d) s = s * 10 + kv.Value; return s * 10 + d["d"];
      }
      public static int Structs() {
        var d = new Dictionary<long, Point>(); d[1] = new Point(1); d[2] = new Point(2); d.Remove(1); d[3] = new Point(3);
        var s = 0; foreach (var kv in d) { var p = kv.Value; p.X += 1; s = s * 10 + p.X; } return s * 10 + d[3].X;
      }
      public static int Boxes() {
        var a = new Box(1); var b = new Box(2); var h = new HashSet<Box> { a, b }; h.Remove(a); h.Add(new Box(3)); h.Add(a);
        var s = 0; foreach (var x in h) s = s * 10 + x.N; return s;
      }
      public static int Missing() { var d = new Dictionary<string, int> { { "a", 1 } }; d.Remove("a"); return d["a"]; }
      public static int Twice() { var d = new Dictionary<string, int> { { "a", 1 } }; d.Remove("b"); d.Add("a", 2); return 0; }
      public static int Inserted() { var d = new Dictionary<int, int> { { 1, 1 }, { 2, 2 } }; d.Remove(1); foreach (var kv in d) d[3] = 3; return 0; }
    }
    """;

  /// <summary>Every operation on types with slots, and the exceptions; the values are those .NET 10 gives for the source.</summary>
  [Test]
  public void EveryOperation_OnATableOfSlots() {
    var module = Imported(Operations);
    var calls = string.Concat(new[] { "Strings", "Structs", "Boxes", "Missing", "Twice", "Inserted" }
      .Select(name => $"    try {{ System.out.println(Slots.{name}()); }} catch (RuntimeException problem) {{ System.out.println(problem.getClass().getName()); }}\n"));
    var printed = RunHarness(JvmEmitter.Emit(module), $"public class Harness {{\n  public static void main(String[] args) {{\n{calls}  }}\n}}\n").Split('\n');
    Assert.That(printed, Is.EqualTo(new[] {
      "42354", "433", "321", "java.util.NoSuchElementException", "java.lang.IllegalArgumentException", "java.util.ConcurrentModificationException"
    }));
  }

  private static IrModule Imported(string source) {
    var imported = CSharpFrontend.Import("Slots.cs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Slots" };
  }

  /// <summary>A type has slots only where the module both removes a key from one and walks one, wherever either is written.</summary>
  [TestCase("d.Remove(1); foreach (var kv in d) { }", true, TestName = "Slots_WhereAKeyIsRemovedBeforeALoop")]
  [TestCase("foreach (var kv in d) { } d.Remove(1);", true, TestName = "Slots_WhereAKeyIsRemovedBehindALoop")]
  [TestCase("Drop(d); foreach (var kv in d) { }", true, TestName = "Slots_WhereAFunctionRemovesAKey")]
  [TestCase("System.Action f = () => { d.Remove(1); }; f(); foreach (var kv in d) { }", true, TestName = "Slots_WhereALambdaRemovesAKey")]
  [TestCase("foreach (var kv in d) d[1] = 2;", true, TestName = "Slots_WhereALoopInserts")]
  [TestCase("d.Remove(1);", false, TestName = "NoSlots_WithoutALoop")]
  [TestCase("d.Clear(); foreach (var kv in d) { }", false, TestName = "NoSlots_WhereItIsOnlyCleared")]
  [TestCase("var o = new Dictionary<int, long>(); o.Remove(1); foreach (var kv in d) { }", false, TestName = "NoSlots_WhereAKeyOfAnotherTypeIsRemoved")]
  public void SlotsOrPlain(string body, bool slots) {
    // The function that removes is there only for the case that calls it, since the rule looks at the whole module.
    var drop = body.Contains("Drop(", StringComparison.Ordinal) ? "static void Drop(Dictionary<int, int> d) { d.Remove(1); }" : "";
    var module = Imported($$"""
      using System.Collections.Generic;
      public static class Slots { {{drop}} public static int Run() { var d = new Dictionary<int, int>(); {{body}} return d.Count; } }
      """);
    Assert.That(JvmEmitter.Check(module), Is.Empty);
    Assert.That(Classes(module), slots ? Does.Contain("Slots$SlotTable.class") : Is.EqualTo(new[] { "Slots.class" }));
  }

  /// <summary>A map in the order of insertion that is walked after a removal needs no class: a LinkedHashMap has that order.</summary>
  [Test]
  public void InsertionOrder_WithARemoval_StaysTheJdks() {
    var table = L("table", IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion));
    var module = new IrModule("Slots", [Function("Run", IrType.I32, [],
      new IrDeclare(table, Op(IrCollectionOp.MapNew, table.Type)),
      Changed(table, Change.Remove, 1, 0),
      new IrForEachCollection(R(table), EnumerationMode.Live, L("key", IrType.I32), null, Block()),
      new IrReturn(I(0)))]);
    Assert.That(Classes(module), Is.EqualTo(new[] { "Slots.class" }));
  }

  /// <summary>A module may have both kinds of tables, each with its own order.</summary>
  [Test]
  public void BothKinds_InOneModule() {
    IrFunction Run(string name, MapOrder order) {
      var table = L("table", IrType.Set(IrType.I32, order));
      var key = L("key", IrType.I32);
      var sum = L("sum", IrType.I32);
      return Function(name, IrType.I32, [],
        new IrDeclare(sum, I(0)),
        new IrDeclare(table, Op(IrCollectionOp.SetNew, table.Type)),
        Changed(table, Change.Put, 1, 0), Changed(table, Change.Put, 2, 0), Changed(table, Change.Put, 3, 0),
        Changed(table, Change.Remove, 1, 0), Changed(table, Change.Put, 4, 0),
        new IrForEachCollection(R(table), EnumerationMode.Live, key, null, Block(
          new IrAssign(sum, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(sum), I(10)), R(key))),
          Changed(table, Change.Remove, 2, 0))),
        new IrReturn(R(sum)));
    }

    var module = new IrModule("Slots", [Run("Reused", MapOrder.SlotReuse), Run("Inserted", MapOrder.Insertion)]);
    Assert.That(RunHarness(JvmEmitter.Emit(module), "public class Harness { public static void main(String[] args) { System.out.println(Slots.Reused() + \" \" + Slots.Inserted()); } }"), Is.EqualTo("43 234"));
    Assert.That(Classes(module), Is.EquivalentTo(new[] { "Slots.class", "Slots$LinkedEntry.class", "Slots$LinkedTable.class", "Slots$SlotEntry.class", "Slots$SlotTable.class" }));
  }

}
