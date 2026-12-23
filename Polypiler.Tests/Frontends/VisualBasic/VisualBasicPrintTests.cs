using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.VisualBasic;

/// <summary>
/// <c>Debug.Print</c> and its output list (#1810), as [MS-VBAL] §5.4.5.8 states it: no oracle observes
/// <c>Debug.Print</c>, so every expected line is derived from the specification, one rule per case -
/// the separators, the print zones of 14 columns, <c>Tab</c> and <c>Spc</c>, the output strings with
/// the sign slot of a number, and a line left open by a trailing separator.
/// </summary>
[TestFixture]
public sealed class VisualBasicPrintTests {

  /// <summary>Fourteen spaces: a whole print zone.</summary>
  private static readonly string _zone = new(' ', 14);

  /// <summary>The output strings: a number with its sign slot and a space after it, the others as their text.</summary>
  [TestCase("Debug.Print 5", " 5 \n")]
  [TestCase("Debug.Print -5", "-5 \n")]
  [TestCase("Debug.Print 0", " 0 \n")]
  [TestCase("Debug.Print 2.5", " 2.5 \n")]
  [TestCase("Debug.Print -2.5!", "-2.5 \n")]
  [TestCase("Debug.Print 70000", " 70000 \n")]
  [TestCase("Debug.Print CByte(7)", " 7 \n")]
  [TestCase("Debug.Print CCur(1.5)", " 1.5 \n")]
  [TestCase("Debug.Print True; False", "TrueFalse\n")]
  [TestCase("Debug.Print \"a\"", "a\n")]
  [TestCase("Debug.Print", "\n")]
  [TestCase("Dim v\n    v = -3\n    Debug.Print v", "-3 \n")]
  [TestCase("Dim v\n    v = \"x\"\n    Debug.Print v", "x\n")]
  [TestCase("Dim v\n    v = Null\n    Debug.Print v", "Null\n")]
  [TestCase("Dim v\n    Debug.Print v; \"|\"", "|\n")]
  [TestCase("Dim v\n    v = CCur(-1.5)\n    Debug.Print v", "-1.5 \n")]
  // The separators: ; and nothing write nothing between the items.
  [TestCase("Debug.Print \"a\"; \"b\"", "ab\n")]
  [TestCase("Debug.Print \"a\" \"b\"", "ab\n")]
  [TestCase("Debug.Print 1; -2; \"a\"", " 1 -2 a\n")]
  public void AnOutputList_WritesTheSpecsLine(string body, string expected)
    => Assert.That(Printed(body), Is.EqualTo(expected));

  /// <summary>A comma advances to the next zone of 14 columns, a whole zone from the start of one: just inside, on and just past a zone's end.</summary>
  [TestCase(0, 14)]
  [TestCase(1, 13)]
  [TestCase(13, 1)]
  [TestCase(14, 14)]
  [TestCase(15, 13)]
  public void AComma_AdvancesToTheNextZone(int written, int spaces) {
    var first = new string('x', written);
    Assert.That(Printed($"Debug.Print \"{first}\", \"y\""), Is.EqualTo(first + new string(' ', spaces) + "y\n"));
  }

  [Test]
  public void TwoCommas_AdvanceTwoZones()
    => Assert.That(Printed("Debug.Print \"a\",, \"b\""), Is.EqualTo("a" + new string(' ', 13) + _zone + "b\n"));

  [Test]
  public void ABareTab_IsAComma()
    => Assert.That(Printed("Debug.Print \"a\"; Tab; \"b\""), Is.EqualTo("a" + new string(' ', 13) + "b\n"));

  /// <summary>Tab(n) moves to the column n: before it, on it, and past it, where the line ends and the next one moves there.</summary>
  [TestCase("Debug.Print \"ab\"; Tab(5); \"c\"", "ab  c\n")]
  [TestCase("Debug.Print \"abcd\"; Tab(5); \"c\"", "abcdc\n")]
  [TestCase("Debug.Print \"abcdef\"; Tab(3); \"c\"", "abcdef\n  c\n")]
  [TestCase("Debug.Print Tab(0); \"c\"", "c\n")]
  [TestCase("Debug.Print \"a\"; Tab(-4); \"c\"", "a\nc\n")]
  public void Tab_MovesToItsColumn(string body, string expected)
    => Assert.That(Printed(body), Is.EqualTo(expected));

