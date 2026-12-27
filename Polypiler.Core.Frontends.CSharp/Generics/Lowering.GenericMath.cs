using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Generic math of integers: what a constraint of <c>System.Numerics</c>, such as
/// <c>IBinaryInteger&lt;T&gt;</c>, brings to a type parameter - operators, constants and static methods -
/// as the operations of the type argument. Unlike the operators C# has on <c>byte</c> or <c>short</c>
/// they give the type itself, not <c>int</c>, and so wrap around, or trap, at its width.
/// A definition with such a constraint is written once per type argument; it has no template.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether a type is one of the interfaces of generic math.</summary>
  private static bool IsMathInterface(ITypeSymbol? type) => type is { TypeKind: TypeKind.Interface } && type.ContainingNamespace.ToDisplayString() == "System.Numerics";

  /// <summary>Whether a constraint of a type parameter brings generic math.</summary>
  private static bool HasMath(ITypeParameterSymbol parameter) => parameter.ConstraintTypes.Any(IsMathInterface);

  /// <summary>Refuses an instantiation that gives a type parameter with generic math anything but one of the eight integer types.</summary>
  private static void RequireIntegers(IEnumerable<ITypeParameterSymbol> parameters, IEnumerable<ITypeSymbol> arguments, SyntaxNode site) {
    foreach (var (parameter, argument) in parameters.Zip(arguments))
      if (HasMath(parameter) && argument.SpecialType is < SpecialType.System_SByte or > SpecialType.System_UInt64)
        throw new UnsupportedException(site, $"generic math on {argument.ToDisplayString()}");
  }

  /// <summary>Whether the compiler bound an operator to one a constraint brings.</summary>
  private bool IsMath(ExpressionSyntax expression) => IsMathInterface(ModelExtensions.GetSymbolInfo(model.Inner, expression).Symbol?.ContainingType);

  /// <summary>The type parameter whose static member an expression names, <c>T.One</c>, or <see langword="null"/>.</summary>
  private ITypeParameterSymbol? QualifierOf(ExpressionSyntax expression)
    => expression is MemberAccessExpressionSyntax member ? ModelExtensions.GetSymbolInfo(model.Inner, member.Expression).Symbol as ITypeParameterSymbol : null;

  /// <summary>
  /// A binary operator of generic math on two values of the type argument, or on one and a shift count.
  /// A type narrower than 32 bits is computed in 32 bits and narrowed again. A count is taken modulo the
  /// width of the type, and <c>&gt;&gt;&gt;</c> shifts in zeros at that width. Only a sum, a difference
  /// and a product trap: .NET has no checked division of a narrow type.
  /// </summary>
  private static IrExpr MathBinary(IrBinaryOp op, IrExpr left, IrExpr right, SyntaxNode node, bool trap) {
    var type = left.Type;
    if (type.Bits >= 32)
      return Binary(op, left, right, node, trap);

    if (op == IrBinaryOp.ShiftRightLogical)
      left = Convert(left, Unsigned(type));

    left = Convert(left, IrType.I32);
    right = op is IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical ? Masked(right, type.Bits - 1) : Convert(right, IrType.I32);
    var computed = Binary(op, left, right, node, false);
    return computed.Type == IrType.Bool ? computed : Convert(computed, type, trap && op is IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply);
  }

  /// <summary>The low bits of a shift count.</summary>
  private static IrExpr Masked(IrExpr count, int mask)
    => count is IrConst constant ? new IrConst(IrType.I32, constant.Value & mask) : new IrBinary(IrBinaryOp.And, count, new IrConst(IrType.I32, mask));

  /// <summary>The complement or the negation of a value of the type argument; the negation of an unsigned value is zero minus the value.</summary>
  private static IrExpr MathUnary(IrUnaryOp op, IrExpr operand, SyntaxNode node, bool trap) {
    var type = operand.Type;
    if (op == IrUnaryOp.Negate && !type.IsSigned)
      return MathBinary(IrBinaryOp.Subtract, new IrConst(type, 0), operand, node, trap);

    var word = type.Bits < 32 ? IrType.I32 : type;
    return Convert(new IrUnary(op == IrUnaryOp.Negate && trap ? IrUnaryOp.NegateChecked : op, Convert(operand, word)), type, trap && op == IrUnaryOp.Negate);
  }

  /// <summary>
  /// A constant of generic math as the value of the type argument, <c>T.One</c>;
  /// <see langword="null"/> for any other expression.
  /// </summary>
  private IrConst? MathConstant(ExpressionSyntax expression, IrType type) {
    if (expression is not MemberAccessExpressionSyntax { Name.Identifier.Text: var name } || this.QualifierOf(expression) is not { } parameter || !HasMath(parameter))
      return null;

    return name switch {
      "Zero" => new(type, 0),
      "One" => new(type, 1),
      "NegativeOne" => new(type, -1),
      "AllBitsSet" => new(type, IrOperators.Wrap(type, -1)),
      "MinValue" => new(type, (long)IrOperators.Minimum(type)),
      "MaxValue" => new(type, IrOperators.Wrap(type, unchecked((long)IrOperators.Maximum(type)))),
      _ => null
    };
  }

  /// <summary>
  /// The method a call means: the one of the type argument, <c>uint.CreateTruncating</c>, where it names a
  /// static method through a type parameter with generic math, and the method itself otherwise.
  /// </summary>
  private IMethodSymbol MethodOf(InvocationExpressionSyntax invocation) {
    // An invocation the compiler accepted and gave a type of the subset is bound to a method.
    var method = (IMethodSymbol)model.GetSymbolInfo(invocation).Symbol!;
    if (this.QualifierOf(invocation.Expression) is not { } parameter || !HasMath(parameter))
      return method;

    var argument = model.Close(parameter)!;
    return argument.GetMembers(method.Name).OfType<IMethodSymbol>().FirstOrDefault(candidate => candidate.IsStatic && candidate.IsGenericMethod == method.IsGenericMethod
        && (candidate.IsGenericMethod || candidate.Parameters.Select(taken => taken.Type).SequenceEqual(method.Parameters.Select(taken => taken.Type), SymbolEqualityComparer.Default)))
      ?? throw new UnsupportedException(invocation, $"{argument.Name}.{method.Name}");
  }

}
