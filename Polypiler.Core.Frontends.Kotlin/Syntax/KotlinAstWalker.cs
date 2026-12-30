using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Frontends.Kotlin.Syntax;

/// <summary>Walks the Kotlin syntax tree: the children of a node, and every node below one with its parent.</summary>
public static class KotlinAstWalker {

  /// <summary>The direct children of a node, in source order.</summary>
  /// <param name="node">The node.</param>
  /// <returns>The children.</returns>
  public static IEnumerable<KNode> Children(KNode node) {
    ArgumentNullException.ThrowIfNull(node);
    return node switch {
      KTemplate template => template.Parts,
      KMember member => [member.Receiver],
      KReference reference => Optional(reference.Receiver),
      KNamedArgument named => [named.Value],
      KCall call => [call.Callee, .. call.Arguments, .. Optional(call.Trailing)],
      KIndex index => [index.Receiver, index.Index, .. index.Rest],
      KPrefix prefix => [prefix.Operand],
      KPostfix postfix => [postfix.Operand],
      KBinary binary => [binary.Left, binary.Right],
      KIs test => [test.Value],
      KAs cast => [cast.Value],
      KIf conditional => [conditional.Condition, conditional.Then, .. Optional(conditional.Else)],
      KWhenEntry entry => [.. entry.Conditions, entry.Body],
      KWhenRange range => [range.Range],
      KWhen choice => [.. Optional(choice.Subject), .. choice.Entries],
      KLambda lambda => lambda.Body,
      KObjectExpression value => [.. value.Supertypes.SelectMany(super => super.Arguments ?? []), .. value.Members],
      KTry attempt => [attempt.Body, .. attempt.Catches, .. Optional(attempt.Finally)],
      KCatch clause => [clause.Body],
      KThrowExpression raise => [raise.Value],
      KJumpExpression jump => [jump.Jump],
      KBlock block => block.Statements,
      KVariable variable => [.. Optional(variable.Initializer), .. Optional(variable.Delegate)],
      KWhenVariable variable => [variable.Value],
      KDestructuring destructuring => [destructuring.Initializer],
      KSpread spread => [spread.Value],
      KVarargs varargs => [.. varargs.Parts],
      KAssignment assignment => [assignment.Target, assignment.Value],
      KExpressionStatement statement => [statement.Expression],
      KWhile loop => [loop.Condition, loop.Body],
      KDoWhile loop => [loop.Body, loop.Condition],
      KFor loop => [loop.Range, loop.Body],
      KReturn result => Optional(result.Value),
      KLocalFunction local => [local.Function],
      KLocalClass local => [local.Class],
      KFunction function => [.. function.Parameters.Select(parameter => parameter.Default).OfType<KNode>(), .. Optional(function.Body), .. Optional(function.Expression)],
      KProperty property => [.. Optional(property.Initializer), .. Optional(property.Delegate), .. Optional(property.Getter), .. Optional(property.Setter)],
      KAccessor accessor => [.. Optional(accessor.Body), .. Optional(accessor.Expression)],
      KInit init => [init.Body],
      KFile file => file.Declarations,
      _ => []
    };
  }

  private static IEnumerable<KNode> Optional(KNode? node) => node is null ? [] : [node];

  /// <summary>Every node below a node, each with its parent, in pre-order.</summary>
  /// <param name="node">The node.</param>
  /// <returns>The nodes and their parents.</returns>
  public static IEnumerable<(KNode Node, KNode Parent)> Descendants(KNode node) {
    ArgumentNullException.ThrowIfNull(node);
    var pending = new Stack<KNode>();
    pending.Push(node);
    while (pending.Count > 0) {
      var parent = pending.Pop();
      foreach (var child in Children(parent).Reverse()) {
        pending.Push(child);
      }

      foreach (var child in Children(parent))
        yield return (child, parent);
    }
  }

}
