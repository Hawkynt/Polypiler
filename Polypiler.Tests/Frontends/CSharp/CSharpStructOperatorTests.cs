using System.Linq;
using NUnit.Framework;
using static Polypiler.Tests.Frontends.CSharp.CSharpAgreement;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Operators and conversions structs declare (#3954).</summary>
[TestFixture]
public sealed class CSharpStructOperatorTests {

  private const string Vec = """
    public readonly struct Vec {
      public readonly int X, Y;
      public Vec(int x, int y) { X = x; Y = y; }
      public static Vec operator +(Vec a, Vec b) => new(a.X + b.X, a.Y + b.Y);
      public static Vec operator -(Vec a, Vec b) => new(a.X - b.X, a.Y - b.Y);
      public static Vec operator -(Vec a) => new(-a.X, -a.Y);
      public static Vec operator *(Vec a, int k) => new(a.X * k, a.Y * k);
      public static Vec operator *(int k, Vec a) => new(a.X * k + 1, a.Y * k);
      public static int operator *(Vec a, Vec b) => a.X * b.X + a.Y * b.Y;
      public static Vec operator /(Vec a, int k) => new(a.X / k, a.Y / k);
      public static Vec operator <<(Vec a, int k) => new(a.X << k, a.Y << k);
      public static bool operator !(Vec a) => a.X == 0;
      public static Vec operator ~(Vec a) => new(a.Y, a.X);
      public static bool operator <(Vec a, Vec b) => a.X < b.X;
      public static bool operator >(Vec a, Vec b) => a.X > b.X;
    }
    """;

  /// <summary>Test design 1 to 4: each operator, its overloads, and one that throws.</summary>
  [TestCase("public static int F(int n) { var v = new Vec(n, 2) - new Vec(1, n); return v.X * 100 + v.Y; }")]
  [TestCase("public static int F(int n) { var v = -new Vec(n, 2) + ~new Vec(5, n); return v.X * 100 + v.Y; }")]
  [TestCase("public static int F(int n) { var v = 2 * new Vec(n, 2) * 3; return v.X * 100 + v.Y + v * v; }")]
  [TestCase("public static int F(int n) { var v = new Vec(8, 9) / n; return v.X * 100 + (v << 2).Y; }")]
  [TestCase("public static int F(int n) { var v = new Vec(n, 1); return (!v ? 1 : 0) + (v < new Vec(2, 2) ? 10 : 0) + (v > new Vec(2, 2) ? 100 : 0); }")]
  [TestCase("public static int F(int n) { var v = new Vec(n, 1); v += new Vec(1, 1); v -= new Vec(4, 0); v *= 3; v <<= 1; return v.X * 100 + v.Y; }")]
  [TestCase("public static int F(int n) { Vec[] all = [new Vec(n, 1), new Vec(2, 3)]; var i = 0; all[i++] += all[1]; all[i] -= all[0]; return all[0].X * 1000 + all[1].X * 10 + i; }")]
  [TestCase("private sealed class C { public Vec V; } public static int F(int n) { var c = new C { V = new Vec(n, n) }; c.V *= 2; return c.V.X + c.V.Y; }")]
  [TestCase("public static int F(int n) { var v = new Vec(int.MaxValue, int.MinValue) + new Vec(n, n); return v.X ^ v.Y; }")]
  public void Operator_IsACall(string members) => AgreesWithDotNet(Vec, members);

  private const string Tag = """

    #pragma warning disable CS0660, CS0661
    public readonly struct Tag {
      private readonly uint _v;
      public Tag(uint v) { _v = v; }
      public static implicit operator Tag(uint v) => new(v);
      public static implicit operator uint(Tag t) => t._v;
      public static explicit operator byte(Tag t) => (byte)(t._v >> 8);
      public static explicit operator Tag(double d) => new((uint)d + 1);
      public static bool operator ==(Tag a, Tag b) => a._v == b._v;
      public static bool operator !=(Tag a, Tag b) => a._v != b._v;
      public uint Value => _v;
    }
    """;

  /// <summary>Test design 2 and 3: conversions the source writes and those the compiler inserts, with the ones of numbers around them.</summary>
  [TestCase("public static uint F(int n) { Tag t = (uint)n; return t.Value + 1; }")]
  [TestCase("public static uint F(int n) { Tag t = 7u; return t; }")]
  [TestCase("public static uint F(int n) { Tag t = (byte)n; uint v = t; return v * 3; }")]
  [TestCase("public static long F(int n) { Tag t = (uint)n; long v = t; return v - 5; }")]
  [TestCase("public static double F(int n) { Tag t = (uint)n; return t; }")]
  [TestCase("public static int F(int n) { var t = (Tag)(uint)(n * 1000); return (byte)t + (int)(byte)(uint)t; }")]
  [TestCase("public static uint F(int n) => ((Tag)(n + 0.5)).Value;")]
  [TestCase("public static bool F(int n) => (Tag)(uint)n == 2u;")]
  [TestCase("public static bool F(int n) { Tag t = (uint)n; return t != (Tag)3u && t != new Tag(1); }")]
  [TestCase("private static uint G(Tag t) => t.Value * 2; public static uint F(int n) => G((uint)n) + G((1u)) + G(n > 1 ? 3u : 4u);")]
  [TestCase("private static Tag G(int n) => (uint)n; public static uint F(int n) => G(n) + 1u;")]
  [TestCase("public static uint F(int n) { Tag[] all = [(uint)n, 5u, new Tag(6)]; return all[0] + all[1] + all[2]; }")]
  public void Conversion_IsACall(string members) => AgreesWithDotNet(Tag, members);

  /// <summary>Test design 1: an operator that writes something else runs in its place among the operands, and structs in fields and arrays keep theirs.</summary>
  [TestCase("public struct S { public int A; public S(int a) { A = a; } public static S operator +(S a, S b) => new(a.A * 10 + b.A + Snippet.Next()); public static implicit operator S(int a) => new(a + Snippet.Next()); public readonly int Get(int x) => A * 1000 + x; }",
    "private static int _k; public static int Next() => ++_k; public static int F(int n) { _k = 0; S s = n; var a = s + 2; var i = 0; int[] t = [1, 2, 3]; t[i++] = (a + s).A; return a.A * 100 + t[0] + i + s.Get((s + a).A); }")]
  [TestCase("public struct Pair { public int A; public static explicit operator Span<int>(Pair p) => new int[p.A]; }", "public static int F(int n) { var p = new Pair { A = 3 }; return ((Span<int>)p).Length + n; }")]
  [TestCase("public struct S { public int A; public static S operator +(S a, S b) { static void Add(ref int x, int y) { x += y * 2; } var sum = a.A; Add(ref sum, b.A); return new S { A = sum }; } }", "public static int F(int n) => (new S { A = n } + new S { A = 5 }).A;")]
  public void Operator_WithAnEffect(string types, string members) => AgreesWithDotNet(types, members);

  /// <summary>The names tell the overloads apart, and no operator is one of the functions others may call.</summary>
  [Test]
  public void Operators_ArePrivateFunctions() {
    var names = AgreesWithDotNet(Vec, "public static int F(int n) => (new Vec(n, 1) * 2).X;").Functions.Where(function => function.Name.Contains("_op_")).ToList();
    Assert.That(names.Select(function => function.Name).Distinct().Count(), Is.EqualTo(names.Count).And.GreaterThan(10));
    Assert.That(names, Has.None.Matches<Core.IR.IrFunction>(function => function.IsPublic));
  }

  /// <summary>Test design 5: what stays refused, by name.</summary>
  [TestCase("public struct S { public int A; public static S operator ++(S a) => a; }", "", "the operator ++ of a struct")]
  [TestCase("public struct S { public int A; public static S operator --(S a) => a; }", "", "the operator -- of a struct")]
  [TestCase("public struct S { public int A; public static bool operator true(S a) => true; public static bool operator false(S a) => false; }", "", "the operator true of a struct")]
  [TestCase("public struct S { public int A; public void operator +=(int b) { A += b; } }", "", "the operator += of a struct")]
  [TestCase("public struct S { public static S operator -(S a, S b) => a; public static S operator checked -(S a, S b) => a; }", "", "a checked operator of a struct")]
  [TestCase("public struct S { public static explicit operator int(S a) => 0; public static explicit operator checked int(S a) => 1; }", "", "a checked operator of a struct")]
  [TestCase("public struct S { public static S operator -(S a, S b) => a; }", "private static S? G(S? a, S? b) => a - b;", "a lifted operator of a struct")]
  [TestCase("public struct S { public static S operator -(S a) => a; }", "private static S? G(S? a) => -a;", "a lifted operator of a struct")]
  [TestCase("public struct S { public static implicit operator int(S a) => 0; }", "private static int? G(S? a) => a;", "a lifted conversion of a struct")]
  [TestCase("public struct S { public static implicit operator int(S a) => 0; public static implicit operator S(int a) => default; public static S operator +(S a, S b) => a; }", "private static int G(int n, S s) { n += s; return n; }", "compound assignment with an operator of a struct that takes or gives another type than the target")]
  [TestCase("public struct S { public static implicit operator S(int a) => default; public static implicit operator int(S a) => 1; public static int operator -(S a, S b) => 3; }", "private static S G(S a, S b) { a -= b; return a; }", "compound assignment with an operator of a struct that takes or gives another type than the target")]
  public void OutOfScope_IsRefused(string type, string member, string construct) => IsRefused(type, $"{member} public static int F(int n) => n;", construct);

}
