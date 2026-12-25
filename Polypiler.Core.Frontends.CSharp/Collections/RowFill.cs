using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Whether every row of <c>new T[n][]</c> has its value before anything can read one: .NET fills the
/// array with <c>null</c>, and where the statements behind it give the rows - a <c>for</c> over all of
/// them, stores at the constant indices 0, 1, 2 - no one ever sees that. An exception may leave them
/// early: a local array is out of scope then, and the object whose constructor threw is held by nobody.
/// </summary>
/// <param name="model">The semantic model of the file.</param>
/// <param name="rows">The local variable or the field that holds the array.</param>
/// <param name="count">The number of rows, as the creation writes it.</param>
internal sealed class RowFill(SemanticModel model, ISymbol rows, ExpressionSyntax count) {

  /// <summary>The number of rows where it is a constant.</summary>
  private readonly int? _count = Constant(model, count);

  /// <summary>The rows below this index have their value.</summary>
  private int _given;

  /// <summary>Whether a creation is one whose rows are all given before they are read.</summary>
  /// <param name="model">The semantic model of the file.</param>
  /// <param name="creation">The array creation, without an initializer.</param>
  /// <returns><see langword="true"/> where no missing row can be read.</returns>
  public static bool IsComplete(SemanticModel model, ArrayCreationExpressionSyntax creation) {
    var count = creation.Type.RankSpecifiers[0].Sizes[0];
    if (Constant(model, count) == 0)
      return true;

    switch (creation.Parent) {
      case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Variables.Count: 1, Parent: LocalDeclarationStatementSyntax { Parent: BlockSyntax block } declaration } } local }:
        var array = new RowFill(model, model.GetDeclaredSymbol(local)!, count);
        return !block.DescendantNodes().OfType<LocalFunctionStatementSyntax>().Any(function => array.Uses(function).Any())
          && array.LastOf(block, block.Statements.IndexOf(declaration) + 1) >= 0;
      case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax } declarator }
        when model.GetDeclaredSymbol(declarator) is IFieldSymbol { IsStatic: false } field:
        return IsHeldAlone(field.ContainingType) && field.ContainingType.InstanceConstructors.All(constructor => IsGivenBy(model, constructor, field, count));
      case AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Parent: ExpressionStatementSyntax { Parent: BlockSyntax { Parent: ConstructorDeclarationSyntax } body } statement } assignment
        when model.GetSymbolInfo(assignment.Left).Symbol is IFieldSymbol { IsStatic: false } field && IsOwn(assignment.Left):
        return IsHeldAlone(field.ContainingType) && new RowFill(model, field, count).IsGivenIn(body, body.Statements.IndexOf(statement) + 1);
      default:
        return false;
    }
  }

  private static int? Constant(SemanticModel model, ExpressionSyntax expression) => model.GetConstantValue(expression).Value as int?;

  /// <summary>Whether no other code holds an object of a class while its constructor runs, unless the constructor hands it out.</summary>
  private static bool IsHeldAlone(INamedTypeSymbol type) => type is { TypeKind: TypeKind.Class, IsRecord: false, BaseType.SpecialType: SpecialType.System_Object };

  /// <summary>Whether a constructor gives the rows of an array the initializer of a field makes, itself or through the one it chains to.</summary>
  private static bool IsGivenBy(SemanticModel model, IMethodSymbol constructor, IFieldSymbol field, ExpressionSyntax count) {
    if (constructor.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not ConstructorDeclarationSyntax source)
      return false;

    if (source.Initializer is { RawKind: (int)SyntaxKind.ThisConstructorInitializer })
      return true;

    // The names of the count mean something else in the constructor, unless it is a constant.
    return source.Body is { } body && source.SyntaxTree == count.SyntaxTree && new RowFill(model, field, count).IsGivenIn(body, 0);
  }

  /// <summary>Whether the body of a constructor gives the rows of a field, and hands the object to nobody before.</summary>
  private bool IsGivenIn(BlockSyntax body, int from) {
    var last = this.LastOf(body, from);
    return last >= 0 && body.Statements.Take(last + 1).All(this.IsKept);
  }

  /// <summary>The index of the statement that gives the last row, or -1 where a row may be missing when it is read.</summary>
  private int LastOf(BlockSyntax block, int from) {
    for (var index = from; index < block.Statements.Count; ++index) {
      var statement = block.Statements[index];
      if (this.IsLoopOverAll(statement, block.Statements[from]))
        return index;

      if (statement is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Left: ElementAccessExpressionSyntax target } store }
          && this.IndexOf(target) is { } at && Constant(model, at) == this._given && this.ReadsGiven(store.Right)) {
        if (++this._given == this._count)
          return index;
      } else if (!this.ReadsGiven(statement) || statement.DescendantNodesAndSelf().Any(node => node is GotoStatementSyntax))
        return -1;
    }

    return -1;
  }

  /// <summary>Whether a statement is a <c>for</c> that gives every row that is still missing, in order.</summary>
  private bool IsLoopOverAll(StatementSyntax statement, StatementSyntax first) {
    if (statement is not ForStatementSyntax {
      Declaration.Variables: [{ Initializer.Value: { } start } counter],
      Condition: BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LessThanExpression, Left: IdentifierNameSyntax tested, Right: var bound },
      Incrementors: [var step]
    } loop)
      return false;

    var index = model.GetDeclaredSymbol(counter)!;
    if (!(Constant(model, start) is >= 0 and var least && least <= this._given) || !this.Is(tested, index) || !this.IsStepOf(step, index) || !this.IsCount(bound, first, statement))
      return false;

    if (model.AnalyzeDataFlow(loop.Statement)!.WrittenInside.Contains(index, SymbolEqualityComparer.Default))
      return false;

    // A list, for a syntax list would hold a copy of the statement, which the model does not know.
    IReadOnlyList<StatementSyntax> body = loop.Statement is BlockSyntax block ? block.Statements : new List<StatementSyntax> { loop.Statement };
    var store = body.FirstOrDefault(candidate => candidate is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Left: ElementAccessExpressionSyntax target } }
      && this.IndexOf(target) is { } at && this.Is(at, index));
    if (store is null || LeavesEarly(loop, store))
      return false;

    var isGiven = false;
    foreach (var part in body) {
      SyntaxNode read = part == store ? ((AssignmentExpressionSyntax)((ExpressionStatementSyntax)part).Expression).Right : part;
      if (!this.ReadsGiven(read, index, least, isGiven))
        return false;

      isGiven |= part == store;
    }

    return true;
  }

  /// <summary>Whether a round of a loop may end, or the loop may, before a row has its value.</summary>
  private static bool LeavesEarly(ForStatementSyntax loop, StatementSyntax store) => loop.Statement.DescendantNodesAndSelf().Any(node => node switch {
    GotoStatementSyntax => true,
    BreakStatementSyntax => node.Ancestors().First(outer => IsLoop(outer) || outer is SwitchStatementSyntax) == loop,
    ContinueStatementSyntax => node.SpanStart < store.SpanStart && node.Ancestors().First(IsLoop) == loop,
    _ => false
  });

  private static bool IsLoop(SyntaxNode node) => node is ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax;

  private bool IsStepOf(ExpressionSyntax step, ISymbol index) => step switch {
    PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression } prefix => this.Is(prefix.Operand, index),
    PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PostIncrementExpression } postfix => this.Is(postfix.Operand, index),
    _ => false
  };

  /// <summary>
  /// Whether the bound of a loop is the number of rows: the length of the array, the same constant, or
  /// the same expression, whose variables nothing writes from the creation to the end of the loop.
  /// </summary>
  private bool IsCount(ExpressionSyntax bound, StatementSyntax first, StatementSyntax loop) {
    if (bound is MemberAccessExpressionSyntax { Name.Identifier.Text: "Length" } length && this.IsRows(length.Expression))
      return true;

    if (this._count is { } known)
      return Constant(model, bound) == known;

    var variables = new List<ISymbol>();
    var counted = new List<ISymbol>();
    if (!SyntaxFactory.AreEquivalent(bound, count) || !this.IsSteady(bound, variables) || !this.IsSteady(count, counted) || !variables.SequenceEqual(counted, SymbolEqualityComparer.Default))
      return false;

    var flow = model.AnalyzeDataFlow(first, loop)!;
    return !variables.Intersect(flow.WrittenInside.Concat(flow.CapturedInside).Concat(flow.CapturedOutside), SymbolEqualityComparer.Default).Any();
  }

  /// <summary>Whether an expression has one value as long as no one writes the variables it names, which are added to a list.</summary>
  private bool IsSteady(ExpressionSyntax expression, List<ISymbol> variables) {
    if (model.GetConstantValue(expression).HasValue)
      return true;

    switch (expression) {
      case ParenthesizedExpressionSyntax inner:
        return this.IsSteady(inner.Expression, variables);
      case CastExpressionSyntax { Type: PredefinedTypeSyntax } cast:
        return this.IsSteady(cast.Expression, variables);
      case BinaryExpressionSyntax binary:
        return this.IsSteady(binary.Left, variables) && this.IsSteady(binary.Right, variables);
      case MemberAccessExpressionSyntax { Name.Identifier.Text: "Length" } length when model.GetTypeInfo(length.Expression).Type is IArrayTypeSymbol or { SpecialType: SpecialType.System_String }:
        return this.IsSteady(length.Expression, variables);
      case IdentifierNameSyntax when model.GetSymbolInfo(expression).Symbol is ILocalSymbol { RefKind: RefKind.None } or IParameterSymbol { RefKind: RefKind.None } && !this.IsKeptByObject(expression):
        variables.Add(model.GetSymbolInfo(expression).Symbol!);
        return true;
      default:
        return false;
    }
  }

  /// <summary>Whether a name is a parameter of a primary constructor, which any member may write between two reads.</summary>
  private bool IsKeptByObject(ExpressionSyntax name)
    => model.GetSymbolInfo(name).Symbol is IParameterSymbol parameter && parameter.ContainingSymbol.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() is TypeDeclarationSyntax);

  /// <summary>Whether a node uses the array only to measure it or at a row that has its value.</summary>
  private bool ReadsGiven(SyntaxNode node, ISymbol? index = null, int least = 0, bool isGiven = false) => this.Uses(node).All(use => {
    if (use.Ancestors().TakeWhile(outer => outer != node.Parent).Any(outer => outer is AnonymousFunctionExpressionSyntax))
      return false;

    var array = use.Parent is MemberAccessExpressionSyntax member && member.Name == use ? member : (ExpressionSyntax)use;
    if (array.Parent is MemberAccessExpressionSyntax { Name.Identifier.Text: "Length" } && this.IsRows(array))
      return true;

    if (array.Parent is not ElementAccessExpressionSyntax element || this.IndexOf(element) is not { } at)
      return false;

    if (Constant(model, at) is { } row)
      return row >= 0 && row < this._given;

    return index is not null && (isGiven && this.Is(at, index)
      || at is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.SubtractExpression } before && this.Is(before.Left, index) && Constant(model, before.Right) is { } back && back >= (isGiven ? 0 : 1) && back <= least);
  });

  /// <summary>Whether a statement of a constructor keeps the object to itself and runs to its end: it uses <c>this</c> only for its fields.</summary>
  private bool IsKept(StatementSyntax statement) => !statement.DescendantNodesAndSelf().Any(node => node switch {
    ReturnStatementSyntax or GotoStatementSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseExpressionSyntax => true,
    ThisExpressionSyntax => node.Parent is not MemberAccessExpressionSyntax member || model.GetSymbolInfo(member).Symbol is not IFieldSymbol,
    SimpleNameSyntax => (node.Parent as MemberAccessExpressionSyntax)?.Name != node && model.GetSymbolInfo(node).Symbol is { IsStatic: false } and (IPropertySymbol or IEventSymbol or IMethodSymbol),
    _ => false
  });

  /// <summary>The index of an element of the array, <c>rows[index]</c>, or <see langword="null"/> for an element of anything else.</summary>
  private ExpressionSyntax? IndexOf(ElementAccessExpressionSyntax element)
    => element.ArgumentList.Arguments is [{ Expression: var index }] && this.IsRows(element.Expression) ? index : null;

  /// <summary>Whether an expression is the array: the variable, or the field of this object.</summary>
  private bool IsRows(ExpressionSyntax expression) => IsOwn(expression) && this.Is(expression, rows);

  private static bool IsOwn(ExpressionSyntax expression) => expression is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax };

  private bool Is(ExpressionSyntax expression, ISymbol symbol) => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(expression).Symbol, symbol);

  private IEnumerable<IdentifierNameSyntax> Uses(SyntaxNode node)
    => node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Where(name => name.Identifier.Text == rows.Name && this.Is(name, rows));

}