  /// <summary>Spc(n) writes n spaces; fewer than none are none.</summary>
  [TestCase("Debug.Print \"a\"; Spc(3); \"b\"", "a   b\n")]
  [TestCase("Debug.Print \"a\"; Spc(0); \"b\"", "ab\n")]
  [TestCase("Debug.Print \"a\"; Spc(-2); \"b\"", "ab\n")]
  public void Spc_WritesItsSpaces(string body, string expected)
    => Assert.That(Printed(body), Is.EqualTo(expected));

  /// <summary>A trailing separator leaves the line open: the next Print goes on with it, from its column.</summary>
  [TestCase("Debug.Print \"a\";\n    Debug.Print \"b\"", "ab\n")]
  [TestCase("Debug.Print \"abc\";\n    Debug.Print , \"x\"", "abc           x\n")]
  [TestCase("Debug.Print \"a\",\n    Debug.Print \"b\"", "a             b\n")]
  [TestCase("Debug.Print \"abc\";\n    Debug.Print Tab(2); \"x\"", "abc\n x\n")]
  [TestCase("Debug.Print \"a\"\n    Debug.Print \"b\";", "a\nb")]
  public void ATrailingSeparator_LeavesTheLineOpen(string body, string expected)
    => Assert.That(Printed(body), Is.EqualTo(expected));

  /// <summary>The items are evaluated in their order.</summary>
  [Test]
  public void TheItems_AreEvaluatedInOrder() {
    var source = "Private n As Integer\nPrivate Function Next1() As Integer\n    n = n + 1\n    Next1 = n\nEnd Function\nPublic Sub S()\n    Debug.Print Next1(); Next1(); Next1()\nEnd Sub\n";
    Assert.That(Run(Import(source)), Is.EqualTo(" 1  2  3 \n"));
  }

  /// <summary>A variable or a function the module names Tab or Spc is that, not the item of the list.</summary>
  [Test]
  public void TabAndSpc_OfTheModule_AreItsOwn() {
    Assert.That(Printed("Dim Tab As Integer\n    Tab = 4\n    Debug.Print Tab"), Is.EqualTo(" 4 \n"));
    var source = "Public Function Spc(ByVal n As Integer) As String\n    Spc = \"<\" & n & \">\"\nEnd Function\nPublic Function Tab(ByVal n As Integer) As String\n    Tab = \"[\" & n & \"]\"\nEnd Function\n" + Sub("Debug.Print Spc(2); Tab(3)");
    Assert.That(Run(Import(source)), Is.EqualTo("<2>[3]\n"));
  }

  /// <summary>Only a module that leaves a line open carries its column, and so the host's write.</summary>
  [Test]
  public void AClosedLine_NeedsNoHost() {
    var closed = Import(Sub("Debug.Print \"a\", 1"));
    var open = Import(Sub("Debug.Print \"a\";"));
    Assert.Multiple(() => {
      Assert.That(closed.Globals.Select(global => global.Name), Does.Not.Contain("PrintColumn"));
      Assert.That(Hosts(closed), Is.False);
      Assert.That(open.Globals.Select(global => global.Name), Does.Contain("PrintColumn"));
      Assert.That(Hosts(open), Is.True);
    });
  }

  /// <summary>A Date has no text in the subset, as before (PLY2646).</summary>
  [Test]
  public void ADate_IsRefused() {
    var result = VisualBasicFrontend.Import("Test.bas", Sub("Dim d As Date\n    Debug.Print \"a\"; d"));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains("PLY2646"));
  }

  private static bool Hosts(IrModule module)
    => module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrHost>().Any();

  private static string Sub(string body) => $"Public Sub S()\n    {body}\nEnd Sub\n";

  private static string Printed(string body) => Run(Import(Sub(body)));

  private static IrModule Import(string source) {
    var result = VisualBasicFrontend.Import("Test.bas", source);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  private static string Run(IrModule module) {
    var host = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(module, host).Call("S");
    return host.Output;
  }

}
