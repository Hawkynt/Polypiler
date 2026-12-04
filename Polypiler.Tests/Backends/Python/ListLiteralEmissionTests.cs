using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Python.PythonIr;

namespace Polypiler.Tests.Backends.Python;

/// <summary>
/// A list literal of the IR, <see cref="IrCollectionOp.ListOf"/> (#1365), in Python (#1794): a
/// <c>list</c> display of its operands in order, the empty one <c>[]</c>, a <c>_PlyList</c> of them
/// where the lists of the module count their changes. Before, the operation fell to the default of the
/// writer, which wrote it as adding to a set.
/// </summary>
[TestFixture]
public sealed class ListLiteralEmissionTests {

  private static readonly IrType Ints = IrType.List(IrType.I32);

  private static IrCollection Of(params long[] values) => new(IrCollectionOp.ListOf, Ints, [.. System.Linq.Enumerable.Select(values, value => (IrExpr)I(value))]);

  [Test]
  public void TheEmptyLiteral_IsTheEmptyList()
    => Assert.That(Emit(Returning(Ints, [], Of())), Does.Contain("return []"));

  [Test]
  public void ALiteralOfOne_IsAListOfOne()
    => Assert.That(Emit(Returning(Ints, [], Of(7))), Does.Contain("return [7]"));

  [Test]
  public void ALiteralOfMany_KeepsTheOrderOfItsOperands()
    => Assert.That(Emit(Returning(Ints, [], Of(1, 2, 3))), Does.Contain("return [1, 2, 3]"));

  /// <summary>A module whose checked loop adds to the list it walks counts the changes of every list, the literal's among them.</summary>
  [Test]
  public void WhereListsCountTheirChanges_TheLiteralIsAVersionedList() {
    var list = L("list", Ints);
    var item = L("item", IrType.I32);
    var grow = new IrFunction("grow", true, IrType.Void, [list], [item], Block(
      new IrForEachCollection(R(list), EnumerationMode.Checked, item, null,
        Block(new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(list), R(item)])))),
      new IrReturn(null)));
    var make = Function("make", Ints, [], new IrReturn(Of(1, 2)));
    Assert.That(Emit(new IrModule("M", [grow, make])), Does.Contain("return _PlyList([1, 2])"));
  }

}
