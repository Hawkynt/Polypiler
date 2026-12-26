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
  public static IrModule Tidy(IrModule module) {
    var tidied = new O0005DeadCode().Run(module, function => !IrBlockValues.Holds(function), (_, _) => { });
    var constructors = module.Types.OfType<IrClassType>().SelectMany(type => type.Constructors).Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);
    var chained = module.Functions.Where(function => constructors.Contains(function.Name)).ToDictionary(function => function.Name, function => Chain(function, constructors), StringComparer.Ordinal);
    var functions = tidied.Functions.Select(function => chained.GetValueOrDefault(function.Name) is { } chain && Chain(function, constructors) is null
      ? function with { Body = new IrBlock([chain, .. function.Body.Statements]) }
      : function).ToList();
    return tidied with { Functions = functions };
  }

  /// <summary>
  /// The call of another constructor a constructor begins with, or <see langword="null"/>. It says how the object is
  /// made, and stays where that constructor does nothing, which makes it dead code for O0005.
  /// </summary>
  private static IrStmt? Chain(IrFunction constructor, HashSet<string> constructors)
    => constructor.Body.Statements is [IrExprStmt { Expression: IrCall call } first, ..] && (constructors.Contains(call.Function) || IrExceptionClass.ConstructorOf(call.Function) is not null) ? first : null;

  private static bool Same<T>(IReadOnlyList<T> left, IReadOnlyList<T> right) where T : class
    => left.Count == right.Count && left.Zip(right).All(pair => ReferenceEquals(pair.First, pair.Second));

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

    private static IEnumerable<IrLocal> Declared(IrStmt statement) => statement switch {
      IrDeclare declaration => [declaration.Local],
      IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
      IrForEachSequence loop => [loop.Element],
      IrUsing scope => [scope.Resource],
      IrTry attempt => attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>(),
      _ => []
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
        case IrWhile or IrFor when written[0] is IrConst { Value: 0 }:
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
      _ => null
    };

  }

}
