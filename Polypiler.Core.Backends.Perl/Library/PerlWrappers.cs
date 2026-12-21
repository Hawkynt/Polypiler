using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

/// <summary>
/// The functions of a module that only wrap an operator - <c>return a &amp; b;</c> - and their calls
/// replaced by the operator itself, as a call of a perl sub costs more than the operator and hides the
/// expression it stands in from the emitter (a product of 64-bit words masked to 64 bits). A wrapper
/// returns one expression of its parameters, each read once and in their order, built only of
/// constants and the operators of the arbitrary-precision integer that cannot trap - the bitwise
/// ones, the sum, the difference and the product - which perl computes alike under <c>use integer</c>
/// and without it. Its arguments are then evaluated as the call evaluates them, once each and in the
/// same order.
/// </summary>
internal sealed class PerlWrappers {

  private readonly Dictionary<string, IrFunction> _wrappers;

  private PerlWrappers(Dictionary<string, IrFunction> wrappers) => this._wrappers = wrappers;

  /// <summary>The wrappers among the functions of a module.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The wrappers by name.</returns>
  public static PerlWrappers Of(IrModule module)
    => new(module.Functions.Where(IsWrapper).ToDictionary(function => function.Name, StringComparer.Ordinal));

  /// <summary>A call of a wrapper as the wrapper's expression of the call's arguments; <see langword="null"/> for any other expression.</summary>
  /// <param name="expression">An expression whose operands are rewritten already.</param>
  /// <returns>The replacement, or <see langword="null"/>.</returns>
  public IrExpr? Rewrite(IrExpr expression) {
    if (expression is not IrCall call || !this._wrappers.TryGetValue(call.Function, out var wrapper))
      return null;

    var arguments = wrapper.Parameters.Zip(call.Arguments).ToDictionary(pair => pair.First, pair => pair.Second);
    return Substitute(((IrReturn)wrapper.Body.Statements[0]).Value!, arguments);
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
    IrLocalRef or IrBigConst => true,
    IrBinary { Op: IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor or IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } binary => binary.Type.IsBigInt,
    _ => false
  };

}
