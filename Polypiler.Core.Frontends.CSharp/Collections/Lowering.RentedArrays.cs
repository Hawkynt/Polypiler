using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Arrays rented from <c>ArrayPool&lt;T&gt;.Shared</c> (#3930). <c>Rent(n)</c> promises at least <c>n</c> elements of any
/// content, which a new array of <c>n</c> elements is; <c>Return(array)</c> is nothing, as no program may use the
/// array after it. A pool that is a value, and elements of anything but numbers and truth values, are refused by name.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Whether the module has an array the source rents, which <see cref="CSharpFrontend.RentedArray"/> records.</summary>
  private bool _rents;

  /// <summary>Whether an expression is a call of a member of <c>ArrayPool&lt;T&gt;.Shared</c>.</summary>
  private bool IsOfSharedPool(ExpressionSyntax expression, string member)
    => expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: var pool } } call
      && model.GetSymbolInfo(call).Symbol is IMethodSymbol method && method.Name == member && IsPool(method.ContainingType)
      && model.GetSymbolInfo(pool).Symbol is IPropertySymbol { Name: "Shared" } shared && IsPool(shared.ContainingType);

  private static bool IsPool(INamedTypeSymbol type) => type.OriginalDefinition.ToDisplayString() == "System.Buffers.ArrayPool<T>";

  /// <summary>Evaluates and checks the size of a rented array in front of the statement that begins with <paramref name="root"/>, where C# always takes it.</summary>
  private void RentedInFront(InvocationExpressionSyntax rent, ExpressionSyntax root, List<IrStmt> into) {
    var size = rent.ArgumentList.Arguments[0].Expression;
    if (this.IsNeverNegative(size) || !this.RunsFirst(rent, root, this.EffectsOf(size)))
      return;

    // A step behind it that is taken in front as well may write the variable the size is.
    var outer = this._moving;
    this._moving = this.EffectsOf(root).Variables;
    var count = this.Once(this.Value(size), into);
    this._moving = outer;
    into.Add(OutOfRangeWhere(new IrBinary(IrBinaryOp.Less, count, Zero(IrType.I32))));
    this._stepped[rent] = this.RentedArray(rent, count);
  }

  /// <summary>The array a call of <c>Rent</c> gives; <see langword="null"/> for any other call.</summary>
  private IrExpr? Rented(InvocationExpressionSyntax invocation) {
    if (!this.IsOfSharedPool(invocation, "Rent"))
      return null;

    if (this._stepped.TryGetValue(invocation, out var made))
      return made;

    var size = invocation.ArgumentList.Arguments[0].Expression;
    return this.IsNeverNegative(size)
      ? this.RentedArray(invocation, this.Value(size))
      : throw new UnsupportedException(invocation, "ArrayPool.Rent of a size that may be negative, where it cannot be checked in front of the statement");
  }

  private IrNewArray RentedArray(InvocationExpressionSyntax rent, IrExpr count) {
    var type = this.Map(model.GetTypeInfo(rent).Type, rent);
    if (!(type.Element!.IsNumeric || type.Element == IrType.Bool))
      throw new UnsupportedException(rent, $"ArrayPool.Rent of {type}");

    this._rents = true;
    return new(type, count);
  }

  /// <summary>Lowers <c>Return(array)</c>, which is nothing, as a statement; <see langword="false"/> for any other call.</summary>
  private bool Returned(InvocationExpressionSyntax invocation) {
    if (!this.IsOfSharedPool(invocation, "Return"))
      return false;

    if (invocation.ArgumentList.Arguments.FirstOrDefault(argument => !this.IsStill(argument.Expression, new([], [], false))) is { } computed)
      throw new UnsupportedException(computed, "ArrayPool.Return of what is more than a variable or a field");

    return true;
  }

  /// <summary>Adds a <c>try</c> to the statements: without a <c>finally</c> that has nothing in it, and its block alone where nothing is caught either.</summary>
  private static void AddTry(TryStatementSyntax source, IrTry attempt, List<IrStmt> into) {
    if (attempt.Finally is { Statements.Count: 0 })
      attempt = attempt with { Finally = null };

    if (attempt is not { Finally: null, Catches.Count: 0 })
      into.Add(attempt);
    else if (source.Parent is BlockSyntax { Statements: [.., var last] } && last == source)
      // Nothing behind it can declare a name again that its block declares.
      into.AddRange(attempt.Body.Statements);
    else
      into.Add(attempt.Body);
  }

}
