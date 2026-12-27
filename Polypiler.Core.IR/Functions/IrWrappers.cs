using System;
using System.Collections.Generic;
using System.Linq;
namespace Polypiler.Core.IR;

/// <summary>
/// The functions of a module that only wrap operators - <c>return (a + b) &gt;&gt;&gt; 0;</c> - and their
/// calls replaced by the operators themselves, as the call of a sub of perl or a function of Python
/// costs more than the operators and hides the expression it stands in from the emitter (a product of
/// 64-bit words masked to 64 bits). A wrapper returns one expression of its parameters, each read once and in their order,
/// built only of constants and of operators that cannot trap: the wrapping arithmetic, the bitwise
/// operators and the shifts of integers, their complement and wrapping negation (#3355), the wrapping
/// conversions between them, and the bitwise operators, the complement, the negation, the sum, the
/// difference and the product of the arbitrary-precision integer. Its
/// arguments are then evaluated as the call evaluates them, once each and in the same order; the
/// emitter writes the operators for the function they now stand in (in Perl under its <c>use integer</c>
/// or without). A complement or a negation called with constant integers alone stays a call: O0002 puts its
/// value there.
/// </summary>
public sealed class IrWrappers {

  private readonly Dictionary<string, IrFunction> _wrappers;

  private IrWrappers(Dictionary<string, IrFunction> wrappers) => this._wrappers = wrappers;

  /// <summary>The wrappers among the functions of a module.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The wrappers by name.</returns>
  public static IrWrappers Of(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return new(module.Functions.Where(IsWrapper).ToDictionary(function => function.Name, StringComparer.Ordinal));
  }

  /// <summary>A call of a wrapper as the wrapper's expression of the call's arguments; <see langword="null"/> for any other expression and for a complement or a negation of constant integers.</summary>
  /// <param name="expression">An expression whose operands are rewritten already.</param>
  /// <returns>The replacement, or <see langword="null"/>.</returns>
  public IrExpr? Rewrite(IrExpr expression) {
    if (expression is not IrCall call || !this._wrappers.TryGetValue(call.Function, out var wrapper))
      return null;

    var value = ((IrReturn)wrapper.Body.Statements[0]).Value!;
    // Not32(7): O0002 evaluates the call, and the passes fold on in a function only where a call was evaluated (#3355). The wrappers
    // of binary operators alone are inlined all the same: they stand in the tables of a module, which O0002 does not look into.
    if (call.Arguments.All(argument => argument is IrConst { Type.IsInteger: true }) && IrTree.Nodes(value).Any(node => node is IrUnary))
      return null;

    var arguments = wrapper.Parameters.Zip(call.Arguments).ToDictionary(pair => pair.First, pair => pair.Second);
    return Substitute(value, arguments);
  }

  private static IrExpr Substitute(IrExpr expression, Dictionary<IrLocal, IrExpr> arguments)
    => expression is IrLocalRef reference ? arguments[reference.Local] : IrTree.With(expression, [.. IrTree.Operands(expression).Select(operand => Substitute(operand, arguments))]);

  private static bool IsWrapper(IrFunction function) {
    if (function.Body.Statements is not [IrReturn { Value: { } value }])
      return false;

    var nodes = IrTree.Nodes(value).ToList();
    if (!nodes.All(Pure))
      return false;

    var reads = nodes.OfType<IrLocalRef>().Select(reference => reference.Local).ToList();
    return reads.SequenceEqual(function.Parameters);
  }

  private static bool Pure(IrExpr node) => node switch {
    IrLocalRef or IrBigConst or IrConst => true,
    IrBinary { Op: IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor or IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } binary => binary.Type.IsInteger || binary.Type.IsBigInt,
    IrBinary { Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical } binary => binary.Type.IsInteger,
    IrConvert { Contract: IrConversion.Wrap } convert => convert.Type.IsInteger && convert.Operand.Type.IsInteger,
    // The complement and the wrapping negation (#3355), OpCodes.Not32's (~a) >>> 0; not the negation that traps, nor that of a float.
    IrUnary { Op: IrUnaryOp.BitNot or IrUnaryOp.Negate } unary => unary.Type.IsInteger || unary.Type.IsBigInt,
    _ => false
  };

}
