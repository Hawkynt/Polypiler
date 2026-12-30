using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Patterns that give the value they test a name, <c>x is { } v</c> and <c>x is T v</c> where <c>T</c> is the type of
/// <c>x</c> without its <c>null</c> (#4524). The variable is what <c>x</c> was, <c>null</c> and all, assigned where it is
/// tested: C# lets it be read only where the pattern matched, so of a nullable value a read is the value it holds.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The variables of patterns on nullable values, each of which is read as the value it holds.</summary>
  private readonly HashSet<IrLocal> _heldNames = new(ReferenceEqualityComparer.Instance);

  /// <summary>What a pattern tests a value for beside that there is one.</summary>
  /// <param name="Members">The patterns of its members.</param>
  /// <param name="Name">The variable it gives the value, or <see langword="null"/>.</param>
  private readonly record struct ValuePattern(SeparatedSyntaxList<SubpatternSyntax> Members, SingleVariableDesignationSyntax? Name);

  /// <summary>A pattern that tests whether there is a value, and then its members, or <see langword="null"/> for one of another kind or for another type.</summary>
  private ValuePattern? ValueTested(PatternSyntax pattern) => pattern switch {
    RecursivePatternSyntax { PositionalPatternClause: null, PropertyPatternClause: { } members } tested when IsName(tested.Designation) && (tested.Type is null || this.IsOwnType(tested, tested.Type))
      => new(members.Subpatterns, tested.Designation as SingleVariableDesignationSyntax),
    DeclarationPatternSyntax tested when IsName(tested.Designation) && this.IsOwnType(tested, tested.Type) => new([], tested.Designation as SingleVariableDesignationSyntax),
    // The test of an object for a type is one of its own.
    TypePatternSyntax tested when this.IsOwnType(tested, tested.Type) && this.ReferenceOf(model.GetTypeInfo(tested.Type).Type) is null => new([], null),
    _ => null
  };

  private static bool IsName(VariableDesignationSyntax? designation) => designation is null or SingleVariableDesignationSyntax or DiscardDesignationSyntax;

  /// <summary>Whether a type a pattern names is that of the value it tests, without its <c>null</c>.</summary>
  private bool IsOwnType(PatternSyntax pattern, TypeSyntax type)
    => model.Inner.GetOperation(pattern) is IPatternOperation { InputType: var input } && this.IsTypeOf(input, type);

  /// <summary>Whether a type is that of a value that may be missing and is no object, without its <c>null</c>.</summary>
  private bool IsOwnType(ExpressionSyntax tested, TypeSyntax type)
    => model.GetTypeInfo(tested).Type is { } own && (IsNullableValue(own) || own.IsReferenceType && this.ReferenceOf(own) is null) && this.IsTypeOf(own, type);

  private bool IsTypeOf(ITypeSymbol? tested, TypeSyntax type)
    => SymbolEqualityComparer.Default.Equals(model.Close(IsNullableValue(tested) ? ((INamedTypeSymbol)tested!).TypeArguments[0] : tested), model.GetTypeInfo(type).Type);

  /// <summary>
  /// The value a pattern tests, assigned to the variable it names, and what is read from that after the test. The
  /// variable is declared at the start of the function, as that of an <c>out</c> argument is.
  /// </summary>
  private (IrExpr First, IrExpr Again) Named(SingleVariableDesignationSyntax name, IrExpr value) {
    var symbol = model.GetDeclaredSymbol(name)!;
    var member = name.FirstAncestorOrSelf<MemberDeclarationSyntax>()!;
    if (value.Type.IsOptional && member.DescendantNodes().OfType<ExpressionSyntax>().Select(WrittenBy).OfType<ExpressionSyntax>().Any(place => this.IsPartOf(place, symbol)))
      throw new UnsupportedException(name, "a pattern variable that is written");

    this.RefuseKeptInLoop(name, "a pattern variable of a loop");
    var variable = this.NamedLocal(name, value.Type);
    return (new IrBind(variable, value), new IrLocalRef(variable));
  }

  /// <summary>Refuses a variable a function in a loop keeps: every turn of the loop has one of its own in C#.</summary>
  private void RefuseKeptInLoop(SingleVariableDesignationSyntax name, string what) {
    var member = name.FirstAncestorOrSelf<MemberDeclarationSyntax>()!;
    if (name.Ancestors().TakeWhile(node => node != member).Any(IsLoop) && this.IsKeptByFunction(model.GetDeclaredSymbol(name)!, name))
      throw new UnsupportedException(name, $"{what} that a function in it keeps");
  }

  /// <summary>The variable a designation inside an expression declares, declared at the start of the function; one that is optional is read as the value it holds.</summary>
  private IrLocal NamedLocal(SingleVariableDesignationSyntax name, IrType type) {
    var variable = this.Local(this.OutName(name) is { IsShared: false, Name: var free } ? free : this.NumberedName(name), type);
    this._bound.Add(variable);
    this._variables[model.GetDeclaredSymbol(name)!] = variable;
    if (type.IsOptional)
      this._heldNames.Add(variable);

    return variable;
  }

  /// <summary>Whether a function inside the member that declares a variable, and not that around the node, reads or writes the variable.</summary>
  private bool IsKeptByFunction(ISymbol variable, SyntaxNode node)
    => node.FirstAncestorOrSelf<MemberDeclarationSyntax>()!.DescendantNodes().Where(inner => inner is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax && !inner.Contains(node))
      .SelectMany(inner => inner.DescendantNodes()).OfType<IdentifierNameSyntax>().Any(use => this.IsPartOf(use, variable));

  /// <summary>Whether a place is a variable, or a field of the struct in it.</summary>
  private bool IsPartOf(ExpressionSyntax place, ISymbol variable) {
    while (place is ParenthesizedExpressionSyntax or MemberAccessExpressionSyntax)
      place = place is MemberAccessExpressionSyntax member ? member.Expression : ((ParenthesizedExpressionSyntax)place).Expression;

    return place is TupleExpressionSyntax parts
      ? parts.Arguments.Any(part => this.IsPartOf(part.Expression, variable))
      : place is IdentifierNameSyntax name && name.Identifier.ValueText == variable.Name && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, variable);
  }

}
