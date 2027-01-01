using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// Steps of parameters passed by reference (#3041) and of fields of <c>this</c> (#3093) whose value is used, as in
/// <c>data[pos++]</c>. The step is a store no expression of the IR is, so it runs in front of the statement:
/// only where C# takes it always and once, and where nothing C# evaluates before it could trap or change. The same
/// holds for a step of a field of another object or of a struct and of an element of a collection (#3859).
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The value of each step taken, and of each joined collection made, in front of the statement it stands in.</summary>
  private readonly Dictionary<ExpressionSyntax, IrExpr> _stepped = [];

  /// <summary>
  /// Takes the steps of parameters passed by reference and of fields of <c>this</c> in an expression, the stores to anything but a variable, the checks of the capacities of
  /// collections, the collections joined of spreads and elements and those copied from another in front of the statement that begins with it. The first step that cannot be moved ends this, and is refused where its value is read.
  /// </summary>
  /// <param name="root">The expression.</param>
  /// <param name="into">The statements in front of it.</param>
  /// <param name="behind">Receives the steps of pointers the caller takes behind the statement, or <see langword="null"/> where nothing can stand there.</param>
  private void StepsInFront(ExpressionSyntax root, List<IrStmt> into, List<ExpressionSyntax>? behind = null) {
    var candidates = root.DescendantNodesAndSelf(node => node is not AnonymousFunctionExpressionSyntax && !(node is CollectionExpressionSyntax joined && IsJoined(joined)) && !this.IsFilled(node.Parent as BaseObjectCreationExpressionSyntax, node)).OfType<ExpressionSyntax>()
      .Where(node => node is BaseObjectCreationExpressionSyntax or WithExpressionSyntax || this.IsOfSharedPool(node, "Rent") || IsTested(node) || StepOf(node) is not null || IsJoined(node) || this.IsStoredInFront(node) && (node != root || behind is null)) // the statement itself is lowered behind this
      .OrderBy(node => node.Span.End); // a step in a capacity comes before its check
    foreach (var step in candidates) {
      if (step is BaseObjectCreationExpressionSyntax creation) {
        this.CapacityInFront(creation, root, into);
        this.CopyInFront(creation, root, into);
        this.MadeInFront(creation, root, into);
      } else if (step is InvocationExpressionSyntax rent)
        this.RentedInFront(rent, root, into);
      else if (step is CollectionExpressionSyntax collection)
        this.JoinInFront(collection, root, into);
      else if (step is WithExpressionSyntax copy)
        this.CopyInFrontOf(copy, root, into);
      else if (step is TupleExpressionSyntax tuple)
        this.PartsInFront(tuple, root, into);
      else if (step is AssignmentExpressionSyntax assignment && !this.StoreInFront(assignment, root, into))
        return;

      if (StepOf(step) is not { } operand)
        continue;

      if (this.IsSteppedAsPlace(operand)) {
        if (!this.RunsFirst(step, root, this.EffectsOf(step)))
          return;

        this.StepPlace(step, operand, into);
        continue;
      }

      if (!this.IsSteppedInFront(operand))
        continue;

      if (this.VariableOf(operand) is { Type.IsPointer: true } pointer) {
        if (!this.PointerStepBeside(step, pointer, root, into, behind))
          return;

        continue;
      }

      if (!this.RunsFirst(step, root, this.EffectsOf(step)))
        return;

      var increment = IsIncrement(step);
      if (step is PrefixUnaryExpressionSyntax)
        this.Step(operand, increment, into);

      var value = (IrLocalRef)this.Once(this.Value(operand), into);
      if (step is PostfixUnaryExpressionSyntax)
        this.Step(operand, increment, into);

      this._stepped[step] = value;
    }
  }

  /// <summary>Whether a step of an operand is a store of its own: a number behind a reference, or in a field of <c>this</c>, or a pointer.</summary>
  private bool IsSteppedInFront(ExpressionSyntax operand) {
    if (this.VariableOf(operand) is { } variable)
      return variable.IsReference ? IsNumber(variable.Type) : variable.Type.IsPointer;

    return this.IsFieldOfThis(operand) && IsNumber(this.Map(model.GetTypeInfo(operand).Type, operand));
  }

  private static bool IsNumber(IrType type) => type.IsInteger || type.IsFloat;

  /// <summary>Whether a step of an operand is a store to a place found once: a number in a field of another object or of a struct, or in an element of a collection.</summary>
  private bool IsSteppedAsPlace(ExpressionSyntax operand) => operand switch {
    ElementAccessExpressionSyntax { ArgumentList.Arguments.Count: 1 } element => this.CollectionOf(element.Expression) is not null || this.IndexerOf(element) is not null,
    ElementAccessExpressionSyntax element => this.IndexerOf(element) is not null,
    MemberAccessExpressionSyntax member => model.GetSymbolInfo(member).Symbol is IFieldSymbol or IPropertySymbol
      && !this.IsComputed(member) && !this.IsFieldOfThis(member) && this.VariableOf(member) is null && this.GlobalOf(member) is null,
    _ => false
  } && IsNumber(this.Map(model.GetTypeInfo(operand).Type, operand));

  /// <summary>Takes a step of such a place and keeps the value it has where it stands.</summary>
  private void StepPlace(ExpressionSyntax step, ExpressionSyntax operand, List<IrStmt> into) {
    var (read, write) = this.Target(operand, into, true);
    var isPostfix = step is PostfixUnaryExpressionSyntax;
    var before = isPostfix ? this.Once(read(), into) : read();
    var after = this.Stepped(before, operand, IsIncrement(step));
    if (!isPostfix)
      after = this.Once(after, into);

    into.Add(write(after));
    this._stepped[step] = isPostfix ? before : after;
  }

  /// <summary>Whether an expression names a field, or a property without accessors of its own, of <c>this</c>.</summary>
  private bool IsFieldOfThis(ExpressionSyntax expression)
    => expression is IdentifierNameSyntax or MemberAccessExpressionSyntax && model.GetSymbolInfo(expression).Symbol is { IsStatic: false } symbol && this.IsOwnField(expression, symbol);

  /// <summary>What a <c>++</c> or <c>--</c> steps, or <see langword="null"/> for any other expression.</summary>
  private static ExpressionSyntax? StepOf(ExpressionSyntax expression) => expression switch {
    PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression } prefix => prefix.Operand,
    PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PostIncrementExpression or (int)SyntaxKind.PostDecrementExpression } postfix => postfix.Operand,
    _ => null
  };

  private static bool IsIncrement(ExpressionSyntax step) => step.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PostIncrementExpression;

  /// <summary>Whether an expression evaluates a step in it always, once, and after nothing the step could change or that could trap.</summary>
  private bool RunsFirst(ExpressionSyntax step, ExpressionSyntax root, Effects effects)
    => this.RunsFirst(step, root, part => this.IsStill(part, effects), place => !this.IsAddressed(place));

  /// <summary>Whether an expression evaluates a step in it always, once, and after nothing but what may as well come after the step.</summary>
  /// <param name="step">The step.</param>
  /// <param name="root">The expression.</param>
  /// <param name="isStill">Whether an expression may be evaluated after the step.</param>
  /// <param name="isPlaceStill">Whether the place of an assignment may be found after the step, the expressions in it aside.</param>
  private bool RunsFirst(ExpressionSyntax step, ExpressionSyntax root, Func<ExpressionSyntax, bool> isStill, Func<ExpressionSyntax, bool> isPlaceStill) {
    for (SyntaxNode child = step; child != root; child = child.Parent!)
      if (!Before(child.Parent!, child))
        return false;

    return true;

    bool Before(SyntaxNode parent, SyntaxNode child) => parent switch {
      ParenthesizedExpressionSyntax or CastExpressionSyntax or CheckedExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax
        or ArgumentSyntax or ExpressionElementSyntax or MemberAccessExpressionSyntax or IsPatternExpressionSyntax => true,
      BinaryExpressionSyntax binary => child == binary.Left
        || (binary.Kind() is not (SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression or SyntaxKind.CoalesceExpression) && isStill(binary.Left)),
      ConditionalExpressionSyntax choice => child == choice.Condition,
      SwitchExpressionSyntax choice => child == choice.GoverningExpression,
      AssignmentExpressionSyntax assignment => child == assignment.Left || IsTargetStill(assignment, isStill, isPlaceStill),
      BaseArgumentListSyntax list => list.Arguments.TakeWhile(argument => argument != child).All(argument => isStill(argument.Expression)),
      // The elements of an argument may be lowered one by one, each with what goes in front of it.
      CollectionExpressionSyntax { Parent: not (ArgumentSyntax or ParenthesizedExpressionSyntax) } list => list.Elements.TakeWhile(element => element != child).All(element => element is ExpressionElementSyntax plain && isStill(plain.Expression)),
      ElementAccessExpressionSyntax element => child == element.Expression || isStill(element.Expression),
      InvocationExpressionSyntax call => child == call.Expression || this.IsReceiverStill(call.Expression, isStill),
      BaseObjectCreationExpressionSyntax creation => child == creation.ArgumentList,
      _ => false
    };
  }

  /// <summary>Whether what an assignment evaluates of its target before its right side can as well be evaluated after a step.</summary>
  private static bool IsTargetStill(AssignmentExpressionSyntax assignment, Func<ExpressionSyntax, bool> isStill, Func<ExpressionSyntax, bool> isPlaceStill) => assignment.Kind() switch {
    SyntaxKind.SimpleAssignmentExpression => WrittenPlaces(assignment).All(place => isPlaceStill(place) && Parts(place).All(isStill)),
    SyntaxKind.CoalesceAssignmentExpression => false,
    _ => isStill(assignment.Left)
  };

  /// <summary>Whether the object or the delegate a call is made on can as well be evaluated after a step; a static method has none.</summary>
  private bool IsReceiverStill(ExpressionSyntax called, Func<ExpressionSyntax, bool> isStill)
    => model.GetSymbolInfo(called).Symbol is IMethodSymbol method
      ? method is { IsStatic: true } or { MethodKind: MethodKind.LocalFunction } || called is not MemberAccessExpressionSyntax access || isStill(access.Expression)
      : isStill(called);

}
