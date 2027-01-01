using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>Rebuilds the statements and the expressions of a function, those inside closures and values with statements among them.</summary>
internal abstract class CppMapper {

  /// <summary>What stands in place of an expression.</summary>
  protected abstract IrExpr Value(IrExpr expression);

  /// <summary>What stands in place of a statement.</summary>
  protected virtual IrStmt Statement(IrStmt statement) => statement is IrBlock block
    ? this.Block(block)
    : IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Value)], [.. IrTree.Blocks(statement).Select(this.Block)]);

  /// <summary>What stands in place of a block.</summary>
  protected virtual IrBlock Block(IrBlock block) => new([.. block.Statements.Select(this.Statement)]) { Origins = block.Origins };

  /// <summary>The expression with its operands and the statements inside it rebuilt.</summary>
  protected IrExpr Inside(IrExpr expression) => expression switch {
    IrLambda lambda => lambda with { Body = this.Block(lambda.Body) },
    IrBlockValue value => new IrBlockValue(this.Block(value.Body), this.Value(value.Value)) { Origins = value.Origins },
    _ when IrTree.Operands(expression) is { Count: > 0 } operands => IrTree.With(expression, [.. operands.Select(this.Value)]),
    _ => expression
  };

}
