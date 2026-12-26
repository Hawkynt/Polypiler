using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.PowerBasic.Passes;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;

namespace Polypiler.Tests.Backends.PowerBasic;

/// <summary>The split of a module into far code segments with <c>$SEGMENT</c> (#3707).</summary>
[TestFixture]
public sealed class PowerBasicCodeSegmentsTests {

  private static PbProcedure Sub(string name, params PbStatement[] body) => new(name, [], null, body) { Leading = PbTrivia.Blank };

  private static PbProcedure Printing(string name, int lines) => Sub(name, [.. Enumerable.Range(0, lines).Select(_ => new PbPrint(new PbString("line")))]);

  private static PbModule Module(params PbDeclaration[] declarations) => new("M", [], [new PbMeta("$ERROR BOUNDS ON"), .. declarations]);

  /// <summary>The names of the declarations, a <c>$SEGMENT</c> as <c>|</c>.</summary>
  private static string Layout(PbModule module) => string.Join(" ", module.Declarations.Select(declaration => declaration switch {
    PbSegment => "|",
    PbProcedure procedure => procedure.Name,
    PbMeta => "meta",
    PbData => "data",
    _ => declaration.GetType().Name
  }));

  private static int Cost(params PbProcedure[] procedures) => procedures.Sum(PowerBasicCodeSegments.Cost);

  [Test]
  public void ModuleThatFitsOneSegment_IsLeftAsItIs() {
    var module = Module(Printing("A", 3), Printing("B", 3));
    Assert.That(PowerBasicCodeSegments.Place(module), Is.SameAs(module));
  }

  [Test]
  public void LargerModule_GoesIntoFarSegments_PackedInOrder() {
    PbProcedure[] procedures = [Printing("A", 4), Printing("B", 4), Printing("C", 4), Printing("D", 4)];
    var far = Cost(procedures[0], procedures[1]);
    var placed = PowerBasicCodeSegments.Place(Module(procedures), 0, far);
    Assert.That(Layout(placed), Is.EqualTo("meta | A B | C D"));
  }

  [Test]
  public void ProcedureThatHandlesErrors_StaysInTheMainSegment_WithTheOtherDeclarations() {
    var handler = Sub("H", new PbIf([new PbIfBranch(new PbName("x"), [new PbOnError("Trap")])], null));
    var placed = PowerBasicCodeSegments.Place(Module(Printing("A", 2), handler, new PbData(["1"]), Printing("B", 2)), 0, 100_000);
    Assert.That(Layout(placed), Is.EqualTo("meta H data | A B"));
  }

  private static IEnumerable<TestCaseData> Handlers() {
    yield return new TestCaseData(new PbOnError("Trap")).SetName("ON ERROR at the top");
    yield return new TestCaseData(new PbIf([new PbIfBranch(new PbName("x"), [])], [new PbOnError("Trap")])).SetName("ON ERROR in an ELSE");
    yield return new TestCaseData(new PbSelect(new PbName("x"), [new PbCase([new PbCaseClause(new PbInteger(1))], [new PbOnError("Trap")])], null)).SetName("ON ERROR in a CASE");
    yield return new TestCaseData(new PbSelect(new PbName("x"), [], [new PbOnError("Trap")])).SetName("ON ERROR in a CASE ELSE");
    yield return new TestCaseData(new PbDoLoop(null, new PbLoopTest(true, new PbName("x")), [new PbOnError("Trap")])).SetName("ON ERROR in a loop");
  }

  [TestCaseSource(nameof(Handlers))]
  public void ErrorHandler_IsFoundWhereverItStands(PbStatement statement)
    => Assert.That(PowerBasicCodeSegments.HandlesErrors(Sub("H", statement)), Is.True);

  [Test]
  public void ProcedureWithoutAHandler_HandlesNoErrors()
    => Assert.That(PowerBasicCodeSegments.HandlesErrors(Sub("A",
      new PbIf([new PbIfBranch(new PbName("x"), [new PbPrint(new PbName("x"))])], null),
      new PbSelect(new PbName("x"), [], null), new PbDoLoop(null, null, []), new PbResume("Done"))), Is.False);

