using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Indexes as Go takes them (#3461): of any integer type, with a panic for every value outside the slice. An array of
  // the IR has at most 2147483647 elements, so a number outside an i32 is outside every one of them.
  private sealed partial class Writer {

    /// <summary>
    /// The functions of a module with every integer that is made an <c>f64</c> and checked back to be one of at most 32
    /// bits left the integer it is (#3507). A double holds each value of such a type, and rounding brings none from
    /// outside in, so the check answers the same.
    /// </summary>
    private static IReadOnlyList<IrFunction> WithoutFloats(IrModule module)
      => LibraryLegalization.Lower(module with { Globals = [] }, () => module, (expression, _) => expression is IrConvert {
        Contract: IrConversion.Trap, Type: { IsInteger: true, IsBigInt: false, Bits: <= 32 },
        Operand: IrConvert { Type.Kind: IrTypeKind.F64, Operand: { Type: { IsInteger: true, IsBigInt: false } } number }
      } conversion ? conversion with { Operand = number } : null).Functions;

    /// <summary>
    /// The checked conversions of the function being written that are an index and nothing else: Go's own test of the
    /// index is the check, and no program can tell which of the two panicked.
    /// </summary>
    private readonly HashSet<IrExpr> _indexes = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The remainders of integers written for those of doubles in such an index (#4168), by the conversion and by themselves. By 0,
    /// where the conversion of the NaN panics, Go's operator does.
    /// </summary>
    private readonly Dictionary<IrExpr, IrBinary> _remainders = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Finds the conversions Go's index makes unnecessary: none in a module that asks for a class of the library, which
    /// tells an overflow from an index outside. Go tests the index of an element it writes behind the value, so there the
    /// value must do nothing the check would have kept from running.
    /// </summary>
    private void FindIndexes(IrBlock body) {
      if (this._asksForClasses)
        return;

      // How often a conversion stands anywhere else than in the place of an index.
      var others = new Dictionary<IrExpr, int>(ReferenceEqualityComparer.Instance);
      var reads = new List<IrExpr>();
      var writes = new List<(IrExpr Index, IrExpr Value)>();
      void Count(IrExpr index, int uses) => others[index] = others.GetValueOrDefault(index) + uses;
      void Write(IrExpr index, IrExpr value) {
        Count(index, -1);
        writes.Add((index, value));
      }

      foreach (var node in IrTree.Nodes(body)) {
        if (IsChecked(node))
          Count(node, 1);

        switch (node) {
          case IrRef { Place: var place }:
            Bound(place);
            break;
          case IrCollection { Op: IrCollectionOp.ListSet, Arguments: [_, var index, var value] }:
            Write(index, value);
            break;
          case IrIntrinsic { Op: IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig, Arguments: [{ Type.IsView: false }, var index, var value] }:
            Write(index, value);
            break;
          case var _ when IndexRead(node) is { } index:
            Count(index, -1);
            reads.Add(index);
            break;
        }
      }

      foreach (var statement in StatementsWithLambdas(body))
        if (statement is IrStore store)
          Write(store.Index, store.Value);
        else if (statement is IrFieldStore field)
          Bound(field.Target);

      bool IsChecked(IrExpr node) {
        if (IsCheckedInteger(node))
          return true;
        if (!this.NarrowsRemainders || node is not IrConvert { Contract: IrConversion.Trap, Type.Kind: IrTypeKind.I32, Operand: var converted } || GoIntegerRemainders.Of(converted) is not { } remainder)
          return false;

        if (this._remainders.TryAdd(node, remainder))
          this._remainders.Add(remainder, remainder);
        return true;
      }

      bool IsIndex(IrExpr index) => others.GetValueOrDefault(index) == 0 && IsChecked(index);
      this._indexes.UnionWith(reads.Where(IsIndex));
      foreach (var (index, value) in writes)
        if (IsIndex(index) && !new Doing(IrEffects.None with { MayTrap = true }, true).Hides(this.DoingOf(value, withLists: true)))
          this._indexes.Add(index);

      // The element a reference is bound to, or a field is written of: what stands behind it may run before Go tests the index.
      void Bound(IrExpr place) {
        while (place is IrFieldLoad { Target: var holder })
          place = holder;

        if (IndexRead(place) is { } index)
          Count(index, 1);
      }
    }

    /// <summary>The index of an element or a word an expression reads; <see langword="null"/> for any other expression.</summary>
    private static IrExpr? IndexRead(IrExpr expression) => expression switch {
      IrArrayLoad load => load.Index,
      IrCollection { Op: IrCollectionOp.ListGet, Arguments: [_, var index] } => index,
      IrIntrinsic { Op: IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig, Arguments: [{ Type.IsView: false }, var index] } => index,
      _ => null
    };

    /// <summary>Whether an expression converts an integer to an <c>i32</c> and traps where it is none; a constant is folded, and Go refuses one that is no index.</summary>
    private static bool IsCheckedInteger(IrExpr expression)
      => expression is IrConvert { Contract: IrConversion.Trap, Operand: { Type: { IsInteger: true, IsBigInt: false } } number } conversion && conversion.Type == IrType.I32 && !IsConstant(number);

    /// <summary>
    /// An index as Go takes it: one the IR checks to be an <c>i32</c> (<see cref="FindIndexes"/>), or a 64-bit or unsigned
    /// one it clamps into 32 bits - so that a value outside them is out of range rather than wrapped into it - is Go's
    /// index as it is. One the ranges show to be an <c>i32</c> (#3920) is computed on 32 bits where that takes no
    /// conversion, <c>a[i+12]</c> for <c>a[int64(i)+12]</c>.
    /// </summary>
    private IrExpr Unclamped(IrExpr index) => index switch {
      IrConvert conversion when this._fitting.ContainsKey(index) && this.Fewest(conversion with { Contract = IrConversion.Wrap }) is var narrow && Conversions(narrow) == 0 => narrow,
      IrConvert conversion when this._indexes.Contains(index) => this._remainders.TryGetValue(index, out var remainder) ? remainder : conversion.Operand,
      IrConvert { Type.Kind: IrTypeKind.I32, Contract: IrConversion.Wrap, Operand: IrIntrinsic { Op: IrIntrinsicOp.Clamp, Arguments: [var value, IrConst { Value: -1 }, IrConst { Value: int.MaxValue }] } } => value,
      IrConvert { Type.Kind: IrTypeKind.I32, Contract: IrConversion.Wrap, Operand: IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [var value, IrConst { Value: int.MaxValue }] } } when !value.Type.IsSigned => value,
      _ => index
    };

    /// <summary>
    /// The element of a slice at an index. A length in it is Go's <c>int</c>, <c>a[len(a)-1]</c>: a sum or difference with
    /// a literal that leaves an <c>int</c> of 32 bits is outside the slice there as well. A negative constant, which Go
    /// refuses as an index, is a variable.
    /// </summary>
    private GoIndex ElementAt(GoExpr items, GoExpr index) => new(items, index switch {
      GoUnary { Op: "-", Operand: GoInt } => this.Hoist(index, IrType.I32),
      GoBinary { Op: "+" or "-" } sum when Literal(sum.Right) is not null => sum with { Left = Length(sum.Left) },
      _ => Length(index)
    });

  }

}
