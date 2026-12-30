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
/// A row stays a C++ reference where it is passed to a parameter that only looks into it (#4089), and keeps a name of its
/// own where the function may keep or replace it. The methods of a slot are passed one array (#4109). All functions give the values of the interpreter.
/// </summary>
[TestFixture]
public sealed class CppPassedRowTests {

  /// <summary>Test design 1, 2, 3 and 9: every name of a row in these functions is a reference, and no row is shared.</summary>
  private const string Referred = """
    using System;
    using System.Collections.Generic;
    public abstract class Mixer { public abstract void Mix(short[] a, int i); public virtual void Turn(sbyte[] a) { a[0]++; } }
    public sealed class Adder : Mixer { public override void Mix(short[] a, int i) { a[0] += (short)i; } public override void Turn(sbyte[] a) { a[1] = (sbyte)(a[0] * 2); } }
    public sealed class Shifter : Mixer { public override void Mix(short[] a, int i) { a[1] <<= 1; a[0] ^= a[1]; } }
    public interface IPeek { long Peek(long[] a); }
    public sealed class First : IPeek { public long Peek(long[] a) => a[0]; }
    public sealed class Last : IPeek { public long Peek(long[] a) => a[a.Length - 1]; }
    public sealed class Summed { public int Sum; public Summed(char[] a) { foreach (var x in a) Sum += x; a[0]++; } }
    public sealed class Holder {
      private byte[][] _own; private List<ushort[]> _list = new List<ushort[]>(); private int _count;
      public Holder(int i) { _own = new[] { new[] { (byte)i, (byte)2 }, new byte[] { 3, 4 } }; _list.Add(new ushort[] { 5, 6 }); _list.Add(new ushort[] { 7, 8 }); }
      private void Step(byte[] a, byte[] b) { a[0] += b[1]; _count++; }
      private void Bump(ushort[] a) { a[1] += (ushort)_count; _own[0][0]++; }
      public int Run() { var s = _own[0]; var t = _own[1]; Step(s, t); Step(t, s); var u = _list[1]; Bump(u); return _own[0][0] * 1000 + _own[1][0] * 100 + _list[1][1] * 10 + _count; }
    }
    public static class Referred {
      private static void Mix(uint[] a, uint[] b) { for (var k = 0; k < 2; ++k) { a[0] += b[1]; b[1] ^= a[0]; } }
      private static ulong Sum(ulong[] a) { var s = 0ul; foreach (var x in a) s = s * 10 + x; return s; }
      private static void Outer(int[] a, int i) { a[0] += i; Inner(a, i); }
      private static void Inner(int[] a, int i) { for (var k = 0; k < a.Length; ++k) a[k] = a[k] * 3 + i; }
      private static int Even(float[] a, int n) { a[0]++; return n <= 0 ? (int)a[0] : Odd(a, n - 1); }
      private static int Odd(float[] a, int n) { a[0] += 2; return n <= 0 ? (int)a[0] : Even(a, n - 1); }
      private static double Beside(double[][] r, double[] a) { r[1][0] += 5; a[1] *= 2; return a[0] * 10 + r[1][1]; }
      private static void All(double[][] r, double[] a) { for (var k = 0; k < 2; ++k) { var t = r[k]; Scale(t, a); } }
      private static void Scale(double[] t, double[] a) { t[0] += a[1]; }
      private static bool At(bool[] a, int i) { a[i] = !a[i]; return a[0]; }
      public static uint Written(int i) { var r = new[] { new[] { (uint)i, 2u }, new[] { 3u, 4u } }; var s = r[0]; var t = r[1]; Mix(s, t); Mix(t, s); return r[0][0] * 1000u + r[0][1] * 100u + r[1][0] * 10u + r[1][1]; }
      public static ulong OnlyRead(int i) { var r = new[] { new[] { (ulong)i, 2ul }, new[] { 3ul, 4ul } }; var t = r[1]; return Sum(t) * 100 + r[0][0]; }
      public static int PassedOn(int i) { var r = new[] { new[] { i, 2 }, new[] { 3, 4 } }; var t = r[1]; Outer(t, i); return r[1][0] * 100 + r[1][1]; }
      public static int EachOther(int i) { var r = new[] { new float[] { i, 2 }, new float[] { 3, 4 } }; var t = r[0]; return Even(t, i) * 100 + (int)r[0][0]; }
      public static double WithItsContainer(int i) { var r = new[] { new double[] { i, 2 }, new double[] { 3, 4 } }; var t = r[1]; var a = Beside(r, t); All(r, t); return a * 100 + r[0][0] + r[1][0]; }
      public static uint Twice(int i) { var r = new[] { new[] { (uint)i, 2u }, new[] { 3u, 4u } }; var t = r[1]; Mix(t, t); return r[1][0] * 100 + r[1][1]; }
      public static int Dispatched(int i) { var r = new[] { new[] { (short)i, (short)2 }, new short[] { 3, 4 } }; Mixer m = new Adder(); if ((i & 1) != 0) m = new Shifter(); var t = r[1]; m.Mix(t, i); return r[1][0] * 100 + r[1][1]; }
      public static int Overridden(int i) { var r = new[] { new sbyte[] { (sbyte)i, 2 }, new sbyte[] { 3, 4 } }; Mixer m = new Adder(); if ((i & 1) != 0) m = new Shifter(); var t = r[0]; m.Turn(t); return r[0][0] * 100 + r[0][1]; }
      public static long Interface(int i) { var r = new[] { new long[] { i, 2 }, new long[] { 3, 4 } }; IPeek p = new First(); if ((i & 1) != 0) p = new Last(); var t = r[0]; return p.Peek(t) * 10 + r[1][0]; }
      public static int Constructor(int i) { var r = new[] { new char[] { (char)i, 'b' }, new char[] { 'c', 'd' } }; var t = r[1]; return new Summed(t).Sum * 1000 + r[1][0]; }
      public static int Methods(int i) => new Holder(i).Run();
      public static int Outside(int i) { var r = new[] { new bool[2], new bool[2] }; var t = r[1]; At(t, i); return (r[1][0] ? 10 : 0) + (r[1][1] ? 1 : 0); }
    }
    """;

