using System;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// The methods of <c>list</c> that search and edit it in place, as CPython's <c>listobject.c</c> does
/// them: positions clamped as CPython clamps them, elements compared by Python's <c>==</c> from the
/// first on, the length read anew at every step, so that an <c>__eq__</c> that changes the list
/// stops the walk where CPython stops it.
/// </summary>
internal sealed partial class PythonHelpers {

  private const string NotInList = "x not in list";

  private static IrExpr Length(IrExpr list) => Convert(IrType.I64, Count(list));

  private static IrStmt RemoveAt(IrExpr list, IrExpr index) => new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveAt, IrType.Void, [list, index]));

  private static IrStmt SetAt(IrExpr list, IrExpr index, IrExpr value) => new IrExprStmt(new IrCollection(IrCollectionOp.ListSet, IrType.Void, [list, index, value]));

  /// <summary>A position counted from the end where it is negative, then held to 0 at the least: CPython's adjustment of a slice bound, and of the index of <c>insert</c>.</summary>
  private static IrStmt FromEnd(IrLocal position, IrLocal n)
    => If(Less(Ref(position), Int(0)), Assign(position, Plus(Ref(position), Ref(n))), If(Less(Ref(position), Int(0)), Assign(position, Int(0))));

  /// <summary><c>a.insert(i, x)</c>: <c>i</c> from the end where it is negative, held to 0 to <c>len(a)</c>.</summary>
  public IrCall ListInsert(IrExpr list, IrExpr index, IrExpr value, IrType listType)
    => this.Call($"PyListInsert_{Name(listType)}", IrType.Void, [list, index, value], name => {
      var (l, given, v, at, n) = (Local("list", listType), Local("index", IrType.I64), Local("value", listType.Element!), Local("at", IrType.I64), Local("n", IrType.I64));
      return Function(name, IrType.Void, [l, given, v], [at, n],
        new IrDeclare(n, Length(Ref(l))),
        new IrDeclare(at, Ref(given)),
        FromEnd(at, n),
        If(Less(Ref(n), Ref(at)), Assign(at, Ref(n))),
        new IrExprStmt(new IrCollection(IrCollectionOp.ListInsert, IrType.Void, [Ref(l), Convert(IrType.I32, Ref(at)), Ref(v)])));
    });

  /// <summary><c>a.index(x, start, end)</c>: the first position from <c>start</c> and before <c>end</c> whose element is <c>== x</c>; <c>ValueError</c> where there is none.</summary>
  public IrCall ListIndex(IrExpr list, IrExpr value, IrExpr start, IrExpr end, IrType listType, Func<IrExpr, IrExpr, IrExpr> equal)
    => this.Call($"PyListIndex_{Name(listType)}", IrType.I64, [list, value, start, end], name => {
      var (l, v, from, to) = (Local("list", listType), Local("value", listType.Element!), Local("start", IrType.I64), Local("end", IrType.I64));
      var (i, stop, n) = (Local("i", IrType.I64), Local("stop", IrType.I64), Local("n", IrType.I64));
      return Function(name, IrType.I64, [l, v, from, to], [i, stop, n],
        new IrDeclare(n, Length(Ref(l))),
        new IrDeclare(i, Ref(from)),
        new IrDeclare(stop, Ref(to)),
        FromEnd(i, n),
        FromEnd(stop, n),
        new IrWhile(And(Less(Ref(i), Ref(stop)), Less(Ref(i), Length(Ref(l)))), Block(
          If(equal(Ref(v), Get(Ref(l), Convert(IrType.I32, Ref(i)), listType.Element!)), Return(Ref(i))),
          Assign(i, Plus(Ref(i), Int(1))))),
        Raise(IrExceptionClass.ArgumentException, "list.index(x): " + NotInList));
    });

  /// <summary><c>a.count(x)</c>: how many elements are <c>== x</c>.</summary>
  public IrCall ListCount(IrExpr list, IrExpr value, IrType listType, Func<IrExpr, IrExpr, IrExpr> equal)
    => this.Call($"PyListCount_{Name(listType)}", IrType.I64, [list, value], name => {
      var (l, v, i, found) = (Local("list", listType), Local("value", listType.Element!), Local("i", IrType.I32), Local("found", IrType.I64));
      return Function(name, IrType.I64, [l, v], [i, found],
        new IrDeclare(found, Int(0)),
        new IrDeclare(i, Int32(0)),
        Counted(i, Count(Ref(l)), If(equal(Ref(v), Get(Ref(l), Ref(i), listType.Element!)), Assign(found, Plus(Ref(found), Int(1))))),
        Return(Ref(found)));
    });

  /// <summary><c>a.remove(x)</c>: the first element <c>== x</c> taken out; <c>ValueError</c> where there is none.</summary>
  public IrCall ListRemove(IrExpr list, IrExpr value, IrType listType, Func<IrExpr, IrExpr, IrExpr> equal)
    => this.Call($"PyListRemove_{Name(listType)}", IrType.Void, [list, value], name => {
      var (l, v, i) = (Local("list", listType), Local("value", listType.Element!), Local("i", IrType.I32));
      return Function(name, IrType.Void, [l, v], [i],
        new IrDeclare(i, Int32(0)),
        Counted(i, Count(Ref(l)), If(equal(Ref(v), Get(Ref(l), Ref(i), listType.Element!)), RemoveAt(Ref(l), Ref(i)), new IrReturn(null))),
        Raise(IrExceptionClass.ArgumentException, "list.remove(x): " + NotInList));
    });

  /// <summary><c>a.reverse()</c>: the elements swapped from both ends to the middle.</summary>
  public IrCall ListReverse(IrExpr list, IrType listType)
    => this.Call($"PyListReverse_{Name(listType)}", IrType.Void, [list], name => {
      var (l, i, j, held) = (Local("list", listType), Local("i", IrType.I32), Local("j", IrType.I32), Local("held", listType.Element!));
      return Function(name, IrType.Void, [l], [i, j, held],
        new IrDeclare(i, Int32(0)),
        new IrDeclare(j, Binary(IrBinaryOp.Subtract, Count(Ref(l)), Int32(1))),
        new IrWhile(Less(Ref(i), Ref(j)), Block(
          new IrDeclare(held, Get(Ref(l), Ref(i), listType.Element!)),
          SetAt(Ref(l), Ref(i), Get(Ref(l), Ref(j), listType.Element!)),
          SetAt(Ref(l), Ref(j), Ref(held)),
          Assign(i, Plus(Ref(i), Int32(1))),
          Assign(j, Binary(IrBinaryOp.Subtract, Ref(j), Int32(1))))));
    });

  /// <summary><c>a.pop(i)</c>: the element at <c>i</c>, from the end where it is negative, taken out; <c>IndexError</c> for an empty list or a position outside it.</summary>
  public IrCall ListPopAt(IrExpr list, IrExpr index, IrType listType)
    => this.Call($"PyListPopAt_{Name(listType)}", listType.Element!, [list, index], name => {
      var (l, given, at, n, taken) = (Local("list", listType), Local("index", IrType.I64), Local("at", IrType.I64), Local("n", IrType.I64), Local("taken", listType.Element!));
      return Function(name, listType.Element!, [l, given], [at, n, taken],
        new IrDeclare(n, Length(Ref(l))),
        If(Equal(Ref(n), Int(0)), Raise(IrExceptionClass.IndexOutOfRangeException, "pop from empty list")),
        new IrDeclare(at, Ref(given)),
        If(Less(Ref(at), Int(0)), Assign(at, Plus(Ref(at), Ref(n)))),
        If(Or(Less(Ref(at), Int(0)), Not(Less(Ref(at), Ref(n)))), Raise(IrExceptionClass.IndexOutOfRangeException, "pop index out of range")),
        new IrDeclare(taken, Get(Ref(l), Convert(IrType.I32, Ref(at)), listType.Element!)),
        RemoveAt(Ref(l), Convert(IrType.I32, Ref(at))),
        Return(Ref(taken)));
    });

  /// <summary><c>a.sort(…)</c> written back: the list emptied and filled with the elements of the sorted copy.</summary>
  public IrCall ListReplace(IrExpr list, IrExpr items, IrType listType)
    => this.Call($"PyListReplace_{Name(listType)}", IrType.Void, [list, items], name => {
      var (l, sorted, i) = (Local("list", listType), Local("items", listType), Local("i", IrType.I32));
      return Function(name, IrType.Void, [l, sorted], [i],
        new IrExprStmt(new IrCollection(IrCollectionOp.ListClear, IrType.Void, [Ref(l)])),
        new IrDeclare(i, Int32(0)),
        Counted(i, Count(Ref(sorted)), Add(Ref(l), Get(Ref(sorted), Ref(i), listType.Element!))));
    });

}
