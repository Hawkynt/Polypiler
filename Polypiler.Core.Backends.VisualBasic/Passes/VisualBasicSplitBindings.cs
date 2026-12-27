using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Passes;

/// <summary>
/// Takes the assignments used as values out of the statement they stand in (#3632):
/// <c>return (t = f(x)) == null ? 0 : t.V</c> is <c>t = f(x)</c> and the statement with <c>t</c> in its place,
/// which Visual Basic .NET writes without the helper an assignment inside an expression needs. The parts of a
/// statement are followed in the order they are evaluated; an assignment leaves it where it is always
/// evaluated and nothing in front of it can tell that it runs first.
/// </summary>
internal static class VisualBasicSplitBindings {

  /// <summary>The module with those assignments taken out; a function without one is as it was.</summary>
  /// <param name="module">The module, legalized.</param>
  /// <returns>The module.</returns>
  public static IrModule Run(IrModule module) {
    if (!module.Functions.Any(Holds))
      return module;

    var constructors = module.Types.OfType<IrClassType>().SelectMany(type => type.Constructors).Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);
    return module with { Functions = [.. module.Functions.Select(function => Holds(function) ? new Splitting(IrClosures.Captured(function.Body), constructors).Function(function) : function)] };
  }

  private static bool Holds(IrFunction function) => IrTree.Nodes(function.Body).Any(node => node is IrBind);

  /// <summary>One function.</summary>
  /// <param name="captured">The variables its closures share with it.</param>
  /// <param name="constructors">The constructors of the module: a call of one is the first statement of another and has to stay it.</param>
  private sealed class Splitting(IReadOnlySet<IrLocal> captured, HashSet<string> constructors) {

    /// <summary>The variables a call may change.</summary>
    private readonly IReadOnlySet<IrLocal> _shared = captured;

    public IrFunction Function(IrFunction function) => function with { Body = this.Block(function.Body) };

    private IrBlock Block(IrBlock block) {
      var statements = new List<IrStmt>();
      foreach (var statement in block.Statements)
        this.Statement(statement, statements);

      return block with { Statements = statements };
    }

    private void Statement(IrStmt statement, List<IrStmt> into) {
      if (statement is IrBlock inner) {
        into.Add(this.Block(inner));
        return;
      }

      var isOnce = this.Takes(statement);
      // An assignment whose value nothing uses is a statement already; those in its value may leave it.
      if (statement is IrExprStmt { Expression: IrBind { Local.IsReference: false } alone })
        statement = new IrAssign(alone.Local, alone.Value);

      var order = new Order(this, isOnce ? into : null);
      var expressions = IrTree.Expressions(statement).Select(order.Visit).ToList();
      statement = IrTree.With(statement, expressions, [.. IrTree.Blocks(statement).Select(this.Block)]);
      if (statement is IrAssign assign)
        Assign(assign, into);
      else
        into.Add(statement);
    }

    /// <summary>Whether assignments may leave a statement: one that evaluates its expressions once, and need not be the first of its function.</summary>
    private bool Takes(IrStmt statement) => statement switch {
      IrExprStmt { Expression: IrCall call } => !constructors.Contains(call.Function) && IrExceptionClass.ConstructorOf(call.Function) is null,
      IrDeclare or IrAssign or IrGlobalAssign or IrStore or IrFieldStore or IrExprStmt or IrWriteLine or IrReturn or IrThrow or IrIf or IrSwitch => true,
      _ => false
    };

    /// <summary>Adds an assignment, as the declaration of its variable where that stands in front of it without a value, with nothing but declarations that do not name the variable in between.</summary>
    private static void Assign(IrAssign assign, List<IrStmt> into) {
      if (IrClosures.Named(assign).Count(local => local == assign.Local) == 1)
        for (var index = into.Count - 1; index >= 0 && into[index] is IrDeclare declare; --index) {
          if (declare is { Initializer: null } && declare.Local == assign.Local) {
            into.RemoveAt(index);
            into.Add(declare with { Initializer = assign.Value });
            return;
          }

          if (IrClosures.Named(declare).Contains(assign.Local))
            break;
        }

      into.Add(assign);
    }

    /// <summary>The parts of one statement, met in the order they are evaluated.</summary>
    /// <param name="splitting">The function.</param>
    /// <param name="into">Where the assignments go; <see langword="null"/> where they stay.</param>
    private sealed class Order(Splitting splitting, List<IrStmt>? into) {

      private enum Before {

        /// <summary>Constants, variables and arithmetic on them alone.</summary>
        Values,

        /// <summary>Something that may trap or reads what a call may change, but changes nothing itself.</summary>
        Reads,

        /// <summary>Something with an effect.</summary>
        Effects

      }

      private Before _before = Before.Values;
      private HashSet<IrLocal> _read = [];

      /// <summary>An expression with its assignments taken out; what it does counts as evaluated before all that follows.</summary>
      public IrExpr Visit(IrExpr expression) {
        switch (expression) {
          case IrBind bind:
            return this.Bound(bind);
          case IrLambda lambda:
            this._before = Before.Effects;
            return lambda with { Body = splitting.Block(lambda.Body) };
          case IrConditional or IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } or IrCoalesce:
            var parts = IrTree.Operands(expression);
            var first = this.Visit(parts[0]);
            // What stands behind the first operand is not always evaluated: its assignments stay.
            var stay = new Order(splitting, null) { _before = this._before, _read = this._read };
            var chosen = IrTree.With(expression, [first, .. parts.Skip(1).Select(stay.Visit)]);
            this._before = stay._before;
            return chosen;
          case IrLocalRef reference:
            this._read.Add(reference.Local);
            return reference;
          case IrStrConst or IrNull or IrConstRef:
          case IrArrayLength { Array: IrConstRef }:
            return expression;
          default:
            var operands = IrTree.Operands(expression);
            var rebuilt = operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(this.Visit)]);
            this.After(!IrPurity.IsSideEffectFreeNode(expression) ? Before.Effects : IrPurity.IsTrapFreeNode(expression) ? Before.Values : Before.Reads);
            return rebuilt;
        }
      }

      private void After(Before evaluated) => this._before = evaluated > this._before ? evaluated : this._before;

      private IrExpr Bound(IrBind bind) {
        var (before, read) = (this._before, this._read.ToHashSet());
        var value = this.Visit(bind.Value);
        if (into is null || bind.Local.IsReference || read.Contains(bind.Local) || !this.IsFirst(value, before, read)) {
          this._before = Before.Effects;
          return bind with { Value = value };
        }

        Assign(new IrAssign(bind.Local, value), into);
        // The value is evaluated in front of the statement now, and the variable read where it stood.
        (this._before, this._read) = (before, [.. read, bind.Local]);
        return new IrLocalRef(bind.Local);
      }

      /// <summary>Whether a value is the same, and does the same, in front of what was evaluated before it.</summary>
      private bool IsFirst(IrExpr value, Before before, HashSet<IrLocal> read) => before switch {
        Before.Values => IrPurity.IsSideEffectFree(value) || !read.Overlaps(splitting._shared) && !read.Overlaps(IrBodies.Writes(new IrBlock([new IrExprStmt(value)])).Keys),
        Before.Reads => IrPurity.IsPure(value),
        _ => false
      };

    }
  }

}
