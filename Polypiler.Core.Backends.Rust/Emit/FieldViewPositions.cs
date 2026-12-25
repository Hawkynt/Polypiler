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
/// (#3170). Only where nothing in the statement calls anything or changes anything, so that the order of evaluation does not
/// change what is read.
/// </summary>
internal static class FieldViewPositions {

  /// <summary>The module with the positions of its views of fields that read the field evaluated first.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var functions = module.Functions.Select(Hoisted).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private static IrFunction Hoisted(IrFunction function) {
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
        var views = Views(statement);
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
  /// array at positions reading that field; none where anything in the statement calls or changes anything.
  /// </summary>
  private static List<IrIntrinsic> Views(IrStmt statement) {
    if (statement is not (IrDeclare or IrAssign or IrStore or IrExprStmt))
      return [];

    var nodes = IrTree.Nodes(statement).ToList();
    if (nodes.Any(node => node is IrCall or IrMethodCall or IrInvoke or IrStep or IrBind or IrLambda))
      return [];

    return [.. nodes.OfType<IrIntrinsic>().Where(view => view.Op is IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice && view.Arguments.Count > 1
      && view.Arguments[0] is IrFieldLoad { Target: IrLocalRef, Field: var field }
      && view.Arguments.Skip(1).SelectMany(IrTree.Nodes).Any(node => node is IrFieldLoad { Field: var read } && read == field))];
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
