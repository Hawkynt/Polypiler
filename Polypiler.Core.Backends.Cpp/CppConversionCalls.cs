using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The part of O0030 that sees through functions which only convert the number they are given (#3868), converted from the one of Go (#3242),
/// <c>function ToUint32(value) { return value &gt;&gt;&gt; 0; }</c>. A sum handed to one is an <c>f64</c> whose
/// conversion stands in another function; with the conversion in the place of the call,
/// <see cref="IrIntegralFloats"/> computes the sum with integers. An argument that is an integer or a constant already is that number. A call
/// whose argument could not be computed so stays.
/// </summary>
internal sealed class CppConversionCalls {

  /// <summary>The bound no value of a tree of whole numbers reaches: from here on a double skips integers.</summary>
  private const double Limit = 9007199254740992.0;

  private readonly Dictionary<string, IrExpr> _conversions;

  private readonly CppMissingWords _missing;

  private CppConversionCalls(Dictionary<string, IrExpr> conversions, CppMissingWords missing) => (this._conversions, this._missing) = (conversions, missing);

  /// <summary>The functions of a module that return their one <c>f64</c> converted to an integer.</summary>
  /// <param name="module">The module.</param>
  /// <param name="missing">What is done with elements that may be missing.</param>
  public static CppConversionCalls Of(IrModule module, CppMissingWords missing)
    => new(module.Functions.Where(IsConversion).ToDictionary(function => function.Name, function => ((IrReturn)function.Body.Statements[0]).Value!, StringComparer.Ordinal), missing);

  /// <summary>A call as the conversion of its argument; <see langword="null"/> for any other expression and where the call stays.</summary>
  /// <param name="expression">An expression whose operands are rewritten already.</param>
  public IrExpr? Rewrite(IrExpr expression) {
    if (expression is not IrCall { Arguments: [not IrLocalRef] } call || !this._conversions.TryGetValue(call.Function, out var conversion))
      return null;

    // An element that may be missing is a word there whatever else is added to it (#3869).
    var isMissing = false;
    var converted = Of(conversion);
    return isMissing || Largest(call.Arguments[0]) is not null ? converted : null;

    // The conversion with the argument in the place of the parameter, the one variable it reads.
    IrExpr Of(IrExpr part) {
      if (part is IrLocalRef)
        return call.Arguments[0];

      var written = IrTree.With(part, [.. IrTree.Operands(part).Select(Of)]);
      if (this._missing.Rewrite(written) is not { } word)
        return Word(written) ?? written;

      isMissing = true;
      return word;
    }
  }

  /// <summary>The word of a number that is an integer of at most 32 bits, or a whole constant; <see langword="null"/> for any other expression.</summary>
  private static IrExpr? Word(IrExpr expression) => expression is not IrIntrinsic { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [var number] } ? null : number switch {
    IrConvert { Operand: { Type: { IsInteger: true, Bits: <= 32 } } integer } => integer.Type == expression.Type ? integer : new IrConvert(expression.Type, integer) { Origins = expression.Origins },
    IrConst constant when Largest(constant) is not null => new IrConst(expression.Type, IrOperators.Wrap(expression.Type, (long)BitConverter.Int64BitsToDouble(constant.Value))),
    _ => null
  };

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
  /// </summary>
  private static double? Largest(IrExpr expression) {
    double? largest = expression switch {
      IrConvert { Type.Kind: IrTypeKind.F64, Operand.Type: { IsInteger: true, Bits: <= 32 } type } => Math.ScaleB(1, type.IsSigned ? type.Bits - 1 : type.Bits),
      IrConst { Type.Kind: IrTypeKind.F64 } constant when BitConverter.Int64BitsToDouble(constant.Value) is var value && Math.Truncate(value) == value => Math.Abs(value),
      IrLocalRef => 0,
      IrUnary { Op: IrUnaryOp.Negate } negation => Largest(negation.Operand),
      IrConditional choice when Largest(choice.WhenTrue) is { } whenTrue && Largest(choice.WhenFalse) is { } whenFalse => Math.Max(whenTrue, whenFalse),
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

}
