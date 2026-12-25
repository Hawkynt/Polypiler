using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0030 that leaves out functions which cut a number to what it is already (#3260),
/// <c>function byte(v) { const r = Math.trunc(v) % 256; return r &lt; 0 ? r + 256 : r; }</c> of a byte. The body is read with
/// the whole numbers the type of the argument can hold; where every path they can take returns the argument itself, the
/// call is the argument.
/// </summary>
internal sealed class GoUnchangedCalls {

  /// <summary>The whole numbers from one to another, none of them <c>-0</c>, and whether they are the argument of the call.</summary>
  private readonly record struct Whole(double Low, double High, bool IsArgument);

  private readonly Dictionary<string, IrFunction> _functions;

  private GoUnchangedCalls(Dictionary<string, IrFunction> functions) => this._functions = functions;

  /// <summary>The functions of a module that make an <c>f64</c> of one number.</summary>
  /// <param name="module">The module.</param>
  public static GoUnchangedCalls Of(IrModule module)
    => new(module.Functions.Where(function => function is { Parameters: [{ IsReference: false }], ReturnType.Kind: IrTypeKind.F64 }).ToDictionary(function => function.Name, StringComparer.Ordinal));

  /// <summary>The argument of a call that returns it unchanged, as the <c>f64</c> it returns; <see langword="null"/> for any other expression.</summary>
  /// <param name="expression">An expression whose operands are rewritten already.</param>
  public IrExpr? Rewrite(IrExpr expression)
    => expression is IrCall { Arguments: [var argument] } call && this._functions.TryGetValue(call.Function, out var function) && Argument(argument) is { } range
      && Returned(function.Body, new() { [function.Parameters[0]] = range }) is { IsArgument: true }
      ? argument.Type.Kind == IrTypeKind.F64 ? argument : new IrConvert(IrType.F64, argument) { Origins = call.Origins }
      : null;

  private static Whole? Argument(IrExpr argument) => argument switch {
    IrConst { Type.Kind: IrTypeKind.F64 } => Constant(argument) is { } constant ? constant with { IsArgument = true } : null,
    IrConvert { Type.Kind: IrTypeKind.F64, Operand: var integer } => integer.Type.IsInteger ? Argument(integer) : null,
    // A parameter every caller hands an integer is one.
    { Type: { IsInteger: true, Bits: <= 32 } } => Integers(argument),
    _ => null
  };

  /// <summary>What an integer can hold, by its type, the one it was widened from, or the bits it is cut to.</summary>
  private static Whole Integers(IrExpr integer) {
    var type = integer.Type;
    if (integer is IrConst { Value: >= 0 } constant)
      return new(constant.Value, constant.Value, true);
    if (integer is IrBinary { Op: IrBinaryOp.And, Right: IrConst { Value: >= 0 } mask })
      return new(0, mask.Value, true);
    if (integer is IrConvert { Operand: { Type: { IsInteger: true } from } operand } && from.Bits < type.Bits && (type.IsSigned || !from.IsSigned))
      return Integers(operand);

    return new(type.IsSigned ? -Math.ScaleB(1, type.Bits - 1) : 0, Math.ScaleB(1, type.IsSigned ? type.Bits - 1 : type.Bits) - 1, true);
  }

  private static Whole? Constant(IrExpr expression)
    => expression is IrConst { Type.Kind: IrTypeKind.F64 } constant && BitConverter.Int64BitsToDouble(constant.Value) is var value && Math.Truncate(value) == value && double.IsFinite(value) && !(value == 0 && double.IsNegative(value))
      ? new(value, value, false)
      : null;

  /// <summary>What a block returns; <see langword="null"/> where it runs to its end, or does what is not followed here.</summary>
  /// <param name="block">The block.</param>
  /// <param name="known">The variables known so far; the block adds what it writes.</param>
  private static Whole? Returned(IrBlock block, Dictionary<IrLocal, Whole> known) {
    foreach (var statement in Taken(block, known))
      switch (statement) {
        // A variable of an inner block may have a namesake outside it.
        case IrDeclare declaration when known.ContainsKey(declaration.Local):
          return null;
        case IrDeclare { Initializer: null }:
          break;
        case IrDeclare { Local: var local, Initializer: { } initializer } when Value(initializer, known) is { } first:
          known[local] = first;
          break;
        case IrAssign { Local: var local, Value: var written } when Value(written, known) is { } next:
          known[local] = next;
          break;
        case IrReturn { Value: { } returned }:
          return Value(returned, known);
        default:
          return null;
      }

    return null;
  }

  /// <summary>
  /// The statements that run, in their order: those of blocks and of the branches the intervals choose. A condition left
  /// open is given as it is. Each is asked for when those before it are done, so a condition sees what they wrote.
  /// </summary>
  private static IEnumerable<IrStmt> Taken(IrBlock block, Dictionary<IrLocal, Whole> known)
    => block.Statements.SelectMany(statement => statement switch {
      IrBlock inner => Taken(inner, known),
      IrIf conditional when Holds(conditional.Condition, known) is { } holds => (holds ? conditional.Then : conditional.Else) is { } taken ? Taken(taken, known) : [],
      _ => [statement]
    });

  private static Whole? Value(IrExpr expression, Dictionary<IrLocal, Whole> known) => expression switch {
    IrConst => Constant(expression),
    IrConvert { Type.Kind: IrTypeKind.F64, Operand: IrLocalRef { Type.IsInteger: true } integer } => Value(integer, known),
    IrLocalRef read => known.TryGetValue(read.Local, out var value) ? value : null,
    IrIntrinsic { Op: IrIntrinsicOp.Truncate or IrIntrinsicOp.Floor or IrIntrinsicOp.Ceiling or IrIntrinsicOp.RoundEven or IrIntrinsicOp.RoundAway or IrIntrinsicOp.RoundHalfUp, Arguments: [var operand] } => Value(operand, known),
    IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Arguments: [var left, var right] } intrinsic when Value(left, known) is { } first && Value(right, known) is { } second
      => Chosen(first, second, intrinsic.Op == IrIntrinsicOp.Min),
    // Below the divisor a remainder is the number itself, with its sign.
    IrBinary { Op: IrBinaryOp.Remainder } remainder when Value(remainder.Left, known) is { } number && Constant(remainder.Right) is { } divisor && Math.Max(-number.Low, number.High) < Math.Abs(divisor.Low) => number,
    IrConditional choice when Holds(choice.Condition, known) is { } holds => Value(holds ? choice.WhenTrue : choice.WhenFalse, known),
    _ => null
  };

  /// <summary>The lower or the higher of two numbers, where it is always the same one.</summary>
  private static Whole? Chosen(Whole first, Whole second, bool lower)
    => first.High <= second.Low ? (lower ? first : second) : second.High <= first.Low ? (lower ? second : first) : null;

  /// <summary>Whether a comparison holds for every number, or for none; <see langword="null"/> where that is open.</summary>
  private static bool? Holds(IrExpr condition, Dictionary<IrLocal, Whole> known) {
    if (condition is not IrBinary comparison || Value(comparison.Left, known) is not { } left || Value(comparison.Right, known) is not { } right)
      return null;

    return comparison.Op switch {
      IrBinaryOp.Less => Below(left, right),
      IrBinaryOp.Greater => Below(right, left),
      IrBinaryOp.LessOrEqual => !Below(right, left),
      IrBinaryOp.GreaterOrEqual => !Below(left, right),
      _ => null
    };

    static bool? Below(Whole low, Whole high) => low.High < high.Low ? true : low.Low >= high.High ? false : null;
  }

}
