using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Filters that test the class of the exception caught (#3231): classes of the library and of the module, thrown
/// and raised by a trap, with a <c>finally</c> block between the throw and the clause. The number of a call
/// selects what is thrown.
/// </summary>
internal static class GoExceptionFilterCases {

  /// <summary>The C# source.</summary>
  public const string Source = """
    using System;
    using System.Collections.Generic;

    public class Lost : Exception { public Lost(string text) : base(text) { } }

    public sealed class Gone : Lost { public Gone(string text) : base(text) { } }

    public sealed class Bad : FormatException { public Bad(string text) : base(text) { } }

    public static class S {
      static string _log = "";

      static int Fail(int k) {
        var none = new int[k - k];
        switch (k) {
          case 0: return 10 / none.Length;
          case 1: return checked(int.MaxValue - none.Length + k);
          case 2: return none[k];
          case 3: { Lost n = null; return n.Message.Length; }
          case 4: { Exception e = new Lost("cast"); return ((Gone)e).Message.Length; }
          case 5: throw new FormatException("format");
          case 6: throw new ArgumentOutOfRangeException();
          case 7: throw new Lost("lost");
          case 8: throw new Gone("gone");
          case 9: throw new Bad("bad");
          case 10: throw new InvalidOperationException("state");
          case 11: throw new Exception("integer overflow");
          default: return k;
        }
      }

      static int Last(List<int> l, int k) => l[l.Count - k];

      static string Listed(int k) {
        try { return "got " + Fail(k); }
        catch (Exception e) when (e is FormatException || e is ArgumentException || e is ArithmeticException || e is Lost) { return "listed"; }
        catch (Exception) { return "other"; }
      }

      static string Others(int k) {
        try { return "got " + Fail(k); }
        catch (Exception e) when (e is not Lost && !(e is IndexOutOfRangeException)) { return "other"; }
        catch (Exception) { return "listed"; }
      }

      static string OverFinally(int k) {
        var steps = 1;
        try { try { steps += Fail(k); } finally { steps *= 10; } }
        catch (Exception e) when (e is Gone || e is OverflowException) { return "taken " + steps; }
        catch (Exception) { return "other " + steps; }
        return "got " + steps;
      }

      static string Each(int k) {
        try { return "got " + Fail(k); }
        catch (Lost a) when (a is Gone) { return "gone " + a.Message; }
        catch (Lost b) when (b.Message == "lost") { return "lost " + b.Message; }
        catch (FormatException c) when (c is Bad && k > 3) { return "bad " + c.Message; }
        catch (Exception d) when (d is InvalidOperationException || d is DivideByZeroException) { return "state"; }
        catch (Exception) { return "rest"; }
      }

      static string PassedOn(int k) {
        try {
          try { _log += Fail(k); }
          catch (Exception e) when (e is IndexOutOfRangeException || e is InvalidCastException) { _log += "inner"; }
          finally { _log += " finally"; }
        } catch (Exception e) when (e is NullReferenceException || e is FormatException) { _log += " outer"; }
        return _log;
      }

      static string Again(int k) {
        try { Fail(k); }
        catch (Exception) {
          try { throw; }
          catch (Exception e) when (e is FormatException) { return "format"; }
          catch (ArithmeticException) { return "arithmetic"; }
        }
        return "none";
      }

      static string Empty(int k) {
        try { Fail(k); } catch (Exception e) when (e is FormatException) { }
        return "end";
      }

      /// <summary>What a way gives, or that an exception left it.</summary>
      public static string Run(int way, int k) {
        _log = "";
        try {
          switch (way) {
            case 0: return Listed(k);
            case 1: return Others(k);
            case 2: return OverFinally(k);
            case 3: return Each(k);
            case 4: return PassedOn(k);
            case 5: return Again(k);
            case 6: return Empty(k);
            default: { var l = new List<int> { 1, 2, 3 }; return "" + Last(l, k); }
          }
        } catch (Exception) {
          return "left " + _log;
        }
      }
    }
    """;

  /// <summary>The calls of <see cref="Source"/>, whose outcomes are .NET's: every way with every number.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. from way in Enumerable.Range(0, 8) from thrown in Enumerable.Range(0, 13) select new PrototypeCall("Run", [way, thrown])
  ];

}
