using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>ref</c> variables that name an element of an array or a span (#4222). The declaration evaluates the array and
/// the index once and keeps both; from then on the variable is that element wherever it is read, written or passed
/// on. No variable of the IR stands for it, so nothing is copied and nothing has to be written back.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The element each <c>ref</c> variable names, of an array and at an index that keep their values as long as it is in scope.</summary>
  private readonly Dictionary<ISymbol, IrArrayLoad> _elements = new(SymbolEqualityComparer.Default);

  /// <summary>The element a name stands for, or <see langword="null"/> where it is no such variable.</summary>
  private IrArrayLoad? ElementNamed(ExpressionSyntax name)
    => this._elements.Count > 0 && model.GetSymbolInfo(name).Symbol is { } symbol && this._elements.TryGetValue(symbol, out var element) ? new(element.Array, element.Index) : null;

  /// <summary>The element a name stands for where it is written, which one of a table of the module never is.</summary>
  private IrArrayLoad? ElementWritten(ExpressionSyntax name)
    => (name is IdentifierNameSyntax ? this.ElementNamed(name) : this.ElementBehind(name)) is { } element ? Writable(element, name) : null;

  /// <summary>An element that is written, which is none of a table of the module.</summary>
  private static IrArrayLoad Writable(IrArrayLoad element, ExpressionSyntax place)
    => element.Array is IrConstRef table ? throw new UnsupportedException(place, $"a write to the static readonly array '{table.Constant.Name}'") : element;

  /// <summary>Declares a <c>ref</c> variable; an index outside its array traps here, whether the variable is used or not.</summary>
  private void ReferenceDeclaration(ILocalSymbol symbol, VariableDeclaratorSyntax variable, List<IrStmt> into) {
    // The compiler requires the initializer, and that it is a ref expression.
    var reference = (RefExpressionSyntax)variable.Initializer!.Value;
    if (this.ReferenceMethod(Bare(reference.Expression)) is not null) {
      this.OriginDeclaration(symbol, variable, Bare(reference.Expression), into);
      return;
    }

    if (Bare(reference.Expression) is not ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: >= 1 } element
        || model.GetTypeInfo(element.Expression).Type is not { } owner || !(owner is IArrayTypeSymbol || IsTruthSpan(owner) || this.ViewType(owner, element) is not null))
      throw this.Reference(reference);

    if (owner is IArrayTypeSymbol { Rank: > 1 })
      throw new UnsupportedException(reference, $"a ref variable of an element of {owner.ToDisplayString()}");

    var type = this.Map(symbol.Type, reference);
    if (!IsScalar(type))
      throw new UnsupportedException(reference, $"a ref variable of the type {symbol.Type.ToDisplayString()}");

    this.StepsInFront(element, into);
    var outer = this._moving;
    this._moving = [.. outer, .. this.MovedInScope(variable), .. this.CursorFieldsIn(element)];
    var (array, index) = this.Written(this.Read(element.Expression), element, into, true);
    this._moving = outer;
    this._elements[symbol] = new(array, index);
    if (!this.IsReadNext(symbol, variable))
      into.Add(new IrExprStmt(new IrArrayLoad(array, index)));
  }

  /// <summary>The variables written while a variable is in scope, from its own declaration on.</summary>
  private IEnumerable<IrLocal> MovedInScope(VariableDeclaratorSyntax variable) {
    var holder = variable.FirstAncestorOrSelf<StatementSyntax>()!;
    while (holder.Parent is LabeledStatementSyntax labelled)
      holder = labelled;

    return Neighbours(holder) is { } list ? this.MovedBy(holder, list[^1]) : this.MovedBy(holder);
  }

  /// <summary>The fields of cursors an expression reads, which a member called on the cursor may write.</summary>
  private IEnumerable<IrLocal> CursorFieldsIn(ExpressionSyntax expression) => expression.DescendantNodesAndSelf().OfType<ExpressionSyntax>()
    .Where(node => model.GetSymbolInfo(node).Symbol is IFieldSymbol or IPropertySymbol)
    .Select(this.VariableOf).OfType<IrLocal>();

  /// <summary>The statements a statement stands among, or <see langword="null"/> for one that is the body of another or its head.</summary>
  private static SyntaxList<StatementSyntax>? Neighbours(StatementSyntax statement) => statement.Parent switch {
    BlockSyntax block => block.Statements,
    SwitchSectionSyntax section => section.Statements,
    _ => null
  };

  /// <summary>
  /// Whether the statement behind the declaration reads the variable always, and before anything that has an effect or
  /// traps: the index is checked there then, and the declaration needs no read of its own.
  /// </summary>
  private bool IsReadNext(ILocalSymbol symbol, VariableDeclaratorSyntax variable) {
    if (variable.Parent is not VariableDeclarationSyntax { Variables.Count: 1, Parent: LocalDeclarationStatementSyntax holder } || Neighbours(holder) is not { } list)
      return false;

    var next = list.IndexOf(holder) + 1;
    var root = next == list.Count ? null : list[next] switch {
      LocalDeclarationStatementSyntax { Declaration.Variables: [{ Initializer.Value: var value }] } => value,
      IfStatementSyntax choice => choice.Condition,
      ReturnStatementSyntax result => result.Expression,
      ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Left: IdentifierNameSyntax } assignment } => assignment.Right,
      ExpressionStatementSyntax statement => statement.Expression,
      _ => null
    };
    return root is not null && root.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(name
      => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, symbol)
        && !(name.Parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } stored && stored.Left == name)
        && name.Parent is not ArgumentSyntax { RefKindKeyword.RawKind: not 0 }
        && this.RunsFirst(name, root, new Effects([], new(SymbolEqualityComparer.Default), false)));
  }

}
