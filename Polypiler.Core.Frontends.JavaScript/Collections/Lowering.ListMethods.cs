using System.Collections.Generic;
using Acornima.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// <c>reverse</c>, <c>shift</c> and <c>splice</c> of a list as values (#2488), and <c>pop</c> of a list of references (#2633): each a function of the module per list type, which
/// changes the list in place as ECMA-262 §23.1.3 does and yields what JavaScript yields - the list itself, the first element or
/// <c>undefined</c>, the list of the removed elements.
/// </summary>
internal sealed partial class Lowering {

  private readonly Dictionary<IrType, string> _reverses = [];
  private readonly Dictionary<IrType, string> _shifts = [];
  private readonly Dictionary<IrType, string> _splices = [];
  private readonly Dictionary<IrType, string> _pops = [];

  /// <summary><c>reverse()</c> of a list (§23.1.3.26): the elements swapped in place from both ends inwards; the list is the value.</summary>
  private IrCall Reversed(IrType list, IrExpr source) {
    if (!this._reverses.TryGetValue(list, out var name)) {
      name = this._reverses[list] = $"$reverse{this._reverses.Count}";
      var (items, low, high, held) = (new IrLocal("l", list), new IrLocal("i", IrType.I32), new IrLocal("j", IrType.I32), new IrLocal("t", list.Element!));
      this.Callbacks.Add(new IrFunction(name, false, list, [items], [low, high, held], new IrBlock([
        new IrDeclare(low, I32(0)),
        new IrDeclare(high, new IrBinary(IrBinaryOp.Subtract, ListOp(IrCollectionOp.ListCount, list, new IrLocalRef(items)), I32(1))),
        new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(low), new IrLocalRef(high)), new IrBlock([
          new IrDeclare(held, ListOp(IrCollectionOp.ListGet, list, new IrLocalRef(items), new IrLocalRef(low))),
          new IrExprStmt(ListOp(IrCollectionOp.ListSet, list, new IrLocalRef(items), new IrLocalRef(low), ListOp(IrCollectionOp.ListGet, list, new IrLocalRef(items), new IrLocalRef(high)))),
          new IrExprStmt(ListOp(IrCollectionOp.ListSet, list, new IrLocalRef(items), new IrLocalRef(high), new IrLocalRef(held))),
          new IrAssign(low, new IrBinary(IrBinaryOp.Add, new IrLocalRef(low), I32(1))),
          new IrAssign(high, new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(high), I32(1)))
        ])),
        new IrReturn(new IrLocalRef(items))
      ])));
    }

    return new IrCall(name, list, [source]);
  }

  /// <summary>
  /// <c>shift()</c> of a list (§23.1.3.27): <c>undefined</c> for an empty list, else the first element, which leaves the list. The
  /// value is of the type <see cref="IrCollectionOp.ListRemoveLast"/> gives <c>pop</c>; a list of a type without one is refused.
  /// </summary>
  private IrCall Shifted(CallExpression call, IrType list, IrExpr source) {
    var element = list.Element!;
    if (IrCollections.Absent(element) is not { } result)
      throw this.Unsupported(call, $"the value of shift of a list of {Inference.JsType.Spell(element)}");

    if (!this._shifts.TryGetValue(list, out var name)) {
      name = this._shifts[list] = $"$shift{this._shifts.Count}";
      var (items, first) = (new IrLocal("l", list), new IrLocal("v", element));
      IrExpr absent = result.IsOptional ? None(result, true) : new IrNull(result);
      IrExpr present = result.IsOptional ? new IrSome(new IrLocalRef(first), result.Missing) : new IrLocalRef(first);
      this.Callbacks.Add(new IrFunction(name, false, result, [items], [first], new IrBlock([
        new IrIf(new IrBinary(IrBinaryOp.Equal, ListOp(IrCollectionOp.ListCount, list, new IrLocalRef(items)), I32(0)), new IrBlock([new IrReturn(absent)]), null),
        new IrDeclare(first, ListOp(IrCollectionOp.ListGet, list, new IrLocalRef(items), I32(0))),
        new IrExprStmt(ListOp(IrCollectionOp.ListRemoveAt, list, new IrLocalRef(items), I32(0))),
        new IrReturn(present)
      ])));
    }

    return new IrCall(name, result, [source]);
  }

  /// <summary>
  /// <c>pop()</c> of a list of arrays, lists or strings (§23.1.3.22): <c>undefined</c> for an empty list - null, which the element's
  /// type holds - else the last element, which leaves the list (#2633). A list of numbers or objects pops as <see cref="IrCollectionOp.ListRemoveLast"/>.
  /// </summary>
  private IrCall Popped(IrType list, IrExpr source) {
    var element = list.Element!;
    if (!this._pops.TryGetValue(list, out var name)) {
      name = this._pops[list] = $"$pop{this._pops.Count}";
      var (items, last, at) = (new IrLocal("l", list), new IrLocal("v", element), new IrLocal("i", IrType.I32));
      this.Callbacks.Add(new IrFunction(name, false, element, [items], [at, last], new IrBlock([
        new IrDeclare(at, new IrBinary(IrBinaryOp.Subtract, ListOp(IrCollectionOp.ListCount, list, new IrLocalRef(items)), I32(1))),
        new IrIf(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), I32(0)), new IrBlock([new IrReturn(new IrNull(element))]), null),
        new IrDeclare(last, ListOp(IrCollectionOp.ListGet, list, new IrLocalRef(items), new IrLocalRef(at))),
        new IrExprStmt(ListOp(IrCollectionOp.ListRemoveAt, list, new IrLocalRef(items), new IrLocalRef(at))),
        new IrReturn(new IrLocalRef(last))
      ])));
    }

    return new IrCall(name, element, [source]);
  }

  /// <summary>
  /// <c>splice(start)</c> and <c>splice(start, count)</c> of a list (§23.1.3.31): the start clamped as <c>slice</c> clamps it, the
  /// count between 0 and the elements after the start - all of them where it is missing; the elements removed, in order, are a new
  /// list, which is the value.
  /// </summary>
  private IrCall Spliced(CallExpression call, IrType list, IrExpr source) {
    if (!this._splices.TryGetValue(list, out var name)) {
      name = this._splices[list] = $"$splice{this._splices.Count}";
      var (items, start, wanted) = (new IrLocal("l", list), new IrLocal("s", IrType.I32), new IrLocal("c", IrType.I32));
      var (count, at, taken, removed) = (new IrLocal("n", IrType.I32), new IrLocal("i", IrType.I32), new IrLocal("k", IrType.I32), new IrLocal("r", list));
      IrExpr Ref(IrLocal local) => new IrLocalRef(local);
      // A start below 0 is counted from the end, never below 0, any other is at most the length; the sum is taken in int64.
      var clamped = new IrConditional(new IrBinary(IrBinaryOp.Less, Ref(start), I32(0)),
        new IrConvert(IrType.I32, Str(IrIntrinsicOp.Max, IrType.I64, new IrBinary(IrBinaryOp.Add, new IrConvert(IrType.I64, Ref(count), IrConversion.Wrap), new IrConvert(IrType.I64, Ref(start), IrConversion.Wrap)), new IrConst(IrType.I64, 0)), IrConversion.Wrap),
        Min(Ref(start), Ref(count)));
      this.Callbacks.Add(new IrFunction(name, false, list, [items, start, wanted], [count, at, taken, removed], new IrBlock([
        new IrDeclare(count, ListOp(IrCollectionOp.ListCount, list, Ref(items))),
        new IrDeclare(at, clamped),
        new IrDeclare(taken, Min(Max(Ref(wanted), I32(0)), new IrBinary(IrBinaryOp.Subtract, Ref(count), Ref(at)))),
        new IrDeclare(removed, ListOp(IrCollectionOp.ListNew, list)),
        new IrWhile(new IrBinary(IrBinaryOp.Greater, Ref(taken), I32(0)), new IrBlock([
          new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, Ref(removed), ListOp(IrCollectionOp.ListGet, list, Ref(items), Ref(at)))),
          new IrExprStmt(ListOp(IrCollectionOp.ListRemoveAt, list, Ref(items), Ref(at))),
          new IrAssign(taken, new IrBinary(IrBinaryOp.Subtract, Ref(taken), I32(1)))
        ])),
        new IrReturn(Ref(removed))
      ])));
    }

    return new IrCall(name, list, [source, this.SlicePosition(call, 0, 0), this.SlicePosition(call, 1, int.MaxValue)]);
  }

  private readonly Dictionary<IrType, string> _splicesIn = [];

  /// <summary>
  /// The function of the module per list type that a <c>splice</c> with values to insert calls (ECMA-262 §23.1.3.31): the start
  /// clamped as <see cref="Spliced"/> clamps it, at most the count of the elements from there removed, and the values of the array
  /// inserted there in order.
  /// </summary>
  private string SplicedIn(IrType list) {
    if (this._splicesIn.TryGetValue(list, out var name))
      return name;

    name = this._splicesIn[list] = $"$spliceIn{this._splicesIn.Count}";
    var (items, start, wanted, values) = (new IrLocal("l", list), new IrLocal("s", IrType.I32), new IrLocal("c", IrType.I32), new IrLocal("v", IrType.Array(list.Element!)));
    var (count, at, taken, next) = (new IrLocal("n", IrType.I32), new IrLocal("i", IrType.I32), new IrLocal("k", IrType.I32), new IrLocal("j", IrType.I32));
    IrExpr Ref(IrLocal local) => new IrLocalRef(local);
    var clamped = new IrConditional(new IrBinary(IrBinaryOp.Less, Ref(start), I32(0)),
      new IrConvert(IrType.I32, Str(IrIntrinsicOp.Max, IrType.I64, new IrBinary(IrBinaryOp.Add, new IrConvert(IrType.I64, Ref(count), IrConversion.Wrap), new IrConvert(IrType.I64, Ref(start), IrConversion.Wrap)), new IrConst(IrType.I64, 0)), IrConversion.Wrap),
      Min(Ref(start), Ref(count)));
    this.Callbacks.Add(new IrFunction(name, false, IrType.Void, [items, start, wanted, values], [count, at, taken, next], new IrBlock([
      new IrDeclare(count, ListOp(IrCollectionOp.ListCount, list, Ref(items))),
      new IrDeclare(at, clamped),
      new IrDeclare(taken, Min(Max(Ref(wanted), I32(0)), new IrBinary(IrBinaryOp.Subtract, Ref(count), Ref(at)))),
      new IrWhile(new IrBinary(IrBinaryOp.Greater, Ref(taken), I32(0)), new IrBlock([
        new IrExprStmt(ListOp(IrCollectionOp.ListRemoveAt, list, Ref(items), Ref(at))),
        new IrAssign(taken, new IrBinary(IrBinaryOp.Subtract, Ref(taken), I32(1)))
      ])),
      new IrDeclare(next, I32(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, Ref(next), new IrArrayLength(Ref(values))), new IrBlock([
        new IrExprStmt(ListOp(IrCollectionOp.ListInsert, list, Ref(items), new IrBinary(IrBinaryOp.Add, Ref(at), Ref(next)), new IrArrayLoad(Ref(values), Ref(next)))),
        new IrAssign(next, new IrBinary(IrBinaryOp.Add, Ref(next), I32(1)))
      ]))
    ])));
    return name;
  }

}
