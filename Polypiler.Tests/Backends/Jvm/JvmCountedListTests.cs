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
/// Checked loops over lists of references on the JVM (#3077), run by <c>java -Xverify:all</c> and compared with the
/// <see cref="List{T}"/> of the .NET that runs the tests; which lists count their changes, and which stay an <c>ArrayList</c>.
/// </summary>
[TestFixture]
public sealed class JvmCountedListTests {

  private const string Changed = "java.util.ConcurrentModificationException";

  private static readonly JvmEmitOptions _class = new() { PackageFormat = JvmPackageFormat.Class };

  private static readonly IrCollectionOp[] _changes = [
    IrCollectionOp.ListSet, IrCollectionOp.ListAdd, IrCollectionOp.ListInsert, IrCollectionOp.ListRemoveAt, IrCollectionOp.ListRemoveLast, IrCollectionOp.ListClear
  ];

  /// <summary>A loop over a list of a length that makes one change in one pass, or none, and then ends or goes on.</summary>
  private sealed record Case(int Count, int Pass, IrCollectionOp? Change, bool Breaks) {

    public string Name => $"C{this.Count}P{this.Pass}{this.Change}{(this.Breaks ? "Breaks" : "")}";

  }

  private static IEnumerable<Case> Cases()
    => Enumerable.Range(0, 5).Select(count => new Case(count, 0, null, false))
      .Concat(from count in Enumerable.Range(1, 4) from pass in Enumerable.Range(1, count) from change in _changes from breaks in new[] { false, true } select new Case(count, pass, change, breaks));

  private static string[] Classes(IrModule module) => [.. JvmEmitter.Emit(module, null, _class).Select(file => file.Path)];

  /// <summary>What Java prints for the functions, one line each; the class of the exception where one throws.</summary>
  private static string[] Java(IrModule module, JvmProfile? profile, IEnumerable<string> functions) {
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    var calls = new StringBuilder();
    foreach (var function in functions)
      calls.Append(CultureInfo.InvariantCulture, $"    try {{ System.out.println({module.Name}.{function}()); }} catch (RuntimeException problem) {{ System.out.println(problem.getClass().getName()); }}\n");
    return RunHarness(JvmEmitter.Emit(module, profile), $"public class Harness {{\n  public static void main(String[] args) {{\n{calls}  }}\n}}\n").Split('\n');
  }

  private static readonly IrStructType _point = Point("Point");

  private static IrStructType Point(string name) {
    var point = new IrStructType(name);
    point.Define([new IrField("X", IrType.I32, false)]);
    return point;
  }

