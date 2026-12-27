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
/// only where C# takes it always and once, and where nothing C# evaluates before it could trap or change.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The value of each step taken, and of each joined collection made, in front of the statement it stands in.</summary>
  private readonly Dictionary<ExpressionSyntax, IrExpr> _stepped = [];

  /// <summary>
  /// Takes the steps of parameters passed by reference and of fields of <c>this</c> in an expression, the checks of the capacities of
  /// collections, the collections joined of spreads and elements and those copied from another in front of the statement that begins with it. The first step that cannot be moved ends this, and is refused where its value is read.
  /// </summary>
  private void StepsInFront(ExpressionSyntax root, List<IrStmt> into) {
    var candidates = root.DescendantNodesAndSelf(node => node is not AnonymousFunctionExpressionSyntax && !(node is CollectionExpressionSyntax joined && IsJoined(joined))).OfType<ExpressionSyntax>()
      .Where(node => node is BaseObjectCreationExpressionSyntax || StepOf(node) is not null || IsJoined(node))
      .OrderBy(node => node.Span.End); // a step in a capacity comes before its check
    foreach (var step in candidates) {
      if (step is BaseObjectCreationExpressionSyntax creation) {
        this.CapacityInFront(creation, root, into);
        this.CopyInFront(creation, root, into);
      } else if (step is CollectionExpressionSyntax collection)
        this.JoinInFront(collection, root, into);

      if (StepOf(step) is not { } operand || !this.IsSteppedInFront(operand))
        continue;

      if (!this.RunsFirst(step, root, this.EffectsOf(step)))
        return;

      var increment = step.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PostIncrementExpression;
      if (step is PrefixUnaryExpressionSyntax)
        this.Step(operand, increment, into);

      var value = (IrLocalRef)this.Once(this.Value(operand), into);
      if (step is PostfixUnaryExpressionSyntax)
        this.Step(operand, increment, into);

      this._stepped[step] = value;
    }
  }

  /// <summary>Whether a step of an operand is a store of its own: a number behind a reference, or in a field of <c>this</c>.</summary>
  private bool IsSteppedInFront(ExpressionSyntax operand) {
    if (this.VariableOf(operand) is { } variable)
      return variable.IsReference && IsNumber(variable.Type);

    return this.IsFieldOfThis(operand) && IsNumber(this.Map(model.GetTypeInfo(operand).Type, operand));

    static bool IsNumber(IrType type) => type.IsInteger || type.IsFloat;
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

  /// <summary>Whether an expression evaluates a step in it always, once, and after nothing the step could change or that could trap.</summary>
  private bool RunsFirst(ExpressionSyntax step, ExpressionSyntax root, Effects effects) {
    for (SyntaxNode child = step; child != root; child = child.Parent!)
      if (!Before(child.Parent!, child))
        return false;

    return true;

    bool Still(ExpressionSyntax expression) => this.IsStill(expression, effects);

    bool Before(SyntaxNode parent, SyntaxNode child) => parent switch {
      ParenthesizedExpressionSyntax or CastExpressionSyntax or CheckedExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax
        or ArgumentSyntax or ExpressionElementSyntax or MemberAccessExpressionSyntax or IsPatternExpressionSyntax => true,
      BinaryExpressionSyntax binary => child == binary.Left
        || (binary.Kind() is not (SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression or SyntaxKind.CoalesceExpression) && Still(binary.Left)),
      ConditionalExpressionSyntax choice => child == choice.Condition,
      SwitchExpressionSyntax choice => child == choice.GoverningExpression,
      AssignmentExpressionSyntax assignment => child == assignment.Left || this.IsTargetStill(assignment, effects),
      BaseArgumentListSyntax list => list.Arguments.TakeWhile(argument => argument != child).All(argument => Still(argument.Expression)),
      // The elements of an argument may be lowered one by one, each with what goes in front of it.
      CollectionExpressionSyntax { Parent: not (ArgumentSyntax or ParenthesizedExpressionSyntax) } list => list.Elements.TakeWhile(element => element != child).All(element => element is ExpressionElementSyntax plain && Still(plain.Expression)),
      ElementAccessExpressionSyntax element => child == element.Expression || Still(element.Expression),
      InvocationExpressionSyntax call => child == call.Expression || this.IsReceiverStill(call.Expression, effects),
      BaseObjectCreationExpressionSyntax creation => child == creation.ArgumentList,
      _ => false
    };
  }

  /// <summary>Whether what an assignment evaluates of its target before its right side can as well be evaluated after a step.</summary>
  private bool IsTargetStill(AssignmentExpressionSyntax assignment, Effects effects) => assignment.Kind() switch {
    SyntaxKind.SimpleAssignmentExpression => WrittenPlaces(assignment).All(place => !this.IsAddressed(place) && Parts(place).All(part => this.IsStill(part, effects))),
    SyntaxKind.CoalesceAssignmentExpression => false,
    _ => this.IsStill(assignment.Left, effects)
  };

  /// <summary>Whether the object or the delegate a call is made on can as well be evaluated after a step; a static method has none.</summary>
  private bool IsReceiverStill(ExpressionSyntax called, Effects effects)
    => model.GetSymbolInfo(called).Symbol is IMethodSymbol method
      ? method is { IsStatic: true } or { MethodKind: MethodKind.LocalFunction } || called is not MemberAccessExpressionSyntax access || this.IsStill(access.Expression, effects)
      : this.IsStill(called, effects);

}
