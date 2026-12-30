using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A container read from a field, a global or an element is held where a later operand may put another one there by a
/// call whose effects are only known by what it can run (#3998), and stays in its place where nothing it runs does.
/// </summary>
[TestFixture]
public sealed class CppReplacedOperandTests {

  private const string Program = """
    using System;
    using System.Collections.Generic;
    public static class Replaced {
      private interface IStep { int Next(int n); }
      private class Swap : IStep {
        public byte[] A = new byte[4];
        public byte[] B = new byte[6];
        public byte[][] Rows = { new byte[1], new byte[2] };
        public List<byte[]> List = new List<byte[]>();
        public List<int> Numbers = new List<int>();
        public virtual int Next(int n) { this.A = new byte[n]; return n; }
        public virtual int Fill(int n) { this.A[0] = (byte)n; return n; }
        public virtual int Row(int n) { this.Rows[1] = new byte[n + 5]; return n; }
        public virtual int Count(int n) { var next = new List<int> { n, n }; this.Numbers = next; return n; }
        public virtual int Perhaps(int n) { if (n > 2) this.A = new byte[n]; return n; }
        public Pack P = new Pack(new byte[1]);
        public virtual int Repack(int n) { this.P = new Pack(new byte[n + 1]); return n; }
        public byte[]? M = new byte[4];
        public virtual int Renew(int n) { this.M = new byte[n + 1]; return n; }
        public Swap Self() => this;
        public int Own(int n) => Arr(this.A, this.Next(n));
      }
      private sealed class Twice : Swap {
        public override int Next(int n) { this.A = new byte[2 * n]; return n; }
        public override int Fill(int n) { this.A[0] = (byte)(n + 1); return n; }
      }
      private struct Pack { public byte[] Cells; public Pack(byte[] cells) { this.Cells = cells; } }
      private static List<int> _g = new List<int>();
      private static int Arr(byte[] m, int k) => m.Length * 10 + k;
      private static int First(byte[] m, int k) => m[0] * 10 + k;
      private static int Put(byte[] m, int k) { m[0] = 9; return k; }
      private static int Total(List<int> list, int k) { var sum = k; foreach (var item in list) sum += item; return sum * 10 + list.Count; }
      private static int SetFirst(List<byte[]> list, int n) { list[0] = new byte[n]; return n; }
      private static int SetOne(Dictionary<int, byte[]> map, int n) { map[1] = new byte[n]; return n; }
      private static int SetPack(List<Pack> list, int n) { list[0] = new Pack(new byte[n]); return n; }
      private static int Through(ref byte[] a, Swap s, int n) => Arr(a, s.Next(n));
      private static int Grow(List<byte[]> list, int n) { for (var i = 0; i < 9; ++i) list.Add(new byte[n]); return n; }
      public static int Field(int n) { Swap s = new Twice(); return Arr(s.A, s.Next(n)) * 100 + s.A.Length; }
      public static int OwnField(int n) => new Twice().Own(n) + new Swap().Own(n);
      public static int ByInterface(int n) { var s = new Swap(); IStep step = s; return Arr(s.A, step.Next(n)) * 100 + s.A.Length; }
      public static int ByFunctionValue(int n) { var s = new Swap(); Func<int, int> f = k => { s.A = new byte[k]; return k; }; return Arr(s.A, f(n)) * 100 + s.A.Length; }
      public static int ByBoundMethod(int n) { var s = new Swap(); Func<int, int> f = s.Next; return Arr(s.A, f(n)) * 100 + s.A.Length; }
      public static int Global(int n) { _g = new List<int>(); Func<int, int> f = k => { var next = new List<int> { k, k }; _g = next; return k; }; return Total(_g, f(n)) * 10 + _g.Count; }
      public static int RowOfArray(int n) { Swap s = new Twice(); return Arr(s.Rows[1], s.Row(n)) * 100 + s.Rows[1].Length; }
      public static int RowOfList(int n) { var s = new Swap(); s.List.Add(new byte[2]); return Arr(s.List[0], SetFirst(s.List, n)) * 100 + s.List[0].Length; }
      public static int RowOfGrownList(int n) { var s = new Swap(); s.List.Add(new byte[2]); return Arr(s.List[0], Grow(s.List, n)) * 100 + s.List.Count; }
      public static int RowOfMap(int n) { var map = new Dictionary<int, byte[]>(); map[1] = new byte[2]; return Arr(map[1], SetOne(map, n)) * 100 + map[1].Length; }
      public static int ListInField(int n) { Swap s = new Twice(); s.Numbers.Add(7); return Total(s.Numbers, s.Count(n)) * 10 + s.Numbers.Count; }
      public static int OtherField(int n) { Swap s = new Twice(); return Arr(s.B, s.Next(n)); }
      public static int OnlyFilled(int n) { Swap s = new Twice(); return First(s.A, s.Fill(n)) * 100 + s.A[0]; }
      public static int WrittenByTheCallee(int n) { Swap s = new Twice(); return Put(s.A, s.Perhaps(n)) * 100 + s.A[0]; }
      public static int InCondition(int n) { Swap s = new Twice(); return n > 1 && Arr(s.A, s.Next(n)) == 40 + n ? s.A.Length : -1; }
      public static int StoredInto(int n) { Swap s = new Twice(); var old = s.A; s.A[1] = (byte)s.Next(n); return old[1] * 100 + s.A.Length; }
      public static int Stepped(int n) { Swap s = new Twice(); var old = s.A; old[0] = 5; s.A[0] += (byte)s.Next(n); return old[0] * 100 + s.A[0]; }
      public static int OfStruct(int n) { Swap s = new Twice(); s.Repack(7); return Arr(s.P.Cells, s.Repack(n)) * 100 + s.P.Cells.Length; }
      public static int OfStructVariable(int n) { var p = new Pack(new byte[2]); Func<int, int> f = k => { p = new Pack(new byte[k]); return k; }; return Arr(p.Cells, f(n)) * 100 + p.Cells.Length; }
      public static int OfListedStruct(int n) { var list = new List<Pack>(); list.Add(new Pack(new byte[2])); return Arr(list[0].Cells, SetPack(list, n)) * 100 + list[0].Cells.Length; }
      public static int ByReference(int n) { Swap s = new Twice(); return Through(ref s.A, s, n) * 100 + s.A.Length; }
      public static int OfNullable(int n) { Swap s = new Twice(); return Arr(s.M!, s.Renew(n)) * 100 + s.M!.Length; }
      public static int OfCallResult(int n) { Swap s = new Twice(); return Arr(s.Self().A, s.Next(n)) * 100 + s.A.Length; }
      public static int ThreeOperands(int n) { Swap s = new Twice(); return Total(s.Numbers, Arr(s.A, s.Next(n)) + s.Count(n)) + s.Numbers.Count; }
      public static int AddedTo(int n) { Swap s = new Twice(); var old = s.Numbers; s.Numbers.Add(s.Count(n)); return old.Count * 10 + s.Numbers.Count; }
    }
    """;

