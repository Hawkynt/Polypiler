using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;
using Polypiler.Core.Recognize;
using Polypiler.Core.Recognize.Rules;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The part of O0140 that sees through functions which make a word of the bytes they are given (#4714), converted from the one of
/// Go (#3360): <c>pack32_le(b[i], b[i + 1], b[i + 2], b[i + 3])</c>. The bytes are loaded in the caller and combined in the function, so
/// the rule sees neither whole. Here it is asked about the body with loads in the place of the parameters; where it finds
/// one load in it, the call is that load. Bytes that fill only a part of the result are asked about as the word they are, and the
/// load is converted. The bytes of a list are those of its copy as an array, which the writer reads in the list itself.
/// </summary>
internal sealed class CppWordCalls : CppMapper {

  /// <summary>An index as a part that is not constant and what is added to it.</summary>
  /// <param name="Base">That part; <see langword="null"/> of a constant.</param>
  /// <param name="Amount">The constant.</param>
  /// <param name="Traps">Whether an <c>i64</c> it is made of traps where it does not fit an <c>i32</c>.</param>
  /// <param name="Cuts">Whether such an <c>i64</c> is cut to one.</param>
  private readonly record struct Position(IrExpr? Base, long Amount, bool Traps = false, bool Cuts = false);

  private static readonly O0140EndianLoad _rule = new();

  /// <summary>The array the rule sees in the place of the one of the call.</summary>
  private static readonly IrLocal _bytes = new("bytes", IrType.Array(IrType.U8));

  private readonly Dictionary<string, IrFunction> _functions;

  /// <summary>Whether the module names one of the two exceptions that are both <c>std::out_of_range</c>: a word outside of a list or a view is another one than a byte.</summary>
  private readonly Lazy<bool> _tellsRangesApart;

  private CppWordCalls(IrModule module) {
    // The code of a library stays called: the notices of a package name what is in it.
    var copied = module.Implementations.Select(pair => pair.Function).ToHashSet(StringComparer.Ordinal);
    this._functions = module.Functions.Where(function => IsCandidate(function) && !copied.Contains(function.Name)).ToDictionary(function => function.Name, StringComparer.Ordinal);
    this._tellsRangesApart = new(() => new CppExceptions(module).Asked.Any(type => type == IrExceptionClass.IndexOutOfRangeException || type == IrExceptionClass.ArgumentOutOfRangeException));
  }

  /// <summary>The module with such calls written as loads of a word, without the functions that leaves without a call.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has no such call.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var calls = new CppWordCalls(module);
    if (calls._functions.Count == 0)
      return module;

    var functions = module.Functions.Select(function => IrTree.Nodes(function.Body).Any(node => node is IrCall call && calls.Word(call) is not null) ? function with { Body = calls.Block(function.Body) } : function).ToList();
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : CppOperatorCalls.WithoutEmptied(module, module with { Functions = functions });
  }

  private static bool IsCandidate(IrFunction function)
    => function is { Parameters.Count: 2 or 4 or 8, ReturnType.IsInteger: true, Body.Statements: [IrReturn { Value: not null }] } && function.Parameters.All(parameter => parameter.Type.IsInteger && !parameter.IsReference);

  protected override IrExpr Value(IrExpr expression) => this.Inside(expression) switch {
    IrCall call when this.Word(call) is { } word => word,
    // A word converted twice is converted once where the first keeps every value of it.
    IrConvert { Operand: IrConvert { Type: { IsInteger: true } held, Operand: IrIntrinsic { Op: IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig } load } } conversion when IrOperators.Contains(held, load.Type) => conversion with { Operand = load },
    var other => other
  };

  /// <summary>The load a call is; <see langword="null"/> where it is something else.</summary>
  private IrExpr? Word(IrCall call) {
    if (!this._functions.TryGetValue(call.Function, out var function))
      return null;

    var loads = call.Arguments.Select(Loaded).ToList();
    // The IR has no value for a whole table.
    if (loads[0] is not { Bytes: var bytes } || bytes is IrConstRef || bytes.Type.IsVolatile || !IsRepeatable(bytes) || !loads.All(load => load is { } other && IsSame(other.Bytes, bytes)))
      return null;

    var positions = loads.Select(load => Split(load!.Value.Index)).ToList();
    var lowest = positions.MinBy(position => position.Amount);
    if (!positions.All(position => IsSame(position.Base, lowest.Base) && unchecked((ulong)(position.Amount - lowest.Amount)) < (ulong)loads.Count) || (lowest.Base is { } start && !IsRepeatable(start))
      // The first byte outside traps as an index, one behind it might as a number: the lowest has to be asked for first,
      // and not cut to an index inside. Where nothing traps so, a sum that wraps is negative and outside as well.
      || (positions.Any(position => position.Traps) && (positions[0].Amount != lowest.Amount || positions.Any(position => position.Cuts))))
      return null;

    var held = function.Parameters.Zip(call.Arguments, (parameter, argument) => (parameter, argument)).Zip(positions, (pair, position)
      => (pair.parameter, Value: Replaced(pair.argument, new IrConst(IrType.I32, position.Amount - lowest.Amount)))).ToDictionary(pair => pair.parameter, pair => pair.Value);
    var value = IrShape.Map(((IrReturn)function.Body.Statements[0]).Value!, node => node is IrLocalRef read ? held[read.Local] : null);
    var type = value.Type;
    if (type.Size > loads.Count) {
      // The load knows nothing of the bits above the bytes: none of them may be set.
      if (Largest(value) is not { } largest || largest >> (8 * loads.Count) != 0)
        return null;

      value = new IrConvert(loads.Count == 2 ? IrType.U16 : IrType.U32, value);
    }

    if (!_rule.TryApply(value, new RuleContext(function, RuleTarget.Neutral), out var word) || (!bytes.Type.IsArray && this._tellsRangesApart.Value))
      return null;

    if (word.Type != type)
      word = new IrConvert(type, word);

    var from = Plain(loads[positions.IndexOf(lowest)]!.Value.Index);
    var array = bytes.Type.IsList ? new IrCollection(IrCollectionOp.ListCopyToArray, IrType.Array(IrType.U8), [bytes]) : bytes;
    var isWhole = false;
    var loaded = IrShape.Map(word, node => {
      if (node is not IrIntrinsic { Arguments: [IrLocalRef, IrConst] } load)
        return null;

      isWhole = load.Type.Size == loads.Count;
      return load with { Arguments = [array, from] };
    });
    return isWhole ? IrOrigins.Replace(loaded, call) : null;
  }

  /// <summary>What a value made of bytes is at most, none of it computed below 0 or cut; <see langword="null"/> where that is not known.</summary>
  private static ulong? Largest(IrExpr expression) {
    var largest = expression switch {
      IrConst { Value: >= 0 } constant => (ulong)constant.Value,
      IrArrayLoad => byte.MaxValue,
      IrConvert { Operand: var operand } => Largest(operand),
      IrBinary { Op: IrBinaryOp.ShiftLeft, Left: var shifted, Right: IrConst { Value: >= 0 and < 32 and var amount } } => Largest(shifted) << (int)amount,
      IrBinary { Op: IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor or IrBinaryOp.Add } joined when (Largest(joined.Left), Largest(joined.Right)) is ( { } left, { } right) => joined.Op switch {
        IrBinaryOp.And => Math.Min(left, right),
        IrBinaryOp.Add => left + right,
        // Every bit up to the highest of either.
        _ => ulong.MaxValue >> BitOperations.LeadingZeroCount(left | right)
      },
      _ => (ulong?)null
    };
    // Every part is held to 32 bits, so that no step here leaves 64.
    return largest <= Math.Min(uint.MaxValue, (ulong)IrOperators.Maximum(expression.Type)) ? largest : null;
  }

  /// <summary>The array, view or list and the index a byte is loaded from, behind the conversions of the argument.</summary>
  private static (IrExpr Bytes, IrExpr Index)? Loaded(IrExpr argument) => argument switch {
    IrConvert { Contract: IrConversion.Wrap, Operand: var operand } => Loaded(operand),
    IrArrayLoad { Array: { Type.Element.Kind: IrTypeKind.U8 } array, Index: var index } => (array, index),
    IrCollection { Op: IrCollectionOp.ListGet, Type.Kind: IrTypeKind.U8, Arguments: [var list, var index] } => (list, index),
    _ => null
  };

  /// <summary>An argument with the load in it made one of the array the rule sees.</summary>
  private static IrExpr Replaced(IrExpr argument, IrConst index)
    => argument is IrConvert conversion ? conversion with { Operand = Replaced(conversion.Operand, index) } : new IrArrayLoad(new IrLocalRef(_bytes), index);

  /// <summary>Whether an expression evaluated once is what it is evaluated for every byte: nothing between two bytes writes.</summary>
  private static bool IsRepeatable(IrExpr expression) => IrTree.Nodes(expression).All(node => node switch {
    IrFieldLoad or IrGlobalRef => true,
    IrCollection operation => operation.Op is IrCollectionOp.ListGet or IrCollectionOp.ListCount,
    _ => IrPurity.IsSideEffectFreeNode(node)
  });

  /// <summary>An index without the 0 added to the first byte where every byte has a number added.</summary>
  private static IrExpr Plain(IrExpr index) => index switch {
    IrConvert conversion => conversion with { Operand = Plain(conversion.Operand) },
    IrBinary { Op: IrBinaryOp.Add, Right: IrConst { Value: 0 } } sum => sum.Left,
    _ => index
  };

  private static bool IsSame(IrExpr? left, IrExpr? right) => (left, right) switch {
    (null, null) => true,
    (null, _) or (_, null) => false,
    // The shared comparison knows no statics.
    (IrGlobalRef a, IrGlobalRef b) => ReferenceEquals(a.Global, b.Global),
    _ => IrShape.Same(left, right)
  };

  private static Position Split(IrExpr index) => index switch {
    // The numbers of 32 bits are those of an i32: a sum in a u32 wraps as one in an i32 does.
    IrConst constant => new(null, Number(constant)),
    IrBinary { Op: IrBinaryOp.Add, Left: var left, Right: IrConst constant } => Moved(left, Number(constant)),
    IrBinary { Op: IrBinaryOp.Add, Left: IrConst constant, Right: var right } => Moved(right, Number(constant)),
    IrBinary { Op: IrBinaryOp.Subtract, Left: var left, Right: IrConst constant } => Moved(left, -Number(constant)),
    IrConvert { Contract: IrConversion.Trap, Operand: { Type.Kind: IrTypeKind.I64 } wide } => Split(wide) with { Traps = true },
    IrConvert { Type.Kind: IrTypeKind.I32, Contract: IrConversion.Wrap, Operand: { Type.Kind: IrTypeKind.I64 } wide } => Split(wide) with { Cuts = true },
    IrConvert { Type.Kind: IrTypeKind.I64, Operand: { Type.Kind: IrTypeKind.I32 } narrow } => Split(narrow),
    IrConvert { Type.Kind: IrTypeKind.I32, Contract: IrConversion.Wrap, Operand: { Type.Kind: IrTypeKind.U32 } same } => Split(same),
    IrConvert { Type.Kind: IrTypeKind.U32, Contract: IrConversion.Wrap, Operand: { Type.Kind: IrTypeKind.I32 } same } => Split(same),
    _ => new(index, 0)
  };

  private static long Number(IrConst constant) => constant.Type.Bits == 32 ? (int)constant.Value : constant.Value;

  private static Position Moved(IrExpr rest, long by) => Split(rest) is var position ? position with { Amount = unchecked(position.Amount + by) } : default;

}