  /// <summary>Test design 4, 5 and 6: each row is kept or replaced by what it is passed to, so both names share it.</summary>
  private const string Shared = """
    using System;
    using System.Collections.Generic;
    public class Look { public virtual int Next(short[] a) { a[0] += 5; return a[0]; } }
    public sealed class Keep : Look { public short[] Kept = { 1, 2 }; public override int Next(short[] a) { Kept = a; Kept[1] = 9; return 1; } }
    public class Calm { public virtual int Next(sbyte[] a) { a[0] += 5; return a[0]; } }
    public sealed class Other : Calm { public override int Next(sbyte[] a) { a = new sbyte[] { 70, 71 }; a[0]++; return a[0]; } }
    public sealed class Keeper { private long[] _row; public Keeper(long[] a) { _row = a; } public long Add(int i) { _row[0] += i; return _row[0]; } }
    public sealed class Box { public uint[] Row = { 1, 2 }; }
    public static class Shared {
      private static void ToField(Box b, uint[] a) { b.Row = a; }
      private static byte[] Same(byte[] a) => a;
      private static int Again(int[] a) { a[0] += 5; a = new[] { 90, 91 }; a[1]++; return a[1]; }
      private static float PassesOn(float[] a, List<float[]> l) { KeepIn(a, l); return a[0]; }
      private static void KeepIn(float[] a, List<float[]> l) { l.Add(a); }
      private static void Put(ushort[][] r, ushort[] a) { r[1] = new ushort[] { 40, 41 }; a[0] += 5; }
      private static void PutOther(char[][] r, char[] a) { PutIn(r); a[0]++; }
      private static void PutIn(char[][] r) { r[1] = new[] { 'x', 'y' }; }
      private static ulong Closed(ulong[] a) { Action f = () => { a = new ulong[] { 7, 8 }; }; a[0] += 5; f(); a[0]++; return a[0]; }
      private static void Swap(ref double[] a) { a = new double[] { 60, 61 }; }
      private static double Swaps(double[] a) { a[0] += 5; Swap(ref a); a[0]++; return a[0]; }
      public static uint Field(int i) { var b = new Box(); var r = new[] { new[] { (uint)i, 2u }, new[] { 3u, 4u } }; var t = r[1]; ToField(b, t); t[0] += 5; return b.Row[0] * 100 + r[1][0]; }
      public static int Returned(int i) { var r = new[] { new[] { (byte)i, (byte)2 }, new byte[] { 3, 4 } }; var t = r[1]; var u = Same(t); u[0] += 5; return t[0] * 100 + r[1][0]; }
      public static int Given(int i) { var r = new[] { new[] { i, 2 }, new[] { 3, 4 } }; var t = r[1]; var a = Again(t); return a * 100 + r[1][0]; }
      public static float Listed(int i) { var l = new List<float[]>(); var r = new[] { new float[] { i, 2 }, new float[] { 3, 4 } }; var t = r[1]; var a = PassesOn(t, l); l[0][0] += 5; return a * 100 + r[1][0]; }
      public static int Replaced(int i) { var r = new[] { new[] { (ushort)i, (ushort)2 }, new ushort[] { 3, 4 } }; var t = r[1]; Put(r, t); return t[0] * 100 + r[1][0]; }
      public static int ReplacedBelow(int i) { var r = new[] { new[] { (char)i, 'b' }, new[] { 'c', 'd' } }; var t = r[1]; PutOther(r, t); return t[0] * 100 + r[1][0]; }
      public static ulong Captured(int i) { var r = new[] { new[] { (ulong)i, 2ul }, new[] { 3ul, 4ul } }; var t = r[1]; var a = Closed(t); return a * 100 + r[1][0]; }
      public static double ByReference(int i) { var r = new[] { new double[] { i, 2 }, new double[] { 3, 4 } }; var t = r[1]; var a = Swaps(t); return a * 100 + r[1][0]; }
      public static long Constructed(int i) { var r = new[] { new long[] { i, 2 }, new long[] { 3, 4 } }; var t = r[1]; var k = new Keeper(t); t[1] = k.Add(i); return r[1][0] * 100 + r[1][1]; }
      public static int OneOverrideKeeps(int i) { var r = new[] { new[] { (short)i, (short)2 }, new short[] { 3, 4 } }; Look l = new Look(); if ((i & 1) != 0) l = new Keep(); var t = r[1]; var a = l.Next(t); t[0]++; return a * 100 + r[1][0] * 10 + r[1][1]; }
      public static int OneOverrideAssigns(int i) { var r = new[] { new[] { (sbyte)i, (sbyte)2 }, new sbyte[] { 3, 4 } }; Calm c = new Calm(); if ((i & 1) != 0) c = new Other(); var t = r[1]; var a = c.Next(t); t[1]++; return a * 100 + r[1][0] * 10 + r[1][1]; }
    }
    """;

