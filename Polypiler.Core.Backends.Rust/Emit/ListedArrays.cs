using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// An array added to a list and written afterwards through its variable (#2497):
/// <c>const row = new Array(n); rows.push(row); row[0] = 1;</c>. In the source the list holds the
/// array the variable names, so the writes reach it; in Rust the list owns a vector of its own. Where
/// nothing between the addition and the variable's last use in the block reads the list or can leave
/// the block, and no handler of an exception can see the list, the addition moves after that last use, and the list takes the array as it is then.
/// </summary>
internal static class ListedArrays {

  /// <summary>The module with the additions of arrays to lists moved after the last use of the arrays' variables, where they may be.</summary>
  public static IrModule Run(IrModule module) {
    var functions = module.Functions.Select(Function).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private static IrFunction Function(IrFunction function) {
    // A handler may read the list an exception leaves behind, with the array added or not.
    var statements = ArrayOwnership.Statements(function.Body).ToList();
    if (!statements.Any(statement => Added(statement) is not null) || statements.Any(statement => statement is IrTry))
      return function;

    var nodes = IrTree.Nodes(function.Body).ToList();
    var body = Block(function.Body, function, nodes);
    return ReferenceEquals(body, function.Body) ? function : function with { Body = body };
  }

  /// <summary>The list and the array variable of a statement that adds an array variable to a list variable, <c>l.Add(a)</c>.</summary>
  private static (IrLocal List, IrLocal Array)? Added(IrStmt statement)
    => statement is IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [IrLocalRef { Local: var list }, IrLocalRef { Local: var array, Type.IsArray: true }] } }
      && !ReferenceEquals(list, array) ? (list, array) : null;

  private static IrBlock Block(IrBlock block, IrFunction function, IReadOnlyList<IrExpr> nodes) {
    var statements = block.Statements.Select(statement => Nested(statement, function, nodes)).ToList();
    for (var index = statements.Count - 1; index >= 0; --index) {
      if (Added(statements[index]) is not var (list, array) || !Movable(list, function, nodes)
          || !statements.Take(index).Any(statement => statement is IrDeclare declare && ReferenceEquals(declare.Local, array)))
        continue;

      var last = statements.FindLastIndex(statement => Names(statement, array));
      if (last <= index)
        continue;

      var between = statements.Skip(index + 1).Take(last - index).ToList();
      if (between.Any(statement => Names(statement, list) || Assigns(statement, array) || Leaves(statement)))
        continue;

      var added = statements[index];
      statements.RemoveAt(index);
      statements.Insert(last, added);
    }

    return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : new IrBlock(statements);
  }

  /// <summary>
  /// Whether the list is one only the function reaches: no parameter, given only lists made where they are given - a list
  /// another variable, a field or a list holds may be read through that one (#2852) - named only as what an
  /// operation of a collection works on or as the result, and never inside a lambda, which may run anywhere.
  /// </summary>
  private static bool Movable(IrLocal list, IrFunction function, IReadOnlyList<IrExpr> nodes) {
    static bool Made(IrExpr? value) => value is null or IrNull or IrCollection { Op: IrCollectionOp.ListNew or IrCollectionOp.ListOf or IrCollectionOp.ListFromArray };
    if (function.Parameters.Contains(list) || nodes.Any(node => node is IrBind bind && ReferenceEquals(bind.Local, list))
        || ArrayOwnership.Statements(function.Body).Any(statement => statement is IrDeclare declare && ReferenceEquals(declare.Local, list) && !Made(declare.Initializer)
          || statement is IrAssign assign && ReferenceEquals(assign.Local, list) && !Made(assign.Value)))
      return false;

    var lambdas = nodes.OfType<IrLambda>().SelectMany(lambda => IrTree.Nodes(lambda.Body)).ToHashSet(ReferenceEqualityComparer.Instance);
    var operated = nodes.Where(node => !lambdas.Contains(node)).OfType<IrCollection>().Select(operation => operation.Arguments.FirstOrDefault())
      .Concat(ArrayOwnership.Statements(function.Body).OfType<IrReturn>().Select(result => result.Value))
      .ToHashSet(ReferenceEqualityComparer.Instance);
    return nodes.OfType<IrLocalRef>().Where(reference => ReferenceEquals(reference.Local, list)).All(operated.Contains);
  }

  private static bool Names(IrStmt statement, IrLocal local)
    => IrTree.Nodes(statement).Any(node => node is IrLocalRef reference && ReferenceEquals(reference.Local, local));

  private static bool Assigns(IrStmt statement, IrLocal local)
    => ArrayOwnership.Statements(new IrBlock([statement])).Any(inner => inner is IrAssign assign && ReferenceEquals(assign.Local, local) || inner is IrDeclare declare && ReferenceEquals(declare.Local, local));

  /// <summary>Whether a statement may leave the block other than at its end: a return, a throw, a break or a continue.</summary>
  private static bool Leaves(IrStmt statement)
    => ArrayOwnership.Statements(new IrBlock([statement])).Any(inner => inner is IrReturn or IrThrow or IrRethrow or IrBreak or IrContinue)
      || IrTree.Nodes(statement).Any(node => node is IrThrowExpression);

  /// <summary>A statement with the blocks inside it rewritten.</summary>
  private static IrStmt Nested(IrStmt statement, IrFunction function, IReadOnlyList<IrExpr> nodes) {
    if (statement is IrBlock inner)
      return Block(inner, function, nodes);

    var blocks = IrTree.Blocks(statement);
    if (blocks.Count == 0)
      return statement;

    var rewritten = blocks.Select(block => Block(block, function, nodes)).ToList();
    return rewritten.SequenceEqual(blocks, ReferenceEqualityComparer.Instance) ? statement : IrTree.With(statement, IrTree.Expressions(statement), rewritten);
  }

}
