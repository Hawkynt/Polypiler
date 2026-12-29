using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// String fields and automatic string properties of classes (#3616). C# starts them as <c>null</c>. Where an
/// initializer gives one a string, or every constructor does in a statement of its body before anything could read it,
/// nothing sees that <c>null</c>; any other may be <c>null</c> (#4346). A field of a tuple with a text, and one whose
/// type is a type parameter, is refused by name there.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>
  /// Whether a type written in a class is the one of a field the IR compares two records by: any but a static field and a
  /// computed property of a record, and none of a record that compares by a function of its own (#4406).
  /// </summary>
  private bool IsCompared(SyntaxNode type) => type.FirstAncestorOrSelf<TypeDeclarationSyntax>() is RecordDeclarationSyntax record && !this._ownEquality.Contains(model.GetDeclaredSymbol(record)!) && type.FirstAncestorOrSelf<MemberDeclarationSyntax>() switch {
    FieldDeclarationSyntax field => !field.Modifiers.Any(SyntaxKind.StaticKeyword),
    PropertyDeclarationSyntax property => property.AccessorList?.Accessors.Any(accessor => accessor.Body is null && accessor.ExpressionBody is null) == true,
    _ => true
  };

  /// <summary>Notes the string fields of a class, whose fields have been made, that something may read while they are <c>null</c>.</summary>
  private void StringFields(IReadOnlyList<MemberDeclarationSyntax> members, bool hasPrimaryConstructor) {
    var unset = members.SelectMany(member => member switch {
      FieldDeclarationSyntax field => field.Declaration.Variables.Where(variable => variable.Initializer is null).Select(variable => (Node: (SyntaxNode)variable, Symbol: model.GetDeclaredSymbol(variable)!)),
      PropertyDeclarationSyntax { Initializer: null } property => [(property, model.GetDeclaredSymbol(property)!)],
      _ => []
    }).Where(member => this._fields.TryGetValue(member.Symbol, out var field) && (field.Type.IsString || this.IsHeldValue(field.Type))).ToList();
    if (unset.Count == 0)
      return;

    // A constructor that chains leaves the fields to the one it calls. A primary constructor and an implicit one assign nothing.
    var constructors = members.OfType<ConstructorDeclarationSyntax>().Where(constructor => constructor.Initializer?.IsKind(SyntaxKind.ThisConstructorInitializer) != true).ToList();
    var left = constructors.Select(constructor => this.LeftNull(constructor, unset.Select(member => member.Symbol))).ToList();
    foreach (var (node, symbol) in unset)
      if (hasPrimaryConstructor || left.Count == 0 || left.Any(fields => fields.Contains(symbol)))
        if (this._fields[symbol].Type.IsString && !symbol.ContainingType.IsGenericType) {
          this._nullTexts.Add(symbol);
          this._nullFields.Add(this._fields[symbol]);
        } else
          throw new UnsupportedException(node, $"{(this._fields[symbol].Type.IsString ? "a string field that may be null" : $"a field of a {(this.IsHeldTuple(this._fields[symbol].Type) ? "tuple" : "struct")} with a text or a collection that may have no value")}, {symbol.Name}");
  }

  /// <summary>The fields among some that a constructor has not assigned when something could read them, or at its end.</summary>
  private HashSet<ISymbol> LeftNull(ConstructorDeclarationSyntax constructor, IEnumerable<ISymbol> fields) {
    var unset = fields.ToHashSet(SymbolEqualityComparer.Default);
    foreach (var part in constructor.Body?.Statements.AsEnumerable<SyntaxNode>() ?? [constructor.ExpressionBody!.Expression]) {
      var assignment = (part is ExpressionStatementSyntax statement ? statement.Expression : part) as AssignmentExpressionSyntax;
      var targets = assignment is not { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } ? []
        : (assignment.Left is TupleExpressionSyntax tuple ? tuple.Arguments.Select(argument => argument.Expression) : [assignment.Left])
          .Select(target => (Name: OwnName(target), model.GetSymbolInfo(target).Symbol)).Where(target => target.Name is not null && target.Symbol is not null && unset.Contains(target.Symbol)).ToList();
      if (part.DescendantNodesAndSelf().Any(node => !targets.Any(target => target.Name == node) && this.MayRead(node, unset)))
        return unset;

      unset.ExceptWith(targets.Select(target => target.Symbol!));
      if (unset.Count == 0)
        break;
    }

    return unset;
  }

  /// <summary>The name of a member of the object itself, <c>F</c> or <c>this.F</c>; <see langword="null"/> for anything else.</summary>
  private static IdentifierNameSyntax? OwnName(ExpressionSyntax expression) => expression switch {
    IdentifierNameSyntax name => name,
    MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax name } => name,
    _ => null
  };

  /// <summary>
  /// Whether a node of a constructor leads to a read of a field that is not assigned yet: it names one, calls a
  /// method or an accessor on the object or a local function, hands the object on, or skips the statements behind it.
  /// </summary>
  private bool MayRead(SyntaxNode node, HashSet<ISymbol> unset) => node switch {
    ReturnStatementSyntax or GotoStatementSyntax => true,
    ThisExpressionSyntax or BaseExpressionSyntax => node.Parent is not MemberAccessExpressionSyntax,
    SimpleNameSyntax name => model.GetSymbolInfo(name).Symbol is (IFieldSymbol or IPropertySymbol or IMethodSymbol) and { IsStatic: false } member
      && (unset.Contains(member) || !this._fields.ContainsKey(member) && IsOfTheObject(name)),
    _ => false
  };

  /// <summary>Whether a name is one of a member of the object itself: alone, or behind <c>this.</c> or <c>base.</c>.</summary>
  private static bool IsOfTheObject(SimpleNameSyntax name)
    => name.Parent is not MemberAccessExpressionSyntax access || access.Name != name || access.Expression is ThisExpressionSyntax or BaseExpressionSyntax;

}
