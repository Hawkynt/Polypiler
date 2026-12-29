using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The part of O0030 that sees through functions which only convert the number they are given (#3460),
/// <c>function ToUint32(value) { return value &gt;&gt;&gt; 0; }</c>. A sum handed to one is an <c>f64</c> whose
/// conversion stands in another function; with the conversion in the place of the call, <see cref="FloatCounters"/> and
/// <see cref="IrIntegralFloats"/> compute the sum, and a variable that holds it, with integers. A call whose argument
/// they could not compute so stays.
/// </summary>
internal sealed class JvmConversionCalls {

  /// <summary>The bound no value of a tree of whole numbers reaches: from here on a double skips integers.</summary>
  private const double Limit = 1L << 53;

  private readonly Dictionary<string, IrExpr> _conversions;

  private JvmConversionCalls(Dictionary<string, IrExpr> conversions) => this._conversions = conversions;

  /// <summary>The functions of a module that return their one <c>f64</c> converted to an integer.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The rewriter of the calls of those functions.</returns>
  public static JvmConversionCalls Of(IrModule module)
    => new(module.Functions.Where(IsConversion).ToDictionary(function => function.Name, function => ((IrReturn)function.Body.Statements[0]).Value!, StringComparer.Ordinal));

  /// <summary>A call as the conversion of its argument; <see langword="null"/> for any other expression and where the call stays.</summary>
  /// <param name="expression">An expression whose operands are rewritten already.</param>
  /// <returns>The conversion, or <see langword="null"/>.</returns>
  public IrExpr? Rewrite(IrExpr expression)
    => expression is IrCall { Arguments: [var argument] } call && this._conversions.TryGetValue(call.Function, out var conversion) && Largest(argument) is not null
      && (!JvmMissingElements.HasMissing(argument) || IrTree.Nodes(conversion).Any(node => node is IrIntrinsic))
      ? Of(conversion, argument)
      : null;

  /// <summary>A conversion with an argument in the place of the parameter, the one variable it reads.</summary>
  private static IrExpr Of(IrExpr conversion, IrExpr argument)
    => conversion is IrLocalRef ? argument : IrTree.With(conversion, [.. IrTree.Operands(conversion).Select(operand => Of(operand, argument))]);

  private static bool IsConversion(IrFunction function)
    => function is { Parameters: [{ Type.Kind: IrTypeKind.F64, IsReference: false }], Body.Statements: [IrReturn { Value: { } value }] } && Converts(value);

  /// <summary>Whether an expression converts a variable to an integer and does no more than convert that and cut it by constants.</summary>
  private static bool Converts(IrExpr expression) => expression switch {
    IrConvert { Type.IsInteger: true, Operand: var operand } => operand is IrLocalRef || Converts(operand),
    IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [IrLocalRef] } => true,
    IrBinary { Op: IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor or IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical, Right: IrConst } binary => Converts(binary.Left),
    _ => false
  };

  /// <summary>
  /// The largest magnitude of a tree of whole numbers; <see langword="null"/> where it is none or a value in it may reach
  /// <see cref="Limit"/>. A variable counts nothing: O0030 finds what it holds, or leaves the conversion to the float.
  /// A side of a choice that is missing counts as the integer <see cref="JvmMissingElements"/> puts there.
  /// </summary>
  /// <param name="expression">The tree.</param>
  /// <returns>The magnitude, or <see langword="null"/>.</returns>
  public static double? Largest(IrExpr expression) {
    double? largest = expression switch {
      IrConvert { Type.Kind: IrTypeKind.F64, Operand.Type: { IsInteger: true, Bits: <= 32 } type } => Math.ScaleB(1, type.IsSigned ? type.Bits - 1 : type.Bits),
      IrConst { Type.Kind: IrTypeKind.F64 } constant when BitConverter.Int64BitsToDouble(constant.Value) is var value && Math.Truncate(value) == value => Math.Abs(value),
      IrLocalRef => 0,
      IrUnary { Op: IrUnaryOp.Negate } negation => Largest(negation.Operand),
      IrConditional choice when Side(choice.WhenTrue) is { } whenTrue && Side(choice.WhenFalse) is { } whenFalse => Math.Max(whenTrue, whenFalse),
      IrBinary binary when Largest(binary.Left) is { } left && Largest(binary.Right) is { } right => binary.Op switch {
        IrBinaryOp.Add or IrBinaryOp.Subtract => left + right,
        IrBinaryOp.Multiply => left * right,
        IrBinaryOp.Remainder when binary.Right is IrConst && right > 0 => Math.Min(left, right),
        _ => null
      },
      _ => null
    };
    return largest < Limit ? largest : null;
  }

  private static double? Side(IrExpr side) => JvmMissingElements.IsNaN(side) ? 1L << 32 : Largest(side);

}
