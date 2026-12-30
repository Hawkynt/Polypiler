using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>?:</c> and <c>switch</c> expressions that choose between objects of several classes (#3964). A conditional
/// expression of the IR has the type of its first branch. A returned choice is an <c>if</c> with a return in each
/// branch, as a returned value needs no conversion to a base class; anywhere else the first branch goes through a
/// variable of the type of the whole.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>One of two values, of the type of the whole expression.</summary>
  private IrConditional Chosen(IrExpr condition, IrExpr whenTrue, IrExpr whenFalse, IrType type, ExpressionSyntax choice) {
    if (whenFalse.Type.IsAssignableTo(whenTrue.Type))
      return new IrConditional(condition, whenTrue, whenFalse);

    return whenTrue.Type.IsAssignableTo(type) && whenFalse.Type.IsAssignableTo(type)
      ? new IrConditional(condition, new IrBind(this.BoundLocal(type), whenTrue), whenFalse)
      : throw new UnsupportedException(choice, $"a choice between {whenTrue.Type} and {whenFalse.Type}");
  }

  /// <summary>Returns the object a choice between several classes gives; <see langword="false"/> for any other expression.</summary>
  private bool ReturnObjectChoice(ExpressionSyntax returned, List<IrStmt> into, Func<IrExpr, IrExpr>? convert) {
    var choice = Bare(returned);
    if (!this.IsObjectChoice(choice))
      return false;

    if (choice is ConditionalExpressionSyntax conditional) {
      this.StepsInFront(conditional.Condition, into);
      into.Add(new IrIf(this.Value(conditional.Condition), Arm(conditional.WhenTrue), null));
      this.Return(conditional.WhenFalse, into, convert);
      return true;
    }

    var selected = (SwitchExpressionSyntax)choice;
    this.StepsInFront(selected.GoverningExpression, into);
    var tests = this.SwitchTests(selected);
    for (var index = 0; index < tests.Count; ++index)
      into.Add(new IrIf(tests[index], Arm(selected.Arms[index].Expression), null));

    this.Return(selected.Arms[^1].Expression, into, convert);
    return true;

    IrBlock Arm(ExpressionSyntax arm) {
      var statements = new List<IrStmt>();
      this.Return(arm, statements, convert);
      return new IrBlock(statements);
    }
  }

  /// <summary>Whether an expression chooses between objects of more than one class.</summary>
  private bool IsObjectChoice(ExpressionSyntax expression)
    => expression is ConditionalExpressionSyntax or SwitchExpressionSyntax && this.ReferenceOf(model.GetTypeInfo(expression).ConvertedType) is not null
      && ArmsOf(expression).Select(arm => model.GetTypeInfo(arm).Type).OfType<ITypeSymbol>().Distinct(SymbolEqualityComparer.Default).Skip(1).Any();

  /// <summary>The values a choice gives, those of a choice that is one of them included.</summary>
  private static IEnumerable<ExpressionSyntax> ArmsOf(ExpressionSyntax expression) => Bare(expression) switch {
    ConditionalExpressionSyntax conditional => ArmsOf(conditional.WhenTrue).Concat(ArmsOf(conditional.WhenFalse)),
    SwitchExpressionSyntax selected => selected.Arms.SelectMany(arm => ArmsOf(arm.Expression)),
    var value => [value]
  };

}