  [Test]
  public void SingleBudget_MetExactly_KeepsOneSegment_OneMore_Splits() {
    PbProcedure[] procedures = [Printing("A", 3), Printing("B", 3)];
    var total = Cost(procedures);
    var module = Module(procedures);
    Assert.That((Layout(PowerBasicCodeSegments.Place(module, total, total)), Layout(PowerBasicCodeSegments.Place(module, total - 1, total))),
      Is.EqualTo(("meta A B", "meta | A B")));
  }

  [Test]
  public void FarBudget_MetExactly_KeepsTheProceduresTogether_OneUnder_Separates() {
    PbProcedure[] procedures = [Printing("A", 3), Printing("B", 5)];
    var total = Cost(procedures);
    var module = Module(procedures);
    Assert.That((Layout(PowerBasicCodeSegments.Place(module, 0, total)), Layout(PowerBasicCodeSegments.Place(module, 0, total - 1))),
      Is.EqualTo(("meta | A B", "meta | A | B")));
  }

  [Test]
  public void DefaultBudgets_JustUnderAndJustOverOneSegment() {
    // One procedure of PRINT lines just under the single segment's budget, then one line more.
    var line = PowerBasicCodeSegments.Cost(Printing("A", 1)) - PowerBasicCodeSegments.Cost(Printing("A", 0));
    var lines = (PowerBasicCodeSegments.SingleSegmentBudget - PowerBasicCodeSegments.Cost(Printing("A", 0))) / line;
    var under = Module(Printing("A", lines));
    var over = Module(Printing("A", lines - lines / 2), Printing("B", lines / 2 + 1));
    Assert.That((Cost(Printing("A", lines)) <= PowerBasicCodeSegments.SingleSegmentBudget, Layout(PowerBasicCodeSegments.Place(under)), Layout(PowerBasicCodeSegments.Place(over))),
      Is.EqualTo((true, "meta A", "meta | A | B")));
  }

  [Test]
  public void SplitModule_PrintsItsSegmentsBetweenProcedures_AndReadsBackAsItself() {
    var placed = PowerBasicCodeSegments.Place(Module(Printing("A", 1), Printing("B", 1)), 0, Cost(Printing("A", 1)));
    var text = PbPrinter.Print(placed);
    Assert.That((text, PbPrinter.Print(PbSyntaxReader.Module("M", text))), Is.EqualTo((
      "$ERROR BOUNDS ON\n\nDECLARE SUB A()\nDECLARE SUB B()\n\n$SEGMENT\n\nSUB A()\n  PRINT \"line\"\nEND SUB\n\n$SEGMENT\n\nSUB B()\n  PRINT \"line\"\nEND SUB\n", text)));
  }

  [Test]
  public void SameModule_IsAlwaysSplitTheSameWay() {
    var module = Module([.. Enumerable.Range(0, 12).Select(index => Printing("P" + index, 1 + index % 4))]);
    var far = Cost(Printing("A", 5));
    Assert.That(PbPrinter.Print(PowerBasicCodeSegments.Place(module, 0, far)), Is.EqualTo(PbPrinter.Print(PowerBasicCodeSegments.Place(module with { }, 0, far))));
  }

  [Test]
  public void ProcedureLargerThanAFarSegment_IsRefusedByName()
    => Assert.That(() => PowerBasicCodeSegments.Place(Module(Printing("A", 1), Printing("Big", 9)), 0, Cost(Printing("A", 2))),
      Throws.ArgumentException.With.Message.Contains("the procedure 'Big' needs more than one code segment"));

  [Test]
  public void ErrorHandlerLargerThanAFarSegment_StaysInTheMainSegment() {
    var handler = Sub("H", [new PbOnError("Trap"), .. Printing("X", 9).Body]);
    Assert.That(Layout(PowerBasicCodeSegments.Place(Module(handler, Printing("A", 1)), 0, Cost(Printing("A", 2)))), Is.EqualTo("meta H | A"));
  }

  [Test]
  public void Arguments_AreChecked() {
    Assert.That(() => PowerBasicCodeSegments.Place(null!), Throws.ArgumentNullException);
    Assert.That(() => PowerBasicCodeSegments.Place(Module(), -1, 1), Throws.TypeOf<ArgumentOutOfRangeException>());
    Assert.That(() => PowerBasicCodeSegments.Place(Module(), 0, 0), Throws.TypeOf<ArgumentOutOfRangeException>());
    Assert.That(() => PowerBasicCodeSegments.HandlesErrors(null!), Throws.ArgumentNullException);
  }

}