  /// <summary>The elements are structs, of which <c>ListRemoveLast</c> gives the last; strings it does not take.</summary>
  private static IrFunction Loop(Case one) {
    var element = IrType.Struct(_point);
    IrExpr Item(int value) => new IrStructNew(element, [I(value)]);
    var type = IrType.List(element);
    var list = L("list", type);
    var item = L("item", element);
    var pass = L("pass", IrType.I32);
    var sum = L("sum", IrType.I32);
    IrStmt Mix(IrExpr value) => new IrAssign(sum, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(sum), I(10)), value));
    IrStmt Do(IrCollectionOp op, params IrExpr[] operands) => new IrExprStmt(new IrCollection(op, IrType.Void, [R(list), .. operands]));

    var change = one.Change switch {
      null => Block(),
      IrCollectionOp.ListAdd => Do(IrCollectionOp.ListAdd, Item(9)),
      IrCollectionOp.ListSet or IrCollectionOp.ListInsert => Do(one.Change.Value, I(0), Item(9)),
      IrCollectionOp.ListRemoveAt => Do(IrCollectionOp.ListRemoveAt, I(0)),
      IrCollectionOp.ListRemoveLast => new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveLast, IrType.Optional(element), [R(list)])),
      _ => Do(IrCollectionOp.ListClear)
    };
    return Function(one.Name, IrType.I32, [],
      new IrDeclare(sum, I(0)),
      new IrDeclare(pass, I(0)),
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListOf, type, [.. Enumerable.Range(0, one.Count).Select(index => Item(index + 1))])),
      new IrForEachCollection(R(list), EnumerationMode.Checked, item, null, Block(
        new IrAssign(pass, Bin(IrBinaryOp.Add, R(pass), I(1))),
        Mix(new IrFieldLoad(R(item), _point.Fields[0])),
        new IrIf(Bin(IrBinaryOp.Equal, R(pass), I(one.Pass)), one.Breaks ? Block(change, new IrBreak()) : Block(change), null))),
      Mix(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(list)])),
      new IrReturn(R(sum)));
  }

  private static string DotNet(Case one) {
    var list = Enumerable.Range(1, one.Count).ToList();
    var (sum, pass) = (0, 0);
    try {
      foreach (var item in list) {
        sum = sum * 10 + item;
        if (++pass != one.Pass)
          continue;

        switch (one.Change) {
          case IrCollectionOp.ListSet:
            list[0] = 9;
            break;
          case IrCollectionOp.ListAdd:
            list.Add(9);
            break;
          case IrCollectionOp.ListInsert:
            list.Insert(0, 9);
            break;
          case IrCollectionOp.ListRemoveAt:
            list.RemoveAt(0);
            break;
          case IrCollectionOp.ListRemoveLast:
            list.RemoveAt(list.Count - 1);
            break;
          default:
            list.Clear();
            break;
        }

        if (one.Breaks)
          break;
      }
    } catch (InvalidOperationException) {
      return Changed;
    }

    return (sum * 10 + list.Count).ToString(CultureInfo.InvariantCulture);
  }

  /// <summary>Every change in every pass of a loop over up to four elements: .NET throws at the next step, also after the last pass.</summary>
  [TestCaseSource(typeof(JvmProfile), nameof(JvmProfile.Names))]
  public void CheckedLoop_ThatChangesItsList_ThrowsWhereDotNetThrows(string profile) {
    var cases = Cases().ToArray();
    var module = new IrModule("Lists", [.. cases.Select(Loop)]) { Types = [_point] };
    Assert.That(Java(module, JvmProfile.Parse(profile), cases.Select(one => one.Name)), Is.EqualTo(cases.Select(DotNet).ToArray()));
    Assert.That(Classes(module), Is.EquivalentTo(new[] { "Lists.class", "Point.class", "Lists$CountedList.class" }));
  }

  private static IrModule Imported(string source) {
    var imported = CSharpFrontend.Import("Lists.cs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Lists" };
  }

  private const string Programs = """
    using System.Collections.Generic;
    public sealed class Box { public int N; public Box(int n) { this.N = n; } }
    public struct Point { public int X; public Point(int x) { this.X = x; } }
    public static class Lists {
      static List<string> Made() { var l = new List<string>(); l.Add("a"); l.Add("bb"); return l; }
      static void Write(List<string> l, int at) { l[at] = "ccc"; }
      public static int Failed() { var l = Made(); var s = 0; foreach (var x in l) { try { Write(l, 2); } catch (System.Exception) { s = s * 10 + x.Length; } } return s; }
      public static int Called() { var l = Made(); var s = 0; foreach (var x in l) { ++s; Write(l, 0); } return s; }
      public static int Before() { var l = Made(); Write(l, 0); l.RemoveAt(1); var s = 0; foreach (var x in l) s += x.Length; Write(l, 0); foreach (var x in l) s = s * 10 + x.Length; return s; }
      public static int Other() { var l = Made(); var o = Made(); var s = 0; foreach (var x in l) { o.Add(x); Write(o, 0); s += o.Count; } return s; }
      public static int Nested() { var l = Made(); var s = 0; foreach (var x in l) { foreach (var y in l) { if (s > 0) { l.Clear(); break; } ++s; } } return s; }
      public static int Boxes() { var l = new List<Box> { new Box(1), new Box(2) }; var s = 0; foreach (var x in l) { x.N += 5; s = s * 10 + x.N; if (s > 60) l[1] = new Box(3); } return s; }
      public static int Points() { var l = new List<Point> { new Point(1), new Point(2) }; var s = 0; foreach (var x in l) { var y = x; y.X = 7; s = s * 10 + x.X; if (s == 12) { l[0] = y; break; } } return s * 10 + l[0].X; }
      public static int Inner() { var l = new List<List<string>> { Made(), Made() }; var s = 0; foreach (var x in l) { foreach (var y in x) s += y.Length; x.Add("c"); Write(x, 0); s = s * 10 + x.Count + x[0].Length; } return s; }
    }
    """;

  /// <summary>
  /// Lists of strings, objects, structs and lists: a write that fails is no change, neither is one before the loop, to another
  /// list or to the element. The values are those .NET 10 prints for the same source.
  /// </summary>
  [Test]
  public void Programs_GiveTheValuesOfDotNet() {
    var module = Imported(Programs);
    string[] names = ["Failed", "Called", "Before", "Other", "Nested", "Boxes", "Points", "Inner"];
    Assert.That(Java(module, null, names), Is.EqualTo(new[] { "12", Changed, "33", "7", Changed, Changed, "127", "396" }));
  }

  /// <summary>A list is counted only where a checked loop may change one of its type; every way to make one makes the same class.</summary>
  [TestCase("foreach (var x in l) l[0] = x;", true, TestName = "Counted_WhereTheBodyWrites")]
  [TestCase("foreach (var x in l) l.RemoveAt(0);", true, TestName = "Counted_WhereTheBodyRemoves")]
  [TestCase("foreach (var x in l) Change(l);", true, TestName = "Counted_WhereAFunctionChangesOne")]
  [TestCase("System.Action f = () => { }; foreach (var x in l) f();", true, TestName = "Counted_WhereTheBodyCallsAFunctionValue")]
  [TestCase("l = new List<string>(new string[] { \"b\", \"c\" }); foreach (var x in l) { l.Clear(); break; }", true, TestName = "Counted_MadeFromAnArray")]
  [TestCase("foreach (var x in l) if (l.Contains(x)) break;", false, TestName = "Uncounted_WhereTheBodyOnlyReads")]
  [TestCase("var o = new List<Box>(); foreach (var x in l) o.Add(new Box());", false, TestName = "Uncounted_WhereTheBodyChangesAnotherType")]
  [TestCase("var o = new List<int> { 1 }; foreach (var x in o) { o.Add(2); break; }", false, TestName = "Uncounted_WhereTheListIsOfNumbers")]
  [TestCase("l.Add(\"b\"); foreach (var x in l) { } l.Clear();", false, TestName = "Uncounted_WhereOnlyTheCodeAroundTheLoopChangesIt")]
  [TestCase("l[0] = \"b\";", false, TestName = "Uncounted_WithoutALoop")]
  public void CountedOrNot(string body, bool counted) {
    var module = Imported($$"""
      using System.Collections.Generic;
      public sealed class Box { }
      public static class Lists {
        static void Change(List<string> l) { l.Add("z"); }
        public static int Run() { var l = new List<string> { "a" }; {{body}} return l.Count; }
      }
      """);
    Assert.That(JvmEmitter.Check(module), Is.Empty);
    Assert.That(Classes(module).Contains("Lists$CountedList.class"), Is.EqualTo(counted));
  }

  /// <summary>A live loop over a list never needs the count, whatever its body does.</summary>
  [Test]
  public void LiveLoop_ThatWrites_KeepsTheArrayList() {
    var list = L("list", IrType.List(IrType.String));
    var item = L("item", IrType.String);
    var module = new IrModule("Lists", [
      Function("Run", IrType.I32, [],
        new IrDeclare(list, new IrCollection(IrCollectionOp.ListOf, list.Type, [new IrStrConst("a"), new IrStrConst("b")])),
        new IrForEachCollection(R(list), EnumerationMode.Live, item, null, Block(new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [R(list), I(0), R(item)])))),
        new IrReturn(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(list)])))
    ]);
    Assert.That(Java(module, null, ["Run"]), Is.EqualTo(new[] { "2" }));
    Assert.That(Classes(module), Is.EqualTo(new[] { "Lists.class" }));
  }

  /// <summary>A declared type may have the name the list would get; both load.</summary>
  [Test]
  public void DeclaredType_WithTheNameOfTheList() {
    var taken = Point("Lists$CountedList");
    var module = new IrModule("Lists", [
      Loop(new(2, 2, IrCollectionOp.ListSet, false)),
      Function("Field", IrType.I32, [], new IrReturn(new IrFieldLoad(new IrStructNew(IrType.Struct(taken), [I(4)]), taken.Fields[0])))
    ]) { Types = [_point, taken] };
    Assert.That(Java(module, null, ["C2P2ListSet", "Field"]), Is.EqualTo(new[] { Changed, "4" }));
    Assert.That(Classes(module), Does.Contain("Lists$CountedList.class").And.Contain("Lists$CountedList2.class"));
  }

}
