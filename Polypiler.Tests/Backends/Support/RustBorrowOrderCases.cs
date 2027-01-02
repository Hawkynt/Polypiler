using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Calls that borrow an array, a list, a map or a view of one exclusively and read it in an operand after that (#3599, #4272),
/// as modules whose public functions take and give an integer: what the interpreter gives is the expected value.
/// </summary>
internal static class RustBorrowOrderCases {

  /// <summary>The numbers every function is called with; the last ones are outside of the arrays.</summary>
  private static readonly int[] _numbers = [0, 1, 3, 4, 5, -1];

  private const string Locals = """
    using System;
    using System.Collections.Generic;
    public static class Order {
      private static int Put(int[] a, int v) { a[0] = v; return v; }
      private static int PutText(int[] a, string s, int v) { a[0] = v; return s.Length * 10 + v; }
      private static int PutAt(Span<int> s, int v) { s[0] = v; return v; }
      private static int Push(List<int> l, int v) { l.Add(v); return v; }
      private static int Enter(Dictionary<int, int> m, int k, int v) { m[k] = v; return v; }
      private static int Next(int[] a) { a[1] += 1; return a[1]; }
      private static int Three(int x, int[] a, int y) { a[2] = x; return x * 10 + y; }
      public static int CopyWhole(int n) { var a = new byte[] { 1, 2, 3 }; var r = new byte[n & 3]; Array.Copy(a, r, r.Length); return r.Length == 0 ? 9 : r[r.Length - 1]; }
      public static int CopyWithin(int n) { var r = new byte[] { 1, 2, 3, 4 }; Array.Copy(r, 0, r, r[0], r.Length - n); return r[1] * 100 + r[2] * 10 + r[3]; }
      public static int Fill(int n) { var r = new int[] { 7, 2, 3, 4 }; Array.Fill(r, r[n]); return r[3] * 10 + r[0]; }
      public static int FillView(int n) { var r = new int[] { 7, 2, 3, 4 }; r.AsSpan(1).Fill(r[n]); return r[3] * 10 + r[0]; }
      public static int ViewAndElement(int n) { var r = new int[] { 7, 2, 3, 4 }; return PutAt(r.AsSpan(n), r[n]) + r[1]; }
      public static int ViewAndLength(int n) { var r = new int[] { 7, 2, 3, 4 }; return PutAt(r.AsSpan(n), r.Length) + r[3]; }
      public static int InAnExpression(int n) { var r = new int[] { 7, 2, 3, 4 }; return Put(r, r[3]) + Put(r, r[n] + 1) * 10 + r[0]; }
      public static int Text(int n) { var r = new int[] { 12, n }; return PutText(r, r[0].ToString(), r[1]) + r[0]; }
      public static int Effects(int n) { var r = new int[] { 7, 2, 3, n }; var k = n; return Three(k++ + r[1], r, Next(r) + k) * 10 + r[2]; }
      public static int ListCount(int n) { var l = new List<int> { n, 2 }; return Push(l, l.Count) * 10 + l.Count; }
      public static int ListElement(int n) { var l = new List<int> { 5, 2 }; return Push(l, l[n]) * 10 + l.Count; }
      public static int MapElement(int n) { var m = new Dictionary<int, int>(); m[1] = 4; return Enter(m, m.Count + 1, m[n]) * 10 + m.Count; }
    }
    """;

  private const string Fields = """
    using System;
    public class Box {
      private byte[] _b = new byte[] { 3, 1, 2, 5 };
      private static int Put(byte[] t, int v) { t[0] = (byte)v; return v; }
      private static int PutAt(Span<byte> t, int v) { t[0] = (byte)v; return v; }
      public int Sum() { var s = 0; foreach (var x in this._b) s = s * 10 + x; return s; }
      public int Copy(byte[] a, int n) { Array.Copy(a, 0, this._b, 0, this._b.Length - n); return this.Sum(); }
      public int Within(int n) { Array.Copy(this._b, 0, this._b, 1, this._b.Length - n); return this.Sum(); }
      public int Fill(int n) { Array.Fill(this._b, this._b[n]); return this.Sum(); }
      public int FillView(int n) { this._b.AsSpan(this._b.Length - n).Fill(this._b[1]); return this.Sum(); }
      public int Call(int n) { return Put(this._b, this._b[n]) + this.Sum(); }
      public int CallView(int n) { return PutAt(this._b.AsSpan(n), this._b[n]) + this.Sum(); }
    }
    public static class Order {
      HOLDER
      public static int Copy(int n) { var b = Made(); return b.Copy(new byte[] { 9, 8, 7, 6 }, n); }
      public static int Within(int n) { var b = Made(); return b.Within(n); }
      public static int Fill(int n) { var b = Made(); return b.Fill(n); }
      public static int FillView(int n) { var b = Made(); return b.FillView(n); }
      public static int Call(int n) { var b = Made(); return b.Call(n); }
      public static int CallView(int n) { var b = Made(); return b.CallView(n); }
    }
    """;

  /// <summary>Arrays, lists, maps and views of variables.</summary>
  public static IrModule OfVariables() => PrototypeFixture.Import("Order.cs", Locals);

  /// <summary>An array in a field of an object one variable holds.</summary>
  public static IrModule OfAField() => PrototypeFixture.Import("Order.cs", Fields.Replace("HOLDER", "private static Box Made() => new Box();", System.StringComparison.Ordinal));

  /// <summary>An array in a field of an object a static field holds as well, which is in a cell.</summary>
  public static IrModule OfACell() => PrototypeFixture.Import("Order.cs", Fields.Replace("HOLDER", "private static Box _kept = new Box(); private static Box Made() { var b = new Box(); _kept = b; return b; }", System.StringComparison.Ordinal));

  /// <summary>The calls of a module: every public function with every number.</summary>
  public static IReadOnlyList<PrototypeCall> Calls(IrModule module)
    => [.. module.Functions.Where(function => function.IsPublic && function.ReturnType == IrType.I32 && function.Parameters is [{ Type.Kind: IrTypeKind.I32 }])
      .SelectMany(function => _numbers.Select(number => new PrototypeCall(function.Name, [(object)number])))];

  /// <summary>A call of a function <c>g</c> of two typed arrays, which the source's <c>BODY</c> writes or only reads.</summary>
  public static IrModule Overlapping(string body, string call)
    => JavaScriptFrontend.Import("overlap.mjs", $$"""
      /** @param {Uint8Array} x @param {Uint8Array} y @returns {int32} */
      function g(x, y) { {{body}} }
      /** @param {int32} n @returns {int32} */
      export function f(n) { const b = new Uint8Array([1, 2, 3, 4]); const v = b.subarray(1); b[0] = n; return {{call}}; }
      """).Module!;

}
