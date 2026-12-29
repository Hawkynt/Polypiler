using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The functions of a module with every node in one place only. The passes in front of the writer use a node again where
/// they need its value twice, and what the writer proves of a read holds for one place (<see cref="GoProvenNull"/>): a
/// node that stands in two of them counts as proven only where both are. So whatever is met a second time is copied. The
/// program stays the same; variables, fields, functions and constants are named, not copied.
/// </summary>
public sealed class GoSingleNodes {

  private readonly HashSet<object> _met = new(ReferenceEqualityComparer.Instance);

  private GoSingleNodes() { }

  /// <summary>The module with the copies; the module itself where no node stands twice.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module to write.</returns>
  public static IrModule Run(IrModule module) {
    var nodes = new GoSingleNodes();
    var functions = module.Functions.Select(function => nodes.Block(function.Body) is var body && ReferenceEquals(body, function.Body) ? function : function with { Body = body }).ToList();
    return IsSame(module.Functions, functions) ? module : module with { Functions = functions };
  }

  private static bool IsSame<T>(IReadOnlyList<T> old, IReadOnlyList<T> now) where T : class => old.Zip(now).All(pair => ReferenceEquals(pair.First, pair.Second));

  private IrBlock Block(IrBlock block) {
    var statements = block.Statements.Select(this.Statement).ToList();
    return IsSame(block.Statements, statements) ? block : block with { Statements = statements };
  }

  private IrStmt Statement(IrStmt statement) {
    if (statement is IrBlock block)
      return this.Block(block);

    var (oldValues, oldBlocks) = (IrTree.Expressions(statement), IrTree.Blocks(statement));
    List<IrExpr> values = [.. oldValues.Select(this.Value)];
    List<IrBlock> blocks = [.. oldBlocks.Select(this.Block)];
    if (!IsSame(oldValues, values) || !IsSame(oldBlocks, blocks))
      return IrTree.With(statement, values, blocks);

    return this._met.Add(statement) ? statement : statement with { };
  }

  private IrExpr Value(IrExpr expression) {
    var copied = expression switch {
      // Nothing is proven of a constant, and a table has thousands.
      IrConst => expression,
      IrLambda lambda => this.Block(lambda.Body) is var body && ReferenceEquals(body, lambda.Body) ? lambda : lambda with { Body = body },
      IrBlockValue value => this.Block(value.Body) is var body && this.Value(value.Value) is var last && ReferenceEquals(body, value.Body) && ReferenceEquals(last, value.Value)
        ? value : new IrBlockValue(body, last) { Origins = value.Origins },
      _ when IrTree.Operands(expression) is { Count: > 0 } old && old.Select(this.Value).ToList() is var operands && !IsSame(old, operands) => IrTree.With(expression, operands),
      _ => expression
    };
    return !ReferenceEquals(copied, expression) || expression is IrConst || this._met.Add(expression) ? copied : expression with { };
  }

}
