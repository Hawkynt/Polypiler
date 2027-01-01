using System;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A variable that only looks into the container of a field or a global is a C++ reference to that place (#4780), where
/// nothing gives the place another value while the variable lives. All functions give the values of the interpreter.
/// </summary>
[TestFixture]
public sealed class CppFieldReferenceTests {

  /// <summary>Test design 1, 2 and 6: every name of a container in these functions is a reference, and each place owns its container.</summary>
  private const string Referred = """
    using System.Collections.Generic;
    public sealed class Box {
      public uint[] Words; private List<int> _items = new List<int>(); private Dictionary<int, long> _map = new Dictionary<int, long>(); private byte[] _bytes = { 1, 2 }; private short[] _fixed = { 5, 6 };
      public Box(int i) { Words = new[] { (uint)i, 2u, 3u }; }
      private void Reset() { _bytes = new byte[] { 7, 8, 9 }; }
      private static void Mix(uint[] a) { a[0] += a[1]; a[1] ^= a[0]; }
      public int Grown(int i) { var t = _items; t.Add(i); t.Add(i + 1); t[0] += 3; return _items.Count * 1000 + _items[0] * 10 + t[1]; }
      public int Counted() { var t = _items; var s = 0; for (var k = 0; k < t.Count; ++k) s += t[k]; foreach (var x in t) s += x; return s; }
      public int Constant(int i) { var t = _fixed; return t[i] * 10 + t.Length; }
      public long Mapped(int i) { var t = _map; t[i] = 5; t[i + 1] = 6; return _map.Count * 100 + t[i]; }
      public uint Passed() { var t = Words; Mix(t); return Words[0] * 100 + t[1]; }
      public int Behind(int i) { Reset(); var t = _bytes; t[0] += (byte)i; return _bytes[0] * 10 + t.Length; }
      public int InLoop(int i) { var s = 0; for (var k = 0; k < 3; ++k) { Reset(); { var t = _bytes; t[k] += (byte)i; s = s * 10 + t[k] - _bytes[0]; } } return s; }
    }
    public sealed class Outer { public Box Inner; public Outer(int i) { Inner = new Box(i); } }
    public static class Fields {
      private static List<ushort> _list = new List<ushort>();
      private static uint Peek(Box b) { var t = b.Words; return t[0] * 10 + t[2]; }
      public static int Grown(int i) { var b = new Box(i); return b.Grown(i) * 100 + b.Counted(); }
      public static int Constant(int i) => new Box(i).Constant(i);
      public static long Mapped(int i) => new Box(i).Mapped(i);
      public static uint Passed(int i) => new Box(i).Passed();
      public static int Behind(int i) => new Box(i).Behind(i);
      public static int InLoop(int i) => new Box(i).InLoop(i);
      public static uint OfParameter(int i) => Peek(new Box(i));
      public static uint OfField(int i) { var o = new Outer(i); var t = o.Inner.Words; t[0] += 5; return t[0] * 100 + o.Inner.Words[0]; }
      public static int Global(int i) { var t = _list; t.Add((ushort)i); t[0]++; var s = _list[0] * 10 + _list.Count; t.Clear(); return s; }
    }
    """;

  /// <summary>Test design 3, 4 and 5: the place may get another container, or the variable keeps its own, so both names live.</summary>
  private const string Kept = """
    using System;
    using System.Collections.Generic;
    public sealed class Keeper {
      public int[] Items; public uint[] Words = { 1, 2 }; private List<byte> _list = new List<byte>(); private long[] _kept = { 0, 0 };
      public Keeper(int i) { Items = new[] { i, 2 }; _list.Add(4); }
      private void Reset() { Items = new[] { 50, 51 }; }
      private static void Other(ref uint[] x) { x = new uint[] { 90, 91 }; }
      public int ByStatement(int i) { var t = Items; Items = new[] { 60, 61 }; t[0] += i; return t[0] * 100 + Items[0]; }
      public int ByMethod(int i) { var t = Items; Reset(); t[0] += i; return t[0] * 100 + Items[0]; }
      public uint ByReference(int i) { var t = Words; Other(ref Words); t[0] += (uint)i; return t[0] * 100 + Words[0]; }
      public int ByClosure(int i) { Action f = () => { _list = new List<byte>(); _list.Add(70); }; var t = _list; f(); t[0] += (byte)i; return t[0] * 100 + _list[0]; }
      public long Stored(long[] a) { var t = a; _kept = t; t[0] += 5; return _kept[0]; }
      public int[] Given() { var t = Items; t[0]++; return t; }
    }
    public sealed class Around { public Keeper Inner; public Around(int i) { Inner = new Keeper(i); } }
    public static class Kept {
      private static List<short> _all = new List<short>();
      private static void Replace() { _all = new List<short>(); _all.Add(80); }
      private static Keeper New(int i) => new Keeper(i);
      public static int ByStatement(int i) => new Keeper(i).ByStatement(i);
      public static int ByMethod(int i) => new Keeper(i).ByMethod(i);
      public static uint ByReference(int i) => new Keeper(i).ByReference(i);
      public static int ByClosure(int i) => new Keeper(i).ByClosure(i);
      public static long Stored(int i) => new Keeper(i).Stored(new long[] { i, 2 });
      public static int Given(int i) { var k = new Keeper(i); var t = k.Given(); t[0]++; return k.Items[0] * 10 + t[1]; }
      public static int OnTheWay(int i) { var o = new Around(i); var t = o.Inner.Items; o.Inner = new Keeper(i + 1); t[0] += 5; return t[0] * 100 + o.Inner.Items[0]; }
      public static int Holder(int i) { var k = new Keeper(i); var t = k.Items; k = new Keeper(i + 7); t[0] += 5; return t[0] * 100 + k.Items[0]; }
      public static int OfCall(int i) { var t = New(i).Items; t[0] += 5; return t[0] * 10 + t[1]; }
      public static int OfElement(int i) { var l = new List<Keeper>(); l.Add(new Keeper(i)); var t = l[0].Items; l.Clear(); t[0] += 5; return t[0] * 10 + t[1]; }
      public static int Global(int i) { var t = _all; t.Add(1); Replace(); t[0] += (short)i; var s = t[0] * 100 + _all[0]; _all = new List<short>(); return s; }
    }
    """;

  private static string BehindTheHelpers(string source) => source[source.IndexOf("\n} // namespace\n", StringComparison.Ordinal)..];

  [Test, Category("Slow")]
  public void ANameThatOnlyLooksIntoAField_IsAReference([Values] CppStandard standard) {
    var source = BehindTheHelpers(Check(Referred, standard));
    Assert.Multiple(() => {
      Assert.That(source, Does.Not.Contain("std::shared_ptr<std::vector"));
      Assert.That(source, Does.Contain("  auto& t = this->items;").And.Contain("auto& t = this->map;").And.Contain("auto& t = this->words;").And.Contain("auto& t = ply_g_list;"));
      // A second name of a constant table is the table (#4536).
      Assert.That(source, Does.Contain("ply_at(Box::fixed, i)").And.Not.Contain("t = Box::fixed"));
      Assert.That(Regex.Matches(source, @"^ +[^/\n]*\bt = ", RegexOptions.Multiline).Where(name => !name.Value.Contains("auto& ", StringComparison.Ordinal)), Is.Empty);
    });
  }

  [Test, Category("Slow")]
  public void ANameWhosePlaceMayBeReplaced_KeepsItsContainer([Values] CppStandard standard) {
    var source = BehindTheHelpers(Check(Kept, standard));
    Assert.That(source, Does.Not.Match(@"auto& t\b"));
  }

  /// <summary>Test design 3: the last other owner of the object lets it go while the variable refers to a field of it.</summary>
  [Test, Category("Slow")]
  public void AnObjectLetGoWhileItsFieldHasAName_LivesUntilTheCallReturns([Values] CppStandard standard) {
    var source = BehindTheHelpers(Check("""
      using System.Collections.Generic;
      public sealed class Node {
        public static List<Node> All = new List<Node>(); public static Node Last; public int[] Items;
        public Node(int i) { Items = new int[40]; Items[0] = i; Items[39] = 2; }
        private static void Forget() { All.Clear(); Last = null; var other = new int[40]; other[0] = 99; All.Add(new Node(other[0])); }
        public int Run(int i) { var t = Items; Forget(); t[0] += i; return t[0] * 100 + t[39]; }
        public static int Look(Node n, int i) { var t = n.Items; Forget(); t[0] += i; return t[0] * 100 + t[39]; }
      }
      public static class Released {
        private static void Fill(int i) { Node.All.Clear(); Node.All.Add(new Node(i)); Node.Last = new Node(i + 1); }
        public static int ByMethod(int i) { Fill(i); return Node.All[0].Run(i); }
        public static int ByArgument(int i) { Fill(i); return Node.Look(Node.All[0], i); }
        public static int ByGlobal(int i) { Fill(i); return Node.Last.Run(i); }
        public static int ByGlobalArgument(int i) { Fill(i); return Node.Look(Node.Last, i); }
        public static int ByVariable(int i) { Fill(i); var n = Node.Last; var t = n.Items; Fill(i + 9); return t[0] * 100 + n.Items[39]; }
      }
      """, standard, OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : null));
    Assert.That(source, Does.Contain("auto& t = "));
  }

  /// <summary>Test design 7: a name of no container, and an index outside of one.</summary>
  [Test, Category("Slow")]
  public void AReferenceToNull_ThrowsWhereItIsRead([Values] CppStandard standard) => Check("""
    public sealed class Empty { public int[] Items; public Empty(int i) { if ((i & 1) != 0) Items = new[] { i, 2 }; } }
    public static class Nulls {
      public static int Tested(int i) { var e = new Empty(i); var t = e.Items; return t == null ? -1 : t[0]; }
      public static int Read(int i) { var e = new Empty(i); var t = e.Items; return t[1]; }
      public static int Outside(int i) { var e = new Empty(1); var t = e.Items; return t[i]; }
    }
    """, standard);

  /// <summary>Test design 3, 4, 5, 8 and 9: which places a variable may be a reference to.</summary>
  [TestCase("field", true)]
  [TestCase("global", true)]
  [TestCase("map", true)]
  [TestCase("volatile field", false)]
  [TestCase("volatile global", false)]
  [TestCase("row of a volatile field", false)]
  [TestCase("row of a volatile global", false)]
  [TestCase("row of a field", true)]
  [TestCase("field stored", false)]
  [TestCase("global stored", false)]
  [TestCase("object replaced", false)]
  [TestCase("captured object", false)]
  [TestCase("field of a call", false)]
  [TestCase("returned", false)]
  [TestCase("assigned", false)]
  [TestCase("number", false)]
  [TestCase("iterator", false)]
  [TestCase("async", false)]
  public void AFieldOrAGlobal_IsReferredToWhereItStays(string use, bool isReference) {
    var (items, rows, map) = (IrType.Array(IrType.U8), IrType.Array(IrType.Array(IrType.U8)), IrType.Map(IrType.I32, IrType.U8, MapOrder.Insertion));
    var isVolatile = use.Contains("volatile", StringComparison.Ordinal);
    var held = use switch { "map" => map, "number" => IrType.U8, _ when use.StartsWith("row", StringComparison.Ordinal) => rows, _ => items };
    var field = new IrField("items", held, false) { IsVolatile = isVolatile };
    var type = new IrClassType("Box");
    type.Define([field]);
    var global = new IrGlobal("all", held, null) { IsVolatile = isVolatile };
    var (o, t) = (L("o", IrType.Object(type)), L("t", use.StartsWith("row", StringComparison.Ordinal) ? items : held));
    IrExpr place = use.Contains("global", StringComparison.Ordinal) ? new IrGlobalRef(global) : new IrFieldLoad(use == "field of a call" ? new IrCall("made", o.Type, []) : R(o), field);
    if (use.StartsWith("row", StringComparison.Ordinal))
      place = new IrArrayLoad(place, I(0));
    IrExpr look = use switch { "map" => new IrCollection(IrCollectionOp.MapGet, IrType.U8, [R(t), I(1)]), "number" => R(t), _ => new IrArrayLoad(R(t), I(1)) };
    var other = new IrNewArray(items, I(2));
    IrStmt[] behind = use switch {
      "field stored" => [new IrFieldStore(R(o), field, other)],
      "global stored" => [new IrGlobalAssign(global, other)],
      "object replaced" => [new IrAssign(o, new IrCall("made", o.Type, []))],
      "captured object" => [new IrExprStmt(new IrLambda(IrType.Function(IrType.Void), [o], [], [], Block(new IrAssign(o, new IrCall("made", o.Type, [])))))],
      "assigned" => [new IrAssign(t, other)],
      "iterator" => [new IrYield(look)],
      _ => []
    };
    var result = use switch { "returned" => items, "iterator" => IrType.Sequence(IrType.U8, true), "async" => IrType.Async(IrType.U8), _ => IrType.U8 };
    var function = Function("f", result, [o], [new IrDeclare(t, place), .. behind, .. use == "iterator" ? Array.Empty<IrStmt>() : [new IrReturn(use == "returned" ? R(t) : look)]]);
    var module = new IrModule("Fields", [function, Function("made", o.Type, [], [new IrReturn(new IrNull(o.Type))])]) { Types = [type], Globals = [global] };
    Assert.That(new CppRowReferences(module).Of("f", t), isReference ? Is.SameAs(place) : Is.Null);
  }

}
