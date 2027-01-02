using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Passes;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0005 the Go backend runs over every function (#3113): a condition that is a constant
/// truth value - what a frontend gives for a test the types decide, <c>if (!this.buffer)</c> of a buffer that is
/// always there - is not tested, and what it switches off is left out, as is what stands behind a throw or a jump. A
/// <c>try</c> with a jump alone in it is that jump (#4819). It runs in front of the
/// legalization and once more in front of the writer, whose analyses see only what is left: Go refuses a variable nothing reads.
/// </summary>
public static partial class GoDecidedConditions {

  /// <summary>The module without the conditions that are constants.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    // In their order: a global whose first value changes is a new one, which what reads or writes it has to name.
    // A class names the globals of its static fields itself; beside one the first values stay.
    var renewed = new Dictionary<IrGlobal, IrGlobal>(ReferenceEqualityComparer.Instance);
    var globals = module.Types.OfType<IrClassType>().Any(type => type.StaticFields.Count > 0) ? module.Globals : module.Globals.Select(global => Global(global, renewed)).ToList();
    var functions = module.Functions.Select(function => {
      var body = new Walk(function.Parameters, IrTree.Nodes(function.Body), [function.Body], renewed).Block(function.Body);
      return ReferenceEquals(body, function.Body) ? function : function with { Body = body };
    }).ToList();
    if (renewed.Count == 0)
      return Same(functions, module.Functions) ? module : module with { Functions = functions };

    return module with { Functions = functions, Globals = globals };
  }

  /// <summary>A global with its first value decided, entered in <paramref name="renewed"/> where that makes it a new one.</summary>
  private static IrGlobal Global(IrGlobal global, Dictionary<IrGlobal, IrGlobal> renewed) {
    if (global.Initializer is not { } initializer)
      return global;

    var written = new Walk([], IrTree.Nodes(initializer), [], renewed).Expression(initializer);
    return ReferenceEquals(written, initializer) ? global : renewed[global] = global with { Initializer = written };
  }

  private static bool Same<T>(IReadOnlyList<T> left, IReadOnlyList<T> right) where T : class
    => left.Count == right.Count && left.Zip(right).All(pair => ReferenceEquals(pair.First, pair.Second));

  /// <summary>Whether a block never runs to its end.</summary>
  private static bool Leaves(IReadOnlyList<IrStmt> statements) => statements.Count > 0 && statements[^1] switch {
    IrReturn or IrYieldBreak or IrThrow or IrRethrow or IrBreak or IrContinue => true,
    IrBlock block => Leaves(block.Statements),
    // A jump that is all there is in a try, which nothing in it can keep from leaving (#4819).
    IrTry { Body.Statements: [var only] } => IsJump(only),
    IrIf { Else: { } otherwise } conditional => Leaves(conditional.Then.Statements) && Leaves(otherwise.Statements),
    _ => false
  };

  /// <summary>Whether a statement is a jump nothing can fail in. One in a try of its own is that jump already, unless a finally on the way could fail.</summary>
  private static bool IsJump(IrStmt statement) => statement is IrReturn { Value: null } or IrYieldBreak or IrBreak or IrContinue;

  /// <summary>Whether a statement yields a value of the iterator around it.</summary>
  private static bool Yields(IrStmt statement)
    => statement is IrYield or IrYieldBreak or IrYieldFrom || (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement).SelectMany(inner => inner.Statements)).Any(Yields);

  /// <summary>Whether a <c>continue</c> of the body, outside its inner loops, continues the loop.</summary>
  internal static bool Continues(IrBlock body) {
    bool Walk(IrStmt statement) => statement switch {
      IrContinue => true,
      IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence => false,
      IrBlock block => block.Statements.Any(Walk),
      _ => IrTree.Blocks(statement).Any(Walk)
    };

    return body.Statements.Any(Walk);
  }

  /// <summary>One function, or the initializer of a global.</summary>
  /// <param name="parameters">The parameters of the function.</param>
  /// <param name="nodes">Every expression, those in the bodies of closures and block values included.</param>
  /// <param name="bodies">The body of the function; none for a global.</param>
  /// <param name="renewed">The globals whose first value changed, by the ones they replace.</param>
  private sealed class Walk(IEnumerable<IrLocal> parameters, IEnumerable<IrExpr> nodes, IEnumerable<IrBlock> bodies, IReadOnlyDictionary<IrGlobal, IrGlobal> renewed) {

    /// <summary>How many places bring a variable into being; counted when first asked for.</summary>
    private readonly Lazy<Dictionary<IrLocal, int>> _declared = new(() => {
      var inner = nodes.Select(node => node switch {
        IrLambda lambda => lambda.Body,
        IrBlockValue value => value.Body,
        _ => null
      }).OfType<IrBlock>();
      return parameters.Concat(bodies.Concat(inner).SelectMany(IrBodies.Statements).SelectMany(Declared)).GroupBy(local => local).ToDictionary(group => group.Key, group => group.Count());
    });

    private static IEnumerable<IrLocal> Declared(IrStmt statement) => statement switch {
      IrDeclare declaration => [declaration.Local],
      IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
      IrForEachSequence loop => [loop.Element],
      IrTry attempt => attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>(),
      _ => []
    };

    /// <summary>A block without the conditions that are constants; the block itself where it has none.</summary>
    public IrBlock Block(IrBlock block) {
      var output = new List<IrStmt>();
      for (var at = 0; at < block.Statements.Count; ++at) {
        var kept = this.Statement(block.Statements[at], out var decided);
        output.AddRange(kept);
        // What stands behind a branch that always leaves was reachable by the text of the source alone, what stands
        // behind any other end not even so, and go vet reports it (#4562). A yield there still makes its function an iterator.
        if (Leaves(kept) && (decided || !block.Statements.Skip(at + 1).Any(Yields)))
          break;
      }

      return Same(output, block.Statements) ? block : new IrBlock(output);
    }

    private IReadOnlyList<IrStmt> Statement(IrStmt statement, out bool decided) {
      decided = false;
      if (statement is IrBlock inner)
        return [this.Block(inner)];

      if (statement is IrGlobalAssign assignment && renewed.TryGetValue(assignment.Global, out var global))
        statement = assignment with { Global = global };

      var expressions = IrTree.Expressions(statement);
      var written = expressions.Select(this.Expression).ToList();
      switch (statement) {
        case IrIf conditional when written[0] is IrConst condition:
          decided = true;
          return (condition.Value != 0 ? conditional.Then : conditional.Else) is { } taken ? this.Spliced(this.Block(taken)) : [];
        case IrWhile or IrFor when written[0] is IrConst { Value: 0 }:
          return [];
        // do { ...; break; } while (c): nothing reaches the test (#4925).
        case IrDoWhile { Body: var body } when written[0] is not IrConst { Value: not 0 } && Leaves(body.Statements) && !Continues(body):
          written = [_true];
          break;
      }

      var blocks = IrTree.Blocks(statement);
      var bodies = blocks.Select(this.Block).ToList();
      var rebuilt = Same(written, expressions) && Same(bodies, blocks) ? statement : IrTree.With(statement, written, bodies);
      // Nothing in it can fail, so no handler runs; one that yields still makes its function an iterator.
      return rebuilt is IrTry { Finally: null, Body.Statements: [var only] } guarded && IsJump(only) && !guarded.Catches.SelectMany(handler => handler.Body.Statements).Any(Yields) ? [only] : [rebuilt];
    }

    /// <summary>The statements of the branch taken: in the block around it, unless a variable it declares has a namesake in the function.</summary>
    private IReadOnlyList<IrStmt> Spliced(IrBlock branch)
      => branch.Statements.OfType<IrDeclare>().Any(declaration => this._declared.Value[declaration.Local] > 1) ? [branch] : branch.Statements;

    /// <summary>An expression without the conditions that are constants; itself where it has none.</summary>
    public IrExpr Expression(IrExpr expression) {
      if (expression is IrGlobalRef read)
        return renewed.TryGetValue(read.Global, out var global) ? read with { Global = global } : read;

      if (expression is IrLambda lambda) {
        var body = this.Block(lambda.Body);
        return ReferenceEquals(body, lambda.Body) ? lambda : lambda with { Body = body };
      }

      var operands = IrTree.Operands(expression);
      var written = operands.Select(this.Expression).ToList();
      if (!Same(written, operands))
        expression = IrTree.With(expression, written);

      if (expression is IrBlockValue value && this.Block(value.Body) is var statements && !ReferenceEquals(statements, value.Body))
        return value with { Body = statements };

      return Decided(expression) ?? expression;
    }

    /// <summary>What an operator on constants is, its operands decided already; <see langword="null"/> where it has to be computed.</summary>
    public static IrExpr? Decided(IrExpr expression) => expression switch {
      IrUnary { Op: IrUnaryOp.LogicalNot, Operand: IrConst operand } => operand with { Value = operand.Value == 0 ? 1 : 0 },
      // 1 == 0 of an argument that is always 1.
      IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual, Left: IrConst, Right: IrConst } => O0001ConstantFolding.Fold(expression),
      // k === null of an argument that is always null (#4124).
      IrIsNull { Value: IrNull } or IrReferenceEquals { Left: IrNull, Right: IrNull } or IrIntrinsic { Op: IrIntrinsicOp.StrEquals, Arguments: [IrNull, IrNull] } => new IrConst(IrType.Bool, 1),
      IrConditional { Condition: IrConst condition } choice => condition.Value != 0 ? choice.WhenTrue : choice.WhenFalse,
      // true && x and false || x are x, false && x and true || x the constant.
      IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr, Left: IrConst left } logical => (left.Value != 0) == (logical.Op == IrBinaryOp.LogicalAnd) ? logical.Right : left,
      IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr, Right: IrConst right } logical when (right.Value != 0) == (logical.Op == IrBinaryOp.LogicalAnd) => logical.Left,
      // x && false and x || true still run an x that does something.
      IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr, Right: IrConst right } logical when IrPurity.IsPure(logical.Left) => right,
      IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } logical => Answered(logical),
      IrIntrinsic { Op: IrIntrinsicOp.StrEquals, Arguments: [var text, IrStrConst { Value: var other }] } => Compared(text, other),
      IrIntrinsic { Op: IrIntrinsicOp.StrEquals, Arguments: [IrStrConst { Value: var other }, var text] } => Compared(text, other),
      _ => null
    };

  }

}
