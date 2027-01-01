using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// <c>System.Collections.ArrayList</c> (#1890): the class of the frontend's own that a script creating
/// one carries (<see cref="ArrayList"/>), whose object <c>CreateObject("System.Collections.ArrayList")</c>
/// makes. Its members are VBScript; <c>For Each</c> over one walks the array its <c>ToArray</c> gives,
/// and <c>TypeName</c> of one is <c>ArrayList</c>.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>The name of the class of the ArrayList a script creates, which the frontend added to the module; <see langword="null"/> where it creates none.</summary>
  public string? ArrayList { get; init; }

  /// <summary>The class of the ArrayList, once the classes are named.</summary>
  private ClassInfo? _arrayList;

  /// <summary>
  /// The statements that put the elements of an object of a class a <c>For Each</c> holder holds into it
  /// as the array a member of the class gives, before the loop walks them - an ArrayList's by its
  /// <c>ToArray</c>; the holder as it is where it holds anything else.
  /// </summary>
  private List<IrStmt> ItemsOf(IrLocal holder, ClassInfo owner, string member) {
    var saved = this._pending;
    this._pending = [];
    try {
      var list = IrType.Object(owner.Type);
      var held = new IrCast(list, new IrVariantValue(new IrLocalRef(holder), IrVariantTag.Object) { IsTested = true });
      var (reached, items) = this.Reached(owner, held, member, Access.Get, [], null, false, 0, null);
      var walk = new List<IrStmt>([.. reached, .. this._pending, new IrAssign(holder, this.Box(items!.Value, 0))]);
      var isObject = new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(new IrLocalRef(holder)), I32((int)IrVariantTag.Object));
      var isList = new IrTypeTest(new IrVariantValue(new IrLocalRef(holder), IrVariantTag.Object) { IsTested = true }, list);
      return [new IrIf(isObject, new IrBlock([new IrIf(isList, new IrBlock(walk), null)]), null)];
    } finally {
      this._pending = saved;
    }
  }

}
