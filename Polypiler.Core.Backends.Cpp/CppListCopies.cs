using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>A function that slices its first parameter.</summary>
/// <param name="Function">The function.</param>
/// <param name="Declared">What its variables are declared with.</param>
/// <param name="First">The position of the first element.</param>
/// <param name="Last">The position behind the last one.</param>
internal sealed record CppSlice(IrFunction Function, IReadOnlyDictionary<IrLocal, IrExpr> Declared, IrExpr First, IrExpr Last) {

  /// <summary>The function that gives a view of the elements in place of a list of them (#4592).</summary>
  /// <param name="name">Its name.</param>
  public IrFunction Viewing(string name) {
    var list = this.Function.Parameters[0];
    var view = list with { Type = IrType.ReadOnlySpan(list.Type.Element!) };
    var measured = new Measured(list, view);
    // The position the loop starts at has a name: its counter.
    var start = this.Declared.FirstOrDefault(declared => ReferenceEquals(declared.Value, this.First)).Key;
    var (first, last, zero) = (start is null ? measured.In(this.First) : new IrLocalRef(start), measured.In(this.Last), new IrConst(IrType.I32, 0));
    var length = new IrIntrinsic(IrIntrinsicOp.Max, IrType.I32, [new IrBinary(IrBinaryOp.Subtract, last, first), zero]);
    var statements = new List<IrStmt> { new IrReturn(new IrIntrinsic(IrIntrinsicOp.Slice, view.Type, [new IrLocalRef(view), first, length])) };
    // Only what the positions are computed from, in its order.
    foreach (var declare in this.Function.Body.Statements.OfType<IrDeclare>().Reverse())
      if (statements.SelectMany(IrTree.Nodes).Any(node => node is IrLocalRef { Local: var named } && named == declare.Local))
        statements.Insert(0, declare with { Initializer = measured.In(declare.Initializer!) });
    return this.Function with {
      Name = name,
      ReturnType = view.Type,
      Parameters = [view, .. this.Function.Parameters.Skip(1)],
      Locals = [.. statements.OfType<IrDeclare>().Select(declare => declare.Local)],
      Body = new(statements)
    };
  }

  /// <summary>Puts the length of the view where the one of the list stands.</summary>
  private sealed class Measured(IrLocal list, IrLocal view) : CppMapper {

    public IrExpr In(IrExpr value) => this.Value(value);

    protected override IrExpr Value(IrExpr expression) => CppListCopies.IsLengthOf(expression, list) ? new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [new IrLocalRef(view)]) : this.Inside(expression);

  }

}

/// <summary>
/// Slices that take a whole list (#4401), a part of O0010. The frontends write <c>list.slice()</c> as a call of the function they
/// have for any slice, which clamps two positions and appends what is between them to a new list. Where the arguments of a call make
/// that every element, it is a new list of the elements here, for which C++ has a constructor.
/// </summary>
internal sealed class CppListCopies : CppMapper {

  /// <summary>What a position is for every length of the list.</summary>
  private enum Position {
    Unknown,
    Start,
    Beyond,
    End
  }

  private readonly Dictionary<string, CppSlice> _slices;

  private bool _isChanged;

  private CppListCopies(Dictionary<string, CppSlice> slices) => this._slices = slices;

  /// <summary>The module with the slices of whole lists as copies.</summary>
  /// <param name="module">The legalized module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    var slices = module.Functions.Select(SliceOf).OfType<CppSlice>().ToDictionary(slice => slice.Function.Name, StringComparer.Ordinal);
    if (slices.Count == 0)
      return module;

