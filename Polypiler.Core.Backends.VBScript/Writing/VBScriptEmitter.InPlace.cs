using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  /// <summary>
  /// The module with every statement inside an expression in front of its statement or in a lambda called where it
  /// stands (#3465). A function that awaits in such a statement keeps it, as no lambda may await, and is refused for it (<c>PLY0102</c>).
  /// </summary>
  private static IrModule LowerBlockValues(IrModule module) => module with {
    Functions = [.. module.Functions.Select(function => {
      var front = IrBlockValues.Lower(function, IrBlockValueForms.None);
      return IrTree.Nodes(front.Body).OfType<IrBlockValue>().Any(block => IrTree.Nodes(block).OfType<IrAwait>().Any())
        ? front
        : IrBlockValues.Lower(function, IrBlockValueForms.Lambda);
    })]
  };

  /// <summary>
  /// The statements inside expressions as the writer takes them (#3465). Legalization leaves the call of a
  /// lambda where the source assigns inside an expression (<see cref="LowerBlockValues"/>). VBScript writes
  /// the statements of such a lambda in front of the text, in the branch that evaluates it, as it does
  /// those of a conditional; so its locals are the function's, and no closure captures anything.
  /// </summary>
  private static class InPlace {

    /// <summary>The module with the calls of lambdas made in place as block values, in the bodies of its functions.</summary>
    public static IrModule Restore(IrModule module) => module with { Functions = [.. module.Functions.Select(Restore)] };

    private static IrFunction Restore(IrFunction function) {
      if (!IrTree.Nodes(function.Body).Any(node => Called(node) is not null))
        return function;

      var (locals, body) = Restored(function.Parameters, function.Locals, function.Body);
      return function with { Locals = locals, Body = body };
    }

    /// <summary>The lambda a call makes and calls at once, without parameters, that ends only by the value at its end; <see langword="null"/> for any other expression.</summary>
    private static IrLambda? Called(IrExpr expression)
      => expression is IrInvoke { Callee: IrLambda { Parameters.Count: 0, Body.Statements: [.., IrReturn { Value: { } value }] } lambda }
        && value.Type == expression.Type && !lambda.Body.Statements.SkipLast(1).SelectMany(IrSequences.Statements).Any(statement => statement is IrReturn) ? lambda : null;

    /// <summary>A body with the block values restored, and the locals it declares with theirs.</summary>
    private static (IReadOnlyList<IrLocal> Locals, IrBlock Body) Restored(IReadOnlyList<IrLocal> parameters, IReadOnlyList<IrLocal> locals, IrBlock body) {
      var nodes = IrTree.Nodes(body).ToList();
      var inPlace = nodes.Select(Called).OfType<IrLambda>().ToHashSet<IrLambda>(ReferenceEqualityComparer.Instance);
      var taken = parameters.Concat(locals).Concat(nodes.OfType<IrLambda>().Where(lambda => !inPlace.Contains(lambda)).SelectMany(lambda => lambda.Parameters.Concat(lambda.Locals))).ToHashSet();
      var all = locals.ToList();

      IrBlock Block(IrBlock block) => block with { Statements = [.. block.Statements.Select(Statement)] };

      IrStmt Statement(IrStmt statement) => statement is IrBlock nested
        ? Block(nested)
        : IrTree.With(statement, [.. IrTree.Expressions(statement).Select(Expression)], [.. IrTree.Blocks(statement).Select(Block)]);

      IrExpr Expression(IrExpr expression) {
        if (Called(expression) is { } called && !called.Locals.Any(taken.Contains)) {
          taken.UnionWith(called.Locals);
          all.AddRange(called.Locals);
          var statements = called.Body.Statements;
          return new IrBlockValue(called.Body with { Statements = [.. statements.SkipLast(1).Select(Statement)] }, Expression(((IrReturn)statements[^1]).Value!));
        }

        if (expression is IrLambda lambda) {
          var (own, inner) = Restored([.. lambda.Parameters, .. lambda.Captures], lambda.Locals, lambda.Body);
          return lambda with { Locals = own, Body = inner };
        }

        // A step of an element names the array it changes, as the operations of Changes do.
        if (expression is IrStep { Target: IrArrayLoad { Array: var stepped } load } step && Called(stepped) is not null)
          return step with { Target = load with { Index = Expression(load.Index) } };

        var operands = IrTree.Operands(expression);
        return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select((operand, index) => Changes(expression, index) && Called(operand) is not null ? operand : Expression(operand))]);
      }

      return (all, Block(body));
    }

    /// <summary>Whether a node changes the array an operand gives: it names the place of the array, which a block value does not.</summary>
    private static bool Changes(IrExpr node, int index) => node switch {
      IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } => index == 2,
      IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig or IrIntrinsicOp.ViewOf or IrIntrinsicOp.Pin or IrIntrinsicOp.AddressOf } => index == 0,
      _ => false
    };

  }

  private sealed partial class Writer {

    /// <summary>A block value: its statements in front of the text of its value.</summary>
    private string EmitBlockValue(IrBlockValue block, StringBuilder pre, int indent) {
      this.EmitBlock(block.Body, pre, indent);
      return this.EmitExpr(block.Value, pre, indent);
    }

    /// <summary>The bodies of the block values a statement evaluates, those within one another and in lambdas left out.</summary>
    private static IEnumerable<IrBlock> InPlaceBodies(IrStmt statement)
      => IrTree.Expressions(statement).SelectMany(DirectExprNodes).OfType<IrBlockValue>().Select(value => value.Body);

    /// <summary>Whether running a statement may change more than locals of the function: anything but a declaration, an assignment and the control flow around them.</summary>
    private bool Acts(IrStmt statement)
      => statement is not (IrBlock or IrDeclare or IrAssign or IrExprStmt or IrIf or IrFor or IrWhile or IrDoWhile or IrSwitch or IrBreak or IrContinue)
        || IrTree.Expressions(statement).SelectMany(DirectExprNodes).Any(this.Acts);

    /// <summary>The locals a statement gives a value, its nested blocks left out.</summary>
    private static IEnumerable<IrLocal> Assigned(IrStmt statement) {
      IEnumerable<IrLocal?> own = statement switch {
        IrDeclare declare => [declare.Local],
        IrAssign assign => [assign.Local],
        IrForEachCollection loop => [loop.Element, loop.Value],
        IrForEachSequence loop => [loop.Element],
        IrUsing scope => [scope.Resource],
        IrTry attempt => attempt.Catches.Select(clause => clause.Local),
        _ => []
      };
      return own.OfType<IrLocal>().Concat(IrTree.Expressions(statement).SelectMany(DirectExprNodes).SelectMany(Stepped));
    }

    /// <summary>The local a node of an expression itself gives a value, if any.</summary>
    private static IEnumerable<IrLocal> Stepped(IrExpr node) => node switch {
      IrStep { Target: IrLocalRef { Local: var stepped } } => [stepped],
      IrBind bind => [bind.Local],
      _ => []
    };

  }

}
