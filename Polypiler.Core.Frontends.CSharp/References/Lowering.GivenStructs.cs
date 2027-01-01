using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>out</c> parameters of a struct type (#4475). C# lets a function give such a struct field by field; the IR
/// knows a parameter as written once the whole of it is, and a field alone has no place before that. So the whole
/// struct has to be given in front of each write of a field.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>Refuses an <c>out</c> struct one of whose fields is written where the whole of it may not be given yet, and one that has no field.</summary>
  private void RefuseGivenByField(IParameterSymbol symbol, ParameterSyntax parameter, SyntaxNode? body) {
    if (symbol.RefKind != RefKind.Out || symbol.Type is not { TypeKind: TypeKind.Struct, SpecialType: SpecialType.None } || body is null)
      return;

    // C# asks for no value of a struct that holds nothing.
    if (!symbol.Type.DeclaringSyntaxReferences.IsEmpty && !symbol.Type.GetMembers().Any(member => member is IFieldSymbol { IsStatic: false }))
      throw new UnsupportedException(parameter, $"the out parameter {symbol.Name} of a struct without fields");

    var fields = body.DescendantNodes().OfType<IdentifierNameSyntax>()
      .Where(name => name.Parent is MemberAccessExpressionSyntax access && access.Expression == name && IsWritten(access) && SymbolEqualityComparer.Default.Equals(model.Inner.GetSymbolInfo(name).Symbol, symbol));
    if (fields.Any(field => !this.IsGivenBefore(field, symbol)))
      throw new UnsupportedException(parameter, $"the out parameter {symbol.Name} of a struct, which is given field by field");
  }

  /// <summary>Whether a field, or a field of the field, is assigned, stepped or passed on to be written.</summary>
  private static bool IsWritten(ExpressionSyntax place) => place.Parent switch {
    MemberAccessExpressionSyntax access when access.Expression == place => IsWritten(access),
    ParenthesizedExpressionSyntax inner => IsWritten(inner),
    AssignmentExpressionSyntax assignment => assignment.Left == place,
    PrefixUnaryExpressionSyntax step => step.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression,
    PostfixUnaryExpressionSyntax step => step.Kind() is SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression,
    ArgumentSyntax { Parent: TupleExpressionSyntax tuple } => IsWritten(tuple),
    ArgumentSyntax argument => argument.RefKindKeyword.Kind() is SyntaxKind.RefKeyword or SyntaxKind.OutKeyword,
    _ => false
  };

  /// <summary>Whether a statement in front of a node, in its block or in one around it, or the condition of an <c>if</c> around it gives the parameter on every path.</summary>
  private bool IsGivenBefore(SyntaxNode node, IParameterSymbol symbol) => node.Ancestors().OfType<StatementSyntax>().Any(statement => {
    IEnumerable<SyntaxNode> before = statement.Parent switch {
      BlockSyntax block => block.Statements.TakeWhile(other => other != statement),
      SwitchSectionSyntax section => section.Statements.TakeWhile(other => other != statement),
      IfStatementSyntax choice => [choice.Condition],
      _ => []
    };
    return before.Any(other => (other is ExpressionSyntax condition ? model.Inner.AnalyzeDataFlow(condition) : model.Inner.AnalyzeDataFlow((StatementSyntax)other))!.AlwaysAssigned.Contains(symbol, SymbolEqualityComparer.Default));
  });
}
