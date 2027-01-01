using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Exceptions;

/// <summary>
/// Which filters may run after the catch (<see cref="IrExceptionFilter.MayRunLate"/>): a test of the class
/// of the exception caught has no effect, cannot trap and gives the same behind every finally block (#3219).
/// </summary>
[TestFixture]
internal sealed class ExceptionFilterTests {

  /// <summary>Whether the filter of the first clause of a method <c>F</c> may run late.</summary>
  private static bool MayRunLate(string clause, string inner = "throw o;") {
    var result = CSharpFrontend.Import("Snippet.cs", $$"""
      #nullable disable
      using System;
      public static class C {
        private static int _n;
        private static bool Log() { ++_n; return true; }
        public static int F(Exception o, int k) { var steps = 1; try { {{inner}} } {{clause}} { return steps; } return 0; }
      }
      """);
    var module = result.Module ?? throw new AssertionException(string.Join("; ", result.Diagnostics));
    var attempt = module.Functions.Single(function => function.Name == "F").Body.Statements.OfType<IrTry>().Single();
    return IrExceptionFilter.MayRunLate(attempt, attempt.Catches[0]);
  }

  /// <summary>Test design 1 and 2: the class of the exception caught, alone, listed, negated and beside what may run late anyway.</summary>
  [TestCase("catch (Exception e) when (e is FormatException)")]
  [TestCase("catch (Exception e) when (e is FormatException || e is OverflowException)")]
  [TestCase("catch (Exception e) when (e is not FormatException)")]
  [TestCase("catch (Exception e) when (e is FormatException && k > 3 && e.Message == \"x\")")]
  public void ATestOfTheExceptionCaught_MayRunLate(string clause) => Assert.That(MayRunLate(clause), Is.True);

  /// <summary>Test design 3, 5 and 6: of another variable, of the inner exception, in a clause without a variable, beside a call.</summary>
  [TestCase("catch (Exception e) when (o is FormatException)")]
  [TestCase("catch (Exception) when (o is FormatException)")]
  [TestCase("catch (Exception e) when (e.InnerException is FormatException)")]
  [TestCase("catch (Exception e) when (e is FormatException && Log())")]
  public void AnyOtherTest_MayNotRunLate(string clause) => Assert.That(MayRunLate(clause), Is.False);

  /// <summary>Test design 4: a finally block that writes what the filter does not read is no reason, one that writes what it reads is.</summary>
  [TestCase("catch (Exception e) when (e is FormatException && k > 3)", true)]
  [TestCase("catch (Exception e) when (e is FormatException && steps > 3)", false)]
  public void AFinallyBlock_CountsWhereTheFilterReadsWhatItWrites(string clause, bool expected)
    => Assert.That(MayRunLate(clause, "try { throw o; } finally { steps *= 10; }"), Is.EqualTo(expected));

}
