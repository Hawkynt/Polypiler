using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// The statements inside expressions as the writer takes them (#3044). Legalization leaves the call of a lambda
/// where the source assigns inside an expression (<see cref="IrBlockValues"/>). Go writes the statements of
/// such a lambda in front of the statement that holds the call, where it writes a step as well, so its
/// variables are the function's own and no closure captures anything.
/// </summary>
internal static class GoBlockValues {

  /// <summary>The module with every lambda that is called where it is made a block value, in the bodies of its functions.</summary>
  /// <param name="module">The module, verified.</param>
  /// <returns>The module to write; an initializer of a global, which has no room for statements, keeps its lambdas.</returns>
  public static IrModule Restore(IrModule module) => module with { Functions = [.. module.Functions.Select(Restore)] };

  private static IrFunction Restore(IrFunction function) {
    if (!IrTree.Nodes(function.Body).Any(node => InPlace(node) is not null))
      return function;

    var restoring = new Restoring(function);
    var body = restoring.Block(function.Body);
    return function with { Locals = [.. function.Locals, .. restoring.Moved], Body = body };
  }

  /// <summary>The blocks directly in a statement: its own and the bodies of the block values of its expressions, not those of its lambdas.</summary>
  public static IEnumerable<IrBlock> Blocks(IrStmt statement) => IrTree.Expressions(statement).SelectMany(Bodies).Concat(IrTree.Blocks(statement));

  private static IEnumerable<IrBlock> Bodies(IrExpr expression) {
    var inner = IrTree.Operands(expression).SelectMany(Bodies);
    return expression is IrBlockValue block ? inner.Prepend(block.Body) : inner;
  }

  /// <summary>The lambda a call makes and calls at once, without parameters, that ends only by the value at its end; <see langword="null"/> for any other expression.</summary>
  private static IrLambda? InPlace(IrExpr expression)
    => expression is IrInvoke { Callee: IrLambda { Parameters.Count: 0, Body.Statements: [.., IrReturn { Value: { } value }] } lambda }
      && value.Type == expression.Type && !lambda.Body.Statements.SkipLast(1).Any(Leaves) ? lambda : null;

  private static bool Leaves(IrStmt statement) => statement is IrReturn or IrYield or IrYieldBreak or IrYieldFrom
    || (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement).SelectMany(inner => inner.Statements)).Any(Leaves);

  /// <summary>Restores the block values of one function. A variable whose name the function has already takes the next free one.</summary>
  private sealed class Restoring {

    private readonly HashSet<IrLocal> _taken;

    /// <summary>The variables of the lambdas around the node that have another name in the function.</summary>
    private Dictionary<IrLocal, IrLocal> _renamed = [];

    /// <summary>The variables that are now those of the function, or of the closure being restored.</summary>
    public List<IrLocal> Moved { get; private set; } = [];

    public Restoring(IrFunction function) {
      var nodes = IrTree.Nodes(function.Body).ToList();
      var restored = nodes.Select(InPlace).OfType<IrLambda>().ToHashSet<IrLambda>(ReferenceEqualityComparer.Instance);
      this._taken = [.. function.Parameters, .. function.Locals, .. nodes.OfType<IrLambda>().Where(lambda => !restored.Contains(lambda)).SelectMany(lambda => lambda.Parameters.Concat(lambda.Locals))];
    }

    private IrLocal Of(IrLocal local) => this._renamed.GetValueOrDefault(local, local);

    public IrBlock Block(IrBlock block) => block with { Statements = [.. block.Statements.Select(this.Statement)] };

    private IrStmt Statement(IrStmt statement) {
      if (statement is IrBlock block)
        return this.Block(block);

      return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)]) switch {
        IrDeclare declaration => declaration with { Local = this.Of(declaration.Local) },
        IrAssign assignment => assignment with { Local = this.Of(assignment.Local) },
        IrFor loop => loop with { PerIteration = [.. loop.PerIteration.Select(this.Of)] },
        IrForEachCollection loop => loop with { Element = loop.Element is { } element ? this.Of(element) : null, Value = loop.Value is { } value ? this.Of(value) : null },
        IrForEachSequence loop => loop with { Element = this.Of(loop.Element) },
        IrTry attempt => attempt with { Catches = [.. attempt.Catches.Select(clause => clause with { Local = clause.Local is { } caught ? this.Of(caught) : null })] },
        var other => other
      };
    }

    private IrExpr Expression(IrExpr expression) => InPlace(expression) is { } lambda ? this.Value(lambda) : expression switch {
      IrLambda closure => this.Closure(closure),
      IrLocalRef reference when this._renamed.ContainsKey(reference.Local) => reference with { Local = this.Of(reference.Local) },
      IrBind bind => bind with { Local = this.Of(bind.Local), Value = this.Expression(bind.Value) },
      _ when IrTree.Operands(expression) is { Count: > 0 } operands => IrTree.With(expression, [.. operands.Select(this.Expression)]),
      _ => expression
    };

    private IrBlockValue Value(IrLambda lambda) {
      var outer = this._renamed;
      this._renamed = new(outer);
      foreach (var local in lambda.Locals) {
        var own = local;
        for (var number = 2; !this._taken.Add(own); ++number)
          own = local with { Name = $"{local.Name}{number}" };

        this._renamed[local] = own;
        this.Moved.Add(own);
      }

      var body = this.Block(lambda.Body with { Statements = [.. lambda.Body.Statements.SkipLast(1)] });
      var value = this.Expression(((IrReturn)lambda.Body.Statements[^1]).Value!);
      this._renamed = outer;
      return new IrBlockValue(body, value);
    }

    /// <summary>A closure that stays one: its own variables hide those of the lambdas around it, and keep their names.</summary>
    private IrLambda Closure(IrLambda closure) {
      var (outer, moved) = (this._renamed, this.Moved);
      this._renamed = new(outer.Where(pair => !closure.Parameters.Contains(pair.Key) && !closure.Locals.Contains(pair.Key)));
      this.Moved = [];
      var body = this.Block(closure.Body);
      IReadOnlyList<IrLocal> locals = [.. closure.Locals, .. this.Moved];
      (this._renamed, this.Moved) = (outer, moved);
      return closure with { Captures = IrClosures.Free(closure.Parameters, locals, body), Locals = locals, Body = body };
    }

  }

}
