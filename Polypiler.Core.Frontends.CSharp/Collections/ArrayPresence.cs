using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Whether the source shows that a variable or a field holds an array and never <c>null</c> where a call resizes it
/// (#3591): its length is read before on every way to the call, or every write of it makes an array. A test for
/// <c>null</c> is left out there, which would make an optional value of the array in a target that tells the two apart.
/// </summary>
internal static class ArrayPresence {

  /// <summary>Whether a place is no <c>null</c> where a call that stands as a statement takes a reference to it.</summary>
  /// <param name="model">The semantic model of the tree.</param>
  /// <param name="call">The call.</param>
  /// <param name="place">The place, without parentheses.</param>
  /// <param name="size">The argument evaluated before the array is read.</param>
  /// <returns><see langword="true"/> only where the array is there.</returns>
  public static bool IsPresent(SemanticModel model, InvocationExpressionSyntax call, ExpressionSyntax place, ExpressionSyntax size) {
    if (SymbolOf(model, place) is not { } symbol)
      return false;

    if (!MayWrite(model, size, symbol) && Measures(model, size, symbol))
      return true;

    return IsMeasuredBefore(model, call, symbol) || (symbol is ILocalSymbol or IFieldSymbol && IsAlwaysMade(model, symbol));
  }

  /// <summary>The variable, the parameter or the field of <c>this</c> a place names, or <see langword="null"/> for one in another object.</summary>
  private static ISymbol? SymbolOf(SemanticModel model, ExpressionSyntax place)
    => place is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } ? model.GetSymbolInfo(place).Symbol : null;

  /// <summary>Whether evaluating an expression to its end always reads the length of the array.</summary>
  private static bool Measures(SemanticModel model, ExpressionSyntax? expression, ISymbol symbol) => expression switch {
    MemberAccessExpressionSyntax { Name.Identifier.Text: "Length", Expression: var measured } when SymbolEqualityComparer.Default.Equals(SymbolOf(model, measured), symbol) => true,
    MemberAccessExpressionSyntax member => Measures(model, member.Expression, symbol),
    ParenthesizedExpressionSyntax inner => Measures(model, inner.Expression, symbol),
    CastExpressionSyntax cast => Measures(model, cast.Expression, symbol),
    CheckedExpressionSyntax inner => Measures(model, inner.Expression, symbol),
    PrefixUnaryExpressionSyntax unary => Measures(model, unary.Operand, symbol),
    AssignmentExpressionSyntax { RawKind: not (int)SyntaxKind.CoalesceAssignmentExpression } assignment => Measures(model, assignment.Right, symbol),
    BinaryExpressionSyntax binary => Measures(model, binary.Left, symbol)
      || (binary.Kind() is not (SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression or SyntaxKind.CoalesceExpression) && Measures(model, binary.Right, symbol)),
    ConditionalExpressionSyntax choice => Measures(model, choice.Condition, symbol),
    InvocationExpressionSyntax call => call.ArgumentList.Arguments.Any(argument => Measures(model, argument.Expression, symbol)),
    _ => false
  };

  /// <summary>Whether a condition that held has read the length: both sides of <c>&amp;&amp;</c> were evaluated.</summary>
  private static bool MeasuresWhereTrue(SemanticModel model, ExpressionSyntax condition, ISymbol symbol) => condition is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression } both
    ? MeasuresWhereTrue(model, both.Left, symbol) || MeasuresWhereTrue(model, both.Right, symbol)
    : Measures(model, condition, symbol);

  /// <summary>
  /// Whether the length is read by a statement in front of the call or by the condition around it, with nothing
  /// between the two that could write the array.
  /// </summary>
  private static bool IsMeasuredBefore(SemanticModel model, InvocationExpressionSyntax call, ISymbol symbol) {
    for (var statement = call.Parent as StatementSyntax; statement is not null; statement = statement.Parent as StatementSyntax) {
      // A condition has just been evaluated where its body begins. Any other loop may come back from behind the call.
      if (statement.Parent is not BlockSyntax block)
        return statement.Parent switch { IfStatementSyntax test => test.Condition, WhileStatementSyntax loop => loop.Condition, _ => null } is { } condition
          && !MayWrite(model, condition, symbol) && MeasuresWhereTrue(model, condition, symbol);

      foreach (var earlier in block.Statements.TakeWhile(candidate => candidate != statement).Reverse())
        if (earlier is LabeledStatementSyntax || MayWrite(model, earlier, symbol))
          return false;
        else if (Evaluated(earlier).Any(expression => Measures(model, expression, symbol)))
          return true;
    }

    return false;
  }

  /// <summary>The expressions a statement that comes to its end has always evaluated.</summary>
  private static IEnumerable<ExpressionSyntax?> Evaluated(StatementSyntax statement) => statement switch {
    LocalDeclarationStatementSyntax declaration => declaration.Declaration.Variables.Select(variable => variable.Initializer?.Value),
    ExpressionStatementSyntax expression => [expression.Expression],
    IfStatementSyntax test => [test.Condition],
    WhileStatementSyntax loop => [loop.Condition],
    _ => []
  };

  /// <summary>Whether running a node may write the variable or the field: it names it as a target, or runs code of the source that may.</summary>
  private static bool MayWrite(SemanticModel model, SyntaxNode node, ISymbol symbol) {
    foreach (var inner in node.DescendantNodesAndSelf())
      if (inner is IdentifierNameSyntax name && model.GetSymbolInfo(name).Symbol is { } named && (IsComputed(named) || (WriteOf(name) is not null && SymbolEqualityComparer.Default.Equals(named, symbol))))
        return true;
      else if (inner is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or AwaitExpressionSyntax && !IsOfLibrary(model.GetSymbolInfo(inner).Symbol))
        return true;

    return false;
  }

  /// <summary>Whether a name is a property whose accessors are code of the source.</summary>
  private static bool IsComputed(ISymbol named) => named is IPropertySymbol { DeclaringSyntaxReferences.IsEmpty: false } property
    && !property.ContainingType.GetMembers().OfType<IFieldSymbol>().Any(field => SymbolEqualityComparer.Default.Equals(field.AssociatedSymbol, property));

  private static bool IsOfLibrary(ISymbol? method) => method is IMethodSymbol { MethodKind: not MethodKind.DelegateInvoke, DeclaringSyntaxReferences.IsEmpty: true, ContainingType.DeclaringSyntaxReferences.IsEmpty: true };

  /// <summary>
  /// Whether every write of a variable, or of a field only this source can write and that a constructor cannot leave
  /// empty, makes an array.
  /// </summary>
  private static bool IsAlwaysMade(SemanticModel model, ISymbol symbol) {
    symbol = symbol.OriginalDefinition;
    var declaration = (VariableDeclaratorSyntax?)symbol.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax()).FirstOrDefault(node => node is VariableDeclaratorSyntax);
    if (declaration is null)
      return false;

    // A struct may be made without its initializers.
    if (symbol is IFieldSymbol { ContainingType.TypeKind: not TypeKind.Class })
      return false;

    if (declaration.Initializer is { } initializer) {
      if (!IsMade(Of(declaration), initializer.Value))
        return false;
    } else if (symbol is IFieldSymbol unset && !IsMadeByConstructors(model, unset))
      return false;

    if (symbol is IFieldSymbol && IsVisible(symbol))
      return false;

    var scopes = symbol is IFieldSymbol ? model.Compilation.SyntaxTrees.Select(tree => tree.GetRoot()) : symbol.ContainingSymbol.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax());
    return scopes.SelectMany(scope => scope.DescendantNodes()).OfType<IdentifierNameSyntax>()
      .Where(name => name.Identifier.Text == symbol.Name && WriteOf(name) is not null && SymbolEqualityComparer.Default.Equals(Of(name).GetSymbolInfo(name).Symbol?.OriginalDefinition, symbol))
      .All(name => WriteOf(name) switch {
        AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Right: var value } => IsMade(Of(name), value),
        ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } => IsResize(Of(name).GetSymbolInfo(call).Symbol),
        _ => false
      });

    SemanticModel Of(SyntaxNode node) => node.SyntaxTree == model.SyntaxTree ? model : model.Compilation.GetSemanticModel(node.SyntaxTree);
  }

  /// <summary>Whether a method is <c>Array.Resize</c>.</summary>
  /// <param name="method">The method, or <see langword="null"/>.</param>
  public static bool IsResize(ISymbol? method) => method is IMethodSymbol { Name: "Resize", ContainingType.SpecialType: SpecialType.System_Array };

  private static bool IsVisible(ISymbol symbol) {
    for (var part = symbol; part is not INamespaceSymbol; part = part.ContainingSymbol)
      if (part.DeclaredAccessibility is Accessibility.Private or Accessibility.Internal or Accessibility.ProtectedAndInternal)
        return false;

    return true;
  }

  /// <summary>
  /// Whether each constructor of a class assigns a field without an initializer before code of the source could read
  /// it: by a statement of its own behind nothing but calls of the library and no way out.
  /// </summary>
  private static bool IsMadeByConstructors(SemanticModel model, IFieldSymbol field)
    => field.ContainingType is { BaseType.SpecialType: SpecialType.System_Object } type
      && type.InstanceConstructors.All(constructor => constructor.DeclaringSyntaxReferences is [var reference] && reference.GetSyntax() is ConstructorDeclarationSyntax { Initializer: null, Body: { } body }
        && Assigns(reference.SyntaxTree == model.SyntaxTree ? model : model.Compilation.GetSemanticModel(reference.SyntaxTree), body, field));

  private static bool Assigns(SemanticModel model, BlockSyntax body, IFieldSymbol field) {
    foreach (var statement in body.Statements) {
      if (statement is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } assignment }
          && SymbolEqualityComparer.Default.Equals(SymbolOf(model, assignment.Left)?.OriginalDefinition, field))
        return !MayWrite(model, assignment.Right, field);

      if (statement.DescendantNodesAndSelf().Any(node => node is ReturnStatementSyntax) || MayWrite(model, statement, field))
        return false;
    }

    return false;
  }

  /// <summary>Whether an expression always makes an array, or ends with an exception.</summary>
  private static bool IsMade(SemanticModel model, ExpressionSyntax value) => value switch {
    ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax or CollectionExpressionSyntax or InitializerExpressionSyntax or ThrowExpressionSyntax => true,
    ParenthesizedExpressionSyntax inner => IsMade(model, inner.Expression),
    ConditionalExpressionSyntax choice => IsMade(model, choice.WhenTrue) && IsMade(model, choice.WhenFalse),
    BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } coalesce => IsMade(model, coalesce.Right),
    // A part of an array is a copy of it.
    ElementAccessExpressionSyntax { ArgumentList.Arguments: [{ Expression: RangeExpressionSyntax }] } part => model.GetTypeInfo(part.Expression).Type is IArrayTypeSymbol,
    InvocationExpressionSyntax call => model.GetSymbolInfo(call).Symbol is IMethodSymbol { ReturnNullableAnnotation: NullableAnnotation.NotAnnotated, OriginalDefinition.ReturnType: IArrayTypeSymbol } method && IsOfLibrary(method),
    _ => false
  };

  /// <summary>
  /// The assignment, the step or the argument a name is written by, in a place such as <c>x</c>, <c>this.x</c> or
  /// <c>o.x</c>; <see langword="null"/> where it is only read.
  /// </summary>
  private static SyntaxNode? WriteOf(IdentifierNameSyntax name) {
    ExpressionSyntax whole = name.Parent is MemberAccessExpressionSyntax member && member.Name == name ? member : name;
    while (whole.Parent is ParenthesizedExpressionSyntax outer)
      whole = outer;

    return whole.Parent switch {
      AssignmentExpressionSyntax assignment when assignment.Left == whole => assignment,
      ArgumentSyntax { Parent: TupleExpressionSyntax } or RefExpressionSyntax => whole.Parent,
      ArgumentSyntax argument when argument.RefKindKeyword.Kind() is SyntaxKind.RefKeyword or SyntaxKind.OutKeyword => argument,
      _ => null
    };
  }

}
