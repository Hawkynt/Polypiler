using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// Arrays of more than one dimension (#1871). One IR array holds the elements, the first index
/// fastest, as Visual Basic lays them out: <c>a(i, j)</c> of a <c>Dim a(2, 3)</c> is the element
/// <c>i + 3 * j</c>. A fixed array's type carries the lengths of its dimensions; a dynamic one carries
/// them in the array, one <c>Variant</c> each before the elements, as its <c>ReDim</c> gave them. An
/// index outside its dimension, or the wrong number of them, is error 9. Such an array is a variable of
/// the procedure or the module: passing it, returning it or assigning it whole is refused.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>The variable of an array of more than one dimension that a name is, if it is one.</summary>
  private (IrLocal? Local, IrGlobal? Global, VbaType Type, IrField? Held)? Multidimensional(VbaExpr expression)
    => expression is VbaName name && this.Lookup(name.Name) is { Type.IsMultidimensional: true } variable ? variable : null;

  /// <summary>The length of the dimension <paramref name="dimension"/>, from 0, of an array.</summary>
  private static IrExpr Extent(IrExpr array, VbaType type, int dimension)
    => type.Extents is { } extents
      ? I32(extents[dimension])
      : new IrVariantValue(new IrArrayLoad(array, I32(dimension)), IrVariantTag.I32) { IsTested = true };

  /// <summary><c>PlyIndexIn(i, n)</c>: the index <c>i</c> where it is below the length <c>n</c> and not negative, error 9 where it is not.</summary>
  private IrExpr IndexIn(IrExpr index, IrExpr length) {
    this._objectHelpers.TryAdd("PlyIndexIn", () => {
      var i = new IrLocal("i", IrType.I32);
      var n = new IrLocal("n", IrType.I32);
      var outside = new IrBinary(IrBinaryOp.LogicalOr, new IrBinary(IrBinaryOp.Less, new IrLocalRef(i), I32(0)), new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(i), new IrLocalRef(n)));
      return new IrFunction("PlyIndexIn", false, IrType.I32, [i, n], [], new IrBlock([
        new IrIf(outside, new IrBlock([Throw(IrExceptionClass.IndexOutOfRangeException)]), null),
        new IrReturn(new IrLocalRef(i))
      ]));
    });
    return new IrCall("PlyIndexIn", IrType.I32, [index, length]);
  }

  /// <summary>The position in the IR array of the element the indices name, each checked against its dimension.</summary>
  private IrExpr Position(IrExpr array, VbaType type, IReadOnlyList<VbaExpr> indices, int line) {
    // The wrong number of indices is "Subscript out of range" where it runs, as in cscript.
    if (indices.Count != type.Dimensions)
      return this.IndexIn(I32(0), I32(0));
    IrExpr? position = null;
    for (var dimension = type.Dimensions - 1; dimension >= 0; --dimension) {
      var index = this.IndexIn(this.Index(indices[dimension], type, line), Extent(array, type, dimension));
      position = position is null ? index : new IrBinary(IrBinaryOp.Add, index, new IrBinary(IrBinaryOp.Multiply, Extent(array, type, dimension), position));
    }

    return type.Header == 0 ? position! : new IrBinary(IrBinaryOp.Add, position!, I32(type.Header));
  }

  /// <summary>An element of an array of more than one dimension, read.</summary>
  private VbaValue MultidimensionalElement(VbaName name, IReadOnlyList<VbaExpr> indices, int line) {
    var variable = this.Lookup(name.Name)!.Value;
    this.RequireAllocated(name);
    var array = this.Read(variable);
    return this.Element(new IrArrayLoad(array, this.Position(array, variable.Type, indices, line)), variable.Type.Element!);
  }

  /// <summary>An element of an array of more than one dimension, written.</summary>
  private IrStmt MultidimensionalStore(VbaName name, IReadOnlyList<VbaExpr> indices, VbaExpr value, int line) {
    var variable = this.Lookup(name.Name)!.Value;
    this.RequireAllocated(name);
    var array = this.Read(variable);
    return new IrStore(array, this.Position(array, variable.Type, indices, line), this.Coerce(this.LetValue(this.Expression(value)), variable.Type.Element!, line));
  }

  /// <summary><c>UBound(a, d)</c> or <c>LBound(a, d)</c> of an array of more than one dimension; a dimension outside it is error 9.</summary>
  private VbaValue MultidimensionalBound(VbaName name, VbaExpr? dimension, bool upper, int line) {
    var variable = this.Lookup(name.Name)!.Value;
    this.RequireAllocated(name);
    var type = variable.Type;
    var array = this.Read(variable);
    IrExpr BoundOf(int index) => upper ? new IrBinary(IrBinaryOp.Add, Extent(array, type, index), I32(type.LowerBound - 1)) : I32(type.LowerBound);
    var outside = this.IndexIn(I32(0), I32(0));
    if (dimension is null)
      return new(BoundOf(0), VbaType.Long);

    var which = this.Temporary(IrType.I32, this.Coerce(this.Expression(dimension), VbaType.Long, line));
    IrExpr chosen = outside;
    for (var index = type.Dimensions - 1; index >= 0; --index)
      chosen = new IrConditional(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(which), I32(index + 1)), BoundOf(index), chosen);
    return new(chosen, VbaType.Long);
  }

  /// <summary>
  /// <c>ReDim</c> of a dynamic array of more than one dimension: a new array of the lengths, which it
  /// holds before its elements. <c>Preserve</c> may change the last dimension only, as Visual Basic's
  /// does (error 9 otherwise), and keeps the elements that fit, which come first in the layout.
  /// </summary>
  private IEnumerable<IrStmt> MultidimensionalReDim(VbaName name, (IrLocal? Local, IrGlobal? Global, VbaType Type, IrField? Held) variable, VbaReDimItem item, bool preserve, int line) {
    var type = variable.Type;
    if (item.Bounds.Count != type.Dimensions)
      throw this.Unsupported(line, $"ReDim of '{name.Name}' to {item.Bounds.Count} dimensions, which has {type.Dimensions}");
    if (item.Bounds.Any(bound => (bound.Lower is { } given ? this.ConstantValue(given, line) : this._optionBase) != type.LowerBound))
      throw this.Unsupported(line, $"ReDim with a lower bound other than the {type.LowerBound} of '{name.Name}'");

    var least = this.Script ? 0 : 1;
    var lengths = new List<IrLocal>();
    foreach (var bound in item.Bounds) {
      var upper = this.Coerce(this.Expression(bound.Upper), VbaType.Long, line);
      var length = this.Temporary(IrType.I32, new IrBinary(IrBinaryOp.AddChecked, new IrBinary(IrBinaryOp.SubtractChecked, upper, I32(type.LowerBound)), I32(1)));
      this._pending.Add(new IrIf(new IrBinary(IrBinaryOp.Less, new IrLocalRef(length), I32(least)), new IrBlock([Throw(IrExceptionClass.IndexOutOfRangeException)]), null));
      lengths.Add(length);
    }

    var count = lengths.Skip(1).Aggregate((IrExpr)new IrLocalRef(lengths[0]), (product, length) => new IrBinary(IrBinaryOp.MultiplyChecked, product, new IrLocalRef(length)));
    var total = this.Temporary(IrType.I32, count);
    var fresh = this.Temporary(type.Ir, NewArray(type, new IrBinary(IrBinaryOp.AddChecked, new IrLocalRef(total), I32(type.Header))));
    var statements = new List<IrStmt>();
    for (var index = 0; index < lengths.Count; ++index)
      statements.Add(new IrStore(new IrLocalRef(fresh), I32(index), new IrVariantOf(IrVariantTag.I32, new IrLocalRef(lengths[index]))));

    if (preserve) {
      // An array the ReDim keeps has the lengths of its dimensions but the last; one never sized has none to keep.
      var old = this.Read(variable);
      var sized = new IrBinary(IrBinaryOp.GreaterOrEqual, new IrArrayLength(old), I32(type.Header));
      var kept = new List<IrStmt>();
      for (var index = 0; index < lengths.Count - 1; ++index)
        kept.Add(new IrIf(new IrBinary(IrBinaryOp.NotEqual, Extent(old, type, index), new IrLocalRef(lengths[index])), new IrBlock([Throw(IrExceptionClass.IndexOutOfRangeException)]), null));
      var held = new IrBinary(IrBinaryOp.Subtract, new IrArrayLength(old), I32(type.Header));
      var fits = new IrConditional(new IrBinary(IrBinaryOp.Less, held, new IrLocalRef(total)), held, new IrLocalRef(total));
      kept.Add(new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [old, I32(type.Header), new IrLocalRef(fresh), I32(type.Header), fits])));
      statements.Add(new IrIf(sized, new IrBlock(kept), null));
    }

    statements.Add(this.Write(variable, new IrLocalRef(fresh)));
    statements.AddRange(this.Allocated(name.Name, true));
    return statements;
  }

}
