using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Value tuples (#3105): what the imported module computes against the C# compiler's build of the same
/// source, the structs the module declares for them, and what is refused by name.
/// </summary>
[TestFixture]
public sealed class CSharpTupleTests {

  private static string Source(string members) => $$"""
    #nullable disable
    using System; using System.Collections.Generic;
    public enum Kind { None, Some = 5 }
    public struct Point { public int X; public int Y; }
    public sealed class Holder { public int V; }
    public static class Snippet {
      {{members}}
    }
    """;

  /// <summary>Holds the result of <c>F</c>, also where it traps, against the C# compiler's build, for the module and for the C# written of it.</summary>
  private static IrModule AgreesWithDotNet(string members, params int[] arguments) {
    var source = Source(members);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    var written = GeneratedCSharp.Compile(CSharpEmitter.Emit(module).Single(file => file.Path.EndsWith(".cs", System.StringComparison.Ordinal)).Content, false);
    foreach (var argument in arguments.DefaultIfEmpty(3)) {
      var call = new PrototypeCall("F", [argument]);
      var expected = built.Outcome(call);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(expected), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(expected), $"{call} written back");
    }

    return module;
  }

  private static string[] Fields(IrModule module) => [.. module.Types.OfType<IrStructType>().Where(type => type.Name.StartsWith("Tuple", System.StringComparison.Ordinal)).Select(type => $"{type.Name}({string.Join(", ", type.Fields.Select(field => field.Name))})")];

  /// <summary>Test design 1: each place a tuple type stands in, and its elements read and written.</summary>
  [TestCase("static (int Length, int Distance) G(int n) => (n + 1, n * 2); public static int F(int n) => G(n).Length * 100 + G(n).Item2;", TestName = "a result")]
  [TestCase("static int G((int A, byte B) t) => t.A * 1000 + t.B; public static int F(int n) => G((n, (byte)(n + 250)));", TestName = "a parameter")]
  [TestCase("public static int F(int n) { (int, long) t = (n, n * 5L); t.Item1 += 3; t.Item2--; var u = t; u.Item1 = 0; return t.Item1 * 100 + (int)t.Item2 + u.Item1; }", TestName = "a variable that is written and copied")]
  [TestCase("sealed class Box { public (int A, int B) V; public (int A, int B) P { get; set; } } public static int F(int n) { var b = new Box { V = (n, 2) }; b.V.B += n; b.P = b.V; return b.V.A * 10 + b.P.B; }", TestName = "a field and a property")]
  [TestCase("struct Pair { public (int A, int B) V; public int C; } public static int F(int n) { var p = new Pair(); p.V.A = n; p.V = (p.V.A + 1, 4); p.C = 1; return p.V.A * 10 + p.V.B + p.C; }", TestName = "a field of a struct")]
  [TestCase("public static int F(int n) { var a = new (int A, int B)[3]; a[1].A = n; a[2] = (n, 7); return a[0].A + a[1].A * 10 + a[2].B; }", TestName = "an array element")]
  [TestCase("public static int F(int n) { (int, int)[] a = [(1, n), (n, 2)]; return a[0].Item2 * 10 + a[1].Item2 + a.Length; }", TestName = "a list of elements")]
  [TestCase("public static int F(int n) { var l = new List<(int A, int B)>(); l.Add((n, 1)); l.Add((2, n)); return l[0].A * 100 + l[1].B + l.Count; }", TestName = "a list element")]
  [TestCase("public static int F(int n) { var t = ((n, 2), (Kind.Some, new Point { X = n }, true)); return t.Item1.Item2 + (int)t.Item2.Item1 * 10 + t.Item2.Item2.X * 100 + (t.Item2.Item3 ? 1 : 0); }", TestName = "tuples, enums, structs and truth values in one")]
  [TestCase("static (byte[] Data, int Count) G(int n) { var d = new byte[n]; d[0] = 9; return (d, 1); } public static int F(int n) { var r = G(n); r.Data[r.Count] = 7; return r.Data[0] * 10 + r.Data[1] + r.Data.Length; }", TestName = "an array in one")]
  [TestCase("static (int A, int B)? G(int n) => n > 1 ? (n, 2) : null; public static int F(int n) { var t = G(n); return t.HasValue ? t.Value.A * 10 + t.Value.B : -1; }", TestName = "one that may be missing")]
  [TestCase("static T G<T>(T v) => v; static (T, T) H<T>(T v) { (T A, T B) t = (v, v); return (t.B, t.A); } public static int F(int n) => G((n, 2)).Item1 + H(n).Item2 + (int)H(2L).Item1;", TestName = "in a generic method")]
  [TestCase("public static int F(int n) { Func<int, (int, int)> f = x => (x, x + 1); var (a, b) = f(n); return a * 10 + b; }", TestName = "the result of a lambda")]
  public void Tuple_IsAValue(string members) => AgreesWithDotNet(members, 0, 1, 2, 5);

  /// <summary>Test design 2: every kind of target and of right side of a deconstruction.</summary>
  [TestCase("static (int, int) G(int n) => (n, n + 1); public static int F(int n) { var (a, b) = G(n); (int c, long d) = G(n * 2); return a + b * 10 + c * 100 + (int)d * 1000; }", TestName = "new variables of a value")]
  [TestCase("public static int F(int n) { var (a, b) = (n, n + 1L); (byte c, var d) = (7, a); return a + (int)b * 10 + c * 100 + d * 1000; }", TestName = "new variables of a literal")]
  [TestCase("static int _s; static int N(int v) { _s = _s * 10 + v; return v; } static (int, int, int) G(int n) => (N(n), N(2), N(3)); public static int F(int n) { _s = 0; var (_, b, _) = G(n); (_, int c) = (N(4), N(5)); (_, _) = (N(6), n); (var d, _) = (1, 2); (_, _, _) = G(1); return _s + b + c + d; }", TestName = "discards")]
  [TestCase("static (int, int) G(int n) => (n, n + 1); static int _s; sealed class Box { public int V; public int P { get; set; } } static void R(ref int x, out int y) => (x, y) = G(x); public static int F(int n) { var a = new int[2]; var b = new Box(); (a[1], b.V) = G(n); (_s, b.P) = G(n + 5); var p = new Point(); (p.X, p.Y) = (b.P, a[1]); var r = n; R(ref r, out var q); return a[1] + b.V * 3 + _s * 5 + b.P * 7 + p.X * 11 + p.Y * 13 + r * 17 + q * 19; }", TestName = "elements, fields, properties, statics and references")]
  [TestCase("public static int F(int n) { byte a; long b; (a, b) = (200, n); int e; (b, e) = n > 1 ? (1, 2) : (3, 4); a += (byte)e; short c; (c, b) = ((short)n, b * 2); return a * 100 + (int)b + c; }", TestName = "conversions to the targets")]
  [TestCase("public static int F(int n) { var l = new List<int> { 1, 2, 3 }; (l[0], l[2]) = (l[2], l[0] + n); return l[0] * 100 + l[2]; }", TestName = "elements of a list")]
  [TestCase("sealed class R { readonly byte[] d; int _p; public R(byte[] x) => d = x; public int Get() { var (a, b) = (d[_p++], d[_p++]); int c; (c, _) = (d[_p++], 0); return a * 100 + b * 10 + c + _p * 1000; } public (int, int) Two() { return (d[_p++], _p); } } public static int F(int n) { var r = new R([1, 2, 3, 4]); var g = r.Get(); var (x, y) = r.Two(); return g * 100 + x * 10 + y + n; }", TestName = "steps of a field on the right side")]
  [TestCase("public static int F(int n) { string s, t; (s, t) = (\"ab\", n > 1 ? \"c\" : \"def\"); (s, t) = (t, s); return s.Length * 10 + t.Length; }", TestName = "texts")]
  [TestCase("public static int F(int n) { int[] a = new int[1], b = new int[2]; (a, b) = (b, null); return a.Length * 10 + (b == null ? 1 : 0) + n; }", TestName = "an array and null")]
  [TestCase("public static int F(int n) { int? a = 1; int? b = 2; (a, b) = (null, n); return (a.HasValue ? 1 : 0) + b.Value * 10; }", TestName = "a missing value")]
  [TestCase("public static int F(int n) { var t = ((byte[], byte))(null, (byte)n); return (t.Item1 == null ? 1 : 0) + t.Item2 * 10; }", TestName = "null in a converted literal")]
  public void Deconstruction_StoresEachElement(string members) => AgreesWithDotNet(members, 0, 1, 2, 5);

  /// <summary>Test design 3: the order of a deconstruction shows where its two sides share something.</summary>
  [TestCase("var a = n; var b = 2; (a, b) = (b, a); return a * 10 + b;", TestName = "a swap of variables")]
  [TestCase("var a = 1; var b = 2; var c = n; (a, b, c) = (b, c, a); return a * 100 + b * 10 + c;", TestName = "a rotation")]
  [TestCase("var a = 0; var b = 1; for (var i = 0; i < n; ++i, (a, b) = (b, a + b)) { if (i == 1) continue; } return a;", TestName = "in the step of a loop")]
  [TestCase("int a, b; for ((a, b) = (n, 0); a > 0; --a) b += a; return b;", TestName = "in the start of a loop")]
  [TestCase("var x = new int[] { 1, 2, 3, 4 }; for (var i = 0; i < 2; ++i) (x[i], x[3 - i]) = (x[3 - i], x[i]); return x[0] * 1000 + x[1] * 100 + x[2] * 10 + x[3];", TestName = "a swap of elements")]
  [TestCase("var x = new int[4]; var i = 1; (i, x[i]) = (2, 5); (x[i], i) = (6, 3); return x[1] * 10 + x[2] + i;", TestName = "an index that is a target")]
  [TestCase("var x = new int[4]; var i = 0; (x[i++], x[i++]) = (i, i++); return x[0] * 100 + x[1] * 10 + i;", TestName = "steps in the targets and in the values")]
  [TestCase("var a = n; int b; (b, _) = (a, a = 9); return a * 10 + b;", TestName = "an assignment in a later value")]
  [TestCase("var a = 1; int G() { a += 5; return a; } int b, c; (b, c) = (a, G()); return a * 100 + b * 10 + c;", TestName = "a call that changes an earlier value")]
  [TestCase("var x = new int[] { n, 1 }; (x[0], x[1]) = ((x[1], 5)); (x[0], x[1]) = Two(x[0]); return x[0] * 10 + x[1]; static (int, int) Two(int v) => (v + 1, v);", TestName = "elements of a value")]
  [TestCase("var t = (n, 2); (t.Item1, t.Item2) = (t.Item2, t.Item1); int a; (a, t) = (t.Item1, (7, 8)); return t.Item1 * 100 + t.Item2 * 10 + a;", TestName = "the elements of a tuple")]
  [TestCase("var t = (A: n, B: 2); (t.A, t.B) = t; (t.B, t.A) = t; return t.A * 10 + t.B;", TestName = "a tuple into its own elements")]
  [TestCase("(int, int) t; var x = new (int, int)[] { (1, n), (2, 3) }; (t, x[0]) = (x[0], x[1]); return t.Item2 * 10 + x[0].Item1;", TestName = "tuples into targets")]
  public void Order_IsKept(string body) => AgreesWithDotNet($"public static int F(int n) {{ {body} }}", 0, 1, 2, 6);

  /// <summary>Test design 3: a swap of two variables needs one temporary and no struct.</summary>
  [Test]
  public void Swap_TakesOneTemporary() {
    var module = AgreesWithDotNet("public static int F(int n) { var a = n; var b = 2; (a, b) = (b, a); return a * 10 + b; }");
    Assert.That(Fields(module), Is.Empty);
    Assert.That(module.Functions.Single(function => function.Name == "F").Locals.Select(local => local.Name), Is.EqualTo(new[] { "a", "b", "$t2" }));
  }

  /// <summary>Test design 4: loops over tuples, equality and the default value.</summary>
  [TestCase("(int Width, int Count)[] a = [(1, n), (3, 4)]; var s = 0; foreach (var (width, count) in a) { if (count == 0) continue; s = s * 10 + width * count; } return s;", TestName = "a loop over an array")]
  [TestCase("var l = new List<(int, byte)> { (n, 1), (2, 3) }; var s = 0; foreach ((int a, var b) in l) s = s * 10 + a + b; foreach (var (_, b) in l) s += b; foreach (var t in l) s += t.Item1; return s;", TestName = "a loop over a list")]
  [TestCase("var a = (n, (byte)2); var b = (X: 1, Y: (byte)2); return (a == b ? 1 : 0) + (a != b ? 10 : 0) + ((n, 2) == (5, 2) ? 100 : 0) + ((a, n) == (b, 1) ? 1000 : 0);", TestName = "equality")]
  [TestCase("(byte, sbyte) t = ((byte)n, (sbyte)-1); (int, long) u = t; var v = ((sbyte, byte))u; (int, int)? w = (n, 2); foreach ((long, int) x in new (int, byte)[] { (n, 3) }) u.Item2 += x.Item1 * x.Item2; var l = new List<(int, byte)> { (n, 4) }; foreach ((long, int) x in l) u.Item2 += x.Item1 * x.Item2; return u.Item1 * 100 + (int)u.Item2 * 10 + v.Item1 + v.Item2 + w.Value.Item1;", TestName = "conversions of tuples")]
  [TestCase("(byte, int) t = (1, n); (int, long) u = (1, 5); return (t == u ? 1 : 0) + (t == (1, 5L) ? 10 : 0) + (t != (n, 1) ? 100 : 0) + (((byte)1, n) == t ? 1000 : 0);", TestName = "equality of other types")]
  [TestCase("try { return checked(((byte, byte))(n, n + 255)).Item2; } catch (OverflowException) { return -1; }", TestName = "a checked conversion of a literal")]
  [TestCase("try { var t = checked((((byte, int), byte, Kind, int[]))((n + 255, 1), (byte)n, default, new int[2])); return t.Item1.Item1 + t.Item2 + t.Item4.Length; } catch (OverflowException) { return -1; }", TestName = "a checked conversion of a literal in a literal")]
  [TestCase("var t = (n, n + 255); try { return checked(((byte, byte))t).Item2; } catch (OverflowException) { return (((byte, byte))t).Item2; }", TestName = "a checked conversion of a value")]
  [TestCase("(int A, bool B, Kind C) t = default; var u = default((int, long)); t.A += n; return t.A + (t.B ? 1 : 0) + (int)t.C + (int)u.Item2;", TestName = "default")]
  public void Use_IsTakenOver(string body) => AgreesWithDotNet($"public static int F(int n) {{ {body} }}", 0, 1, 5);

  /// <summary>Test design 5: as many elements as .NET nests, and elements at the ends of their types.</summary>
  [TestCase("var t = (n, 2, 3, 4, 5, 6, 7); return t.Item1 + t.Item7;")]
  [TestCase("var t = (n, 2, 3, 4, 5, 6, 7, 8); var (a, _, _, _, _, _, _, h) = t; return t.Item8 * 10 + h + a;")]
  [TestCase("(int A, int B, int C, int D, int E, int G, int H, int I, int J) t = (n, 2, 3, 4, 5, 6, 7, 8, 9); t.J += t.I; return t.J * 10 + t.Item9 + t.A;")]
  [TestCase("(ulong A, long B, sbyte C, double D, float E, char G) t = (ulong.MaxValue, long.MinValue, sbyte.MinValue, 0.1, 0.1f, '\\uffff'); return (int)(t.A >> 60) + (int)(t.B >> 60) + t.C + (t.D == t.E ? 1 : 0) + t.G + n;")]
  public void Boundary_IsKept(string body) => AgreesWithDotNet($"public static int F(int n) {{ {body} }}", -1, 3);

  /// <summary>Test design 5: which stores are done where an index of a target or of a value is outside the array, or a value traps.</summary>
  [TestCase("var x = new int[] { 1, 2, 3 }; try { (x[0], x[n]) = (7, 8); } catch (IndexOutOfRangeException) { x[1] = 50; } return x[0] * 100 + x[1] * 10 + x[2];")]
  [TestCase("Span<int> x = new int[] { 1, 2, 3 }; try { (x[0], x[n]) = (7, 8); } catch (IndexOutOfRangeException) { x[1] = 50; } return x[0] * 100 + x[1] * 10 + x[2];")]
  [TestCase("Span<int> x = new int[] { 1, 2, 3 }; try { (x[0], x[n]) = (x[n], x[0]); } catch (IndexOutOfRangeException) { x[1] = 50; } return x[0] * 100 + x[1] * 10 + x[2];")]
  [TestCase("var x = new int[] { 1, 2, 3 }; var a = 4; try { (a, x[1]) = (x[n], 6 / n); } catch (IndexOutOfRangeException) { a += 10; } catch (DivideByZeroException) { a += 20; } return a * 10 + x[1];")]
  [TestCase("var x = new int[] { 1, 2, 3 }; var a = 4; try { (x[n], a) = (7, 8); } catch (IndexOutOfRangeException) { a += 10; } return a * 10 + x[0];")]
  [TestCase("var x = new int[] { 1, 2, 3 }; var a = 4; try { (x[n], a) = (7, 6 / n); } catch (IndexOutOfRangeException) { a += 10; } catch (DivideByZeroException) { a += 20; } return a * 10 + x[0];")]
  [TestCase("var x = new int[] { 1, 2, 3 }; var c = 0; int G() { c += 1; return 1; } try { (x[n], x[G()]) = (7, 8); } catch (IndexOutOfRangeException) { c += 10; } return c * 100 + x[0] * 10 + x[1];")]
  [TestCase("Holder h = n > 0 ? new Holder() : null; var a = 4; try { (a, h.V) = (5, 6); } catch (NullReferenceException) { a += 10; } return a;")]
  [TestCase("Holder h = n > 0 ? new Holder() : null; var a = 4; try { (h.V, a) = (5, 6 / n); } catch (NullReferenceException) { a += 10; } catch (DivideByZeroException) { a += 20; } return a;")]
  [TestCase("var x = new Point[] { default, default, default }; try { (x[0].X, x[n].Y) = (7, 8); } catch (IndexOutOfRangeException) { x[1].X = 50; } return x[0].X * 100 + x[1].X * 10 + x[2].Y;")]
  public void Trap_IsKept(string body) => AgreesWithDotNet($"public static int F(int n) {{ {body} }}", -1, 0, 2, 3);

  /// <summary>Test design 6: one struct for one list of types; the names of its fields where the sources agree on them.</summary>
  [TestCase("static (int Length, int Distance) G(int n) => (n, 1); static (int, int) H(int n) => G(n); public static int F(int n) => H(n).Item1 + G(n).Distance;", new[] { "Tuple_i32_i32(Length, Distance)" })]
  [TestCase("static (int Length, int Distance) G(int n) => (n, 1); static (int X, int Y) H(int n) => G(n); public static int F(int n) => H(n).X + G(n).Distance;", new[] { "Tuple_i32_i32(Item1, Item2)" })]
  [TestCase("static (int Length, int) G(int n) => (n, 1); public static int F(int n) => G(n).Length;", new[] { "Tuple_i32_i32(Length, Item2)" })]
  [TestCase("public static int F(int n) { var t = (a: n, b: 2L); return t.a; }", new[] { "Tuple_i32_i64(Item1, Item2)" })]
  [TestCase("struct Tuple_i32_i64 { public int V; } public static int F(int n) { var u = new Tuple_i32_i64(); u.V = 1; var t = (n, 2L); return t.Item1 + u.V; }", new[] { "Tuple_i32_i64(V)", "Tuple_i32_i64_(Item1, Item2)" })]
  [TestCase("static ((int A, int B) P, byte[] D) G(int n) => ((n, 1), new byte[1]); public static int F(int n) => G(n).P.A + G(n).D.Length;", new[] { "Tuple_i32_i32(A, B)", "Tuple_Tuple_i32_i32_u8__(P, D)" })]
  public void Struct_IsNamedAfterItsElements(string members, string[] expected) => Assert.That(Fields(AgreesWithDotNet(members)), Is.EqualTo(expected));

  /// <summary>Test design 6: the fields are read-only unless an element is written anywhere.</summary>
  [TestCase("t.A = 5;", false)]
  [TestCase("++t.A;", false)]
  [TestCase("(t.A, _) = (1, 2);", false)]
  [TestCase("R(ref t.A);", false)]
  [TestCase("var x = t.A; x = 2; R(ref x);", true)]
  public void Fields_AreReadOnlyUnlessWritten(string statement, bool readOnly) {
    var module = AgreesWithDotNet($"static void R(ref int x) => x += 1; public static int F(int n) {{ (int A, int B) t = (n, 2); {statement} return t.A * 10 + t.B; }}");
    Assert.That(module.Types.Single(type => type.Name == "Tuple_i32_i32").Fields.Select(field => field.IsReadOnly), Is.All.EqualTo(readOnly));
  }

  /// <summary>A table whose elements a deconstruction writes is state, no constant.</summary>
  [Test]
  public void TableThatIsSwapped_IsState() {
    var module = AgreesWithDotNet("private static readonly int[] T = [1, 2, 3]; public static int F(int n) { (T[0], T[2]) = (T[2], T[0]); return T[0] * 10 + T[2] + n; }");
    Assert.That((module.Constants.Count, module.Globals.Count), Is.EqualTo((0, 1)));
  }

  /// <summary>Test design 7: what is refused, by name.</summary>
  [TestCase("var ((a, b), c) = ((n, 2), 3); return a + b + c;", "a nested deconstruction")]
  [TestCase("(int, int) t = (n, 2); int c; ((_, _), c) = (t, 3); return c;", "a nested deconstruction")]
  [TestCase("var t = (n, \"x\"); return t.Item1;", "a tuple with an element of the type str")]
  [TestCase("var t = (n, new List<int>()); return t.Item1;", "a tuple with an element of the type list<i32>")]
  [TestCase("var t = (n, new string[1] { \"x\" }); return t.Item1;", "a tuple with an element of the type str[]")]
  [TestCase("var t = (n, 2.0); return t == (1, 2.0) ? 1 : 0;", "EqualsExpression on Tuple_i32_f64 and Tuple_i32_f64")]
  [TestCase("static void R(ref int x) => ++x; var t = (A: n, B: 2); R(ref t.A); return t == (2, 2) ? 1 : 0;", "EqualsExpression on Tuple_i32_i32 and Tuple_i32_i32")]
  [TestCase("var t = (n, 2); return t.GetHashCode();", "(int n, int).GetHashCode")]
  [TestCase("var t = (n, 2); return t.Equals((1, 2)) ? 1 : 0;", "(int n, int).Equals")]
  [TestCase("var s = new HashSet<(int, int)>(); return s.Count;", "System.Collections.Generic.HashSet<(int, int)>")]
  [TestCase("object t = (n, 2); return n;", "object")]
  [TestCase("var (s, c) = Math.SinCos(n); return (int)(s + c);", "Math.SinCos")]
  [TestCase("foreach (var ((a, b), c) in new ((int, int), int)[1]) n += a + b + c; return n;", "a nested deconstruction")]
  [TestCase("int a, b, c, d; (a, b) = (c, d) = (n, 2); return a;", "TupleExpression")]
  [TestCase("var (a, b) = new Two(); return a + b;", "DeclarationExpression")]
  [TestCase("foreach (var (a, b) in new Two[1]) n += a; return n;", "ForEachVariableStatement")]
  [TestCase("int a; (a, _) = new Two(); return a;", "TupleExpression")]
  [TestCase("foreach (var (a, b) in new (int, int)[1, 1]) n += a; return n;", "ForEachVariableStatement")]
  [TestCase("foreach (var (a, b) in new int[1][]) n += a; return n;", "ForEachVariableStatement")]
  [TestCase("int a, b; (a, b) = new int[1]; return a + b;", "TupleExpression")]
  public void Refused_IsNamed(string body, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", Source($"public static int F(int n) {{ {body} }}").Replace("public struct Point", "public struct Two { public int V; } public static class Parts { public static void Deconstruct(this Two t, out int a, out int b) { a = 1; b = 2; } public static void Deconstruct(this int[] t, out int a, out int b) { a = 1; b = 2; } } public struct Point"));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains($"'{named}' is not supported yet"), string.Join("\n", result.Diagnostics));
  }

}
