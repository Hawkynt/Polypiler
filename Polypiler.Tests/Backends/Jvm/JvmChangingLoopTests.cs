using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Loops that change the list, the map or the set they walk on the JVM (#3078), run by <c>java -Xverify:all</c> and
/// compared with the IR interpreter; which maps and sets are linked tables for it, and which stay the JDK's.
/// </summary>
[TestFixture]
public sealed class JvmChangingLoopTests {

  private const string Changed = "java.util.ConcurrentModificationException: null";

  private static readonly JvmEmitOptions _class = new() { PackageFormat = JvmPackageFormat.Class };

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrStmt Do(IrCollectionOp op, params IrExpr[] arguments) => new IrExprStmt(Op(op, IrType.Void, arguments));

  private static IrStmt Asked(IrCollectionOp op, params IrExpr[] arguments) => new IrExprStmt(Op(op, IrType.Bool, arguments));

  private static string[] Classes(IrModule module) => [.. JvmEmitter.Emit(module, null, _class).Select(file => file.Path)];

  /// <summary>What Java prints for the functions without parameters, one line each; the class and the text of an exception where one throws.</summary>
  private static string[] Java(IrModule module, JvmProfile? profile, IEnumerable<string> functions) {
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    var calls = new StringBuilder();
    foreach (var function in functions)
      calls.Append(CultureInfo.InvariantCulture, $"    try {{ System.out.println({module.Name}.{function}()); }} catch (RuntimeException problem) {{ System.out.println(problem.getClass().getName() + \": \" + problem.getMessage()); }}\n");
    return RunHarness(JvmEmitter.Emit(module, profile), $"public class Harness {{\n  public static void main(String[] args) {{\n{calls}  }}\n}}\n").Split('\n');
  }

  /// <summary>What the interpreter gives for a function, as <see cref="Java"/> prints it.</summary>
  private static string Interpreted(IrModule module, string function) {
    try {
      return Convert.ToString(IrInterpreter.Call(module, function, []), CultureInfo.InvariantCulture)!;
    } catch (IrTrapException trap) when (trap.Trap == IrTrap.CollectionModified) {
      return Changed;
    }
  }

  private static void AgreesWithTheInterpreter(IrModule module, JvmProfile? profile = null) {
    var names = module.Functions.Where(function => function.IsPublic).Select(function => function.Name).ToArray();
    Assert.That(Java(module, profile, names), Is.EqualTo(names.Select(name => Interpreted(module, name)).ToArray()));
  }

  /// <summary>
  /// A function that fills a map or a set with the keys 0, 1, … and walks it: each pass adds its key, and its value, to a
  /// checksum and then runs its own changes. The result tells the passes, their order and what is left.
  /// </summary>
  private static IrFunction Walk(string name, IrType type, EnumerationMode mode, int count, Func<IrLocal, IrStmt[][]> changes) {
    var isMap = type.Kind == IrTypeKind.Map;
    var table = L("table", type);
    var key = L("key", IrType.I32);
    var value = L("value", IrType.I32);
    var pass = L("pass", IrType.I32);
    var sum = L("sum", IrType.I32);
    IrStmt Mix(IrExpr item) => new IrAssign(sum, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(sum), I(31)), Bin(IrBinaryOp.Add, item, I(1))));

    var body = new List<IrStmt> { new IrAssign(pass, Bin(IrBinaryOp.Add, R(pass), I(1))), Mix(R(key)) };
    if (isMap)
      body.Add(Mix(R(value)));
    body.AddRange(changes(table).Select((statements, index) => new IrIf(Bin(IrBinaryOp.Equal, R(pass), I(index + 1)), Block(statements), null)));
    return Function(name, IrType.I32, [], [
      new IrDeclare(table, Op(isMap ? IrCollectionOp.MapNew : IrCollectionOp.SetNew, type)),
      new IrDeclare(sum, I(0)),
      new IrDeclare(pass, I(0)),
      .. Enumerable.Range(0, count).Select(index => Insert(table, index, index * 3)),
      new IrForEachCollection(R(table), mode, key, isMap ? value : null, Block([.. body])),
      Mix(Op(isMap ? IrCollectionOp.MapCount : IrCollectionOp.SetCount, IrType.I32, R(table))),
      new IrReturn(R(sum))
    ]);
  }

  private static IrStmt Insert(IrLocal table, int key, int value)
    => table.Type.Kind == IrTypeKind.Map ? Do(IrCollectionOp.MapPut, R(table), I(key), I(value)) : Asked(IrCollectionOp.SetAdd, R(table), I(key));

  private static IrStmt Remove(IrLocal table, int key)
    => Asked(table.Type.Kind == IrTypeKind.Map ? IrCollectionOp.MapRemove : IrCollectionOp.SetRemove, R(table), I(key));

  private static IrStmt Clear(IrLocal table) => Do(table.Type.Kind == IrTypeKind.Map ? IrCollectionOp.MapClear : IrCollectionOp.SetClear, R(table));

  private static IEnumerable<(IrType Type, EnumerationMode Mode)> Loops() {
    yield return (IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion), EnumerationMode.Live);
    yield return (IrType.Set(IrType.I32, MapOrder.Insertion), EnumerationMode.Live);
    yield return (IrType.Map(IrType.I32, IrType.I32, MapOrder.SlotReuse), EnumerationMode.Checked);
    yield return (IrType.Set(IrType.I32, MapOrder.SlotReuse), EnumerationMode.Checked);
    yield return (IrType.Map(IrType.I32, IrType.I32, MapOrder.SlotReuse), EnumerationMode.Live);
  }

  private static IEnumerable<TestCaseData> LoopCases() => Loops().Select(loop => new TestCaseData(loop.Type, loop.Mode).SetArgDisplayNames(loop.Type.Kind.ToString(), loop.Type.Order.ToString(), loop.Mode.ToString()));

  private static IEnumerable<TestCaseData> LoopsAndProfiles()
    => Loops().SelectMany(loop => JvmProfile.Names.Select(name => new TestCaseData(loop.Type, loop.Mode, JvmProfile.Parse(name)).SetArgDisplayNames(loop.Type.Kind.ToString(), loop.Type.Order.ToString(), loop.Mode.ToString(), name)));

  /// <summary>Each change by itself, at the first, a middle and the last entry: the entry the loop stands on, its neighbours, all of them.</summary>
  [TestCaseSource(nameof(LoopsAndProfiles))]
  public void Loop_ThatChangesItsTable_VisitsWhatTheInterpreterVisits(IrType type, EnumerationMode mode, JvmProfile profile) {
    (string Name, int Count, Func<IrLocal, IrStmt[][]> Changes)[] cases = [
      ("Empty", 0, table => [[Insert(table, 7, 7)]]),
      ("OnlyEntryRemoved", 1, table => [[Remove(table, 0)]]),
      ("FirstRemoved", 3, table => [[Remove(table, 0)]]),
      ("MiddleRemoved", 3, table => [[], [Remove(table, 1)]]),
      ("LastRemoved", 3, table => [[], [], [Remove(table, 2)]]),
      ("EachRemoved", 3, table => [[Remove(table, 0)], [Remove(table, 1)], [Remove(table, 2)]]),
      ("WithTheOneBefore", 4, table => [[], [Remove(table, 1), Remove(table, 0)]]),
      ("TheOneBeforeFirst", 4, table => [[], [Remove(table, 0), Remove(table, 1)]]),
      ("WithTheOneBehind", 4, table => [[], [Remove(table, 1), Remove(table, 2)]]),
      ("TheOneBehindFirst", 4, table => [[], [Remove(table, 2), Remove(table, 1)]]),
      ("AllOneByOne", 3, table => [[], [Remove(table, 0), Remove(table, 1), Remove(table, 2)]]),
      ("AbsentRemoved", 2, table => [[Remove(table, 9)]]),
      ("Cleared", 3, table => [[], [Clear(table)]]),
      ("ClearedTwice", 3, table => [[], [Remove(table, 1), Clear(table), Clear(table)]]),
      ("ValueReplaced", 3, table => [[Insert(table, 0, 50), Insert(table, 1, 60)]]),
      ("Added", 2, table => [[Insert(table, 5, 5)]]),
      ("AddedInTheLastPass", 2, table => [[], [Insert(table, 5, 5)]]),
      ("ClearedAndAdded", 3, table => [[], [Clear(table), Insert(table, 1, 8), Insert(table, 9, 9)]]),
      ("RemovedAndAddedAgain", 3, table => [[Remove(table, 0), Insert(table, 0, 1)]]),
      ("AllRemovedThenAdded", 2, table => [[], [Remove(table, 0), Remove(table, 1), Insert(table, 4, 4)]])
    ];
    var module = new IrModule("Tables", [.. cases.Select(one => Walk(one.Name, type, mode, one.Count, one.Changes))]);
    AgreesWithTheInterpreter(module, profile);
    var kind = type.Order == MapOrder.SlotReuse ? "Slot" : "Linked";
    Assert.That(Classes(module), Is.EquivalentTo(new[] { "Tables.class", $"Tables${kind}Entry.class", $"Tables${kind}Table.class" }));
  }

  /// <summary>Random changes in the first passes of a loop, 150 loops of each kind: the passes and what is left are the interpreter's.</summary>
  [TestCaseSource(nameof(LoopCases))]
  public void RandomChanges_InALoop(IrType type, EnumerationMode mode) {
    var random = new Random(3078);
    IrStmt Change(IrLocal table) => random.Next(12) switch {
      // An insertion ends a checked loop, so most of its changes are removals.
      0 => Clear(table),
      < 6 when mode == EnumerationMode.Live => Insert(table, random.Next(8), random.Next(100)),
      1 => Insert(table, random.Next(8), random.Next(100)),
      _ => Remove(table, random.Next(8))
    };
    var module = new IrModule("Tables", [.. Enumerable.Range(0, 150).Select(index => Walk($"F{index}", type, mode, random.Next(7),
      table => [.. Enumerable.Range(0, random.Next(1, 7)).Select(_ => Enumerable.Range(0, random.Next(4)).Select(_ => Change(table)).ToArray())]))]);
    AgreesWithTheInterpreter(module);
  }

  /// <summary>A live loop over a list of strings: what the body appends is visited, what it removes from the end is not.</summary>
  [Test]
  public void LiveLoop_OverAListOfReferences_GoesByIndex() {
    IrFunction Run(string name, int count, Func<IrLocal, IrLocal, IrStmt> change) {
      var list = L("list", IrType.List(IrType.String));
      var item = L("item", IrType.String);
      var sum = L("sum", IrType.I32);
      return Function(name, IrType.I32, [],
        new IrDeclare(sum, I(0)),
        new IrDeclare(list, Op(IrCollectionOp.ListOf, list.Type, [.. Enumerable.Range(0, count).Select(index => new IrStrConst(new string('x', index + 1)))])),
        new IrForEachCollection(R(list), EnumerationMode.Live, item, null, Block(
          new IrAssign(sum, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(sum), I(10)), new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(item)]))),
          change(list, item))),
        new IrReturn(R(sum)));
    }

    IrExpr Count(IrLocal list) => Op(IrCollectionOp.ListCount, IrType.I32, R(list));
    var module = new IrModule("Lists", [
      Run("Empty", 0, (list, item) => Do(IrCollectionOp.ListAdd, R(list), R(item))),
      Run("Unchanged", 3, (_, _) => Block()),
      Run("Appends", 2, (list, item) => new IrIf(Bin(IrBinaryOp.Less, Count(list), I(5)), Block(Do(IrCollectionOp.ListAdd, R(list), R(item))), null)),
      Run("Shrinks", 4, (list, _) => Do(IrCollectionOp.ListRemoveAt, R(list), I(0))),
      Run("Clears", 3, (list, _) => Do(IrCollectionOp.ListClear, R(list))),
      Run("Continues", 3, (_, _) => new IrContinue()),
      Run("Breaks", 3, (_, _) => new IrBreak())
    ]);
    AgreesWithTheInterpreter(module);
    Assert.That(Classes(module), Is.EqualTo(new[] { "Lists.class" }));
  }

  private const string Operations = """
    using System.Collections.Generic;
    public sealed class Box { public int N; public Box(int n) { this.N = n; } }
    public struct Point { public int X; public Point(int x) { this.X = x; } }
    public static class Tables {
      static int DropStrings(Dictionary<string, int> d) { foreach (var kv in d) d.Remove(kv.Key); return d.Count; }
      static int DropFloats(Dictionary<double, Point> d) { foreach (var kv in d) if (kv.Value.X > 1) d.Remove(kv.Key); return d.Count; }
      static int DropLongs(HashSet<long> s) { foreach (var x in s) if (x < 0) s.Remove(x); return s.Count; }
      static int DropBoxes(Dictionary<Box, bool> d) { foreach (var key in d.Keys) d.Remove(key); return d.Count; }
      public static int Strings() {
        var d = new Dictionary<string, int> { { "a", 1 }, { "b", 2 } };
        d["a"] = 5; d["c"] = 7;
        var r = d["a"] * 100 + d.Count * 10 + (d.ContainsKey("b") ? 1 : 0) + (d.ContainsKey("z") ? 2 : 0);
        if (d.TryAdd("a", 9)) r += 1000;
        if (d.TryAdd("d", 9)) r += 2000;
        if (d.Remove("z")) r += 4000;
        if (d.Remove("d")) r += 8000;
        return r * 10 + DropStrings(d);
      }
      public static int Floats() {
        var d = new Dictionary<double, Point>();
        d[0.0] = new Point(1); d[-0.0] = new Point(2); d[double.NaN] = new Point(3); d[double.NaN] = new Point(1);
        var p = d[0.0]; p.X = 40;
        return d.Count * 100 + d[0.0].X * 10 + DropFloats(d);
      }
      public static int Longs() {
        var s = new HashSet<long> { long.MinValue, long.MaxValue, -1 };
        var r = (s.Add(-1) ? 1 : 0) + (s.Add(3) ? 2 : 0) + (s.Contains(long.MaxValue) ? 4 : 0) + (s.Remove(4) ? 8 : 0);
        return r * 10 + DropLongs(s);
      }
      public static int Boxes() {
        var a = new Box(1); var b = new Box(1);
        var d = new Dictionary<Box, bool>(); d[a] = true; d[b] = false;
        return d.Count * 100 + (d[a] ? 10 : 0) + (d[b] ? 1 : 0) + DropBoxes(d);
      }
      public static int Cleared() { var d = new Dictionary<string, int> { { "a", 1 } }; d.Clear(); d["b"] = 2; return d.Count * 10 + d["b"] + DropStrings(d); }
      public static int Missing() { var d = new Dictionary<string, int> { { "a", 1 } }; return d["b"] + DropStrings(d); }
      public static int Twice() { var d = new Dictionary<string, int> { { "a", 1 } }; d.Add("b", 1); d.Add("a", 2); return DropStrings(d); }
    }
    """;

  /// <summary>Every operation on linked tables of several types; the values are those .NET 10 gives, the exceptions those of the JDK's maps.</summary>
  [Test]
  public void EveryOperation_OnALinkedTable() {
    var module = Imported(Operations);
    string[] expected = [
      "105310",
      "221",
      "62",
      "210",
      "12",
      "java.util.NoSuchElementException: The given key was not present in the dictionary.",
      "java.lang.IllegalArgumentException: An item with the same key has already been added."
    ];
    Assert.That(Java(module, null, ["Strings", "Floats", "Longs", "Boxes", "Cleared", "Missing", "Twice"]), Is.EqualTo(expected));
    Assert.That(Classes(module), Does.Contain("Tables$SlotTable.class"));
  }

  /// <summary>An operation that may give no value, which only JavaScript's <c>get</c> writes: absent, present, a string.</summary>
  [Test]
  public void TryGet_OnALinkedTable() {
    var type = IrType.Map(IrType.I32, IrType.I32, MapOrder.Insertion);
    var table = L("table", type);
    var key = L("key", IrType.I32);
    IrExpr Try(int sought) => new IrCoalesce(Op(IrCollectionOp.MapTryGet, IrType.Optional(IrType.I32), R(table), I(sought)), I(-1));
    AgreesWithTheInterpreter(new("Tables", [
      Function("Run", IrType.I32, [],
        new IrDeclare(table, Op(IrCollectionOp.MapNew, type)),
        Insert(table, 1, 5),
        new IrForEachCollection(R(table), EnumerationMode.Live, key, null, Block(Insert(table, 2, 6))),
        new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, Try(2), I(10)), Try(3))))
    ]));
  }

  /// <summary>The struct a loop gives is a copy: what the body writes into it reaches neither the table nor the list.</summary>
  [Test]
  public void Struct_OfALoop_IsACopy() {
    var point = new IrStructType("Point");
    var x = new IrField("X", IrType.I32, false);
    point.Define([x]);
    var type = IrType.Map(IrType.I32, IrType.Struct(point), MapOrder.Insertion);
    var table = L("table", type);
    var value = L("value", IrType.Struct(point));
    var list = L("list", IrType.List(value.Type));
    AgreesWithTheInterpreter(new("Tables", [
      Function("Run", IrType.I32, [],
        new IrDeclare(table, Op(IrCollectionOp.MapNew, type)),
        Do(IrCollectionOp.MapPut, R(table), I(1), new IrStructNew(value.Type, [I(5)])),
        Do(IrCollectionOp.MapPut, R(table), I(2), new IrStructNew(value.Type, [I(6)])),
        new IrForEachCollection(R(table), EnumerationMode.Live, null, value, Block(new IrFieldStore(R(value), x, I(9)), Asked(IrCollectionOp.MapRemove, R(table), I(1)))),
        new IrReturn(new IrFieldLoad(Op(IrCollectionOp.MapGet, value.Type, R(table), I(2)), x))),
      Function("List", IrType.I32, [],
        new IrDeclare(list, Op(IrCollectionOp.ListOf, list.Type, new IrStructNew(value.Type, [I(7)]))),
        new IrForEachCollection(R(list), EnumerationMode.Live, value, null, Block(new IrFieldStore(R(value), x, I(9)))),
        new IrReturn(new IrFieldLoad(Op(IrCollectionOp.ListGet, value.Type, R(list), I(0)), x)))
    ]) { Types = [point] });
  }

  private static IrModule Imported(string source) {
    var imported = CSharpFrontend.Import("Tables.cs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Tables" };
  }

  /// <summary>
  /// A dictionary no key is removed from is a table only where a loop over it may change one of its type: in the body, or in
  /// whatever the body runs. Of a function value and a method of an interface nothing is known.
  /// </summary>
  [TestCase("foreach (var kv in d) d.Remove(kv.Key);", true, TestName = "Table_WhereTheBodyRemoves")]
  [TestCase("foreach (var kv in d) d.Clear();", true, TestName = "Table_WhereTheBodyClears")]
  [TestCase("foreach (var kv in d) d[1] = 2;", true, TestName = "Table_WhereTheBodyInserts")]
  [TestCase("foreach (var kv in d) Outer(d);", true, TestName = "Table_WhereAFunctionTheBodyReachesChangesOne")]
  [TestCase("foreach (var kv in d) new Taker(d);", true, TestName = "Table_WhereAConstructorChangesOne")]
  [TestCase("Base b = new Derived(); foreach (var kv in d) b.Touch(d);", true, TestName = "Table_WhereAnOverrideChangesOne")]
  [TestCase("var t = new Derived(); foreach (var kv in d) t.Direct(d);", true, TestName = "Table_WhereAMethodChangesOne")]
  [TestCase("ITouch i = new Quiet(); foreach (var kv in d) i.Look(d);", true, TestName = "Table_WhereTheBodyCallsAnInterface")]
  [TestCase("System.Func<int, int> f = x => x + 1; foreach (var kv in d) f(kv.Key);", true, TestName = "Table_WhereTheBodyCallsAFunctionValue")]
  [TestCase("System.Action f = () => { foreach (var kv in d) d.Clear(); }; f();", true, TestName = "Table_WhereTheLoopIsInALambda")]
  [TestCase("foreach (var kv in d) foreach (var x in Lazy(d)) { }", true, TestName = "Table_WhereTheBodyWalksALazySequence")]
  [TestCase("foreach (var kv in d) using (var c = new Closer()) { }", true, TestName = "Table_WhereTheBodyDisposes")]
  [TestCase("foreach (var kv in d) Recursive(d, 2);", false, TestName = "Plain_WhereAFunctionThatCallsItselfOnlyReads")]
  [TestCase("foreach (var kv in d) d.ContainsKey(kv.Value);", false, TestName = "Plain_WhereTheBodyOnlyReads")]
  [TestCase("var o = new Dictionary<int, long>(); foreach (var kv in d) o[kv.Key] = 1;", false, TestName = "Plain_WhereTheBodyChangesAnotherType")]
  [TestCase("d[1] = 2; foreach (var kv in d) { } d.Clear();", false, TestName = "Plain_WhereOnlyTheCodeAroundTheLoopChangesIt")]
  [TestCase("foreach (var kv in d) if (kv.Key < 0) throw new System.InvalidOperationException(\"x\");", false, TestName = "Plain_WhereTheBodyThrows")]
  [TestCase("d.Remove(1);", false, TestName = "Plain_WithoutALoop")]
  public void TableOrPlain(string body, bool table) {
    var module = Imported($$"""
      using System.Collections.Generic;
      public interface ITouch { int Look(Dictionary<int, int> d); }
      public sealed class Quiet : ITouch { public int Look(Dictionary<int, int> d) { return d.Count; } }
      public abstract class Base { public abstract void Touch(Dictionary<int, int> d); }
      public sealed class Derived : Base { public override void Touch(Dictionary<int, int> d) { d.Clear(); } public void Direct(Dictionary<int, int> d) { d[3] = 3; } }
      public sealed class Taker { public Taker(Dictionary<int, int> d) { d[2] = 2; } }
      public sealed class Closer : System.IDisposable { public void Dispose() { } }
      public static class Tables {
        static IEnumerable<int> Lazy(Dictionary<int, int> d) { yield return d.Count; foreach (var x in Inner()) yield return x; }
        static IEnumerable<int> Inner() { yield return 1; }
        static void Outer(Dictionary<int, int> d) { Changes(d); }
        static void Changes(Dictionary<int, int> d) { d[1] = 1; }
        static int Recursive(Dictionary<int, int> d, int n) { return n == 0 ? d.Count : Recursive(d, n - 1); }
        public static int Run() { var d = new Dictionary<int, int>(); {{body}} return d.Count; }
      }
      """);
    Assert.That(JvmEmitter.Check(module), Is.Empty);
    Assert.That(Classes(module).Contains("Tables$SlotTable.class"), Is.EqualTo(table));
  }

  /// <summary>A declared class may have the name the table would get; both load.</summary>
  [Test]
  public void DeclaredClass_WithTheNameOfTheTable() {
    var taken = new IrStructType("Tables$LinkedTable");
    taken.Define([new IrField("X", IrType.I32, false)]);
    var type = IrType.Set(IrType.I32, MapOrder.Insertion);
    var module = new IrModule("Tables", [
      Walk("Run", type, EnumerationMode.Live, 2, table => [[Insert(table, 5, 0)]]),
      Function("Field", IrType.I32, [], new IrReturn(new IrFieldLoad(new IrStructNew(IrType.Struct(taken), [I(4)]), taken.Fields[0])))
    ]) { Types = [taken] };
    AgreesWithTheInterpreter(module);
    Assert.That(Classes(module), Does.Contain("Tables$LinkedTable.class").And.Contain("Tables$LinkedTable2.class"));
  }

}
