// Filters that test the class of the exception they filter (#3219): a list of classes, one left out,
// a test over a finally block that writes what the filter does not read, and a filter on each of
// several clauses. Such a test has no effect and no finally block changes its answer, so a target
// without filters makes it after the catch. Written for this repository.
#nullable disable
using System;

namespace Polypiler.Fixtures.Prototype.Exceptions;

public class DamagedException : Exception {

  public DamagedException(string message) : base(message) {
  }

}

public sealed class ShortException : DamagedException {

  public ShortException(string message) : base(message) {
  }

}

public static class FiltersDemo {

  private static void Thrower(int k) {
    switch (k) {
      case 1: throw new FormatException("format");
      case 2: throw new OverflowException("overflow");
      case 3: throw new DamagedException("damaged");
      case 4: throw new ShortException("short");
      case 5: throw new InvalidOperationException("state");
      case 6: throw new ArgumentException("argument");
      case 7: throw new DivideByZeroException("zero");
      case 8: throw new Exception("any");
    }
  }

  // One handler for two classes of the library and one of the file with what derives from it: 10 for 1 to 4, 20 for 5 to 8.
  public static int Listed(int k) {
    try {
      Thrower(k);
      return 0;
    } catch (Exception e) when (e is FormatException || e is OverflowException || e is DamagedException) {
      return 10;
    } catch (Exception) {
      return 20;
    }
  }

  // Every class but one, which goes on to the outer handler: "outer" for 3 and 4.
  public static string Others(int k) {
    try {
      try {
        Thrower(k);
        return "none";
      } catch (Exception e) when (!(e is DamagedException)) {
        return "inner " + e.Message;
      }
    } catch (DamagedException e) {
      return "outer " + e.Message;
    }
  }

  // A finally block between the throw and the filter writes a variable the filter does not read.
  public static int OverFinally(int k) {
    var steps = 1;
    try {
      try {
        Thrower(k);
      } finally {
        steps *= 10;
      }
    } catch (Exception e) when (e is DamagedException && k > 3) {
      return steps + 1;
    } catch (DamagedException) {
      return steps + 2;
    } catch (Exception) {
      return steps + 3;
    }

    return steps;
  }

  // A filter on each clause, the last one with the message beside the class.
  public static string Each(int k) {
    try {
      Thrower(k);
      return "none";
    } catch (ArithmeticException first) when (first is OverflowException) {
      return "a " + first.Message;
    } catch (DamagedException second) when (!(second is ShortException)) {
      return "b " + second.Message;
    } catch (Exception third) when (third is ShortException || third.Message == "state") {
      return "c " + third.Message;
    } catch (Exception) {
      return "d";
    }
  }

}
