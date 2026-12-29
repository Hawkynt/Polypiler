using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>What holds the array, who else may reach it, and how an expression uses it.</summary>
internal sealed partial class RowFill {

  /// <summary>A variable or a member of the object under construction, or a row below it: <c>root[i][j]</c>.</summary>
  /// <param name="Root">The local variable, the field or the auto-property.</param>
  /// <param name="Variables">The indices that lead to the array: a variable, or <see langword="null"/> for a constant.</param>
  /// <param name="Constants">The same indices: a constant, or <see langword="null"/> for a variable.</param>
  /// <param name="Scope">The block of the declaration of the variable, or the body of the constructor.</param>
  /// <param name="IsFresh">Whether the creation is the initializer of the variable, so no code before it, or in another round of a loop, knows the array.</param>
  internal sealed record Place(ISymbol Root, IReadOnlyList<ISymbol?> Variables, IReadOnlyList<int?> Constants, BlockSyntax Scope, bool IsFresh) {

    /// <summary>The number of indices behind the root.</summary>
    public int Depth => this.Variables.Count;

  }

  /// <summary>The place an assignment gives an array to, or <see langword="null"/> where other code may hold what contains it.</summary>
  private static Place? PlaceOf(SemanticModel model, ExpressionSyntax target, StatementSyntax statement) {
    var variables = new List<ISymbol?>();
    var constants = new List<int?>();
    for (; target is ElementAccessExpressionSyntax element; target = element.Expression) {
      if (element.ArgumentList.Arguments is not [{ Expression: var index }])
        return null;

      var constant = Constant(model, index);
      var variable = model.GetSymbolInfo(index).Symbol is ILocalSymbol { RefKind: RefKind.None } or IParameterSymbol { RefKind: RefKind.None } && !IsKeptByObject(model, index) ? model.GetSymbolInfo(index).Symbol : null;
      if (constant is null && variable is null)
        return null;

      constants.Insert(0, constant);
      variables.Insert(0, constant is null ? variable : null);
    }

    if (!IsOwn(target))
      return null;

    var root = model.GetSymbolInfo(target).Symbol;
    var scope = root switch {
      ILocalSymbol { RefKind: RefKind.None } local => (local.DeclaringSyntaxReferences[0].GetSyntax() as VariableDeclaratorSyntax)?.Parent?.Parent is LocalDeclarationStatementSyntax { Parent: BlockSyntax block } ? block : null,
      not null when IsOwnMember(root) && IsHeldAlone(root.ContainingType) => statement.Ancestors().OfType<MemberDeclarationSyntax>().First() is ConstructorDeclarationSyntax { Body: { } body } ? body : null,
      _ => null
    };
    return scope is not null && scope.Contains(statement) ? new(root!, variables, constants, scope, false) : null;
  }

  /// <summary>Whether a symbol is a field or an auto-property of an object, which no subclass replaces.</summary>
  private static bool IsOwnMember(ISymbol symbol) => symbol is { IsStatic: false } and (IFieldSymbol or IPropertySymbol { IsVirtual: false, IsOverride: false }) && (symbol is IFieldSymbol || IsAuto(symbol));

  /// <summary>Whether the compiler writes the accessors of a property, those of a parameter of a record among them.</summary>
  private static bool IsAuto(ISymbol property) => property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is ParameterSyntax || property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is PropertyDeclarationSyntax { AccessorList.Accessors: var accessors } && accessors.All(accessor => accessor is { Body: null, ExpressionBody: null })
    && property.ContainingType.GetMembers().OfType<IFieldSymbol>().Any(field => SymbolEqualityComparer.Default.Equals(field.AssociatedSymbol, property));

  /// <summary>Whether no other code holds an object of a class while its constructor runs, unless the constructor hands it out.</summary>
  private static bool IsHeldAlone(INamedTypeSymbol type) => type is { TypeKind: TypeKind.Class, IsRecord: false, BaseType.SpecialType: SpecialType.System_Object };

