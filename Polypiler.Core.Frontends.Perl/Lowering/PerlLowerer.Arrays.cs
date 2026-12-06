using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// <c>shift</c>, <c>pop</c>, <c>push</c> and <c>unshift</c> as perl gives them (#1907, perlfunc):
/// <c>shift</c> and <c>pop</c> remove the first or the last element and give it, <c>undef</c> when the
/// array is empty; without an array they take it off <c>@_</c>, the arguments of the sub they stand
/// in. <c>push</c> and <c>unshift</c> add every value of their list, in order, and give the new number
/// of elements.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>
  /// The element <c>shift</c> or <c>pop</c> takes off a list: a scalar of any kind for a list of scalars
  /// of any kind or of strings, which have no optional form, an optional or a reference that may be null
  /// otherwise. A function of the module per list type, so that the list is evaluated once.
  /// </summary>
  private IrExpr Removed(IrExpr list, bool first) {
    var elemType = list.Type.Element!;
    var dynamic = elemType.IsVariant || elemType == IrType.String;
    // An element that is neither has no optional form and is a reference: an array, a list, a map.
    var result = dynamic ? IrType.Variant : IrCollections.Absent(elemType) ?? elemType;
    var name = (first ? "PerlShift_" : "PerlPop_") + new string([.. list.Type.ToString().Select(c => char.IsLetterOrDigit(c) ? c : '_')]);
    return this.CallGenerated(name, () => {
      var (source, element) = (new IrLocal("list", list.Type), new IrLocal("element", elemType));
      var count = new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(source)]);
      var at = first ? (IrExpr)new IrConst(IrType.I32, 0) : new IrBinary(IrBinaryOp.Subtract, count, new IrConst(IrType.I32, 1));
      IrExpr given = dynamic ? this.Boxed(new IrLocalRef(element)) : result.IsOptional ? new IrSome(new IrLocalRef(element)) : new IrLocalRef(element);
      IrExpr none = dynamic ? Undefined() : result.IsOptional ? new IrNone(result) : new IrNull(result);
      return new IrFunction(name, false, result, [source], [element], new IrBlock([
        new IrIf(new IrBinary(IrBinaryOp.Greater, count, new IrConst(IrType.I32, 0)), new IrBlock([
          new IrDeclare(element, new IrCollection(IrCollectionOp.ListGet, elemType, [new IrLocalRef(source), at])),
          new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveAt, IrType.Void, [new IrLocalRef(source), at])),
          new IrReturn(given)
        ]), null),
        new IrReturn(none)
      ]));
    }, list);
  }

  /// <summary>
  /// <c>push @a, LIST</c> or <c>unshift @a, LIST</c>: one value alone added as a statement; any other
  /// list, or one whose new count is wanted, in a function called where it stands, which adds the values
  /// in order - an array among them as its elements - and gives the new count.
  /// </summary>
  private IrExpr Added(IrExpr target, IReadOnlyList<PerlExpr> values, bool front, PerlWant want) {
    var elemType = target.Type.Element!;
    if (want == PerlWant.Void && values is [var only] && !IsArrayItem(only) && !this.IsListCall(only)) {
      var value = this.ToType(this.LiftExpr(only, PerlWant.List), elemType);
      return front
        ? new IrCollection(IrCollectionOp.ListInsert, IrType.Void, [target, new IrConst(IrType.I32, 0), value])
        : new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [target, value]);
    }
    var outerLocals = this._locals.Count;
    try {
      var body = new List<IrStmt>();
      var list = this.TempLocal(target.Type, "_target");
      body.Add(new IrDeclare(list, target));
      var pieces = values.SelectMany(Flattened).SelectMany(this.SourcePieces).ToList();
      // The values are gathered first, as perl evaluates the list before it adds to the array: an array
      // added to itself gives its elements once, and the loop over them never sees the ones it adds.
      var added = this.TempLocal(IrType.List(elemType), "_added");
      body.Add(new IrDeclare(added, new IrCollection(IrCollectionOp.ListNew, added.Type, [])));
      this.Append(added, pieces, body);
      if (front) {
        // In front in their order: inserted from the last.
        var index = this.TempLocal(IrType.I32, "_i");
        body.Add(new IrDeclare(index, new IrBinary(IrBinaryOp.Subtract, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(added)]), new IrConst(IrType.I32, 1))));
        body.Add(new IrWhile(new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(index), new IrConst(IrType.I32, 0)), new([
          new IrExprStmt(new IrCollection(IrCollectionOp.ListInsert, IrType.Void, [new IrLocalRef(list), new IrConst(IrType.I32, 0),
            new IrCollection(IrCollectionOp.ListGet, elemType, [new IrLocalRef(added), new IrLocalRef(index)])])),
          new IrAssign(index, new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(index), new IrConst(IrType.I32, 1)))
        ])));
      } else {
        this.Append(list, [new SpreadPiece(new IrLocalRef(added))], body);
      }
      body.Add(new IrReturn(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(list)])));
      var inner = this._locals.GetRange(outerLocals, this._locals.Count - outerLocals);
      foreach (var local in inner)
        this._innerNames.Add(local.Name);
      return new IrInvoke(IrType.I32, IrLambda.Of([], IrType.I32, inner, new IrBlock(body)), []);
    } finally {
      this._locals.RemoveRange(outerLocals, this._locals.Count - outerLocals);
    }
  }

}
