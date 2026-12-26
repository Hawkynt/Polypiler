using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

internal sealed partial class Lowering {

  private readonly Dictionary<IMethodSymbol, (string Name, string Path, BoundModel Model, OperatorDeclarationSyntax Declaration)> _structAdditions
    = new(SymbolEqualityComparer.Default);

  /// <summary>Records a declaration before any operator bodies or callers are lowered.</summary>
  private void DeclareStructAddition(OperatorDeclarationSyntax declaration) {
    if (declaration.Body is null && declaration.ExpressionBody is null)
      throw new UnsupportedException(declaration, "an operator of a struct without a body");

    var symbol = model.GetDeclaredSymbol(declaration)!;
    // Emitters declare this as a free function, so its name must be a plain identifier.
    var name = $"{this.TypeName(symbol.ContainingType)}_op_Addition{this._structAdditions.Count}";
    while (model.Inner.Compilation.ContainsSymbolsWithName(name, SymbolFilter.Type | SymbolFilter.Member))
      name += "_";
    this._structAdditions.Add(symbol, (name, path, model, declaration));
  }

  /// <summary>Imports each operator as a private function with its declared signature.</summary>
  private IEnumerable<IrFunction> StructAdditionBodies() {
    foreach (var (symbol, (name, file, semantics, declaration)) in this._structAdditions) {
      (path, model) = (file, semantics);
      IrFunction body;
      try {
        NoAwaitUsing(declaration);
        this.RefuseSkipLocalsInit(declaration);
        body = this.Function(name, false, symbol, declaration, declaration.ParameterList.Parameters, null, null, declaration.Body, declaration.ExpressionBody?.Expression);
        RefuseDangling(body, declaration);
      } catch (UnsupportedException unsupported) {
        this.Report(unsupported);
        continue;
      }

      yield return body;
    }
  }

  private IrExpr? StructAddition(ExpressionSyntax expression, IrType type) {
    if (this._structAdditions.Count == 0 || expression is not BinaryExpressionSyntax binary || !binary.IsKind(SyntaxKind.AddExpression))
      return null;

    if (model.Inner.GetOperation(binary) is not IBinaryOperation { OperatorMethod: { } method } addition
        || !this._structAdditions.TryGetValue(method, out var function))
      return null;

    if (addition.IsLifted)
      throw new UnsupportedException(binary, "a lifted user-defined addition");

    return new IrCall(function.Name, type, [this.Value(binary.Left), this.Value(binary.Right)]);
  }

}
