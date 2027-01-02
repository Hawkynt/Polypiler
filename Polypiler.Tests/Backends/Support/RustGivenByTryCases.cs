using System.Collections.Generic;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Programs in which a variable declared without a value gets one in a <c>try</c> and its clauses (#4963), and programs in
/// which a value of an interface or a class goes to a variable of one it extends (#4944), each with what .NET 10 gives for
/// <c>F(0)</c>, <c>F(3)</c> and <c>F(7)</c>.
/// </summary>
public static class RustGivenByTryCases {

  private const string Prelude = """
    using System;
    public class E : Exception { public E(string m) : base(m) { } }
    public class D : E { public D(string m) : base(m) { } }
    public class Held { public int Value; public Held(int v) => Value = v; }
    public enum Tone { Low, Mid, High }
    public enum Step { One = 1, Two = 2, Four = 4 }
    public struct Point { public int X; public int Y; }
    public static class S {
      static int H(int n) { if (n > 5) throw new E("seven n"); return n; }
      static int K(int n) { if (n == 3) throw new D("d"); return H(n); }
      static Held M(int n) => new Held(H(n));
      static int[] A(int n) => new int[] { H(n), 2 };
      static string T(int n) => H(n) == 0 ? "a" : "bc";

    """;

  private const string Interfaces = """
    public interface ISource { int Data(int n); }
    public interface INamed : ISource { int Size(); }
    public class Plain : INamed { public int Data(int n) => n; public int Size() => 2; }
    public class Other : INamed { public int Data(int n) => n * 2; public int Size() => 3; }
    public class Keeper { public ISource Kept; public Keeper(INamed n) { Kept = n; } }
    public abstract class Root { public abstract int Id(int n); }
    public abstract class Middle : Root { public virtual int More(int n) => n + 1; }
    public class LeafA : Middle { public override int Id(int n) => n + 10; }
    public class LeafB : Middle { public override int Id(int n) => n + 20; public override int More(int n) => n + 2; }
    public static class S {
      static INamed Make(int n) { if (n > 0) return new Other(); return new Plain(); }
      static Middle Mid(int n) { if (n > 0) return new LeafB(); return new LeafA(); }

    """;

  /// <summary>The programs of a variable a <c>try</c> and its clauses give a value, by name.</summary>
  public static IReadOnlyDictionary<string, string> Given { get; } = new Dictionary<string, string> {
    ["a call or a constant"] = Prelude + """  public static int F(int n) { int r; try { r = H(n); } catch (E) { r = -3; } return r; } }""",
    ["a call or what the exception holds"] = Prelude + """  public static int F(int n) { int r; try { r = H(n); } catch (E e) { r = -e.Message.Length; } return r + 1; }}""",
    ["statements before the value"] = Prelude + """  public static int F(int n) { int r; try { int a = H(n); int b = H(n + 1); r = a * 10 + b; } catch (E) { int c = n * 2; r = c + 1; } return r; } }""",
    ["an operation on the call"] = Prelude + """  public static int F(int n) { int r; try { r = H(n) * 2 + H(n + 1); } catch (E) { r = 5; } return r; } }""",
    ["two clauses"] = Prelude + """  public static int F(int n) { int r; try { r = K(n); } catch (D) { r = 40; } catch (E e) { r = e.Message.Length; } return r; } }""",
    ["a clause that leaves"] = Prelude + """  public static int F(int n) { int r; try { r = H(n); } catch (E) { return -9; } return r * 2; } }""",
    ["a clause that throws on"] = Prelude + """  static int G(int n) { int r; try { r = K(n); } catch (D) { r = 1; } catch (E) { throw; } return r; } public static int F(int n) { int r = -1; try { r = G(n); } catch (E) { } return r; } }""",
    ["both branches of a choice"] = Prelude + """  public static int F(int n) { int r; try { if (n == 0) r = H(n + 1); else r = H(n) + 7; } catch (E e) { if (e.Message.Length == 7) r = 70; else r = 60; } return r; } }""",
    ["changed afterwards"] = Prelude + """  public static int F(int n) { int r; try { r = H(n); } catch (E) { r = -3; } r += 2; r++; return r; } }""",
    ["not the last statement"] = Prelude + """  public static int F(int n) { int r; int k = 0; try { r = H(n); k = H(n + 1); } catch (E) { r = -3; k++; } return r * 10 + k; } }""",
    ["two variables"] = Prelude + """  public static int F(int n) { int a, b; try { a = H(n); b = H(n + 3); } catch (E) { a = 1; b = 2; } return a * 10 + b; } }""",
    ["in a loop"] = Prelude + """  public static int F(int n) { int s = 0; for (int i = 0; i < 3; ++i) { int r; try { r = H(n + i * 2); } catch (E) { r = 100; } s += r; } return s; } }""",
    ["in an outer clause"] = Prelude + """  public static int F(int n) { int r; try { try { r = H(n); } catch (D) { r = 3; } } catch (E) { r = 8; } return r; } }""",
    ["a finally alone"] = Prelude + """  static int G(int n, int[] k) { int r; try { r = H(n); } finally { k[0] += 5; } return r; } public static int F(int n) { var k = new int[1]; int r; try { r = G(n, k); } catch (E) { r = -3; } return r * 10 + k[0]; } }""",
    ["clauses and a finally"] = Prelude + """  public static int F(int n) { int k = 1; int r; try { r = H(n); } catch (E) { r = -3; } finally { k = 4; } return r * 10 + k; } }""",
    ["an array"] = Prelude + """  public static int F(int n) { int[] r; try { r = A(n); } catch (E) { r = new int[] { 9 }; } return r[0] * 10 + r.Length; } }""",
    ["an array written afterwards"] = Prelude + """  public static int F(int n) { int[] r; try { r = A(n); } catch (E) { r = new int[] { 9 }; } r[0] += 1; return r[0] * 10 + r.Length; } }""",
    ["a string"] = Prelude + """  public static int F(int n) { string r; try { r = T(n); } catch (E) { r = "none"; } return r.Length; } }""",
    ["an object"] = Prelude + """  public static int F(int n) { Held r; try { r = M(n); } catch (E) { r = new Held(-3); } r.Value += 1; return r.Value; } }""",
    ["an object before a finally"] = Prelude + """  static int G(int n, int[] k) { Held r; try { r = M(n); } finally { k[0] += 5; } return r.Value; } public static int F(int n) { var k = new int[1]; int r; try { r = G(n, k); } catch (E) { r = -3; } return r * 10 + k[0]; } }""",
    ["a truth value and a fraction"] = Prelude + """  public static int F(int n) { bool b; double d; try { d = H(n) * 0.5; b = H(n + 1) > 2; } catch (E) { d = 8.0; b = false; } return (int)(d * 2) + (b ? 100 : 0); } }""",
    ["a struct"] = Prelude + """  static Point P(int n) => new Point { X = H(n), Y = 2 }; public static int F(int n) { Point r; try { r = P(n); H(n + 1); } catch (E) { r = new Point { X = 8, Y = 9 }; } return r.X * 10 + r.Y; } }""",
    ["an enumeration"] = Prelude + """  public static int F(int n) { Tone r; try { H(n); r = n == 0 ? Tone.Mid : Tone.High; H(n + 1); } catch (E) { r = Tone.Low; } return (int)r + 5; } }""",
    ["an enumeration without a zero"] = Prelude + """  public static int F(int n) { Step r; try { H(n); r = n == 0 ? Step.Two : Step.Four; H(n + 1); } catch (E) { r = Step.One; } return (int)r + 5; } }""",
    ["a break out of the body"] = Prelude + """  public static int F(int n) { int s = 0; for (int i = 0; i < 4; ++i) { int r; try { if (i == 2) break; r = H(n + i); } catch (E) { r = 7; } s = s * 10 + r; } return s; } }""",
    ["a switch"] = Prelude + """  public static int F(int n) { int r; try { switch (n) { case 0: r = H(1); break; case 3: r = H(2); break; default: r = H(n); break; } } catch (E) { r = -4; } return r; } }""",
    ["two clauses that leave"] = Prelude + """  public static int F(int n) { int r; try { r = K(n); } catch (D) { return 40; } catch (E) { return 50; } return r + 1; } }""",
    ["a view"] = Prelude + """  static int L(ReadOnlySpan<int> d, int n) { ReadOnlySpan<int> r; try { H(n); r = d; H(n + 1); } catch (E) { r = d.Slice(1); } return r.Length * 10 + r[0]; } public static int F(int n) => L(new int[] { 4, 5, 6 }, n); }""",
    ["a view written afterwards"] = Prelude + """  static int L(Span<int> d, int n) { Span<int> r; try { H(n); r = d; H(n + 1); } catch (E) { r = d.Slice(1); } r[0] = 9; return r.Length * 10 + d[0]; } public static int F(int n) => L(new int[] { 4, 5, 6 }, n); }""",
    ["a call that holds a field the clause writes"] = Prelude + """  class Row { public int V; public int[] A; public Row(int v) { V = v; A = new int[] { v, 2 }; } } static Row Keep(Row h) => h; static int Sum(int[] a, int n) { a[1] += 1; return a[0] + a[1] + H(n); } public static int F(int n) { var h = new Row(n); var k = Keep(h); int r; try { r = Sum(h.A, n); } catch (E) { k.A[0] = 30; r = k.A[0] + h.A[1]; } return r * 10 + k.V; } }""",
    ["statements in an inner try"] = Prelude + """  public static int F(int n) { int r; try { try { int a = H(n + 1); r = a + K(n); } catch (D) { r = 30; } } catch (E) { r = 8; } return r; } }""",
    ["a clause that goes on after the value"] = Prelude + """  public static int F(int n) { int r; int k = 0; try { k = 1; r = H(n); } catch (E) { r = -3; k++; } return r * 10 + k; } }""",
    ["a clause that may leave, a value nothing reads"] = Prelude + """  public static int F(int n) { int r; try { r = H(n); } catch (E) { if (n > 6) return 1; } return n; } }""",
    ["a declaration after the value"] = Prelude + """  public static int F(int n) { int r; try { r = H(n); int q = H(n + 1); } catch (E) { r = 1; } return r; } }""",
    ["changed in the body"] = Prelude + """  public static int F(int n) { int r; try { r = H(n); var q = new int[] { H(n + 1) }; if (q[0] > 2) r += 1; } catch (E) { r = 1; } return r; } }""",
    ["narrow and wide numbers"] = Prelude + """  public static int F(int n) { short r; ulong q; try { H(n); r = (short)(n + 1); q = 5; H(n + 1); } catch (E) { r = -7; q = 9; } return r * 3 + (int)q; } }""",
    ["a trap or a constant"] = Prelude + """  public static int F(int n) { var a = new int[] { 4, 5, 6, 7 }; int r; try { r = a[n]; } catch (Exception) { r = -3; } return r; } }""",
    ["a trap or an exception"] = Prelude + """  public static int F(int n) { var a = new int[] { 4, 5, 6 }; int r; try { r = H(n) + a[n]; } catch (Exception e) { r = e.Message == "seven n" ? 70 : -3; } return r; } }""",
    ["an array or a trap"] = Prelude + """  public static int F(int n) { var a = new int[] { 4, 5, 6, 7 }; int[] r; try { r = new int[a[n]]; } catch (Exception) { r = new int[] { 1 }; } return r.Length; } }""",
    ["returned from the body"] = Prelude + """  public static int F(int n) { try { return H(n); } catch (E) { return -3; } } }"""
  };

  /// <summary>The programs of a value that goes to a variable of an interface or a class its own extends, by name.</summary>
  public static IReadOnlyDictionary<string, string> Extended { get; } = new Dictionary<string, string> {
    ["an interface declared"] = Interfaces + """  public static int F(int n) { INamed s = new Plain(); if (n > 0) s = new Other(); ISource t = s; return t.Data(n) * 10 + s.Size(); } }""",
    ["an interface assigned"] = Interfaces + """  public static int F(int n) { ISource t = new Plain(); INamed s = Make(n); if (n > 5) t = s; return t.Data(n) * 10 + s.Size(); } }""",
    ["an interface returned"] = Interfaces + """  static ISource Up(INamed s) => s; static ISource Up2(int n) => Make(n); public static int F(int n) => Up(Make(n)).Data(n) * 100 + Up2(n).Data(n); }""",
    ["an interface or null"] = Interfaces + """  static ISource? Up(int n) { INamed? s = n > 5 ? null : Make(n); ISource? t = s; return t; } public static int F(int n) { var t = Up(n); return t == null ? -1 : t.Data(n); } }""",
    ["an interface kept"] = Interfaces + """  public static int F(int n) { var k = new Keeper(Make(n)); ISource t = k.Kept; return t.Data(n); } }""",
    ["a class declared"] = Interfaces + """  public static int F(int n) { Middle m = Mid(n); Root r = m; return r.Id(n) * 100 + m.More(n); } }""",
    ["a class returned"] = Interfaces + """  static Root Up(int n) { var m = Mid(n); return m; } public static int F(int n) => Up(n).Id(n); }""",
    ["a choice of an interface or a new object"] = Interfaces + """  public static int F(int n) { INamed s = Make(n); ISource t = n > 5 ? s : new Other(); ISource? u = n > 5 ? null : n > 2 ? s : new Plain(); return t.Data(n) * 100 + (u == null ? 5 : u.Data(n)); } }""",
    ["a new object of a class that is extended"] = Interfaces + """  class One : Root { public override int Id(int n) => 1; } class Two : One { public override int Id(int n) => 2; } public static int F(int n) { Root r = new One(); if (n > 5) r = new Two(); One o = new One(); if (n > 2) o = new Two(); Root q = o; return r.Id(n) * 10 + q.Id(n); } }""",
    ["the same object"] = Interfaces + """  public static int F(int n) { INamed s = Make(n); ISource t = s; ISource u = s; return ReferenceEquals(t, u) ? 1 : 0; } }"""
  };

  /// <summary>What .NET gives for <c>F(0)</c>, <c>F(3)</c> and <c>F(7)</c> of each program.</summary>
  public static IReadOnlyDictionary<string, string[]> Expected { get; } = new Dictionary<string, string[]> {
    ["a call or a constant"] = ["0", "3", "-3"],
    ["a call or what the exception holds"] = ["1", "4", "-6"],
    ["statements before the value"] = ["1", "34", "15"],
    ["an operation on the call"] = ["1", "10", "5"],
    ["two clauses"] = ["0", "40", "7"],
    ["a clause that leaves"] = ["0", "6", "-9"],
    ["a clause that throws on"] = ["0", "1", "-1"],
    ["both branches of a choice"] = ["1", "10", "70"],
    ["changed afterwards"] = ["3", "6", "0"],
    ["not the last statement"] = ["1", "34", "-29"],
    ["two variables"] = ["3", "12", "12"],
    ["in a loop"] = ["6", "108", "300"],
    ["in an outer clause"] = ["0", "3", "8"],
    ["a finally alone"] = ["5", "35", "-25"],
    ["clauses and a finally"] = ["4", "34", "-26"],
    ["an array"] = ["2", "32", "91"],
    ["an array written afterwards"] = ["12", "42", "101"],
    ["a string"] = ["1", "2", "4"],
    ["an object"] = ["1", "4", "-2"],
    ["an object before a finally"] = ["5", "35", "-25"],
    ["a truth value and a fraction"] = ["0", "103", "16"],
    ["a struct"] = ["2", "32", "89"],
    ["an enumeration"] = ["6", "7", "5"],
    ["an enumeration without a zero"] = ["7", "9", "6"],
    ["a break out of the body"] = ["1", "34", "77"],
    ["a switch"] = ["1", "2", "-4"],
    ["two clauses that leave"] = ["1", "40", "50"],
    ["a view"] = ["34", "34", "25"],
    ["a view written afterwards"] = ["39", "39", "24"],
    ["a call that holds a field the clause writes"] = ["30", "93", "337"],
    ["statements in an inner try"] = ["1", "30", "8"],
    ["a clause that goes on after the value"] = ["1", "31", "-28"],
    ["a clause that may leave, a value nothing reads"] = ["0", "3", "1"],
    ["a declaration after the value"] = ["0", "3", "1"],
    ["changed in the body"] = ["0", "4", "1"],
    ["narrow and wide numbers"] = ["8", "17", "-12"],
    ["a trap or a constant"] = ["4", "7", "-3"],
    ["a trap or an exception"] = ["4", "-3", "70"],
    ["an array or a trap"] = ["4", "7", "1"],
    ["returned from the body"] = ["0", "3", "-3"],
    ["an interface declared"] = ["2", "63", "143"],
    ["an interface assigned"] = ["2", "33", "143"],
    ["an interface returned"] = ["0", "606", "1414"],
    ["an interface or null"] = ["0", "6", "-1"],
    ["an interface kept"] = ["0", "6", "14"],
    ["a class declared"] = ["1001", "2305", "2709"],
    ["a class returned"] = ["10", "23", "27"],
    ["a choice of an interface or a new object"] = ["0", "606", "1405"],
    ["a new object of a class that is extended"] = ["11", "12", "22"],
    ["the same object"] = ["1", "1", "1"]
  };

}
