using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The elements that need no test of their index (#4522). The walk is the one that settles the writes to lists; it looks at arrays
/// as well, whose length never changes, and changes nothing. C++ leaves the order of operands open, so that
/// what an access tells holds from the next statement on, and what is known of a value with statements stays in it.
/// </summary>
internal sealed partial class CppListStores {

  /// <summary>Takes the elements; <see langword="null"/> in a walk that settles writes.</summary>
  private CppKnownIndices? _elements;

  /// <summary>Finds the elements of a module whose index is known to be inside.</summary>
  /// <param name="module">The module as it is written: the nodes asked about are the ones in it.</param>
  /// <param name="isComplete">Whether no call is added any more; before that, a library function may still get one.</param>
  public static CppKnownIndices Known(IrModule module, bool isComplete = false) {
    var stores = new CppListStores(module) { _elements = new() };
    stores.SettleCallersFirst(module, isComplete);
    return stores._elements;
  }

  /// <summary>An index as the number it is, without the conversions that keep one below a length, and the number a constant is.</summary>
  private IrExpr? NumberOf(IrExpr index, State state) {
    if (CppLengthTerm.Constant(index) is { } constant)
      return constant >= int.MinValue && constant <= int.MaxValue ? new IrConst(IrType.I32, (long)constant) : null;

    return this.IndexOf(Bare(index), state) is { } made ? Bare(made) : null;
  }

  /// <summary>
  /// A number without its conversions: to a type that holds it, one that traps, or one to at least as many bits and at least 32. The
  /// last one keeps what is from 0 on and below a length, and makes a number that is no index of every other one; a byte
  /// of -1 is the index 255 as one without a sign.
  /// </summary>
  /// <param name="number">The number.</param>
  /// <param name="isExact">Whether it has to be the same number whatever it is.</param>
  private static IrExpr Bare(IrExpr number, bool isExact = false) {
    while (number is IrConvert { Operand: { Type: { IsInteger: true, IsEnum: false } from } operand, Type: { IsEnum: false } to } convert
      && (to.Kind == IrTypeKind.F64 || (to.IsInteger && (convert.Contract == IrConversion.Trap || CppRangeWalk.Covers(to, from) || (!isExact && to.Bits >= int.Max(32, from.Bits))))))
      number = operand;
    return number;
  }

  /// <summary>The array, list, view or text whose length an expression is, <see langword="null"/> for any other one.</summary>
  private Place? MeasuredBy(IrExpr length, State state) => Bare(length) switch {
    IrArrayLength { Array: var array } => this.PlaceOf(array, state),
    IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var list] } => this.PlaceOf(list, state),
    IrIntrinsic { Op: IrIntrinsicOp.ViewLength or IrIntrinsicOp.StrLength, Arguments: [var view] } => this.PlaceOf(view, state),
    _ => null
  };

  /// <summary>The places whose length a number with a sign is not above: a length, one less a constant, the smaller of two numbers, or a variable that was given one of these.</summary>
  private IEnumerable<Place> NotAbove(IrExpr number, State state) {
    if (this.MeasuredBy(number, state) is { } measured)
      return [measured];

    // Any other number may be below zero, which a conversion to one without a sign makes a very large one.
    return Bare(number, isExact: true) switch {
      IrLocalRef { Local: var local } => state.NotAbove.Where(known => known.Number == local).Select(known => known.List),
      IrBinary { Op: IrBinaryOp.Subtract, Type: { IsInteger: false } or { IsSigned: true } } less when CppLengthTerm.Constant(less.Right) is { } constant && constant >= 0 && this.MeasuredBy(less.Left, state) is { } from => [from],
      IrIntrinsic { Op: IrIntrinsicOp.Min, Type: { IsInteger: false } or { IsSigned: true }, Arguments: [var first, var second] } => this.NotAbove(first, state).Concat(this.NotAbove(second, state)),
      _ => []
    };
  }

  /// <summary>Adds the index a comparison shows to be below a length; it is from 0 on as well where the comparison knows no sign.</summary>
  private void LearnIndex(IrExpr condition, bool holds, State state) {
    // A bound that writes the index compared the number before that.
    if (Ordered(condition, holds) is not var (less, than) || !this.ChangesOf(than).IsNone || this.NumberOf(less, state) is not { } index)
      return;

    if (less.Type is not { IsInteger: true, IsSigned: false }) {
      foreach (var place in this.NotAbove(than, state).ToList())
        state.Inside.Add((place, index));
    } else if (this.MeasuredBy(than, state) is { } place) {
      state.Inside.Add((place, index));
      state.Tested.Add((place, index));
    }
  }

  /// <summary>Notes what is known of an index where it is compared with a length, under the length; the comparison itself tells nothing.</summary>
  private void NoteTest(IrExpr index, IrExpr length, State state) {
    var (isInside, isBelow, least) = this.MeasuredBy(length, state) is { } place ? this.KnownOf(place, index, state) : default;
    this._elements!.Add(length, index, isInside, isBelow, least);
  }

  /// <summary>What is known of an index of a place: whether it is from 0 on and below the length, whether it is below it, and the least number of elements.</summary>
  private (bool IsInside, bool IsBelow, int Least) KnownOf(Place place, IrExpr index, State state) {
    var number = this.NumberOf(index, state);
    return (number is not null && (state.Tested.Contains((place, number)) || (number is IrConst { Value: >= 0 } && state.IsInside(place, number))),
      number is not null && (state.IsInside(place, number) || this.IsLess(place, index, state) || (state.Made.TryGetValue(place, out var made) && this.TermOf(index, state) is { } term && state.Below.Contains((term, made)))),
      state.Least.GetValueOrDefault(place));
  }

  /// <summary>Notes what is known of an element where it is read or written, and what the access itself tells.</summary>
  /// <param name="container">The array, the list or the text.</param>
  /// <param name="index">The index.</param>
  /// <param name="isLasting">Whether nothing in the access changes either.</param>
  /// <param name="state">What is known there.</param>
  private void Note(IrExpr container, IrExpr index, bool isLasting, State state) {
    if (this.PlaceOf(container, state) is not { } place) {
      this._elements!.Add(container, index, false, false, 0);
      return;
    }

    var (isInside, isBelow, least) = this.KnownOf(place, index, state);
    this._elements!.Add(container, index, isInside, isBelow, least);
    if (isLasting && this.NumberOf(index, state) is { } number)
      state.Pending.Add((place, number));
  }

  /// <summary>Notes what the check of a number read from bytes tells (#4714): all of its bytes are inside.</summary>
  private void NoteWord(IrIntrinsic load, State state) {
    var bytes = load.Arguments[0] is IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [var list] } ? list : load.Arguments[0];
    if (this.PlaceOf(bytes, state) is not { } place)
      return;

    var (start, from) = Bare(load.Arguments[1]) switch {
      IrBinary { Op: IrBinaryOp.Add, Left: var left, Right: IrConst added } => (left, added.Value),
      var index => (index, 0L)
    };
    for (var offset = 0; offset < load.Type.Size; ++offset) {
      IrExpr index = start is IrConst first ? first with { Value = first.Value + from + offset }
        : from + offset == 0 ? start
        : new IrBinary(IrBinaryOp.Add, start, new IrConst(start.Type, from + offset));
      if (this.NumberOf(index, state) is { } number)
        state.Pending.Add((place, number));
    }
  }

  /// <summary>What the accesses of a statement tell holds from here on.</summary>
  private static void Pass(State state) {
    state.Inside.UnionWith(state.Pending);
    state.Tested.UnionWith(state.Pending);
    state.Pending.Clear();
  }

}
