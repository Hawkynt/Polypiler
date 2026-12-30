using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Loops over consecutive elements that append them to a list or put them into a new array (#3378, #4492).
  private sealed partial class Writer {

    /// <summary>
    /// A loop from one index up to another whose passes append the element and do nothing else, as the append of
    /// the range: <c>*l = append(*l, a[i:j:len(a)]...)</c>. The third index holds the range inside the length, since
    /// Go slices up to the capacity. The range panics where the loop did, but before its first append, so the list
    /// is one nobody else can reach yet, or the range ends with the array and starts at a constant. Elements behind a
    /// place, <c>a[p+i]</c>, are the range moved by it: <c>a[p:p+n:len(a)]</c>; where a sum leaves the <c>int32</c>, it is negative, which panics as well.
    /// </summary>
    /// <param name="counter">The counter, which nothing reads after the loop.</param>
    /// <param name="first">The value the counter starts with.</param>
    /// <param name="condition">The condition of the loop.</param>
    /// <param name="body">The statements of a pass, without the step.</param>
    /// <param name="step">The step.</param>
    /// <returns>The statement, or <see langword="null"/> for any other loop.</returns>
    private GoStmt? AppendRange(IrLocal counter, IrExpr first, IrExpr condition, IReadOnlyList<IrStmt> body, IrStmt step) {
      if (counter.Type != IrType.I32 || first is not (IrConst { Value: >= 0 } or IrLocalRef) || Limit(counter, condition, step) is not { } limit
        || Appended(body) is not var (target, value) || Element(value) is not var (source, index) || Place(index, counter) is not { } place
        || !IsPath(source) || source == target || this.ElementOf(source) != target.Type.Element || this.MayBeNull(source))
        return null;

      var isMoved = place is not IrConst { Value: 0 };
      var toTheEnd = !isMoved && Measured(limit) == source;
      if (!(limit is IrConst || IsPath(limit) || Measured(limit) is { } other && IsPath(other)) || !(this._private.Contains(body[^1]) || (toTheEnd && first is IrConst)))
        return null;

      if (first is IrConst from && limit is IrConst to && from.Value >= to.Value)
        return null;

      if (Moved(first, place) is not { } start || Moved(limit, place) is not { } end)
        return null;

      var items = this.ItemsOf(source);
      var room = Call(Name("len"), items);
      var low = start is IrConst { Value: 0 } ? null : this.Bound(start);
      var range = toTheEnd ? new GoSliceExpr(items, low, null) : new GoSliceExpr(items, low, this.Bound(end), room);
      var list = this.Expression(target);
      var append = Become(list, Append(Items(list), range, true));
      if (first is IrConst && limit is IrConst)
        return append;

      var test = (first, toTheEnd) switch {
        (IrConst behind, true) => new GoBinary(room, ">", new GoInt(behind.Value)),
        (IrConst, _) => this.Expression(new IrBinary(IrBinaryOp.Greater, limit, first)),
        _ => this.Expression(new IrBinary(IrBinaryOp.Less, first, limit))
      };
      return new GoIf(null, test, new GoBlock([append]), null);
    }

    /// <summary>The same of a loop that goes on from the value a variable has, where nothing reads the variable after the loop.</summary>
    private GoStmt? AppendRange(IrStmt loop) {
      var parts = loop switch {
        IrFor { Step.Statements: [var only] } counted => (counted.Condition, counted.Body.Statements, only),
        IrWhile { Body.Statements: [.., var last] all } repeated => (repeated.Condition, [.. all.Take(all.Count - 1)], last),
        _ => default((IrExpr Condition, IReadOnlyList<IrStmt> Body, IrStmt Step)?)
      };
      return parts is var (condition, body, step) && condition is IrBinary { Left: IrLocalRef { Local: var counter } reference }
        && this.AppendRange(counter, reference, condition, body, step) is { } append && this.EndsWith(loop, counter)
        ? append
        : null;
    }

    /// <summary>
    /// A loop over all elements of an array or a list that stores each at its index in the array the statement in
    /// front made with the length of the source: <c>copy(t, a)</c>.
    /// </summary>
    /// <param name="counter">The counter, which nothing reads after the loop.</param>
    /// <param name="first">The value the counter starts with.</param>
    /// <param name="condition">The condition of the loop.</param>
    /// <param name="body">The statements of a pass, without the step.</param>
    /// <param name="step">The step.</param>
    /// <returns>The statement, or <see langword="null"/> for any other loop.</returns>
    private GoStmt? CopyAll(IrLocal counter, IrExpr first, IrExpr condition, IReadOnlyList<IrStmt> body, IrStmt step) {
      if (this._ahead is not IrDeclare { Local: var made, Initializer: IrNewArray { Length: var length } } || first is not IrConst { Value: 0 }
        || Limit(counter, condition, step) is not { } limit || Measured(limit) is not { } source || !IsPath(source) || Measured(length) != source)
        return null;

      var stored = body switch {
        [IrStore only] => (only.Array, only.Index, only.Value),
        [IrDeclare { Initializer: { } read } held, IrStore { Value: IrLocalRef { Local: var value } } store] when value == held.Local => (store.Array, store.Index, read),
        _ => default((IrExpr Array, IrExpr Index, IrExpr Value)?)
      };
      return stored is var (array, place, element) && array is IrLocalRef { Local: var filled } && filled == made && IsCounter(place, counter)
        && Element(element) is var (from, index) && from == source && IsCounter(index, counter) && this.ElementOf(source) == this.ElementOf(array)
        ? new GoExprStmt(Call(Name("copy"), this.Expression(array), this.ItemsOf(source)))
        : null;
    }

    /// <summary>What a counter that steps by one is tested to be less than; <see langword="null"/> for any other loop.</summary>
    private static IrExpr? Limit(IrLocal counter, IrExpr condition, IrStmt step)
      => IsNext(step, counter) && condition is IrBinary { Op: IrBinaryOp.Less, Left: IrLocalRef { Local: var tested }, Right: var limit } && tested == counter ? limit : null;

    /// <summary>The array or list whose length an expression is.</summary>
    private static IrExpr? Measured(IrExpr length) => Whole(length) switch {
      IrArrayLength { Array: var array } when IsSlice(array.Type) => array,
      IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var list] } => list,
      _ => null
    };

    private static bool IsCounter(IrExpr index, IrLocal counter) => Whole(index) is IrLocalRef { Local: var read } && read == counter;

    /// <summary>
    /// What an index adds to a counter: 0 for the counter itself, or a number a pass neither changes nor panics at;
    /// <see langword="null"/> for any other index. A sum of two <c>int32</c> in an <c>int64</c> is that of an <c>int32</c>:
    /// where they differ it is negative, and outside the array as well.
    /// </summary>
    private static IrExpr? Place(IrExpr index, IrLocal counter) {
      if (IsCounter(index, counter))
        return new IrConst(IrType.I32, 0);

      var (left, right) = index switch {
        IrBinary { Op: IrBinaryOp.Add } sum when sum.Type == IrType.I32 => (sum.Left, sum.Right),
        IrConvert { Operand: IrBinary { Op: IrBinaryOp.Add } sum } when index.Type == IrType.I32 && sum.Type == IrType.I64 => (Narrow(sum.Left), Narrow(sum.Right)),
        _ => default((IrExpr?, IrExpr?))
      };
      if (left is null || right is null)
        return null;

      var place = IsCounter(left, counter) ? right : IsCounter(right, counter) ? left : null;
      return place is not null && IsPlain(place) && !IrTree.Nodes(place).Any(node => node is IrLocalRef { Local: var read } && read == counter) ? place : null;
    }

    /// <summary>The <c>int32</c> an <c>int64</c> holds; <see langword="null"/> where it may hold another number.</summary>
    private static IrExpr? Narrow(IrExpr value) => value switch {
      IrConst { Value: >= int.MinValue and <= int.MaxValue and var literal } => new IrConst(IrType.I32, literal),
      IrConvert { Operand: var operand } when operand.Type == IrType.I32 => operand,
      _ => null
    };

    /// <summary>A bound of a range moved by a place; <see langword="null"/> for a literal Go takes for no index.</summary>
    private static IrExpr? Moved(IrExpr bound, IrExpr place) => (bound, place) switch {
      (_, IrConst { Value: 0 }) => bound,
      (_, IrConst { Value: < 0 }) => null,
      (IrConst { Value: 0 }, _) => place,
      (IrConst from, IrConst by) => from.Value + by.Value <= int.MaxValue ? new IrConst(IrType.I32, from.Value + by.Value) : null,
      (_, IrConst) => new IrBinary(IrBinaryOp.Add, bound, place),
      _ => new IrBinary(IrBinaryOp.Add, place, bound)
    };

    /// <summary>The type of the elements of an array or a list as Go holds them.</summary>
    private IrType? ElementOf(IrExpr source) => source.Type.IsList ? source.Type.Element : this.ArrayType(source).Element;

    /// <summary>The slice of an array or a list.</summary>
    private GoExpr ItemsOf(IrExpr source) => source.Type.IsList ? Items(this.Expression(source)) : this.Expression(source);

    /// <summary>A bound of a range: Go takes any integer, so a length needs no conversion.</summary>
    private GoExpr Bound(IrExpr bound) => bound switch {
      IrConst constant => new GoInt(constant.Value),
      _ when Measured(bound) is { } array => Call(Name("len"), this.ItemsOf(array)),
      _ => this.Expression(bound)
    };

    /// <summary>Whether a variable ends with a loop: nothing of the function reads it elsewhere, and no loop around comes back to it.</summary>
    private bool EndsWith(IrStmt loop, IrLocal counter) {
      int Reads(IrStmt statement) => IrTree.Nodes(statement).Count(node => node is IrLocalRef reference && reference.Local == counter || node is IrLambda lambda && lambda.Captures.Contains(counter));
      var around = IrTreeStatements(this._body).Where(statement => IrTreeStatements(statement).Any(inner => ReferenceEquals(inner, loop))).ToList();
      return around.Count > 0 && Reads(this._body) == Reads(loop) && !around.Any(statement => !ReferenceEquals(statement, loop) && (IsLoop(statement) || statement is IrForEachSequence));
    }

  }

}