    var copies = new CppListCopies(slices);
    var functions = module.Functions.Select(function => slices.ContainsKey(function.Name) ? function : function with { Body = copies.Block(function.Body) }).ToList();
    return copies._isChanged ? CppOperatorCalls.WithoutEmptied(module, module with { Functions = functions }) : module;
  }

  protected override IrExpr Value(IrExpr expression) {
    var inside = this.Inside(expression);
    if (inside is not IrCall { Function: var name, Arguments: [var list, ..] arguments } || !this._slices.TryGetValue(name, out var slice)
        || PositionOf(slice, slice.First, arguments) != Position.Start || PositionOf(slice, slice.Last, arguments) != Position.End)
      return inside;

    this._isChanged = true;
    var array = new IrCollection(IrCollectionOp.ListCopyToArray, IrType.Array(list.Type.Element!), [list]);
    return new IrCollection(IrCollectionOp.ListFromArray, list.Type, [array]) { Origins = expression.Origins };
  }

  /// <summary>
  /// The slice a function is: declarations of the length, of a new list and of two positions, a loop that appends the elements
  /// between them, the return of the list; <see langword="null"/> for any other function.
  /// </summary>
  /// <param name="function">The function.</param>
  public static CppSlice? SliceOf(IrFunction function) {
    if (function is not { IsPublic: false, IsAsync: false, ReturnType.IsList: true, Parameters: [var list, ..], Body.Statements: [_, .., var loop, IrReturn { Value: IrLocalRef { Local: var given } }] statements }
        || list.Type != function.ReturnType || function.Parameters.Any(parameter => parameter.IsReference) || CppCounters.CounterOf(loop) is not { } at || CppCounters.LoopOf(loop, at) is not { } counted)
      return null;

    var declared = new Dictionary<IrLocal, IrExpr>();
    foreach (var statement in statements.SkipLast(2))
      if (statement is not IrDeclare { Local: var local, Initializer: { } value } || !declared.TryAdd(local, value))
        return null;

    return declared.TryGetValue(at, out var first) && declared.TryGetValue(given, out var made) && IsNew(made) && declared.Values.All(value => ReferenceEquals(value, made) || IsPure(value, list))
      && CppAppends.Of(at, first, counted) is { List: IrLocalRef { Local: var grown }, Source: IrLocalRef { Local: var read }, From: var from, End: var last } && grown == given && read == list
      ? new(function, declared, from ?? new IrConst(IrType.I32, 0), last) : null;
  }

  private static bool IsNew(IrExpr value) => value is IrCollection { Op: IrCollectionOp.ListNew, Arguments.Count: 0 };

  /// <summary>Whether a value is computed from variables, constants and the length of the list alone, so that nothing is lost with it.</summary>
  private static bool IsPure(IrExpr value, IrLocal list) => IrTree.Nodes(value).All(node => node is IrLocalRef or IrConst or IrConditional or IrConvert { Contract: IrConversion.Wrap }
    or IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max } or IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Less }
    || IsLengthOf(node, list));

  /// <summary>Whether a node is the length of a list.</summary>
  /// <param name="node">The node.</param>
  /// <param name="list">The list.</param>
  public static bool IsLengthOf(IrExpr node, IrLocal list) => node is IrCollection { Op: IrCollectionOp.ListCount, Arguments: [IrLocalRef { Local: var measured }] } && measured == list;

  /// <summary>What a position is with the arguments of a call. Every one that is known is at least 0.</summary>
  private static Position PositionOf(CppSlice slice, IrExpr position, IReadOnlyList<IrExpr> arguments) {
    switch (position) {
      case IrConst { Type.IsInteger: true, Value: 0 }:
        return Position.Start;
      case IrConst { Type.IsInteger: true, Value: int.MaxValue }:
        return Position.Beyond;
      case IrLocalRef { Local: var local }:
        // An argument names variables of the caller: only a constant is taken from there.
        var index = slice.Function.Parameters.TakeWhile(parameter => parameter != local).Count();
        return index < arguments.Count ? arguments[index] is IrConst given ? PositionOf(slice, given, arguments) : Position.Unknown
          : slice.Declared.TryGetValue(local, out var value) ? PositionOf(slice, value, arguments) : Position.Unknown;
      case IrCollection when IsLengthOf(position, slice.Function.Parameters[0]):
        return Position.End;
      // A slice between positions of 64 bits clamps them before it takes them for 32.
      case IrConvert { Type.IsInteger: true, Operand.Type.IsInteger: true } converted:
        return PositionOf(slice, converted.Operand, arguments);
      case IrConditional { Condition: IrBinary { Op: IrBinaryOp.Less, Left: var tested, Right: IrConst { Value: 0 } }, WhenFalse: var otherwise } when PositionOf(slice, tested, arguments) != Position.Unknown:
        return PositionOf(slice, otherwise, arguments);
      case IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [var left, var right] }:
        var (one, other) = (PositionOf(slice, left, arguments), PositionOf(slice, right, arguments));
        return one == Position.Unknown || other == Position.Unknown ? Position.Unknown
          : one == Position.Start || other == Position.Start ? Position.Start
          : one == Position.End || other == Position.End ? Position.End : Position.Beyond;
      default:
        return Position.Unknown;
    }
  }

}
