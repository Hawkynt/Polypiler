using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Exceptions made because of another (#4657): of the library in one of the library, of the module in one of the
/// library and the other way round, of a derived class, of a trap, with <c>null</c> and with none; read, followed to
/// the first one, tested, cast, thrown again and computed. The number of a call selects what is thrown; the text of a
/// trap is Go's own, so the cases name it.
/// </summary>
internal static class GoInnerExceptionCases {

  /// <summary>The C# source: <see cref="Classes"/> asks for classes of the library, so its exceptions are told by class.</summary>
  public const string Source = Declarations + Members + "}";

  /// <summary>The same with clauses, tests and casts for classes of the library.</summary>
  public const string Classes = Declarations + Members + """
      public static int Clause(int k) {
        try {
          return Check(k);
        } catch (ArithmeticException) {
          return 1;
        } catch (FormatException e) {
          return e.InnerException == null ? 2 : e.InnerException is ArithmeticException ? 3 : 4;
        } catch (ArgumentException e) {
          return e.InnerException is FormatException ? 5 : 6;
        } catch (Exception e) {
          return e.InnerException == null ? 7 : 8;
        }
      }

      public static string Converted(int k) {
        try {
          return "" + Check(k);
        } catch (Exception e) {
          var format = e.InnerException as FormatException;
          return format == null ? "none" : format.Message;
        }
      }

      public static string Cast(int k) {
        try {
          return "" + Check(k);
        } catch (Exception e) {
          return ((FormatException)e.InnerException).Message;
        }
      }
    }
    """;

  private const string Declarations = """
    using System;

    public class DataError : Exception {
      public int At;
      public DataError(string text, int at, Exception inner) : base(text, inner) { this.At = at; }
      public DataError(string text) : base(text) { this.At = -1; }
      public string Unwrap() { return "own"; }
    }

    public sealed class EndError : DataError {
      public EndError(Exception inner) : base("end", 3, inner) { }
    }

    public sealed class LimitError : ArgumentException {
      public LimitError(string text) : base(text, new FormatException("limit of " + text)) { }
    }

    """;

  private const string Members = """
    public static class S {
      static string _log = "";

      static Exception Made(string text) {
        _log += text;
        return new Exception(text);
      }

      static string Said(string text) {
        _log += text;
        return text;
      }

      static int Check(int k) {
        Exception none = null;
        switch (k) {
          case 1: throw new Exception("a", new Exception("b"));
          case 2: throw new Exception("a", null);
          case 3: throw new Exception("a", none);
          case 4: throw new Exception("a");
          case 5: throw new DataError("d", 7, new FormatException("f"));
          case 6: throw new DataError("d");
          case 7: throw new EndError(new DataError("d", 2, new EndError(null)));
          case 8: throw new LimitError("x");
          case 9: throw new FormatException("f", new DataError("d", 5, null));
          case 10: throw new Exception(Said("s"), Made("m"));
          case 11: throw new ArgumentException("arg", new FormatException("f", new OverflowException()));
          case 12: throw new FormatException("f", new OverflowException());
          case 13: try { return k / (k - 13); } catch (Exception e) { throw new Exception("wrapped", e); }
          case 14: return k / (k - 14);
          default: return k;
        }
      }

      public static string Inner(int k) {
        try {
          return "" + Check(k);
        } catch (Exception e) {
          return e.InnerException == null ? (k == 14 ? "trap" : e.Message) : e.Message + "<" + (k == 13 ? "trap" : e.InnerException.Message);
        }
      }

      public static int Depth(int k) {
        var depth = 0;
        try {
          Check(k);
        } catch (Exception e) {
          for (Exception at = e; at != null; at = at.InnerException)
            ++depth;
        }

        return depth;
      }

      public static string First(int k) {
        try {
          Check(k);
        } catch (Exception e) {
          while (e.InnerException != null)
            e = e.InnerException;

          return k > 12 ? "trap" : e.Message;
        }

        return "";
      }

      public static int OfModule(int k) {
        try {
          return Check(k);
        } catch (EndError e) {
          if (e.InnerException is DataError d)
            return d.At;

          return -2;
        } catch (DataError e) {
          return e.InnerException == null ? -3 : e.At;
        } catch (Exception e) {
          var data = e.InnerException as DataError;
          return data == null ? -4 : data.At;
        }
      }

      public static string Again(int k) {
        try {
          try {
            Check(k);
          } catch (Exception e) {
            throw e.InnerException;
          }
        } catch (DataError e) {
          return "data " + e.Message + e.Unwrap();
        } catch (Exception) {
          return "other";
        }

        return "nothing";
      }

      public static string Order() {
        _log = "";
        var e = new Exception(Said("1"), Made("2"));
        var d = new DataError(Said("3"), 1, new Exception(Said("4"), Made("5")));
        return _log + e.InnerException.Message + d.InnerException.InnerException.Message;
      }

      public static string OfNull(int k) {
        Exception e = k > 0 ? new Exception("a", new Exception("b")) : null;
        return e.InnerException.Message;
      }

      public static bool OfNoData(int k) {
        DataError e = k > 0 ? new EndError(null) : null;
        return e.InnerException == null;
      }

    """;

  private static IEnumerable<PrototypeCall> Numbers(params string[] methods) => methods.SelectMany(method => Enumerable.Range(0, 15).Select(k => new PrototypeCall(method, [k])));

  /// <summary>The calls of <see cref="Source"/>.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. Numbers("Inner", "Depth", "First", "OfModule", "Again"), new("Order", []),
    .. new[] { "OfNull", "OfNoData" }.SelectMany(method => new[] { new PrototypeCall(method, [0]), new PrototypeCall(method, [1]) })
  ];

  /// <summary>The calls of <see cref="Classes"/>.</summary>
  public static IReadOnlyList<PrototypeCall> ClassCalls { get; } = [.. Calls, .. Numbers("Clause", "Converted", "Cast")];

}
