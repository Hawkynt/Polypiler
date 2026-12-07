using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Tests.Optional;

/// <summary>
/// The library legalization rebuilds the nodes around a replaced expression: an optional of several
/// missing values keeps its set there (#2029) - the value it makes, and which missing value a test asks for.
/// </summary>
[TestFixture]
public sealed class MissingSetLegalizationTests {

  [Test]
  public void TheSetOfASomeAndATest_SurviveTheLegalization() {
    var set = IrType.Optional(IrType.I64, IrMissing.Undefined | IrMissing.Empty);
    var x = new IrLocal("x", set);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [], [x], new IrBlock([
      new IrDeclare(x, new IrSome(new IrBinary(IrBinaryOp.Add, new IrConst(IrType.I64, 7), new IrConst(IrType.I64, 1)), set.Missing)),
      new IrReturn(new IrIsNone(new IrLocalRef(x)) { Missing = IrMissing.Empty })]))]);
    // A rewrite that replaces the 7, so that every node around it is rebuilt.
    IrExpr? Seven(IrExpr expression, LibraryCalls calls) => expression is IrConst { Value: 7L } ? new IrConst(IrType.I64, 6) : null;
    var legalized = LibraryLegalization.Lower(module, () => new IrModule("L", []), Seven);
    Assert.That(IrVerifier.Verify(legalized), Is.Empty);
    var nodes = IrTree.Nodes(legalized.Functions.Single().Body).ToList();
    Assert.That(nodes.OfType<IrSome>().Single().Missing, Is.EqualTo(set.Missing));
    Assert.That(nodes.OfType<IrIsNone>().Single().Missing, Is.EqualTo(IrMissing.Empty));
    Assert.That(nodes.OfType<IrConst>().Select(constant => constant.Value), Does.Contain(6L));
  }

}
