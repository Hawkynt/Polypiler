using System.Collections.Generic;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Programs in which a value or a throw stands where an array, an object, a string or a number is taken (#4462, #4722),
/// each with what .NET 10 gives for <c>F(0)</c>, <c>F(3)</c> and <c>F(7)</c>.
/// </summary>
public static class RustThrownChoiceCases {

  private const string Prelude = """
    using System;
    public class E : Exception { public E(string m) : base(m) { } }
    public class Box { public int Value; public Box(int v) => Value = v; }

    """;

  /// <summary>The export every program ends with: what <c>G</c> gives, or -1 where it throws.</summary>
  private const string Caught = " public static int F(int n) { int r = -1; try { r = G(n); } catch (E) { } return r; } }";

  /// <summary>The programs by name.</summary>
  public static IReadOnlyDictionary<string, string> Sources { get; } = new Dictionary<string, string> {
    ["array made"] = Prelude + """public static class S { static byte[] M(int n) => n == 0 ? [] : n < 5 ? new byte[n] : throw new E("n"); static int G(int n) => M(n).Length;""" + Caught,
    ["throw first"] = Prelude + """public static class S { static byte[] M(int n) => n > 5 ? throw new E("n") : new byte[n + 1]; static int G(int n) => M(n).Length;""" + Caught,
    ["switch"] = Prelude + """public static class S { static int[] M(int n) => n switch { 0 => [], 3 => new int[] { 4, 5 }, _ => throw new E("n") }; static int G(int n) => M(n).Length;""" + Caught,
    ["array lent"] = Prelude + """public static class S { static int Sum(int[] a) { int s = 0; foreach (var x in a) s += x; return s; } static int G(int n) { var a = new int[] { n, 2 }; return Sum(n < 5 ? a : throw new E("n")) * 10 + a[0]; }""" + Caught,
    ["array lent to be written"] = Prelude + """public static class S { static void Set(int[] a) { a[0] = 8; } static int G(int n) { var a = new int[] { n, 2 }; Set(n < 5 ? a : throw new E("n")); return a[0]; }""" + Caught,
    ["new array lent"] = Prelude + """public static class S { static int Sum(int[] a) { int s = a.Length; foreach (var x in a) s += x; return s; } static int G(int n) => Sum(n < 5 ? new int[] { n, 2 } : throw new E("n"));""" + Caught,
    ["array or null"] = Prelude + """public static class S { static int H(int[]? a) { var b = a ?? throw new E("a"); return b[0] + b.Length; } static int G(int n) => H(n > 5 ? null : new int[] { n, 2 });""" + Caught,
    ["array tested"] = Prelude + """public static class S { static int H(int[]? a) { var b = a is not null ? a : throw new E("a"); return b[1]; } static int G(int n) => H(n > 5 ? null : new int[] { n, 2 });""" + Caught,
    ["another value tested"] = Prelude + """public class Q { public int[]? A; public Q(int[]? a) { A = a; } } public static class S { static int G(int n) { var h = new Q(n > 5 ? null : new int[] { n }); var x = new int[] { 7, n }; var y = h.A == null ? throw new E("a") : x; return y[0] + y[1]; }""" + Caught,
    ["array kept"] = Prelude + """public class H { readonly byte[] _d; public H(byte[]? d) => _d = d ?? throw new E("d"); public int At(int i) => _d[i]; } public static class S { static int G(int n) => new H(n > 5 ? null : new byte[] { (byte)n, 2 }).At(0);""" + Caught,
    ["fields chosen"] = Prelude + """public class H { readonly int[] _a; readonly int[] _b; public H(int n) { _a = new int[] { n, 1 }; _b = new int[] { 2, 3 }; } int[] Row(int i) => i == 0 ? _a : i == 3 ? _b : throw new E("i"); public int At(int i) => Row(i)[1]; } public static class S { static int G(int n) => new H(n).At(n);""" + Caught,
    ["object made"] = Prelude + """public static class S { static Box M(int n) => n < 5 ? new Box(n) : throw new E("n"); static int G(int n) => M(n).Value;""" + Caught,
    ["object or null"] = Prelude + """public static class S { static int H(Box? b) { var c = b ?? throw new E("b"); c.Value += 1; return c.Value * 10 + b.Value; } static int G(int n) => H(n > 5 ? null : new Box(n));""" + Caught,
    ["object kept"] = Prelude + """public sealed class H { private readonly Box _box; public H(Box? box) => this._box = box ?? throw new E("box"); public int Value => this._box.Value; } public static class S { static int G(int n) => new H(n > 5 ? null : new Box(n)).Value;""" + Caught,
    ["constructor after constructor"] = Prelude + """public class H { readonly Box _v; public H(Box? v) { _v = v ?? throw new E("v"); } public H(int n) : this(n > 5 ? null : new Box(n)) { } public int V => _v.Value; } public static class S { static int G(int n) => new H(n).V;""" + Caught,
    ["constructor that tests"] = Prelude + """public class H { readonly int _v; public H(int v) { if (v > 5) throw new E("v"); _v = v; } public int V => _v; } public static class S { static int G(int n) => new H(n).V;""" + Caught,
    ["string or null"] = Prelude + """public static class S { static int H(string? s) { var t = s ?? throw new E("s"); return t.Length; } static int G(int n) => H(n > 5 ? null : "abc");""" + Caught,
    ["number or nothing"] = Prelude + """public static class S { static int H(int? s) => s ?? throw new E("s"); static int G(int n) => H(n > 5 ? null : n);""" + Caught,
    ["array, null or a throw"] = Prelude + """public static class S { static int H(int n) { int[]? a = n == 0 ? null : n < 5 ? new int[n] : throw new E("n"); return a == null ? 9 : a.Length; } static int G(int n) => H(n);""" + Caught,
    ["object, null or a throw"] = Prelude + """public static class S { static int H(int n) { Box? b = n == 0 ? null : n < 5 ? new Box(n) : throw new E("n"); return b == null ? 9 : b.Value; } static int G(int n) => H(n);""" + Caught,
    ["string, null or a throw"] = Prelude + """public static class S { static int H(int n) { string? s = n == 0 ? null : n < 5 ? "abcd" : throw new E("n"); return s == null ? 9 : s.Length; } static int G(int n) => H(n);""" + Caught,
    ["list made"] = Prelude + """public static class S { static int G(int n) { var l = n < 5 ? new System.Collections.Generic.List<int>() : throw new E("n"); l.Add(n); return l.Count + l[0]; }""" + Caught,
    ["array given to a constructor"] = Prelude + """public class H { readonly int[] _d; public H(int[] d) => _d = d; public void Set(int v) => _d[0] = v; public int At(int i) => _d[i]; } public static class S { static int G(int n) { var h = new H(n < 5 ? new int[] { n, 2 } : throw new E("n")); h.Set(n + 1); return h.At(0) + h.At(1); }""" + Caught,
    ["rows"] = Prelude + """public static class S { static int G(int n) { var rows = new System.Collections.Generic.List<int[]>(); rows.Add(n < 5 ? new int[] { n, 1 } : throw new E("n")); rows.Add(new int[] { 3, 4 }); rows[0][1] = 7; return rows[0][1] + rows[0][0]; }""" + Caught,
    ["number or a call that throws"] = Prelude + """public static class S { static int? M(int n) => n < 9 ? n : throw new E("n"); static int? H(int? s, int n) => s ?? M(n); static int G(int n) => H(n > 2 ? null : n, n + 4) ?? 0;""" + Caught
  };

  /// <summary>What .NET gives for <c>F(0)</c>, <c>F(3)</c> and <c>F(7)</c> of each program.</summary>
  public static IReadOnlyDictionary<string, string[]> Expected { get; } = new Dictionary<string, string[]> {
    ["array made"] = ["0", "3", "-1"],
    ["throw first"] = ["1", "4", "-1"],
    ["switch"] = ["0", "2", "-1"],
    ["array lent"] = ["20", "53", "-1"],
    ["array lent to be written"] = ["8", "8", "-1"],
    ["new array lent"] = ["4", "7", "-1"],
    ["array or null"] = ["2", "5", "-1"],
    ["array tested"] = ["2", "2", "-1"],
    ["another value tested"] = ["7", "10", "-1"],
    ["array kept"] = ["0", "3", "-1"],
    ["fields chosen"] = ["1", "3", "-1"],
    ["object made"] = ["0", "3", "-1"],
    ["object or null"] = ["11", "44", "-1"],
    ["object kept"] = ["0", "3", "-1"],
    ["constructor after constructor"] = ["0", "3", "-1"],
    ["constructor that tests"] = ["0", "3", "-1"],
    ["string or null"] = ["3", "3", "-1"],
    ["number or nothing"] = ["0", "3", "-1"],
    ["array, null or a throw"] = ["9", "3", "-1"],
    ["object, null or a throw"] = ["9", "3", "-1"],
    ["string, null or a throw"] = ["9", "4", "-1"],
    ["list made"] = ["1", "4", "-1"],
    ["rows"] = ["7", "10", "-1"],
    ["array given to a constructor"] = ["3", "6", "-1"],
    ["number or a call that throws"] = ["0", "7", "-1"]
  };

}
