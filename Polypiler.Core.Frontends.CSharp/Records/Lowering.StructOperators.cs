using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The operators and the conversions a struct declares (#3954): each is a private function of the module with the
/// declared parameters, and its use a call. A conversion the compiler inserts is the same call, with the conversions of
/// numbers the compiler has in front of it and behind it.
/// </summary>
internal sealed partial class Lowering {

  private readonly Dictionary<IMethodSymbol, (string Name, string Path, BoundModel Model, BaseMethodDeclarationSyntax Declaration)> _structOperators
    = new(SymbolEqualityComparer.Default);

  /// <summary>Records a declaration before any operator bodies or callers are lowered.</summary>
  private void DeclareStructOperator(BaseMethodDeclarationSyntax declaration) {
    if (declaration is OperatorDeclarationSyntax { CheckedKeyword.RawKind: not 0 } or ConversionOperatorDeclarationSyntax { CheckedKeyword.RawKind: not 0 })
      throw new UnsupportedException(declaration, "a checked operator of a struct");

    // C# calls the first four by a name or a place of their own; a compound assignment writes the struct.
    if (declaration is OperatorDeclarationSyntax { OperatorToken: var token } named
        && (token.Kind() is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken or SyntaxKind.TrueKeyword or SyntaxKind.FalseKeyword || !named.Modifiers.Any(SyntaxKind.StaticKeyword)))
      throw new UnsupportedException(declaration, $"the operator {token.Text} of a struct");

    if (declaration.Body is null && declaration.ExpressionBody is null)
      throw new UnsupportedException(declaration, "an operator of a struct without a body");

    var symbol = model.GetDeclaredSymbol(declaration)!;
    // Emitters declare this as a free function, so its name must be a plain identifier.
    var name = $"{this.TypeName(symbol.ContainingType)}_{symbol.Name}{this._structOperators.Count}";
    while (model.Inner.Compilation.ContainsSymbolsWithName(name, SymbolFilter.Type | SymbolFilter.Member))
      name += "_";
    this._structOperators.Add(symbol, (name, path, model, declaration));
  }

  /// <summary>Imports each operator as a private function with its declared signature.</summary>
  private IEnumerable<IrFunction> StructOperatorBodies() {
    foreach (var (symbol, (name, file, semantics, declaration)) in this._structOperators) {
      (path, model) = (file, semantics);
      IrFunction body;
      try {
        NoAwaitUsing(declaration);
        body = this.Function(name, false, symbol, declaration, declaration.ParameterList.Parameters, null, null, declaration.Body, declaration.ExpressionBody?.Expression);
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
        continue;
      }

      yield return body;
      foreach (var lifted in this.LiftedFunctions())
        yield return lifted;
    }
  }

  /// <summary>A call of the operator of a struct an expression uses, a cast among them; <see langword="null"/> for any other expression.</summary>
  private IrExpr? StructOperator(ExpressionSyntax expression, IrType type) {
    if (this._structOperators.Count == 0)
      return null;

    switch (expression) {
      case BinaryExpressionSyntax binary when model.Inner.GetOperation(binary) is IBinaryOperation { OperatorMethod: { } method } operation && this._structOperators.TryGetValue(method, out var function):
        // x == null asks whether there is a value, and calls no operator (#4206).
        if (operation.IsLifted && (IsNull(binary.Left) || IsNull(binary.Right)) && binary.Kind() is SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression)
          return null;

        RefuseLifted(operation.IsLifted, binary);
        return new IrCall(function.Name, type, [this.Value(binary.Left), this.Value(binary.Right)]);
      case PrefixUnaryExpressionSyntax unary when model.Inner.GetOperation(unary) is IUnaryOperation { OperatorMethod: { } method } operation && this._structOperators.TryGetValue(method, out var function):
        RefuseLifted(operation.IsLifted, unary);
        return new IrCall(function.Name, type, [this.Value(unary.Operand)]);
      case CastExpressionSyntax cast when model.GetSymbolInfo(cast).Symbol is IMethodSymbol conversion && this._structOperators.ContainsKey(conversion):
        return this.StructConversion(conversion, this.Value(cast.Expression), type, cast);
      default:
        return null;
    }

    static void RefuseLifted(bool isLifted, SyntaxNode node) {
      if (isLifted)
        throw new UnsupportedException(node, "a lifted operator of a struct");
    }
  }

  /// <summary>A value that goes through a conversion a struct declares, which the compiler puts where another type is wanted.</summary>
  private IrExpr? InsertedConversion(ExpressionSyntax expression, BoundType info)
    => this.ConversionInserted(expression) is { } conversion
      ? this.StructConversion(conversion, this.Natural(expression, this.Map(info.Type, expression)), this.Map(info.ConvertedType, expression), expression)
      : null;

  /// <summary>The conversion of a struct the compiler applies to what an expression gives, or <see langword="null"/>.</summary>
  private IMethodSymbol? ConversionInserted(ExpressionSyntax expression)
    => this._structOperators.Count > 0 && model.Inner.GetConversion(expression) is { IsUserDefined: true, MethodSymbol: { } method } && this._structOperators.ContainsKey(method) ? method : null;

  /// <summary>The call of a conversion, with the conversions of its operand to the parameter and of its result to the type wanted.</summary>
  private IrExpr StructConversion(IMethodSymbol conversion, IrExpr operand, IrType type, SyntaxNode node) {
    var taken = this.Map(conversion.Parameters[0].Type, node);
    if (operand.Type.IsOptional && !taken.IsOptional)
      throw new UnsupportedException(node, "a lifted conversion of a struct");

    var trap = this.IsChecked(node);
    var made = new IrCall(this._structOperators[conversion].Name, this.Map(conversion.ReturnType, node), [this.Converted(operand, taken, trap)]);
    return this.Converted(made, type, trap);
  }

  /// <summary>What <c>x op= v</c> stores where the operator is one of a struct; <see langword="null"/> for any other operator.</summary>
  private IrExpr? OperatorAssigned(AssignmentExpressionSyntax assignment, IMethodSymbol operation, IrExpr current) {
    if (!this._structOperators.TryGetValue(operation, out var function))
      return null;

    var result = this.Map(operation.ReturnType, assignment);
    if (result != current.Type || this.Map(operation.Parameters[0].Type, assignment) != current.Type)
      throw new UnsupportedException(assignment, "compound assignment with an operator of a struct that takes or gives another type than the target");

    return new IrCall(function.Name, result, [current, this.Value(assignment.Right)]);
  }

}
