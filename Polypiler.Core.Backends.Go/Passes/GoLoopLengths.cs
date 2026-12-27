using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0012 the Go backend runs (#3335): the length of a string the condition of a loop asks for,
/// <c>for (let i = 0; i &lt; s.length; i += 2)</c>, is counted once in front of the loop where nothing in it writes the
/// string. Go's strings are UTF-8, so counting the units of UTF-16 walks the string. It has no
/// effect, and only the length of <c>null</c> traps: that of a variable that is never <c>null</c> may be taken early.
/// </summary>
public sealed class GoLoopLengths {

  private readonly HashSet<string> _taken;

  private readonly Func<IrLocal, bool> _mayBeNull;

  /// <summary>The variables something but an assignment of the function may write, or that a closure has a namesake of.</summary>
  private readonly HashSet<IrLocal> _shared;

  private readonly List<IrLocal> _lengths = [];

  private GoLoopLengths(IrFunction function, Lazy<GoNullness> nulls) {
    this._mayBeNull = local => nulls.Value.MayBeNull(function.Name, local);
    // What a closure declares may have the name and type of a variable around it.
    var closed = IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Captures.Concat(lambda.Parameters).Concat(lambda.Locals)).ToList();
    this._taken = function.Parameters.Concat(function.Locals).Concat(closed).Select(local => local.Name).ToHashSet(StringComparer.Ordinal);
    this._shared = [.. closed, .. IrReferences.Bound(function)];
  }

  /// <summary>The module with such lengths taken in front of their loops.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var nulls = new Lazy<GoNullness>(() => GoNullness.Of(module));
    var functions = module.Functions.Select(function => Function(function, nulls)).ToList();
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : module with { Functions = functions };
  }

  private static IrFunction Function(IrFunction function, Lazy<GoNullness> nulls) {
    // The statements of a block value are not among those a walk over the statements of the function sees.
    if (IrTree.Nodes(function.Body).Any(node => node is IrBlockValue))
      return function;

    var lengths = new GoLoopLengths(function, nulls);
    var body = lengths.Block(function.Body);
    return lengths._lengths.Count == 0 ? function : function with { Body = body, Locals = [.. function.Locals, .. lengths._lengths] };
  }

  private IrBlock Block(IrBlock block) {
    var output = new List<IrStmt>();
    foreach (var statement in block.Statements) {
      var written = statement;
      if (statement is IrFor or IrWhile)
        foreach (var text in this.Asked(statement)) {
          var length = this.Named();
          var declaration = new IrDeclare(length, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrLocalRef(text)]));
          // The declaration of the counter stays beside its loop, which the writer makes one clause of.
          var isCounter = output is [.., IrDeclare or IrAssign] && !TreeDataflow<ValueRange>.Assigned(output[^1]).Contains(text);
          output.Insert(output.Count - (isCounter ? 1 : 0), declaration);
          written = Replaced(written, text, length);
        }

      written = this.Inside(written);
      // A block around the loop and its counter alone needs no braces in Go: it stays so.
      while (written is IrBlock { Statements: [IrDeclare first, ..] scope } && this._lengths.Contains(first.Local)) {
        output.Add(first);
        written = new IrBlock([.. scope.Skip(1)]);
      }

      output.Add(written);
    }

    return new IrBlock(output);
  }

  private IrStmt Inside(IrStmt statement)
    => statement is IrBlock block ? this.Block(block) : IrTree.Blocks(statement) is { Count: > 0 } blocks ? IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(this.Block)]) : statement;

  /// <summary>The strings the condition of a loop asks the length of, that are never <c>null</c> and that nothing in the loop writes.</summary>
  private IReadOnlyList<IrLocal> Asked(IrStmt loop) {
    var asked = IrTree.Expressions(loop).SelectMany(IrTree.Nodes).Select(Text).OfType<IrLocal>().Distinct().ToList();
    if (asked.Count > 0) {
      var written = TreeDataflow<ValueRange>.Assigned(loop);
      asked.RemoveAll(text => this._shared.Contains(text) || written.Contains(text) || this._mayBeNull(text));
    }

    return asked;
  }

  /// <summary>The variable an expression is the length of; <see langword="null"/> where it is something else.</summary>
  private static IrLocal? Text(IrExpr expression) => expression is IrIntrinsic { Op: IrIntrinsicOp.StrLength, Arguments: [IrLocalRef text] } ? text.Local : null;

  private static IrStmt Replaced(IrStmt statement, IrLocal text, IrLocal length) {
    return Statement(statement);

    IrStmt Statement(IrStmt current)
      => current is IrBlock block ? Inner(block) : IrTree.With(current, [.. IrTree.Expressions(current).Select(Expression)], [.. IrTree.Blocks(current).Select(Inner)]);

    IrBlock Inner(IrBlock block) => new([.. block.Statements.Select(Statement)]);

    // A closure does not see the string: it would have captured it.
    IrExpr Expression(IrExpr expression)
      => Text(expression) == text ? new IrLocalRef(length) : IrTree.Operands(expression) is { Count: > 0 } operands ? IrTree.With(expression, [.. operands.Select(Expression)]) : expression;
  }

  private IrLocal Named() {
    var name = "length";
    for (var number = 2; !this._taken.Add(name); ++number)
      name = $"length${number}";

    var local = new IrLocal(name, IrType.I32);
    this._lengths.Add(local);
    return local;
  }

}