  /// <summary>Whether only the place holds the array until its rows are given: no closure, no handler of an exception and no other name reaches it.</summary>
  private bool IsHeldHere() {
    if (place.IsFresh)
      return true;

    if (this._region.Block.AncestorsAndSelf().TakeWhile(outer => outer != place.Scope).Any(outer => outer is TryStatementSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
      return false;

    if (place.Root is ILocalSymbol && this.Uses(place.Scope).Any(use => use.Ancestors().TakeWhile(outer => outer != place.Scope).Any(outer => outer is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)))
      return false;

    if (place.Depth == 0)
      return true;

    // Above the row, the arrays that lead to it are new ones no other name was given, in earlier rounds of a loop either.
    var end = this._region.Block.AncestorsAndSelf().TakeWhile(outer => outer != place.Scope).LastOrDefault(IsLoop)?.Span.End ?? this._region.Block.Statements[this._region.From - 1].SpanStart;
    return this.IsNewAtDeclaration() && this.Uses(place.Scope).Where(use => use.SpanStart < end).All(use => {
      var (array, depth) = this.Climb(use, place.Depth);
      return depth == place.Depth || IsMeasured(array) || array.Parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Right: ArrayCreationExpressionSyntax { Initializer: null }, Parent: ExpressionStatementSyntax } store && store.Left == array;
    });
  }

  /// <summary>Whether the declaration of the root gives it no array, or a new one without rows of its own.</summary>
  private bool IsNewAtDeclaration() {
    var value = place.Root.DeclaringSyntaxReferences[0].GetSyntax() switch {
      VariableDeclaratorSyntax declarator => declarator.Initializer?.Value,
      PropertyDeclarationSyntax property => property.Initializer?.Value,
      _ => null
    };
    return value is null or ArrayCreationExpressionSyntax { Initializer: null };
  }

  /// <summary>Whether the constructor, up to a statement, keeps the object to itself where a member of it holds the array.</summary>
  private bool IsKeptUntil(StatementSyntax last) {
    if (place.Root is ILocalSymbol)
      return true;

    return place.Scope.Statements.TakeWhile(statement => statement.SpanStart <= last.SpanStart).All(statement => this.IsKept(statement, []));
  }

  /// <summary>Whether a node uses <c>this</c> only for its fields, its auto-properties and for members that do the same and do not name the array.</summary>
  private bool IsKept(SyntaxNode node, HashSet<ISymbol> visited) => node.DescendantNodesAndSelf().All(part => part switch {
    GotoStatementSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseExpressionSyntax => false,
    ThisExpressionSyntax => part.Parent is MemberAccessExpressionSyntax member && this.IsKeptMember(model.GetSymbolInfo(member).Symbol, visited),
    SimpleNameSyntax => (part.Parent as MemberAccessExpressionSyntax)?.Name == part || part.Parent is NameEqualsSyntax or NameColonSyntax || IsOfNewObject(part)
      || model.GetSymbolInfo(part).Symbol is not ({ IsStatic: false } and (IPropertySymbol or IEventSymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary }) and var symbol) || this.IsKeptMember(symbol, visited),
    _ => true
  });

