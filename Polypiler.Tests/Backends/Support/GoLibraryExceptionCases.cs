using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Clauses and type tests for classes of the library (#3212): every trap Go raises itself or a helper raises, and
/// exceptions the program throws, asked for by their class, a base class and a class beside it. The number of a
/// call selects what is thrown. Lists are in a source of their own: Go gives one text for an index outside a
/// list and one outside an array, and a module that asks for neither beside the other tests no index.
/// </summary>
internal static class GoLibraryExceptionCases {

  /// <summary>The C# source.</summary>
  public const string Source = """
    using System;
    using System.Collections.Generic;

    public sealed class LimitError : ArgumentException { public LimitError(string text) : base(text) { } }

    public class Node { public int Value; public Node Next; }

    public sealed class Leaf : Node { public int Depth; }

    public static class S {
      static string _log = "";

      static int Check(int k) {
        var ints = new int[] { 1, 2, 3 };
        switch (k) {
          case 1: return 10 / (k - 1);
          case 2: return checked(int.MaxValue + k);
          case 3: return checked((byte)(k * 100));
          case 4: return new int[k - 5].Length;
          case 5: return ints[k];
          case 6: return "abc"[k];
          case 7: { Node n = null; return n.Value; }
          case 8: { Node n = new Node(); return ((Leaf)n).Depth; }
          case 9: { int? n = null; return n.Value; }
          case 10: return new Dictionary<int, int>()[k];
          case 11: { var d = new Dictionary<int, int>(); d.Add(1, 1); d.Add(1, 2); return d.Count; }
          case 12: return new ReadOnlySpan<int>(ints).Slice(k).Length;
          case 13: return Math.Sign(double.NaN);
          case 14: throw new FormatException("format");
          case 15: throw new ArgumentException("argument");
          case 16: throw new ArgumentOutOfRangeException();
          case 17: throw new LimitError("limit");
          case 18: throw new NotSupportedException("unsupported");
          case 19: throw new InvalidOperationException("operation");
          case 20: throw new Exception("integer overflow");
          case 21: throw new OverflowException("own");
          case 22: throw new Exception("index out of range");
          case 23: throw new IndexOutOfRangeException("thrown");
          case 24: throw new DivideByZeroException();
          default: return k;
        }
      }

      static string Name(int k) {
        try { return "got " + Check(k); }
        catch (DivideByZeroException) { return "divide"; }
        catch (OverflowException) { return "overflow"; }
        catch (ArithmeticException) { return "arithmetic"; }
        catch (IndexOutOfRangeException) { return "index"; }
        catch (NullReferenceException) { return "null"; }
        catch (InvalidCastException) { return "cast"; }
        catch (InvalidOperationException) { return "operation"; }
        catch (KeyNotFoundException) { return "key"; }
        catch (ArgumentOutOfRangeException) { return "range"; }
        catch (LimitError e) { return "limit " + e.Message; }
        catch (ArgumentException) { return "argument"; }
        catch (FormatException e) { return "format " + e.Message; }
        catch (NotSupportedException e) { return "unsupported " + e.Message; }
        catch (Exception e) { return "other " + e.Message; }
      }

      static string Base(int k) { try { return "got " + Check(k); } catch (ArithmeticException) { return "arithmetic"; } catch (ArgumentException) { return "argument"; } }
      static string Beside(int k) { try { return "got " + Check(k); } catch (KeyNotFoundException) { return "key"; } }
      static int Ignored(int k) { var s = 1; try { s = Check(k); } catch (OverflowException) { } return s; }
      static int Set(int k) { var s = 1; try { s = Check(k); } catch (IndexOutOfRangeException) { s = 20; } return s; }
      static string Filtered(int k) { try { Check(k); } catch (ArgumentException e) when (e.Message == "limit") { return "far"; } catch (ArgumentException) when (k == 15) { return "fifteen"; } catch (FormatException) { return "format"; } return "none"; }
      static string Again(int k) { try { try { Check(k); } catch (ArithmeticException) { throw; } catch (FormatException e) { throw e; } } catch (OverflowException) { return "overflow"; } catch (FormatException e) { return e.Message; } return "none"; }
      static string Finally(int k) { _log = ""; try { try { Check(k); _log += "a"; } catch (DivideByZeroException) { _log += "d"; } finally { _log += "f"; } } catch (InvalidCastException) { _log += "c"; } return _log; }
      static string Tested(int k) { try { Check(k); } catch (Exception e) { return (e is ArithmeticException) + " " + (e is ArgumentException) + " " + (e is IndexOutOfRangeException) + " " + (e is LimitError); } return "none"; }
      static string When(int k) { try { Check(k); } catch (Exception e) when (k > 13 && e.Message == "format") { return "" + (e is FormatException || e is NullReferenceException); } return "none"; }

      static Exception Any(int k) { if (k == 0) return null; if (k == 1) return new FormatException("one"); if (k == 2) return new ArgumentOutOfRangeException(); if (k == 3) return new LimitError("three"); return new Exception("format"); }
      static string As(int k) { var e = Any(k) as ArgumentException; return e == null ? "none" : e is LimitError ? e.Message : "argument"; }
      static string Cast(int k) { var e = (FormatException)Any(k); return e == null ? "none" : e.Message; }
      static bool IsNull(int k) => Any(k) is FormatException;

      /// <summary>What a way gives, or that an exception left it.</summary>
      public static string Run(int way, int k) {
        try {
          switch (way) {
            case 0: return Name(k);
            case 1: return Base(k);
            case 2: return Beside(k);
            case 3: return "" + Ignored(k);
            case 4: return "" + Set(k);
            case 5: return Filtered(k);
            case 6: return Again(k);
            case 7: return Finally(k);
            case 8: return Tested(k);
            case 9: return When(k);
            case 10: return As(k);
            case 11: return Cast(k);
            default: return "" + IsNull(k);
          }
        } catch (Exception) {
          return "left";
        }
      }
    }
    """;

  /// <summary>The calls of <see cref="Source"/>, whose outcomes are .NET's: every way with every number.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. from way in Enumerable.Range(0, 13) from thrown in Enumerable.Range(0, 25) select new PrototypeCall("Run", [way, thrown])
  ];

  /// <summary>A C# source with lists, whose bodies index no array.</summary>
  public const string Lists = """
    using System;
    using System.Collections.Generic;

    public static class S {
      static int Read(List<int> l, int k) { return l[k]; }

      static string Change(int way, int k) {
        var l = new List<int> { 1, 2, 3 };
        switch (way) {
          case 0: return "" + Read(l, k);
          case 1: l[k] = 5; break;
          case 2: l.RemoveAt(k); break;
          default: l.Insert(k, 9); break;
        }
        return "" + l.Count;
      }

      public static string Run(int way, int k) { try { return Change(way, k); } catch (IndexOutOfRangeException) { return "index"; } catch (ArgumentOutOfRangeException) { return "range"; } }
      public static string Base(int way, int k) { try { return Change(way, k); } catch (ArgumentException) { return "argument"; } }
    }
    """;

  /// <summary>The calls of <see cref="Lists"/>: every change just inside, on and outside the ends.</summary>
  public static IReadOnlyList<PrototypeCall> ListCalls { get; } = [
    .. from method in new[] { "Run", "Base" } from way in Enumerable.Range(0, 4) from at in new[] { -1, 0, 2, 3, 4 } select new PrototypeCall(method, [way, at])
  ];

  /// <summary>
  /// The C# source of lists and arrays indexed in one <c>try</c> (#4753): reads, writes, steps, insertions and removals
  /// whose value or index may end the evaluation first, and arrays that may be <c>null</c>.
  /// </summary>
  public const string Both = """
    using System;
    using System.Collections.Generic;

    public sealed class ObjectP { public int X; }
    public struct StructP { public int X, Y; }
    public sealed class NullListH { public List<int> L; public int[] A; }

    public static class S {
      static string J(List<int> l) { var s = ""; foreach (var x in l) s += x + ","; return s; }

      static int ReadG(List<int> l, int[] a, int i, int k) => k == 0 ? l[i] : a[i];
      public static string Read(int n) { var l = new List<int> { 1, 2, 3 }; var a = new int[] { 4, 5 }; var s = ""; for (int i = -1; i < 4; i++) { try { s += ReadG(l, a, i, n % 2); } catch (IndexOutOfRangeException) { s += "i"; } catch (ArgumentOutOfRangeException) { s += "a"; } } return s; }

      public static string Sum(int n) { var l = new List<int> { 1, 2, 3 }; var a = new int[] { 4, 5, 6, 7 }; try { int s = 0; for (int i = 0; i <= n; i++) s += l[i] * a[i]; return "" + s; } catch (ArgumentException) { return "a"; } }

      public static string Set(int n) { var l = new List<int> { 1, 2, 3 }; var a = new int[] { 4, 5, 6, 7 }; try { l[n - 1] = a[n]; return J(l); } catch (ArgumentOutOfRangeException) { return "a" + J(l); } catch (IndexOutOfRangeException) { return "i"; } }

      static int SetThrowsH(int n) => n > 4 ? throw new FormatException("x") : n;
      public static string SetThrows(int n) { var l = new List<int> { 1, 2, 3 }; var a = new int[] { 4, 5, 6, 7, 8 }; try { l[n] = SetThrowsH(n) + a[n]; return J(l); } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } catch (FormatException) { return "f"; } }

      public static string SetDiv(int n) { var l = new List<int> { 1, 2, 3 }; var a = new int[] { 0, 5, 6, 7, 0, 1 }; try { l[n] = 10 / a[n]; return J(l); } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } catch (DivideByZeroException) { return "d"; } }

      public static string Compound(int n) { var l = new List<int> { 1, 2, 3 }; var a = new int[] { 4, 5, 6, 7 }; try { l[n] += 5; l[n]++; l[n] -= a[n]; l[n] <<= 2; l[n + 1]--; return J(l); } catch (ArgumentOutOfRangeException) { return "a" + J(l); } catch (IndexOutOfRangeException) { return "i"; } }

      public static string StepValue(int n) { var l = new List<int> { 1, 2, 3 }; var a = new int[] { 0, 1, 2, 3, 4, 5 }; try { int b = l[a[n]]++ + l[n]; return b + ":" + J(l); } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } }

      public static string Remove(int n) { var l = new List<int> { 1, 2, 3 }; var a = new int[] { 4, 5, 6, 7 }; try { l.RemoveAt(a[n] - 5); return J(l); } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } }

      public static string RemoveZero(int n) { var l = new List<int>(); var a = new int[3]; for (int i = 0; i < n % 3; i++) l.Add(i); try { l.RemoveAt(0); return J(l) + a[n]; } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } }

      public static string Insert(int n) { var l = new List<int> { 1, 2, 3 }; var a = new int[] { 4, 5, 6, 7, 8, 9 }; try { l.Insert(n - 1, a[n]); return J(l); } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } }

      static int InsertCallH(List<int> l, int n) { l.Add(n); if (n == 6) throw new FormatException("x"); return n; }
      public static string InsertCall(int n) { var l = new List<int> { 1, 2, 3 }; var a = new int[] { 4, 5, 6, 7, 8, 9 }; try { l.Insert(n, InsertCallH(l, n)); return J(l) + a[n]; } catch (ArgumentOutOfRangeException) { return "a" + l.Count; } catch (IndexOutOfRangeException) { return "i"; } catch (FormatException) { return "f"; } }

      public static string Object(int n) { var l = new List<ObjectP> { new ObjectP(), null, new ObjectP() }; var a = new int[] { 4, 5, 6, 7 }; try { l[n].X = a[n]; l[n].X++; return "" + l[n].X; } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } catch (NullReferenceException) { return "n"; } }

      public static string Struct(int n) { var l = new List<StructP> { new StructP { X = 1 }, new StructP { Y = 2 } }; var a = new int[] { 4, 5, 6, 7 }; try { var p = l[n]; p.X += a[n]; l[n] = p; return "" + l[n].X + l[n].Y; } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } }

      public static string NullList(int n) { var h = new NullListH(); if (n != 1) { h.L = new List<int>(); h.L.Add(1); } if (n != 2) h.A = new int[] { 3 }; try { return "" + (n == 2 ? h.A[0] : h.L[n % 4 == 0 ? 0 : n]) + h.A[n]; } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } catch (NullReferenceException) { return "n"; } }

      public static string Clamp(int n) { var l = new List<int> { 1, 2, 3 }; var a = new int[] { 4, 5, 6, 7 }; var q = new List<int> { 7, 8, 9 }; try { l[n] = q[n] + a[n]; q.Insert(0, l[n]); q.RemoveAt(q.Count - 1); q[q.Count - 1] += l[l.Count - 1]; return J(l) + J(q); } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } }

      public static string Nested(int n) { var p = new List<byte> { 1, 2 }; var q = new List<byte>(); var l = new List<List<byte>> { p, q }; var a = new int[] { 0, 1, 2, 0 }; try { l[n][a[n]] = (byte)(l[0][n] + 1); return "" + l[0][0] + l[0][1]; } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } }

      public static string Is(int n) { var l = new List<string> { "x", "y", "z" }; var a = new string[] { "p", "q" }; try { return n % 2 == 0 ? l[n] + a[0] : a[n] + l[0]; } catch (Exception e) { return e is ArgumentOutOfRangeException ? "a" : e is IndexOutOfRangeException ? "i" : "?"; } }

      public static string When(int n) { var l = new List<string> { "x", "y", "z" }; var a = new string[] { "p", "q" }; try { return n % 2 == 0 ? l[n] + a[0] : a[n] + l[0]; } catch (Exception e) when (e is ArgumentException) { return "a"; } catch (Exception) { return "o"; } }

      static Exception AsG(int n) { var l = new List<string> { "x", "y", "z" }; var a = new string[] { "p", "q" }; try { var s = n % 2 == 0 ? l[n] + a[0] : a[n] + l[0]; return null; } catch (Exception e) { return e; } }
      public static string As(int n) { var e = AsG(n); return e == null ? "-" : (e as ArgumentException) != null ? "a" : "i"; }

      public static string Tested(int n) { var l = new List<int> { 1, 2, 3 }; var a = new int[] { 4, 5 }; try { if (n < 0 || n >= l.Count) throw new FormatException("f"); return "" + l[n] + a[n] + l[n + 1]; } catch (FormatException) { return "f"; } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } }

      public static string Lambda(int n) { var l = new List<int> { 1, 2, 3 }; var a = new int[] { 4, 5 }; Func<int, int> g = i => l[i] + a[i]; try { return "" + g(n); } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } }

      public static string Resize(int n) { int[] a = n % 2 == 0 ? null : new int[] { 1, 2, 3 }; try { Array.Resize(ref a, n - 1); return "" + a.Length + a[n - 2]; } catch (NullReferenceException) { return "n"; } catch (IndexOutOfRangeException) { return "i"; } catch (ArgumentOutOfRangeException) { return "a"; } }

      public static string Fill(int n) { int[] a = n == 2 ? null : new int[3]; try { a.AsSpan().Fill(n); return "" + a[n]; } catch (NullReferenceException) { return "n"; } catch (IndexOutOfRangeException) { return "i"; } }

      static string[] JoinM(int n) => n == 2 ? null : new string[] { "u", "v" };
      public static string Join(int n) { var a = JoinM(n); try { return a[n % 2] + string.Join("-", a) + a[n]; } catch (NullReferenceException) { return "n"; } catch (IndexOutOfRangeException) { return "i"; } }

      static int RethrowG(List<int> l, int[] a, int n) { try { return l[n] + a[n]; } catch (ArgumentOutOfRangeException) { throw; } }
      public static string Rethrow(int n) { var l = new List<int> { 1, 2, 3 }; try { return "" + RethrowG(l, new int[] { 1, 2, 3, 4, 5, 6 }, n) + new int[n].Length; } catch (IndexOutOfRangeException) { return "i"; } catch (ArgumentException) { return "a"; } }

      public static string Long(int n) { var l = new List<double> { 1, 2, 3 }; var a = new double[] { 4, 5 }; try { l[(int)((uint)n % 5u)] *= 2; uint u = (uint)n - 1; return "" + (int)l[(int)u] + (int)a[u]; } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } }

      static string _log = "";
      static int OrderT(int n, string t) { _log += t; return n; }
      public static string Order(int n) { _log = ""; var l = new List<int> { 1, 2, 3 }; var a = new int[] { 4, 5 }; try { l[OrderT(n, "x")] = l[OrderT(n + 1, "y")] + a[OrderT(0, "z")]; _log += OrderT(l[OrderT(n, "p")], "q") + OrderT(a[OrderT(n, "r")], "s"); } catch (ArgumentOutOfRangeException) { _log += "!a"; } catch (IndexOutOfRangeException) { _log += "!i"; } return _log; }

      public static string Word(int n) { var l = new List<byte> { 1, 2, 3, 4, 5 }; var a = new int[] { 4, 5 }; try { uint v = l[n] | (uint)l[n + 1] << 8 | (uint)l[n + 2] << 16 | (uint)l[n + 3] << 24; return "" + v + a[n]; } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } }

      static uint WordOf(uint a, uint b, uint c, uint d) => a | b << 8 | c << 16 | d << 24;
      public static string Loaded(int n) { var l = new List<byte> { 1, 2, 3, 4, 5, 6 }; var a = new int[] { 4, 5, 6 }; int at = n - 1; try { uint v = WordOf(l[at], l[at + 1], l[at + 2], l[at + 3]); return "" + v + a[n - 2]; } catch (ArgumentOutOfRangeException) { return "a"; } catch (IndexOutOfRangeException) { return "i"; } }
    }
    """;

  /// <summary>The calls of <see cref="Both"/>: every function with each number from 0 to 8.</summary>
  public static IReadOnlyList<PrototypeCall> BothCalls { get; } = [
    .. from method in new[] { "Read", "Sum", "Set", "SetThrows", "SetDiv", "Compound", "StepValue", "Remove", "RemoveZero", "Insert", "InsertCall", "Object", "Struct", "NullList", "Clamp", "Nested", "Is", "When", "As", "Tested", "Lambda", "Resize", "Fill", "Join", "Rethrow", "Long", "Order", "Word", "Loaded" } from n in Enumerable.Range(0, 9) select new PrototypeCall(method, [n])
  ];

}
