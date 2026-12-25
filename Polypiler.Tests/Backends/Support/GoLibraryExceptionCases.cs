using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Clauses and type tests for classes of the library (#3212): every trap Go raises itself or a helper raises, and
/// exceptions the program throws, asked for by their class, a base class and a class beside it. The number of a
/// call selects what is thrown. Lists are in a source of their own: Go gives one text for an index outside a
/// list and one outside an array, which a <c>try</c> that holds both cannot tell apart.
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

}
