using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.PowerBasic;

/// <summary>
/// <c>ARRAY SORT</c> and <c>ARRAY SCAN</c> (#2356) on the IR interpreter.
/// <c>tests/fixtures/powerbasic/arrays/SORTSCAN.BAS</c> checks them against PB-Compiler's x64 build; these
/// cases hold the boundaries, procedures and the refusals.
/// </summary>
[TestFixture]
public sealed class PowerBasicArrayStatementTests {

  private static string Run(string program) {
    var module = PowerBasicRun.Module("T.BAS", program);
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(module, host).Call("Main", []);
    return PowerBasicRun.Normalized(host.Output);
  }

  private static void Refused(string program, string code, string message) {
    var exception = Assert.Catch(() => PowerBasicRun.Module("T.BAS", program))!;
    Assert.That(exception.Message, Does.Contain(code).And.Contain(message));
  }

  private const string Five = "DIM a%(1 TO 5)\nFOR i% = 1 TO 5 : READ a%(i%) : NEXT\nDATA 3, 1, 2, 5, 4\n";

  private const string Show = "\nFOR i% = 1 TO 5 : PRINT a%(i%); : NEXT\n";

  [TestCase("ARRAY SORT a%()", " 1  2  3  4  5")]
  [TestCase("ARRAY SORT a%(1)", " 1  2  3  4  5")]
  [TestCase("ARRAY SORT a%(), DESCEND", " 5  4  3  2  1")]
  [TestCase("ARRAY SORT a%(2) FOR 3", " 3  1  2  5  4")]
  [TestCase("ARRAY SORT a%(2) FOR 4", " 3  1  2  4  5")]
  [TestCase("ARRAY SORT a%(5)", " 3  1  2  5  4")]
  [TestCase("ARRAY SORT a%(1) FOR 1", " 3  1  2  5  4")]
  [TestCase("ARRAY SORT a%(1) FOR 0", " 3  1  2  5  4")]
  [TestCase("ARRAY SORT a%(1) FOR -1", " 3  1  2  5  4")]
  public void Sort_OrdersTheRange(string statement, string expected)
    => Assert.That(Run(Five + statement + Show), Is.EqualTo(expected));

  [Test]
  public void Sort_WithATagArray_IsStable() {
    const string program = "DIM k%(4), t$(1 TO 5)\nk%(0) = 2 : k%(1) = 1 : k%(2) = 2 : k%(3) = 1 : k%(4) = 0\n"
      + "FOR i% = 1 TO 5 : t$(i%) = CHR$(64 + i%) : NEXT\nARRAY SORT k%(), TAGARRAY t$()\nFOR i% = 1 TO 5 : PRINT t$(i%); : NEXT\n";
    Assert.That(Run(program), Is.EqualTo("EBDAC"));
  }

  [Test]
  public void Sort_WithATagArrayStart_MovesThatPartOfTheTags() {
    const string program = "DIM k%(1), t%(5)\nk%(0) = 9 : k%(1) = 8\nt%(3) = 1 : t%(4) = 2\nARRAY SORT k%(), TAGARRAY t%(3)\nPRINT t%(3); t%(4)\n";
    Assert.That(Run(program), Is.EqualTo(" 2  1"));
  }

  [Test]
  public void Sort_OfAParameter_SortsTheCallersArray() {
    const string program = "SUB S(x() AS INTEGER)\nARRAY SORT x()\nEND SUB\n" + Five + "S a%()" + Show;
    Assert.That(Run(program), Is.EqualTo(" 1  2  3  4  5"));
  }

  [TestCase("ARRAY SCAN a%(), = 5, TO f%", " 4")]
  [TestCase("ARRAY SCAN a%(), = 6, TO f%", " 0")]
  [TestCase("ARRAY SCAN a%(2), > 2, TO f%", " 3")]
  [TestCase("ARRAY SCAN a%(2) FOR 2, > 2, TO f%", " 0")]
  [TestCase("ARRAY SCAN a%(), <> 3, TO f%", " 2")]
  [TestCase("ARRAY SCAN a%(), < 2, TO f%", " 2")]
  [TestCase("ARRAY SCAN a%(), <= 2, TO f%", " 2")]
  [TestCase("ARRAY SCAN a%(), >= 5, TO f%", " 4")]
  [TestCase("ARRAY SCAN a%(), = 1.4, TO f%", " 2")]
  [TestCase("ARRAY SCAN a%(1) FOR 0, = 3, TO f%", " 0")]
  public void Scan_AnswersThePositionFromTheStart(string statement, string expected)
    => Assert.That(Run(Five + statement + "\nPRINT f%\n"), Is.EqualTo(expected));

  [TestCase("FROM 2 TO 3, = \"pp\"", " 2")]
  [TestCase("FROM 0 TO 1, = \"ba\"", " 3")]
  [TestCase("FROM 0 TO 1, = \"b\"", " 0")]
  [TestCase("FROM 3 TO 2, = \"\"", " 1")]
  [TestCase("FROM 9 TO 12, = \"\"", " 1")]
  public void Scan_OfStrings_ComparesTheWindow(string clauses, string expected) {
    var program = $"DIM s$(2)\ns$(0) = \"fig\" : s$(1) = \"apple\" : s$(2) = \"banana\"\nARRAY SCAN s$(), {clauses}, TO f%\nPRINT f%\n";
    Assert.That(Run(program), Is.EqualTo(expected));
  }

  [Test]
  public void Scan_IntoAParameter_ChangesTheCallersVariable() {
    const string program = "SUB S(r AS INTEGER)\nDIM x%(2)\nx%(2) = 7\nARRAY SCAN x%(), = 7, TO r\nEND SUB\nS f%\nPRINT f%\n";
    Assert.That(Run(program), Is.EqualTo(" 3"));
  }

  [TestCase("ARRAY SORT a%(), COLLATE 1\n", "PLY1201", "ARRAY SORT COLLATE")]
  [TestCase("ARRAY SORT n%()\n", "PLY1202", "'n' is no array")]
  [TestCase("DIM m%(2, 2)\nARRAY SORT m%()\n", "PLY1202", "one dimension")]
  [TestCase("TYPE T\nx AS INTEGER\nEND TYPE\nDIM r(2) AS T\nARRAY SORT r()\n", "PLY1202", "not of records")]
  [TestCase("ARRAY SORT a%(), FROM 1 TO 2\n", "PLY1202", "a range of characters")]
  [TestCase("ARRAY SORT a%(), = 1\n", "PLY1202", "ARRAY SORT takes no =")]
  [TestCase("ARRAY SORT a%(), TO f%\n", "PLY1202", "ARRAY SORT takes no TO")]
  [TestCase("DIM t%(5)\nARRAY SCAN a%(), TAGARRAY t%(), = 1, TO f%\n", "PLY1202", "ARRAY SCAN takes no TAGARRAY")]
  [TestCase("ARRAY SCAN a%(), = 1\n", "PLY1202", "needs a relation")]
  [TestCase("ARRAY SCAN a%(), TO f%\n", "PLY1202", "needs a relation")]
  [TestCase("ARRAY SORT a%(), 1\n", "PLY1200", "")]
  [TestCase("ARRAY SORT a%\n", "PLY1200", "")]
  public void Refusals_SayWhy(string statement, string code, string message)
    => Refused("DIM a%(5)\n" + statement, code, message);
}
