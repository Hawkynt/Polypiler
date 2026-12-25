using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The natural order of a list or a set (#3291): <c>sorted</c>, <c>sortedDescending</c>, <c>sort</c>,
/// <c>sortDescending</c>, <c>max</c>, <c>min</c>, <c>maxOrNull</c> and <c>minOrNull</c> of numbers, strings,
/// booleans and enum entries. The sorts are the stable insertion sort of <c>sortedBy</c>
/// (<see cref="StableSort"/>) with the elements as their own keys - floating-point numbers by the order of
/// <c>compareTo</c>, -0.0 below 0.0 and NaN above every number, booleans and enum entries as integers. The
/// extremes keep the first of equal elements, as <c>compareValues</c> (<see cref="ValuesCompared"/>) orders
/// them; of floating-point numbers they are those of <c>Math.max</c> and <c>Math.min</c>, NaN where any
/// element is NaN.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Natural order

  /// <summary>The members of the natural order; <see langword="null"/> where the call is none of them.</summary>
  private IrExpr? NaturalOrder(string name, IrExpr receiver, IReadOnlyList<KExpression> arguments, KCall call) {
    var type = receiver.Type;
    if (name is not ("sorted" or "sortedDescending" or "sort" or "sortDescending" or "max" or "min" or "maxOrNull" or "minOrNull") || arguments.Count != 0 || call.Trailing is not null)
      return null;

    if (name is "sort" or "sortDescending" && !type.IsList || !type.IsList && type.Kind != IrTypeKind.Set)
      return null;

    var element = type.Element!;
    if (!element.IsInteger && !element.IsFloat && !element.IsString && element != IrType.Bool && element.EnumType is null)
      throw Refuse(KotlinFrontend.Function, call, $"{name} of a {Spelled(type)} is outside the imported subset: the subset has the natural order of numbers, strings, booleans and enum entries");

    var listType = IrType.List(element);
    var items = name is "sort" or "sortDescending" ? this.Once(receiver, "items") : this.Once(this.Copy(receiver, listType), "items");
    if (name is "max" or "min" or "maxOrNull" or "minOrNull") {
      var orNull = name.EndsWith("OrNull", StringComparison.Ordinal);
      return new IrCall(this.NaturalExtreme(listType, name.StartsWith("max", StringComparison.Ordinal), orNull, call), orNull ? Nullable(element, call) : element, [items]);
    }

    var keys = element.IsInteger && element.EnumType is null || element.IsString ? items : this.Once(new IrCall(this.NaturalKeys(listType), IrType.List(KeyOf(element)), [items]), "keys");
    var sort = new IrCall(this.StableSort(listType, keys.Type, name is "sortedDescending" or "sortDescending"), IrType.Void, [items, keys]);
    if (name is "sort" or "sortDescending")
      return sort;

    this._pending.Add(new IrExprStmt(sort));
    return items;
  }

  /// <summary>The integer that orders an element that is no integer and no string: the bits of <see cref="FloatOrder"/>, a boolean as 0 or 1, an enum entry's ordinal.</summary>
  private static IrType KeyOf(IrType element) => element == IrType.F64 ? IrType.I64 : IrType.I32;

  /// <summary>The list of the keys of a list's elements, in order.</summary>
  private string NaturalKeys(IrType listType) {
    var element = listType.Element!;
    var key = KeyOf(element);
    var order = element.IsFloat ? this.FloatOrder(element) : null;
    return this.Helper($"natural keys {listType}", IrType.List(key), [new IrLocal("items", listType)], parameters => {
      var keys = new IrLocal("keys", IrType.List(key));
      var i = new IrLocal("i", IrType.I32);
      IrExpr item = new IrCollection(IrCollectionOp.ListGet, element, [new IrLocalRef(parameters[0]), new IrLocalRef(i)]);
      IrExpr keyed = element.IsFloat ? new IrCall(order!, key, [item]) : element == IrType.Bool ? new IrConditional(item, new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 0)) : Ordinal(item);
      return [
        new IrDeclare(keys, new IrCollection(IrCollectionOp.ListNew, IrType.List(key), [])),
        new IrDeclare(i, new IrConst(IrType.I32, 0)),
        new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(i), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(parameters[0])])), new IrBlock([
          new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(keys), keyed])),
          new IrAssign(i, new IrBinary(IrBinaryOp.Add, new IrLocalRef(i), new IrConst(IrType.I32, 1)))
        ])),
        new IrReturn(new IrLocalRef(keys))
      ];
    });
  }

  /// <summary>
  /// The greatest or the least element of a list: the first, replaced by each later one that is strictly
  /// greater or less; of floating-point numbers as <c>Math.max</c> and <c>Math.min</c> fold them. An empty list
  /// gives <c>null</c>, or for <c>max</c> and <c>min</c> a <c>NoSuchElementException</c>.
  /// </summary>
  private string NaturalExtreme(IrType listType, bool greatest, bool orNull, KNode at) {
    var element = listType.Element!;
    var result = orNull ? IrType.Optional(element) : element;
    var order = element.IsFloat ? this.FloatOrder(element) : null;
    var compared = element.IsFloat ? null : this.ValuesCompared(element, at);
    var name = $"{(greatest ? "max" : "min")}{(orNull ? "OrNull" : "")} {listType}";
    return this.Helper(name, result, [new IrLocal("items", listType)], parameters => {
      var items = new IrLocalRef(parameters[0]);
      var (best, next, i) = (new IrLocal("best", element), new IrLocal("next", element), new IrLocal("i", IrType.I32));
      IrExpr Count() => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [items]);
      IrExpr At(IrExpr index) => new IrCollection(IrCollectionOp.ListGet, element, [items, index]);
      IrExpr Key(IrLocal value) => new IrCall(order!, KeyOf(element), [new IrLocalRef(value)]);
      IrExpr NaN(IrLocal value) => new IrIntrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, [new IrLocalRef(value)]);
      // NaN orders above every number, so the greatest is the greatest key; the least stays NaN once it is.
      IrExpr replaced = element.IsFloat
        ? greatest
          ? new IrBinary(IrBinaryOp.Greater, Key(next), Key(best))
          : new IrBinary(IrBinaryOp.LogicalAnd, new IrUnary(IrUnaryOp.LogicalNot, NaN(best)), new IrBinary(IrBinaryOp.LogicalOr, NaN(next), new IrBinary(IrBinaryOp.Less, Key(next), Key(best))))
        : new IrBinary(greatest ? IrBinaryOp.Less : IrBinaryOp.Greater, new IrCall(compared!, IrType.I32, [new IrLocalRef(best), new IrLocalRef(next)]), new IrConst(IrType.I32, 0));
      IrStmt empty = orNull
        ? new IrReturn(new IrNone(result))
        : new IrThrow(new IrNew(IrType.Object(IrExceptionClass.KeyNotFoundException), IrExceptionClass.Constructor(IrExceptionClass.KeyNotFoundException, 0), []));
      return [
        new IrIf(new IrBinary(IrBinaryOp.Equal, Count(), new IrConst(IrType.I32, 0)), new IrBlock([empty]), null),
        new IrDeclare(best, At(new IrConst(IrType.I32, 0))),
        new IrDeclare(i, new IrConst(IrType.I32, 1)),
        new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(i), Count()), new IrBlock([
          new IrDeclare(next, At(new IrLocalRef(i))),
          new IrIf(replaced, new IrBlock([new IrAssign(best, new IrLocalRef(next))]), null),
          new IrAssign(i, new IrBinary(IrBinaryOp.Add, new IrLocalRef(i), new IrConst(IrType.I32, 1)))
        ])),
        new IrReturn(orNull ? new IrSome(new IrLocalRef(best)) : new IrLocalRef(best))
      ];
    });
  }

  #endregion

}
