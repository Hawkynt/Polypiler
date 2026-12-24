using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The static guards of <c>System.ArgumentOutOfRangeException</c> (#2923), <c>ThrowIfNegative</c> and
/// its siblings, on integers: each is the check it makes and the throw of the library class. The
/// message is no part of the contract, as for the traps of library operations. On floating-point
/// numbers .NET compares with <c>CompareTo</c>, which orders NaN, and takes -0.0 as negative; no
/// comparison operator does, so those are refused.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The guards, with the comparison that throws: of the value with zero, or with the second operand where the guard has one.</summary>
  private static readonly Dictionary<string, (IrBinaryOp Throws, bool HasBound)> _guards = new() {
    ["ThrowIfZero"] = (IrBinaryOp.Equal, false),
    ["ThrowIfNegative"] = (IrBinaryOp.Less, false),
    ["ThrowIfNegativeOrZero"] = (IrBinaryOp.LessOrEqual, false),
    ["ThrowIfEqual"] = (IrBinaryOp.Equal, true),
    ["ThrowIfNotEqual"] = (IrBinaryOp.NotEqual, true),
    ["ThrowIfGreaterThan"] = (IrBinaryOp.Greater, true),
    ["ThrowIfGreaterThanOrEqual"] = (IrBinaryOp.GreaterOrEqual, true),
    ["ThrowIfLessThan"] = (IrBinaryOp.Less, true),
    ["ThrowIfLessThanOrEqual"] = (IrBinaryOp.LessOrEqual, true)
  };

  /// <summary>Lowers a guard of <c>ArgumentOutOfRangeException</c>; <see langword="false"/> for any other call.</summary>
  private bool ArgumentGuard(InvocationExpressionSyntax invocation, List<IrStmt> into) {
    if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method
        || !_guards.TryGetValue(method.Name, out var guard)
        || LibraryClass(method.ContainingType) != IrExceptionClass.ArgumentOutOfRangeException)
      return false;

    RefuseGuardForms(invocation, method);
    var arguments = invocation.ArgumentList.Arguments;
    var count = guard.HasBound ? 2 : 1;
    if (arguments.Count > count)
      _ = this.ParameterName(arguments[count]);

    var value = this.Value(arguments[0].Expression);
    if (!value.Type.IsInteger)
      throw new UnsupportedException(invocation, $"{method.ContainingType.Name}.{method.Name} on {value.Type}");

    // The operators of C# compare integers narrower than int as int.
    var type = value.Type.IsWideInteger ? value.Type : IrType.I32;
    var bound = guard.HasBound ? Convert(this.Value(arguments[1].Expression), type) : new IrConst(type, 0);
    var throws = guard.Throws;
    if (!guard.HasBound && !value.Type.IsSigned) {
      if (throws == IrBinaryOp.Less) {
        // No unsigned value is negative: what is left of the guard is what evaluating the value does.
        if (!IrPurity.IsPure(value))
          into.Add(new IrExprStmt(value));

        return true;
      }

      throws = IrBinaryOp.Equal;
    }

    var exception = new IrNew(IrType.Object(IrExceptionClass.ArgumentOutOfRangeException), IrExceptionClass.Constructor(IrExceptionClass.ArgumentOutOfRangeException, 0), []);
    into.Add(new IrIf(Binary(throws, Convert(value, type), bound, invocation, false), new IrBlock([new IrThrow(exception)]), null));
    return true;
  }

  /// <summary>Refuses a guard where it is no statement of its own, and one whose named arguments stand in another order than its parameters.</summary>
  private static void RefuseGuardForms(InvocationExpressionSyntax invocation, IMethodSymbol method) {
    if (invocation.Parent is ForStatementSyntax loop && loop.Incrementors.Contains(invocation))
      throw new UnsupportedException(invocation, "a guard as the step of a for");

    if (invocation.ArgumentList.Arguments.Where((argument, index) => argument.NameColon is { } name && name.Name.Identifier.ValueText != method.Parameters[index].Name).Any())
      throw new UnsupportedException(invocation, "named arguments out of order");
  }

}
