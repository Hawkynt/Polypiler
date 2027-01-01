using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Deconstruction of tuples (#3105): <c>var (a, b) = F()</c>, <c>(a, b) = (b, a)</c>, <c>foreach (var (a, b) in …)</c>.
/// C# evaluates what the targets are made of from the left, then the right side, then stores from the left. A
/// literal on the right side is never made a struct or an object.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>What takes one element: the type it is converted to, the store, and the variable where the target is one.</summary>
  private sealed record ElementTarget(IrType Type, Func<IrExpr, IrStmt> Write, IrLocal? Variable);

  /// <summary>Lowers the deconstruction of a tuple as a statement; <see langword="false"/> for any other expression.</summary>
  private bool Deconstruction(ExpressionSyntax statement, List<IrStmt> into) {
    if (statement is not AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } assignment)
      return false;

    var places = Elements(assignment.Left);
    if (places.Length == 0)
      return false;

    RefuseNested(places);
    var right = Bare(assignment.Right);
    if (right is AssignmentExpressionSyntax || (right is not TupleExpressionSyntax && model.GetTypeInfo(right).Type is not INamedTypeSymbol { IsTupleType: true }))
      return false;

    var outer = this._moving;
    this._moving = this.EffectsOf(assignment).Variables;
    var targets = new List<ElementTarget?>();
    foreach (var place in places)
      targets.Add(this.TargetOf(place, right, targets.Count == 0, into));

    if (right is TupleExpressionSyntax literal) {
      this._moving = outer;
      this.StoreLiteral(literal, targets, places.All(IsNew), into);
      return true;
    }

    if (this.EntryOf(right) is var (table, position)) {
      var index = this.Once(this.ArrayIndex(position), into);
      this._moving = outer;
      this.StoreEntry(table, index, targets, right, into);
      return true;
    }

    var value = this.Once(this.Value(right), into);
    this._moving = outer;
    this.StoreFields(value, targets, into);
    return true;

    static bool IsNew(SyntaxNode place) => place is VariableDesignationSyntax or DeclarationExpressionSyntax;
  }

  private static void RefuseNested(IEnumerable<SyntaxNode> places) {
    if (places.FirstOrDefault(place => place is ParenthesizedVariableDesignationSyntax or TupleExpressionSyntax or DeclarationExpressionSyntax { Designation: ParenthesizedVariableDesignationSyntax }) is { } nested)
      throw new UnsupportedException(nested, "a nested deconstruction");
  }

  /// <summary>What an element is stored to, evaluated as far as C# evaluates it before the right side; <see langword="null"/> for a discard.</summary>
  private ElementTarget? TargetOf(SyntaxNode place, ExpressionSyntax? right, bool isFirst, List<IrStmt> into) {
    if (((place as DeclarationExpressionSyntax)?.Designation ?? place) is VariableDesignationSyntax designation) {
      if (designation is not SingleVariableDesignationSyntax single)
        return null;

      var symbol = (ILocalSymbol)model.GetDeclaredSymbol(single)!;
      var local = this.Local(symbol.Name, this.Map(symbol.Type, single));
      this._variables[symbol] = local;
      return new(local.Type, value => new IrDeclare(local, value), local);
    }

    var expression = (ExpressionSyntax)place;
    if (this.IsDiscard(expression))
      return null;

    var target = this.Target(expression, into, true);
    // C# takes the address of these here, which checks the index before anything is stored.
    if ((this.IsAddressed(expression) || IsArrayElement(expression)) && !this.IsCheckedAnyway(expression, right!, isFirst))
      into.Add(new IrExprStmt(target.Read()));

    return new(this.Map(model.GetTypeInfo(expression).Type, expression), target.Write, this.VariableOf(expression));

    bool IsArrayElement(ExpressionSyntax element) => element is ElementAccessExpressionSyntax access && model.GetTypeInfo(access.Expression).Type is IArrayTypeSymbol;
  }

  /// <summary>
  /// Whether the check of a target is seen no earlier than its store or the reads of the right side make it: a
  /// swap reads the very elements it writes, and nothing goes before the first store where the values and the targets only name variables and constants.
  /// </summary>
  private bool IsCheckedAnyway(ExpressionSyntax target, ExpressionSyntax right, bool isFirst) {
    if (right is not TupleExpressionSyntax literal || right.Parent is not AssignmentExpressionSyntax { Left: TupleExpressionSyntax targets })
      return false;

    var values = literal.Arguments.Select(argument => argument.Expression).ToList();
    var none = new Effects([], new(SymbolEqualityComparer.Default), false);
    return (isFirst && values.Concat(targets.Arguments.SelectMany(other => Parts(other.Expression))).All(value => this.IsStill(value, none)))
      || (values.Any(value => SyntaxFactory.AreEquivalent(value, target)) && values.All(value => targets.Arguments.Any(other => SyntaxFactory.AreEquivalent(other.Expression, value))));
  }

  /// <summary>
  /// The elements of a literal, each evaluated and converted, then stored. New variables take them directly, as
  /// nothing on the right side can name one; elsewhere a value that something behind it could change waits in a temporary.
  /// </summary>
  private void StoreLiteral(TupleExpressionSyntax literal, List<ElementTarget?> targets, bool allNew, List<IrStmt> into) {
    var outer = this._moving;
    var moving = this.EffectsOf(literal).Variables;
    var stores = new List<IrStmt>();
    for (var index = 0; index < targets.Count; ++index) {
      var element = literal.Arguments[index].Expression;
      this.StepsInFront(element, into);
      var value = this.Value(element);
      if (targets[index] is not { } target) {
        if (!IsMereRead(value))
          into.Add(new IrExprStmt(value));

        continue;
      }

      value = this.Converted(value, target.Type);
      if (allNew) {
        into.Add(target.Write(value));
        continue;
      }

      this._moving = [.. moving, .. targets.Take(index).Select(earlier => earlier?.Variable).OfType<IrLocal>()];
      stores.Add(target.Write(value is IrStrConst or IrNull or IrNone ? value : this.Once(value, into)));
      this._moving = outer;
    }

    into.AddRange(stores);
  }

  /// <summary>Stores the fields of a tuple that is a variable, from the left.</summary>
  private void StoreFields(IrExpr tuple, IEnumerable<ElementTarget?> targets, List<IrStmt> into) {
    foreach (var (target, field) in targets.Zip(TupleFields(tuple.Type)))
      if (target is not null)
        into.Add(target.Write(this.Converted(new IrFieldLoad(tuple, field), target.Type)));
  }

  /// <summary>Whether a loop deconstructs the elements of an array of tuples.</summary>
  private bool IsTupleLoop(ForEachVariableStatementSyntax loop)
    => model.GetTypeInfo(loop.Expression).Type is IArrayTypeSymbol { Rank: 1, ElementType: INamedTypeSymbol { IsTupleType: true } };

  /// <summary>The variables of a loop, declared at the start of a pass with the fields of the element.</summary>
  private void DeconstructElement(ForEachVariableStatementSyntax loop, IrLocal element, List<IrStmt> into) {
    var places = Elements(loop.Variable);
    RefuseNested(places);
    this.StoreFields(new IrLocalRef(element), places.Select(place => this.TargetOf(place, null, false, into)), into);
  }

}