  /// <summary>#4109, test design 1 to 5: one method of each slot gives its parameter another value, the others write into the array of the caller.</summary>
  private const string Slots = """
    using System.Collections.Generic;
    public class Calm { public virtual int Next(int[] a) { a[0] += 5; return a[0]; } }
    public sealed class Other : Calm { public override int Next(int[] a) { a = new[] { 70, 71 }; a[0]++; return a[0]; } }
    public class First { public virtual int Next(uint[] a) { a = new uint[] { 70, 71 }; a[0]++; return (int)a[0]; } }
    public class Second : First { public override int Next(uint[] a) { a[0] += 5; return (int)a[0]; } }
    public sealed class Third : Second { public override int Next(uint[] a) { a[0] += 6; return (int)a[1]; } }
    public interface IStep { int Step(long[] a); }
    public sealed class Plain : IStep { public int Step(long[] a) { a[0] += 3; return (int)a[1]; } }
    public sealed class Assigns : IStep { public int Step(long[] a) { a = new long[] { 5, 6 }; a[0]++; return (int)a[0]; } }
    public class Grows { public virtual void Add(List<short> l) { l.Add(7); } }
    public sealed class Drops : Grows { public override void Add(List<short> l) { l = new List<short>(); l.Add(9); } }
    public class Pair { public virtual int Both(byte[] a, sbyte[] b) { a[0]++; b[0]++; return a[0] + b[0]; } }
    public sealed class Half : Pair { public override int Both(byte[] a, sbyte[] b) { b = new sbyte[] { 8, 9 }; a[0] += 2; return b[1]; } }
    public static class Slots {
      public static int BaseWrites(int i) { Calm c = new Calm(); if ((i & 1) != 0) c = new Other(); var t = new[] { i, 2 }; var a = c.Next(t); return a * 100 + t[0]; }
      public static int OverrideWrites(int i) { First c = new Second(); if ((i & 1) != 0) c = new First(); var t = new[] { (uint)i, 2u }; var a = c.Next(t); return a * 100 + (int)t[0]; }
      public static int OnTheClass(int i) { var c = new Third(); var t = new[] { (uint)i, 2u }; var a = c.Next(t); return a * 100 + (int)t[0]; }
      public static int ThroughTheInterface(int i) { IStep p = new Plain(); if ((i & 1) != 0) p = new Assigns(); var t = new long[] { i, 3 }; var a = p.Step(t); return a * 100 + (int)t[0]; }
      public static int BesideTheInterface(int i) { var p = new Plain(); var t = new long[] { i, 3 }; var a = p.Step(t); return a * 100 + (int)t[0]; }
      public static int Listed(int i) { var g = new Grows(); if ((i & 1) != 0) g = new Drops(); var l = new List<short>(); l.Add((short)i); g.Add(l); return l.Count * 100 + l[l.Count - 1]; }
      public static int OneOfTwo(int i) { var p = new Pair(); if ((i & 1) != 0) p = new Half(); var s = new byte[] { (byte)i, 2 }; var t = new sbyte[] { 3, 4 }; var a = p.Both(s, t); return a * 10000 + s[0] * 100 + t[0]; }
    }
    """;

