using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Assignments and steps inside expressions (#3044): what the operands before one see and what those after it do,
/// where the source evaluates one only sometimes or again and again, and compound assignments whose right side
/// changes their target.
/// </summary>
internal static class GoBlockValueCases {

  /// <summary>The C# source: steps, calls and closures that change what an operand before them reads.</summary>
  public const string Source = """
    using System;

    public struct Cell { public int Value; public int Count; }

    public sealed class Box { public int Value; public Box Next; }

    public static class S {
      static int _g;

      static int Bump(int[] a, int i) { a[i] += 5; return 1; }
      static int Read(int[] a, int i) { return a[i] * 2; }
      static int Global(int by) { _g += by; return by; }

      public static int Variable(int k) { var x = k; x = x + x++; return x; }
      public static int Compound(int k) { var x = k; x += x++ * 10; return x; }
      public static int Prefix(int k) { var x = k; x -= ++x * 2; return x; }
      public static int Other(int k) { var x = k; var y = 3; x += y++ * 10; return x * 100 + y; }
      public static int Index(int k) { var a = new int[] { 4, 5, 6, 7, 8, 9 }; var i = k; a[i] = a[i] + i++; return a[k] * 100 + a[k + 1] * 10 + i; }
      public static int Element(int k) { var a = new int[] { 4, 5, 6, 7, 8 }; var i = k; a[i] += a[i]++ * 3; return a[i]; }
      public static int Another(int k) { var a = new int[] { 4, 5, 6, 7, 8 }; var i = k; a[i] += a[0]++ * 3; return a[i] * 100 + a[0]; }
      public static int Called(int k) { var a = new int[] { 4, 5, 6, 7, 8 }; var i = k; a[i] += Bump(a, i); return a[i]; }
      public static int CalledReading(int k) { var a = new int[] { 4, 5, 6, 7, 8 }; var i = k; a[i] += Read(a, i); return a[i]; }
      public static int Shared(int k) { _g = k; _g = _g + Global(4); _g += Global(2); return _g; }
      public static int Captured(int k) { var x = k; Func<int, int> f = d => { x += d; return x; }; x += f(3); var r = x + f(1); return r * 100 + x; }
      public static int Uncaptured(int k) { var x = k; Func<int, int> f = d => d * 2; x += f(3); return x + f(x); }
      public static int Structs(int k) { var a = new Cell[6]; var i = k; a[i].Value = i++ + 10; a[i].Count = 3; return a[k].Value * 100 + a[k].Count * 10 + a[i].Count; }
      public static int Fields(int k) { var b = new Box(); var i = k; b.Next = new Box(); b.Next.Value = i++ * 10 + i; b.Value = b.Next.Value + i++; return b.Value * 10 + i; }
      public static int Argument(int k) { var i = k; return Math.Max(i, i++) * 100 + Math.Max(i++ * 2, i); }
      public static int Trapping(int k) { var a = new int[] { 4, 5, 6 }; var n = 0; try { a[k] += n++ + 10 / (k - 1); return a[k] * 10 + n; } catch (Exception) { return n; } }
      public static int Looped(int k) { var n = k + 3; var s = 0; while (n-- > 0) { if (n == 2) continue; s = s * 3 + n; } return s * 10 + n; }
    }
    """;

  /// <summary>The calls of <see cref="Source"/>, whose outcomes are .NET's.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. from method in new[] {
         "Variable", "Compound", "Prefix", "Other", "Index", "Element", "Another", "Called",
         "CalledReading", "Shared", "Captured", "Uncaptured", "Structs", "Fields", "Argument", "Trapping",
         "Looped"
       }
       from k in new[] { 0, 1, 2, 3, 4 }
       select new PrototypeCall(method, [k])
  ];

  /// <summary>The JavaScript source: assignments that are values.</summary>
  public const string Script = """
    class Reader {
      constructor(data) { this.data = data; this.at = 0; }
      next() { return this.at < this.data.length ? this.data[this.at++] : -1; }
      check(k) { if (k > 2) throw new Error('key ' + k); return k; }
    }
    export function waits(k) { let i = k | 0; const r = (i * 100 + i++ * 10 + i) | 0; return r; }
    export function several(k) { let x = k | 0, y = 1, z = 2; const r = (x * 1000 + (y = (x + 1) | 0) * 100 + y * 10 + (z = (y + x) | 0) + z) | 0; return (r + y + z) | 0; }
    export function rewritten(k) { let x = k | 0; const r = (x * 100 + (x = 7) * 10 + x) | 0; return r; }
    export function both(k) { let x = k | 0, y = 1; const b = x > 2 && (y = (x * 2) | 0) > 7; return b ? y : -y; }
    export function either(k) { let x = k | 0, y = 1; const b = x > 2 || (y = (x + 5) | 0) > 6; return b ? y : -y; }
    export function chosen(k) { let x = k | 0, y = 0; const r = (x + (x > 1 ? (y = 5) : (y = 6)) * 10) | 0; return (r * 10 + y) | 0; }
    export function drained(k) { let n = k | 0, s = 0, c = 0; while ((c = n--) > 0) s = (s * 3 + c) | 0; return (s * 10 + c) | 0; }
    export function skipping(k) { let n = ((k | 0) + 4) | 0, s = 0, c = 0; while ((c = n--) > 0) { if (c === 2) continue; s = (s * 3 + c) | 0; } return s; }
    export function last(k) { let n = k | 0, s = 0, c = 0; do { s = (s + n) | 0; if (n === 3) continue; s = (s * 2) | 0; } while (s < 50 && (c = --n) > 0); return (s * 10 + c) | 0; }
    export function counted(k) { let s = 0, c = 0; for (let i = 0; (c = (i * i) | 0) < (k | 0); i++) s = (s + c + 1) | 0; return s; }
    export function read(k) { const r = new Reader([5, 6, 7, 8]); let b = 0, s = 0; while (s < (k | 0) * 5 && (b = r.next()) >= 0) s = (s + b) | 0; return (s * 10 + r.at) | 0; }
    export function thrown(k) { const r = new Reader([1]); let a = 0, s = 0; try { s = (s + (a = r.check(k | 0)) * 10 + r.check(((k | 0) + 1) | 0)) | 0; } catch (e) { return (a * 100 + s + 7) | 0; } return s; }
    export function stored(k) { const a = new Uint8Array(6); let p = k | 0, v = 0; a[p++] = (v = (p + 3) | 0) + p; a[p] = a[p - 1] + (v = 2); return (a[k | 0] * 100 + a[((k | 0) + 1) | 0] * 10 + p + v) | 0; }
    export function closed(k) { let x = k | 0, n = 0; const f = (v) => { let y = v | 0; return (y * 10 + (y = 3) + (n = y)) | 0; }; const r = (f(x) + f((x + 1) | 0)) | 0; return (r * 10 + n) | 0; }
    export function named(q) { const k = q | 0; let s = 0; for (let i = 0; i < 3; i++) { let t = 0; s = (s * 2 + (k > i && (t = (i + 1) | 0) > 1 ? t : 9)) | 0; } let t = 1; return (s + (t = 4) * 100 + t) | 0; }
    """;

  /// <summary>Every call of <see cref="Script"/> with the value node 22 gives.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> ScriptCalls { get; } = [
    .. Values("both", -1, -1, -1, -6, 8),
    .. Values("chosen", 606, 616, 525, 535, 545),
    .. Values("closed", 223, 423, 623, 823, 1023),
    .. Values("counted", 0, 1, 3, 3, 3),
    .. Values("drained", 0, 10, 70, 340, 1420),
    .. Values("either", -5, -6, 7, 1, 1),
    .. Values("last", -1, 20, 100, 220, 541),
    .. Values("named", 467, 467, 453, 447, 447),
    .. Values("read", 0, 51, 112, 183, 264),
    .. Values("rewritten", 77, 177, 277, 377, 477),
    .. Values("several", 114, 1231, 2348, 3465, 4582),
    .. Values("skipping", 46, 181, 667, 2368, 8200),
    .. Values("stored", 573, 794, 1015, 1236, 1457),
    .. Values("thrown", 1, 12, 207, 7, 7),
    .. Values("waits", 1, 112, 223, 334, 445)
  ];

  /// <summary>The values of a function for 0, 1, 2 and so on.</summary>
  private static IEnumerable<(PrototypeCall Call, string Value)> Values(string method, params IReadOnlyList<int> values)
    => values.Select((value, k) => (new PrototypeCall(method, [k]), value.ToString(System.Globalization.CultureInfo.InvariantCulture)));

}
