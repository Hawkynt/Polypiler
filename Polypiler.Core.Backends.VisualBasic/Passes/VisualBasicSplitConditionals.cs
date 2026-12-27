using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Passes;

/// <summary>
/// Writes a conditional that is the whole value of its statement, and has a statement inside an
/// expression in a branch, as an <c>If</c> with the statement in each branch (#3300):
/// <c>return this._key ? [...this._key] : null</c> needs no lambda then, and classic Visual Basic, which
/// has none, a form at all. The statements a branch evaluates first stand in front of its statement. It
/// runs before <see cref="IrBlockValues.Lower(IrModule, IrBlockValueForms)"/>, which has the block values left.
/// </summary>
internal static class VisualBasicSplitConditionals {

  /// <summary>The module with those conditionals split; a function without one is as it was.</summary>
  /// <param name="module">The module, before its block values are lowered.</param>
  /// <returns>The module.</returns>
  public static IrModule Run(IrModule module)
    => module.Functions.Any(IrBlockValues.Holds) ? module with { Functions = [.. module.Functions.Select(Split)] } : module;

  private static IrFunction Split(IrFunction function)
    => IrBlockValues.Holds(function) ? function with { Body = new Splitting(Written(function.Body)).Block(function.Body) } : function;

  /// <summary>
  /// The variables a body gives another value than their declaration does, in its lambdas and the statements
  /// inside its expressions too. A store into a field of an object leaves the variable that holds it.
  /// </summary>
  private static HashSet<IrLocal> Written(IrBlock body) {
    var nodes = IrTree.Nodes(body).ToList();
    var inner = nodes.Select(node => node switch {
      IrLambda lambda => lambda.Body,
      IrBlockValue value => value.Body,
      _ => null
    }).OfType<IrBlock>();
    return [
      .. inner.Prepend(body).SelectMany(IrBodies.Statements).OfType<IrAssign>().Select(assign => assign.Local),
      .. nodes.OfType<IrBind>().Select(bind => bind.Local),
      .. nodes.OfType<IrRef>().Select(reference => reference.Place).OfType<IrLocalRef>().Select(place => place.Local)
    ];
  }

  private sealed class Splitting(HashSet<IrLocal> written) {

    public IrBlock Block(IrBlock block) {
      var statements = new List<IrStmt>();
      foreach (var statement in block.Statements)
        this.Statement(statement, statements);

      return block with { Statements = statements };
    }

    private void Statement(IrStmt statement, List<IrStmt> into) {
      switch (statement) {
        case IrBlock block:
          into.Add(this.Block(block));
          break;
        case IrDeclare { Initializer: { } value } declare when Splits(value) && !Names(value, declare.Local):
          into.Add(declare with { Initializer = null });
          this.Store(value, chosen => new IrAssign(declare.Local, chosen), into);
          break;
        case IrReturn { Value: { } value } returned when Splits(value):
          this.Store(value, chosen => returned with { Value = chosen }, into);
          break;
        case IrAssign assign when Splits(assign.Value):
          this.Store(assign.Value, chosen => assign with { Value = chosen }, into);
          break;
        case IrGlobalAssign assign when Splits(assign.Value):
          this.Store(assign.Value, chosen => assign with { Value = chosen }, into);
          break;
        case IrFieldStore { Target: IrLocalRef target } store when Splits(store.Value) && !written.Contains(target.Local):
          this.Store(store.Value, chosen => store with { Value = chosen }, into);
          break;
        default:
          into.Add(IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)]));
          break;
      }
    }

    /// <summary>The statement for a value, in each branch of the conditionals it is made of.</summary>
    private void Store(IrExpr value, Func<IrExpr, IrStmt> store, List<IrStmt> into) {
      switch (value) {
        case IrBlockValue block when Splits(block):
          foreach (var inner in block.Body.Statements)
            this.Statement(inner, into);
          this.Store(block.Value, store, into);
          break;
        case IrConditional choice when Splits(choice):
          into.Add(new IrIf(this.Expression(choice.Condition), this.Branch(choice.WhenTrue, store), this.Branch(choice.WhenFalse, store)));
          break;
        default:
          into.Add(store(this.Expression(value)));
          break;
      }
    }

    private IrBlock Branch(IrExpr value, Func<IrExpr, IrStmt> store) {
      var statements = new List<IrStmt>();
      this.Store(value, store, statements);
      return new IrBlock(statements);
    }

    /// <summary>Whether a value is a conditional with a statement in a branch, or one after statements of its own.</summary>
    private static bool Splits(IrExpr value) => value switch {
      IrBlockValue block => Splits(block.Value),
      IrConditional choice => IrTree.Nodes(choice.WhenTrue).Concat(IrTree.Nodes(choice.WhenFalse)).Any(node => node is IrBlockValue),
      _ => false
    };

    private static bool Names(IrExpr value, IrLocal local)
      => IrTree.Nodes(value).Any(node => node is IrLocalRef reference && reference.Local == local || node is IrBind bind && bind.Local == local);

    /// <summary>An expression whose lambdas have their conditionals split.</summary>
    private IrExpr Expression(IrExpr expression) {
      if (expression is IrLambda lambda)
        return lambda with { Body = this.Block(lambda.Body) };

      var operands = IrTree.Operands(expression);
      var rebuilt = operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(this.Expression)]);
      return rebuilt is IrBlockValue block ? block with { Body = this.Block(block.Body) } : rebuilt;
    }

  }

}
