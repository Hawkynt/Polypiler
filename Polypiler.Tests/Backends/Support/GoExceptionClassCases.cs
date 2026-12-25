using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Exception classes a module declares, in the forms Go has for them (#2960): made, thrown, caught by class, by a
/// base class and by a filter, passed on, tested, cast and held as <c>null</c>, beside traps and exceptions of the
/// library that no clause for a class of the module may take. The number of a call selects what is thrown.
/// </summary>
internal static class GoExceptionClassCases {

  /// <summary>The C# source.</summary>
  public const string Source = """
    using System;

    public class DataError : Exception {
      public int At;
      public DataError(string text, int at) : base(text) { this.At = at; }
      public virtual string Kind() { return "data"; }
      public string Error() { return this.Kind() + ":" + this.Message; }
    }

    public sealed class EndError : DataError {
      public int Missing;
      public EndError(int at) : base("end at " + at, at) { this.Missing = at * 2; }
      public override string Kind() { return "end"; }
    }

    public sealed class PlainError : Exception { }

    public sealed class LimitError : ArgumentException {
      public LimitError() { }
      public LimitError(string text) : base(text) { }
      public LimitError(string text, Exception inner) : base(text, inner) { }
    }

    public class Error : Exception { public Error(string text) : base(text) { } }

    public sealed class LostError : Error { public LostError() : base("lost") { } }

    public static class S {
      static string _log = "";

      static int Check(int k) {
        switch (k) {
          case 1: throw new DataError("bad", 7);
          case 2: throw new EndError(5);
          case 3: throw new PlainError();
          case 4: throw new LimitError();
          case 5: throw new LimitError("too much");
          case 6: throw new InvalidOperationException("library");
          case 7: return 10 / (k - 7);
          case 8: { var one = new int[1]; return one[k]; }
          case 9: throw new LimitError("inner", new Exception("kept"));
          default: return k;
        }
      }

      static string Lost(int k) { try { if (k > 0) throw new LostError(); return "kept"; } catch (Error e) { return e.Message + " " + (e is LostError); } }

      static DataError Data(int k) { if (k == 0) return null; if (k == 1) return new DataError("one", 1); return new EndError(k); }
      static Exception Any(int k) { if (k < 3) return Data(k); if (k == 3) return new PlainError(); return new FormatException("format"); }

      /// <summary>What a way gives, or which exception leaves it.</summary>
      public static string Run(int way, int k) {
        try {
          switch (way) {
            case 0: return "" + ByClass(k);
            case 1: return "" + ByBase(k);
            case 2: return "" + Unnamed(k);
            case 3: return "" + UnnamedBase(k);
            case 4: return "" + Ignored(k);
            case 5: return "" + Outside(k);
            case 6: return "" + Filtered(k);
            case 7: return "" + Again(k);
            case 8: return "" + Wrapped(k);
            case 9: return "" + Changed(k);
            case 10: return "" + Finally(k);
            case 11: return "" + Looped(k);
            case 12: return "" + Tested(k);
            case 13: return "" + Converted(k);
            case 14: return "" + Cast(k);
            case 15: return "" + CastDown(k);
            case 16: return "" + Thrown(k);
            case 17: return "" + ThrownAny(k);
            case 18: return "" + Same(k);
            case 19: return "" + Held(k);
            case 20: return Lost(k);
            default: return "" + Check(k);
          }
        } catch (DataError e) {
          return "left by " + e.Error();
        } catch (PlainError e) {
          return "left by a plain one " + e.Message;
        } catch (LimitError e) {
          return "left by a limit " + e.Message;
        } catch (Exception) {
          return "left by another";
        }
      }

      public static int Uncaught(int k) { return Check(k); }
      static string ByClass(int k) {
        try { return "got " + Check(k); }
        catch (EndError e) { return "end " + e.At + " " + e.Missing + " " + e.Message + " " + e.Error(); }
        catch (DataError e) { return "data " + e.At + " " + e.Message + " " + e.Kind(); }
        catch (LimitError e) { return "limit " + e.Message; }
        catch (Exception e) { return e is PlainError ? "plain " + e.Message : "other"; }
      }
      static string ByBase(int k) { try { Check(k); } catch (DataError e) { return e.Error() + " " + (e is EndError) + " " + e.At; } return "none"; }
      static int Unnamed(int k) { var s = 1; try { s = Check(k); } catch (LimitError) { s = 20; } return s; }
      static int UnnamedBase(int k) { var s = 1; try { s = Check(k); } catch (DataError) { s = 20; } return s; }
      static int Ignored(int k) { var s = 1; try { s = Check(k); } catch (PlainError) { } return s; }
      static string Outside(int k) { try { try { Check(k); } catch (PlainError) { return "plain"; } catch (EndError) { return "end"; } } catch (Exception e) { return "outside " + (e is DataError || e is LimitError ? e.Message : ""); } return "none"; }
      static string Filtered(int k) {
        try { Check(k); }
        catch (DataError e) when (e.Message == "bad") { return "far " + e.At; }
        catch (LimitError e) when (e.Message == "too much") { return "much"; }
        catch (LimitError) when (k == 4) { return "four"; }
        catch (Exception) { return "rest"; }
        return "none";
      }
      static string Again(int k) { try { try { Check(k); } catch (DataError e) { if (k == 1) throw; throw e; } } catch (EndError e) { return "end " + e.Missing; } catch (DataError e) { return "data " + e.At; } catch (Exception) { return "rest"; } return "none"; }
      static string Wrapped(int k) { try { try { Check(k); } catch (Exception e) { throw new LimitError("wrapped", e); } } catch (LimitError e) { return e.Message; } return "none"; }
      static string Changed(int k) { try { Check(k); } catch (DataError e) { if (k == 2) e = new DataError("changed", 1); return e.Message + e.At; } return "none"; }
      static string Finally(int k) { _log = ""; try { try { Check(k); _log += "a"; } catch (EndError) { _log += "e"; throw; } finally { _log += "f"; } } catch (DataError e) { _log += e.Kind(); } return _log; }
      static int Looped(int k) { var s = 0; for (var i = 0; i < 4; ++i) { try { if (i == 2) continue; s += Check(k - i); } catch (DataError e) { s += 100 + e.At; if (k == 2) break; } catch (PlainError) { return s + 1000; } } return s; }

      static string Tested(int k) { var e = Any(k); return (e == null) + " " + (e is DataError) + " " + (e is EndError) + " " + (e is PlainError); }
      static int Converted(int k) { var e = Any(k) as DataError; return e == null ? -1 : e.At; }
      static int Cast(int k) { return ((DataError)Any(k)).At; }
      static int CastDown(int k) { return ((EndError)Data(k)).Missing; }
      static string Thrown(int k) { try { throw Data(k); } catch (EndError e) { return "end " + e.At; } catch (DataError e) { return "data " + e.At; } }
      static string ThrownAny(int k) { try { throw Any(k); } catch (EndError e) { return "end " + e.At; } catch (Exception) { return "any"; } }
      static bool Same(int k) { var e = Data(k); var f = e; return e == f && (k == 0 || e != Data(k)); }
      static string Held(int k) { Exception e = new EndError(k); var d = (DataError)e; return e.Message + d.Message + d.Error(); }
    }
    """;

  /// <summary>The calls of <see cref="Source"/>, whose outcomes are .NET's: every way with every number.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. from way in Enumerable.Range(0, 22) from thrown in Enumerable.Range(0, 10) select new PrototypeCall("Run", [way, thrown])
  ];

}
