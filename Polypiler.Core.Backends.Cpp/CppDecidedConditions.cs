using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Passes;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The conditions that are constants: what a frontend gives for a test the types decide, <c>if (!this.buffer)</c>
/// of a buffer that is always there (#3451). <see cref="Decide"/> leaves out the test and what it switches off, in the
/// bodies of closures too, and <see cref="Tidy"/> what that leaves without a use.
/// </summary>
internal static class CppDecidedConditions {

  /// <summary>The module without the conditions that are constants.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Decide(IrModule module) {
    var functions = module.Functions.Select(function => {
      var body = new Walk(function).Block(function.Body);
      return ReferenceEquals(body, function.Body) ? function : function with { Body = body };
    }).ToList();
    return Same(functions, module.Functions) ? module : module with { Functions = functions };
  }

  /// <summary>
  /// The module without empty blocks, blocks that declare nothing and variables nothing reads (O0005). A function
  /// that still holds a block value keeps them: O0005 does not see what such a value assigns.
  /// </summary>
  /// <param name="module">The module.</param>
  public static IrModule Tidy(IrModule module)
    => new O0005DeadCode().Run(module, function => !IrBlockValues.Holds(function), (_, _) => { });

  private static bool Same<T>(IReadOnlyList<T> left, IReadOnlyList<T> right) where T : class
    => left.Count == right.Count && left.Zip(right).All(pair => ReferenceEquals(pair.First, pair.Second));

  /// <summary>The variables a statement brings into being, those of its blocks aside.</summary>
  /// <param name="statement">The statement.</param>
  public static IEnumerable<IrLocal> Declared(IrStmt statement) => statement switch {
    IrDeclare declaration => [declaration.Local],
    IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
    IrForEachSequence loop => [loop.Element],
    IrUsing scope => [scope.Resource],
    IrTry attempt => attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>(),
    _ => []
  };

  /// <summary>One function.</summary>
  /// <param name="function">The function.</param>
  private sealed class Walk(IrFunction function) {

    /// <summary>How many places bring a variable into being; counted when first asked for.</summary>
    private readonly Lazy<Dictionary<IrLocal, int>> _declared = new(() => function.Parameters
      .Concat(IrTree.Nodes(function.Body).Select(BodyOf).OfType<IrBlock>().Prepend(function.Body).SelectMany(IrBodies.Statements).SelectMany(Declared))
      .GroupBy(local => local).ToDictionary(group => group.Key, group => group.Count()));

    private static IrBlock? BodyOf(IrExpr node) => node switch {
      IrLambda lambda => lambda.Body,
      IrBlockValue value => value.Body,
      _ => null
    };

    /// <summary>A block without the conditions that are constants; the block itself where it has none.</summary>
    public IrBlock Block(IrBlock block) {
      var statements = block.Statements.SelectMany(this.Statement).ToList();
      return Same(statements, block.Statements) ? block : new IrBlock(statements);
    }

    private IEnumerable<IrStmt> Statement(IrStmt statement) {
      if (statement is IrBlock inner)
        return [this.Block(inner)];

      var expressions = IrTree.Expressions(statement);
      var written = expressions.Select(this.Expression).ToList();
      switch (statement) {
        case IrIf conditional when written[0] is IrConst condition:
          return (condition.Value != 0 ? conditional.Then : conditional.Else) is { } taken ? this.Spliced(this.Block(taken)) : [];
        // What the test does besides goes in front of the branch it takes.
        case IrIf conditional when written[0] is IrBinary test && CppWideRanges.Answer(test) is { } answer:
          var effects = new[] { test.Left, test.Right }.Where(operand => !IrPurity.IsPure(operand)).Select(operand => new IrExprStmt(operand) { Origins = statement.Origins });
          return [.. effects, .. (answer ? conditional.Then : conditional.Else) is { } reached ? this.Spliced(this.Block(reached)) : []];
        case IrWhile or IrFor when written[0] is IrConst { Value: 0 }:
          return [];
        // What a decided choice leaves of it, x = x !== undefined ? x : 0, does nothing; a volatile store releases.
        case IrAssign assign when written[0] is IrLocalRef { Local: var kept } && kept == assign.Local:
        case IrGlobalAssign store when written[0] is IrGlobalRef { Global: { IsVolatile: false } held } && held == store.Global:
          return [];
      }

      var blocks = IrTree.Blocks(statement);
      var bodies = blocks.Select(this.Block).ToList();
      return [Same(written, expressions) && Same(bodies, blocks) ? statement : IrTree.With(statement, written, bodies)];
    }

    /// <summary>The statements of the branch taken: in the block around it, unless a variable it declares has a namesake in the function.</summary>
    private IReadOnlyList<IrStmt> Spliced(IrBlock branch)
      => branch.Statements.OfType<IrDeclare>().Any(declaration => this._declared.Value[declaration.Local] > 1) ? [branch] : branch.Statements;

    /// <summary>An expression without the conditions that are constants; itself where it has none.</summary>
    private IrExpr Expression(IrExpr expression) {
      var operands = IrTree.Operands(expression);
      var written = operands.Select(this.Expression).ToList();
      if (!Same(written, operands))
        expression = IrTree.With(expression, written);

      if (BodyOf(expression) is { } body && this.Block(body) is var decided && !ReferenceEquals(decided, body))
        return expression is IrLambda lambda
          ? lambda with { Body = decided, Captures = IrLambda.Of(lambda.Parameters, lambda.ReturnType, lambda.Locals, decided).Captures }
          : (IrBlockValue)expression with { Body = decided };

      return Decided(expression) ?? expression;
    }

    /// <summary>What a condition or a choice on a constant is, its operands decided already; <see langword="null"/> where it has to be computed.</summary>
    private static IrExpr? Decided(IrExpr expression) => expression switch {
      // Whatever x does: x && true and x || false are x, which O0001 says of an x without an effect.
      IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr, Right: IrConst right } logical when (right.Value != 0) == (logical.Op == IrBinaryOp.LogicalAnd) => logical.Left,
      IrBinary comparison when CppWideRanges.Answer(comparison) is { } answer && IrPurity.IsPure(comparison) => new IrConst(IrType.Bool, answer ? 1 : 0),
      IrUnary { Op: IrUnaryOp.LogicalNot } or IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual or IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } or IrConditional => O0001ConstantFolding.Fold(expression),
      IrIntrinsic { Op: IrIntrinsicOp.StrEquals, Arguments: [IrConditional choice, IrStrConst text] } => Chosen(choice, text.Value),
      IrIntrinsic { Op: IrIntrinsicOp.StrEquals, Arguments: [IrStrConst text, IrConditional choice] } => Chosen(choice, text.Value),
      _ => null
    };

    /// <summary>
    /// What a choice between two texts compared with a text asks (#4880): <c>(x is null ? "object" : "string") == "string"</c>, the
    /// <c>typeof</c> of a value that may be missing, is <c>!(x is null)</c>. Alternatives that answer alike leave the condition only where it has no effect.
    /// </summary>
    private static IrExpr? Chosen(IrConditional choice, string text) => choice switch {
      { WhenTrue: IrStrConst first, WhenFalse: IrStrConst second } when (first.Value == text) is var isFirst && isFirst == (second.Value == text)
        => IrPurity.IsPure(choice.Condition) ? new IrConst(IrType.Bool, isFirst ? 1 : 0) : null,
      { WhenTrue: IrStrConst first, WhenFalse: IrStrConst } when first.Value == text => choice.Condition,
      { WhenTrue: IrStrConst, WhenFalse: IrStrConst, Condition: IrUnary { Op: IrUnaryOp.LogicalNot } negation } => negation.Operand,
      { WhenTrue: IrStrConst, WhenFalse: IrStrConst } => new IrUnary(IrUnaryOp.LogicalNot, choice.Condition),
      _ => null
    };

  }

}