  private static readonly int[] _numbers = [1, 2, 3, 5];

  /// <summary>What .NET 10 gives for the functions of the program and <see cref="_numbers"/>.</summary>
  private const string DotNet = """
    Field: 4102 4204 4306 4510
    OwnField: 82 84 86 90
    ByInterface: 4101 4202 4303 4505
    ByFunctionValue: 4101 4202 4303 4505
    ByBoundMethod: 4101 4202 4303 4505
    Global: 102 202 302 502
    RowOfArray: 2106 2207 2308 2510
    RowOfList: 2101 2202 2303 2505
    RowOfGrownList: 2110 2210 2310 2510
    RowOfMap: 2101 2202 2303 2505
    ListInField: 812 912 1012 1212
    OtherField: 61 62 63 65
    OnlyFilled: 2102 3203 4304 6506
    WrittenByTheCallee: 109 209 300 500
    InCondition: -1 4 6 10
    StoredInto: 102 204 306 510
    Stepped: 600 700 800 1000
    OfStruct: 8102 8203 8304 8506
    OfStructVariable: 2101 2202 2303 2505
    OfListedStruct: 2101 2202 2303 2505
    ByReference: 4102 4204 4306 4510
    OfNullable: 4102 4203 4304 4506
    OfCallResult: 4102 4204 4306 4510
    ThreeOperands: 422 442 462 502
    AddedTo: 12 12 12 12
    """;

