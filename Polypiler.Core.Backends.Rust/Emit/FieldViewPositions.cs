using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// The positions of a view of a field's array that read the same field, evaluated into variables before the statement:
/// <c>this.buffer.fill(0, this.position)</c> (asymmetric/hawk.js's SHAKE256 flip), whose start is clamped to the buffer's
/// length. Rust borrows the field's cell for the view before it evaluates the positions, which would find the cell held
/// (#3170). Only where nothing in the statement changes anything and it calls only functions of the module that change nothing
/// either, the clamp of <c>Math.max</c> among them, so that the order of evaluation does not change what is read.
/// </summary>
internal static class FieldViewPositions {

  /// <summary>The module with the positions of its views of fields that read the field evaluated first.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var pure = Pure(module);
    var functions = module.Functions.Select(function => Hoisted(function, pure)).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private static IrFunction Hoisted(IrFunction function, HashSet<string> pure) {
    var added = new List<IrLocal>();
    var taken = function.Locals.Concat(function.Parameters).Select(local => local.Name).ToHashSet(StringComparer.Ordinal);
    IrLocal Fresh(IrType type) {
      for (var index = 1; ; ++index) {
        var name = "position" + index.ToString(CultureInfo.InvariantCulture);
        if (taken.Add(name)) {
          var fresh = new IrLocal(name, type);
          added.Add(fresh);
          return fresh;
        }
      }
    }

    IrBlock Block(IrBlock block) {
      var statements = new List<IrStmt>();
      foreach (var original in block.Statements) {
        var statement = Nested(original);
        var views = Views(statement, pure);
        if (views.Count == 0) {
          statements.Add(statement);
          continue;
        }

        var replaced = new Dictionary<IrExpr, IrExpr>(ReferenceEqualityComparer.Instance);
        foreach (var view in views) {
          var arguments = view.Arguments.ToList();
          for (var index = 1; index < arguments.Count; ++index) {
            if (arguments[index] is IrConst or IrLocalRef)
              continue;

            var value = Fresh(arguments[index].Type);
            statements.Add(new IrDeclare(value, arguments[index]));
            arguments[index] = new IrLocalRef(value);
          }

          replaced[view] = view with { Arguments = arguments };
        }

        statements.Add(IrTree.With(statement, [.. IrTree.Expressions(statement).Select(expression => Replace(expression, replaced))], IrTree.Blocks(statement)));
      }

      return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : new IrBlock(statements);
    }

    IrStmt Nested(IrStmt statement) {
      if (statement is IrBlock inner)
        return Block(inner);

      var blocks = IrTree.Blocks(statement);
      var rebuilt = blocks.Select(Block).ToList();
      return rebuilt.SequenceEqual(blocks, ReferenceEqualityComparer.Instance) ? statement : IrTree.With(statement, IrTree.Expressions(statement), rebuilt);
    }

    var body = Block(function.Body);
    return ReferenceEquals(body, function.Body) ? function : function with { Body = body, Locals = [.. function.Locals, .. added] };
  }

  /// <summary>
  /// The views of a simple statement - a declaration, an assignment, a store or an expression - that take a part of a field's
  /// array at positions reading that field; none where anything in the statement changes anything or calls what may, and none
  /// the statement evaluates only sometimes, whose positions may trap where it does not (<c>i &lt; n ? b.slice(b[i]) : c</c>).
  /// </summary>
  private static List<IrIntrinsic> Views(IrStmt statement, HashSet<string> pure) {
    if (statement is not (IrDeclare or IrAssign or IrStore or IrExprStmt))
      return [];

    var nodes = IrTree.Nodes(statement).ToList();
    if (nodes.Any(node => node is IrCall call ? !pure.Contains(call.Function) : node is IrMethodCall or IrInvoke or IrStep or IrBind or IrLambda))
      return [];

    return [.. IrTree.Expressions(statement).SelectMany(Always).OfType<IrIntrinsic>().Where(view => view.Op is IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice && view.Arguments.Count > 1
      && view.Arguments[0] is IrFieldLoad { Target: IrLocalRef, Field: var field }
      && view.Arguments.Skip(1).SelectMany(IrTree.Nodes).Any(node => node is IrFieldLoad { Field: var read } && read == field))];
  }

  /// <summary>The expressions evaluated whenever an expression is: not the arms of a choice, nor what <c>&amp;&amp;</c>, <c>||</c> and <c>??</c> may skip.</summary>
  private static IEnumerable<IrExpr> Always(IrExpr expression) => (expression switch {
    IrConditional choice => [choice.Condition],
    IrBinary { Op: IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr } lazy => [lazy.Left],
    IrCoalesce coalesce => [coalesce.Value],
    _ => IrTree.Operands(expression)
  }).SelectMany(Always).Prepend(expression);

  /// <summary>
  /// The functions of the module that change nothing: of value parameters, made of declarations, assignments of their own
  /// variables, conditions and returns over expressions without effect - reads of fields among them - and calls of such
  /// functions only. The largest such set, found by striking out every function that calls one struck out.
  /// </summary>
  private static HashSet<string> Pure(IrModule module) {
    var candidates = module.Functions.Where(function => function.Parameters.All(parameter => !parameter.IsReference)
      && ArrayOwnership.Statements(function.Body).All(statement => statement is IrBlock or IrDeclare or IrAssign or IrIf or IrReturn)).ToList();
    var pure = candidates.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    for (var changed = true; changed;) {
      changed = false;
      foreach (var function in candidates.Where(function => pure.Contains(function.Name)))
        if (ArrayOwnership.Statements(function.Body).SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes)
          .Any(node => node is IrCall call ? !pure.Contains(call.Function) : node is not IrFieldLoad && !IrPurity.IsSideEffectFreeNode(node))) {
          pure.Remove(function.Name);
          changed = true;
        }
    }

    return pure;
  }

  /// <summary>An expression with the nodes of a map, found by identity, in place of those nodes.</summary>
  private static IrExpr Replace(IrExpr expression, Dictionary<IrExpr, IrExpr> replaced) {
    if (replaced.TryGetValue(expression, out var replacement))
      return replacement;

    var operands = IrTree.Operands(expression);
    if (operands.Count == 0 || expression is IrLambda)
      return expression;

    var rebuilt = operands.Select(operand => Replace(operand, replaced)).ToList();
    return rebuilt.SequenceEqual(operands, ReferenceEqualityComparer.Instance) ? expression : IrTree.With(expression, rebuilt);
  }

}