  /// <summary>Whether a name is a member an object initializer or a pattern names, of an object that is not this one.</summary>
  private static bool IsOfNewObject(SyntaxNode name) => name.Parent is AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } entry && entry.Left == name;

  private bool IsKeptMember(ISymbol? member, HashSet<ISymbol> visited) {
    if (member is IFieldSymbol || member is IPropertySymbol { IsVirtual: false, IsOverride: false } && IsAuto(member))
      return true;

    if (member is not (IMethodSymbol or IPropertySymbol) || member is not { IsVirtual: false, IsOverride: false, IsAbstract: false, DeclaringSyntaxReferences: [var reference] } || reference.SyntaxTree != model.SyntaxTree)
      return false;

    return !visited.Add(member) || !this.Uses(reference.GetSyntax()).Any() && this.IsKept(reference.GetSyntax(), visited);
  }

  /// <summary>Whether a node uses the array only to measure it or at a row that has its value.</summary>
  private bool ReadsGiven(SyntaxNode node, in Given given) {
    var state = given;
    return this.Uses(node).All(use => {
      if (use.Ancestors().TakeWhile(outer => outer != node.Parent).Any(outer => outer is AnonymousFunctionExpressionSyntax))
        return false;

      var (array, depth) = this.Climb(use, place.Depth);
      if (depth < place.Depth)
        return IsMeasured(array);

      return this.Compare(array) switch {
        true => IsMeasured(array) || array.Parent is ElementAccessExpressionSyntax { ArgumentList.Arguments: [{ Expression: var at }] } && this.Has(at, state),
        false => true,
        _ => false
      };
    }) && !this.CallsHidden(node);
  }

  /// <summary>Whether a node names a local function, where one of them names the array.</summary>
  private bool CallsHidden(SyntaxNode node)
    => (this._isNamedByFunction ??= place.Scope.DescendantNodes().OfType<LocalFunctionStatementSyntax>().Any(function => this.Uses(function).Any()))
      && node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(name => model.GetSymbolInfo(name).Symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction });

  /// <summary>Whether a row at an index has its value.</summary>
  private bool Has(ExpressionSyntax at, in Given given) {
    if (Constant(model, at) is { } row)
      return row >= 0 && given.Has(row);

    return given.Round is { } index && (given.IsRoundGiven && this.Is(at, index)
      || at is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.SubtractExpression } before && this.Is(before.Left, index) && Constant(model, before.Right) is > 0 && given.IsBelowGiven);
  }

  /// <summary>The outermost expression that reaches into the root with at most so many indices, and their number.</summary>
  private (ExpressionSyntax Array, int Depth) Climb(IdentifierNameSyntax use, int most) {
    var array = use.Parent is MemberAccessExpressionSyntax member && member.Name == use ? member : (ExpressionSyntax)use;
    var depth = 0;
    for (; depth < most && array.Parent is ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } element && element.Expression == array; ++depth)
      array = element;

    return (array, depth);
  }

  /// <summary>Whether <c>root[i][j]</c> is the array, is another one, or may be either.</summary>
  private bool? Compare(ExpressionSyntax array) {
    var isSame = true;
    for (var level = place.Depth - 1; level >= 0; --level) {
      var element = (ElementAccessExpressionSyntax)array;
      var at = element.ArgumentList.Arguments[0].Expression;
      array = element.Expression;
      if (place.Variables[level] is { } variable) {
        if (this.Is(at, variable))
          continue;

        if (at is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.SubtractExpression or (int)SyntaxKind.AddExpression } other && this.Is(other.Left, variable) && Constant(model, other.Right) is not (null or 0))
          return this.IsOwnArray(array) ? false : null;
      } else if (Constant(model, at) is { } constant) {
        if (constant == place.Constants[level])
          continue;

        return this.IsOwnArray(array) ? false : null;
      }

      isSame = false;
    }

    return isSame && IsOwn(array) ? true : null;
  }

  /// <summary>Whether what an index is taken of leads to the root of this object, not of another one.</summary>
  private bool IsOwnArray(ExpressionSyntax array) {
    while (array is ElementAccessExpressionSyntax element)
      array = element.Expression;

    return IsOwn(array);
  }

  private static bool IsMeasured(ExpressionSyntax array) => array.Parent is MemberAccessExpressionSyntax { Name.Identifier.Text: "Length" };

  /// <summary>The index of a row of the array, <c>rows[index]</c>, or <see langword="null"/> for an element of anything else.</summary>
  private ExpressionSyntax? IndexOf(ExpressionSyntax target)
    => target is ElementAccessExpressionSyntax { ArgumentList.Arguments: [{ Expression: var index }] } element && this.IsRows(element.Expression) ? index : null;

  /// <summary>Whether an expression is the array.</summary>
  private bool IsRows(ExpressionSyntax expression) {
    var root = expression;
    var depth = 0;
    for (; root is ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } element; ++depth)
      root = element.Expression;

    return depth == place.Depth && this.Is(root, place.Root) && this.Compare(expression) == true;
  }

  private static bool IsOwn(ExpressionSyntax expression) => expression is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax };

  private bool Is(ExpressionSyntax expression, ISymbol symbol) => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(expression).Symbol, symbol);

  private IEnumerable<IdentifierNameSyntax> Uses(SyntaxNode node)
    => node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Where(name => name.Identifier.Text == place.Root.Name && this.Is(name, place.Root));

}