  [Test, Category("Slow")]
  public void EveryOperand_IsTheOneOfItsTurn([Values] CppStandard standard) => GivesTheValuesOfDotNet(Program, "replaced", DotNet, _numbers, standard);

  /// <summary>The definition of a function <c>F</c> beside the members of the program.</summary>
  private static string Written(string body) {
    var source = Program.ReplaceLineEndings("\n");
    var module = Legalize(ImportCSharp(source[..source.LastIndexOf('}')] + $"  public static int F(int n) {{ {body} }}\n}}\n"), CppProfile.Cpp20);
    var written = CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    return written[written.LastIndexOf("std::int32_t f(std::int32_t n) {", StringComparison.Ordinal)..];
  }

  [TestCase("Swap s = new Twice(); return Arr(s.A, s.Next(n));", "held_1 = s->a;", TestName = "a field, a virtual call")]
  [TestCase("var s = new Swap(); IStep step = s; return Arr(s.A, step.Next(n));", "held_1 = s->a;", TestName = "a field, a call through an interface")]
  [TestCase("var s = new Swap(); Func<int, int> f = k => { s.A = new byte[k]; return k; }; return Arr(s.A, f(n));", "->a;\n  return arr(held_1, ", TestName = "a field, a function value")]
  [TestCase("var s = new Swap(); return Arr(s.Rows[n], s.Row(n));", "held_1 = ply_at(s->rows, n);", TestName = "an element of an array")]
  [TestCase("var s = new Swap(); return Arr(s.List[0], SetFirst(s.List, n));", "held_1 = ply_at(s->list, 0);", TestName = "an element of a list")]
  [TestCase("var s = new Swap(); return Arr(s.List[0], Grow(s.List, n));", "held_1 = ply_at(s->list, 0);", TestName = "an element of a list that grows")]
  [TestCase("var s = new Swap(); return Arr(s.P.Cells, s.Repack(n));", "held_1 = s->p.cells;", TestName = "a field of a struct that is replaced")]
  [TestCase("var list = new List<Pack>(); list.Add(new Pack(new byte[2])); return Arr(list[0].Cells, SetPack(list, n));", "held_1 = ply_at(list, 0).cells;", TestName = "a field of a struct in a list")]
  [TestCase("var s = new Swap(); return Arr(s.M!, s.Renew(n));", "held_1 = s->m;", TestName = "a field that may be null")]
  public void AContainerThatMayBeReplaced_IsHeld(string body, string held) => Assert.That(Written(body), Does.Contain(held));

  [TestCase("Swap s = new Twice(); return Arr(s.B, s.Next(n));", TestName = "another field")]
  [TestCase("Swap s = new Twice(); return Arr(s.A, s.Fill(n));", TestName = "a virtual call that fills the array")]
  [TestCase("var s = new Swap(); return Arr(s.A, s.Row(n));", TestName = "an array beside a replaced element of an array of arrays")]
  [TestCase("var s = new Swap(); return Arr(s.Rows[0], s.Next(n));", TestName = "an element beside a replaced field")]
  [TestCase("var s = new Swap(); return Total(s.Numbers, Grow(s.List, n));", TestName = "a list beside another that grows")]
  [TestCase("return Total(_g, new Swap().Next(n));", TestName = "a global nothing replaces")]
  [TestCase("var s = new Swap(); return Arr(s.P.Cells, s.Next(n));", TestName = "a field of a struct that stays")]
  [TestCase("var s = new Swap(); return Arr(s.A, new Swap().B.Length + n);", TestName = "an object that is made")]
  public void AContainerThatStays_IsNotHeld(string body) => Assert.That(Written(body), Does.Not.Contain("held_"));

}
