using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Whether every row of <c>new T[n][]</c> has its value before anything can read one: .NET fills the
/// array with <c>null</c>, and where the statements behind it give the rows on every path (#3122, #4343) no
/// one ever sees that. An exception may leave them early: a local array is out of reach then, and the
/// object whose constructor threw is held by nobody.
/// </summary>
/// <param name="model">The semantic model of the file.</param>
/// <param name="place">What holds the array.</param>
/// <param name="count">The number of rows, as the creation writes it.</param>
internal sealed partial class RowFill(SemanticModel model, RowFill.Place place, ExpressionSyntax count) {

  /// <summary>The number of rows where it is a constant.</summary>
  private readonly int? _count = Constant(model, count);

  /// <summary>The statements between the creation and the last row lie in this block, from the index on.</summary>
  private (BlockSyntax Block, int From) _region;

  /// <summary>Whether a local function names the array.</summary>
  private bool? _isNamedByFunction;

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
        return new RowFill(model, new(model.GetDeclaredSymbol(local)!, [], [], block, true), count).IsGivenIn(block, block.Statements.IndexOf(declaration) + 1);
      case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax } declarator }:
        return IsGivenByConstructors(model, model.GetDeclaredSymbol(declarator)!, count);
      case EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property }:
        return IsGivenByConstructors(model, model.GetDeclaredSymbol(property)!, count);
      case AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Parent: ExpressionStatementSyntax { Parent: BlockSyntax block } statement } assignment
        when PlaceOf(model, assignment.Left, statement) is { } place:
        return new RowFill(model, place, count).IsGivenIn(block, block.Statements.IndexOf(statement) + 1);
      default:
        return false;
    }
  }

  private static int? Constant(SemanticModel model, ExpressionSyntax expression) => model.GetConstantValue(expression).Value as int?;

  /// <summary>Whether every constructor of a class gives the rows of an array the initializer of a member makes, itself or through the one it chains to.</summary>
  private static bool IsGivenByConstructors(SemanticModel model, ISymbol member, ExpressionSyntax count)
    => IsOwnMember(member) && IsHeldAlone(member.ContainingType) && member.ContainingType.InstanceConstructors.All(constructor => {
      if (constructor.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not ConstructorDeclarationSyntax source)
        return false;

      if (source.Initializer is { RawKind: (int)SyntaxKind.ThisConstructorInitializer })
        return true;

      // The names of the count mean something else in the constructor, unless it is a constant or a member.
      return source.Body is { } body && source.SyntaxTree == count.SyntaxTree && new RowFill(model, new(member, [], [], body, false), count).IsGivenIn(body, 0);
    });

  /// <summary>Whether the statements of a block give every row from an index on, before one that is missing can be read.</summary>
  private bool IsGivenIn(BlockSyntax block, int from) {
    this._region = (block, from);
    if (!this.IsHeldHere())
      return false;

    var given = new Given(0, []);
    foreach (var statement in block.Statements.Skip(from)) {
      if (this.After(statement, given) is not { } next)
        return false;

      if (next.IsAll)
        return this.IsKeptUntil(statement) && this.IsSteadyUntil(place.Variables, statement);

      given = next;
    }

    return false;
  }

}