  private static string BehindTheHelpers(string source) => source[source.IndexOf("\n} // namespace\n", StringComparison.Ordinal)..];

  [Test, Category("Slow")]
  public void ARowPassedToAFunctionThatOnlyLooks_IsAReference([Values] CppStandard standard) {
    var source = BehindTheHelpers(Check(Referred, standard));
    Assert.Multiple(() => {
      Assert.That(source, Does.Not.Contain("std::shared_ptr<std::vector"));
      Assert.That(source, Does.Contain("auto& t = r[1];").And.Contain("const auto& t = r[1];"));
      Assert.That(Regex.Matches(source, @"^ +[^/\n]*\b[stu]\b = (ply_at\(|\w+\[)", RegexOptions.Multiline).Where(name => !name.Value.Contains("auto& ", StringComparison.Ordinal)), Is.Empty);
    });
  }

  [Test, Category("Slow")]
  public void ARowAFunctionMayKeepOrReplace_IsShared([Values] CppStandard standard)
    => Assert.That(BehindTheHelpers(Check(Shared, standard)), Does.Not.Match(@"auto& [tu]\b"));

  [Test, Category("Slow")]
  public void AnArrayPassedToASlot_IsWrittenThroughWhereOneMethodAssignsItsParameter([Values] CppStandard standard) {
    var source = BehindTheHelpers(Check(Slots, standard));
    Assert.That(source, Does.Contain("std::shared_ptr<std::vector<std::int8_t>>").And.Not.Contain("std::shared_ptr<std::vector<std::uint8_t>>"));
  }

  /// <summary>Test design 7 and 8: what no C# of the tests writes.</summary>
  [TestCase("looks", true)]
  [TestCase("never called", true)]
  [TestCase("itself", true)]
  [TestCase("itself in another place", false)]
  [TestCase("unknown", false)]
  [TestCase("iterator", false)]
  [TestCase("async", false)]
  [TestCase("in", false)]
  [TestCase("bound", false)]
  [TestCase("viewed", false)]
  [TestCase("function value", false)]
  public void AParameter_LooksWhereItKeepsNothing(string use, bool looks) {
    var row = IrType.Array(IrType.U8);
    var (r, t, a, b) = (L("r", IrType.Array(row)), L("t", row), new IrLocal("a", row) { Mode = use == "in" ? IrLocalMode.In : IrLocalMode.Value }, L("b", row));
    IrExpr Look(IrLocal local) => new IrArrayLoad(R(local), I(1));
    IrStmt Do(IrExpr value) => new IrExprStmt(value);
    IrExpr Call(string name, params IrExpr[] arguments) => new IrCall(name, IrType.U8, arguments);
    var view = IrType.ReadOnlySpan(IrType.U8);
    IrStmt[] body = use switch {
      "itself" => [Do(Call("g", R(a), R(b)))],
      "itself in another place" => [Do(Call("g", R(b), R(a))), Do(new IrCollection(IrCollectionOp.ListOf, IrType.List(row), [R(b)]))],
      "iterator" => [new IrYield(Look(a))],
      "bound" => [Do(new IrArrayLength(new IrBind(a, R(b))))],
      _ => []
    };
    var result = use == "iterator" ? IrType.Sequence(IrType.U8, true) : use == "async" ? IrType.Async(IrType.U8) : IrType.U8;
    var function = Function("g", result, [a, b], [.. body, .. use == "iterator" ? Array.Empty<IrStmt>() : [new IrReturn(use == "in" ? I(0) : Look(a))]]);
    IrExpr passed = use switch {
      "never called" => Look(t),
      "unknown" => Call("h", R(t), R(t)),
      "viewed" => Call("v", new IrIntrinsic(IrIntrinsicOp.ViewOf, view, [R(t)])),
      "function value" => new IrInvoke(IrType.U8, new IrFunctionRef(IrType.Function(IrType.U8, row, row), "g"), [R(t), R(t)]),
      _ => new IrCall("g", result, [R(t), new IrNewArray(row, I(2))])
    };
    var module = new IrModule("Rows", [
      Function("f", IrType.Void, [r], new IrDeclare(t, new IrArrayLoad(R(r), I(0))), Do(passed)),
      function,
      Function("v", IrType.U8, [L("s", view)], new IrReturn(I(0)))
    ]);
    Assert.That(new CppRowReferences(module).Of("f", t), looks ? Is.Not.Null : Is.Null);
  }

}
