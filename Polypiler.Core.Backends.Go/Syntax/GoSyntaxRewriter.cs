using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Polypiler.Core.Backends.Go.Syntax;

/// <summary>Walks a Go syntax tree: every node below one, and the shape two trees compare by.</summary>
public static class GoSyntaxRewriter {

  /// <summary>A node and every node below it, depth first, the node first.</summary>
  /// <param name="node">The tree.</param>
  /// <returns>The nodes.</returns>
  public static IEnumerable<GoNode> DescendantsAndSelf(GoNode node) {
    ArgumentNullException.ThrowIfNull(node);
    var pending = new Stack<GoNode>();
    pending.Push(node);
    while (pending.TryPop(out var current)) {
      yield return current;
      var children = Children(current).ToList();
      for (var index = children.Count - 1; index >= 0; --index)
        pending.Push(children[index]);
    }
  }

  /// <summary>The nodes directly below a node, in source order.</summary>
  /// <param name="node">The node.</param>
  /// <returns>The children.</returns>
  public static IEnumerable<GoNode> Children(GoNode node) {
    ArgumentNullException.ThrowIfNull(node);
    IEnumerable<GoNode?> children = node switch {
      GoBinary binary => [binary.Left, binary.Right],
      GoUnary unary => [unary.Operand],
      GoStar star => [star.Operand],
      GoCall call => [call.Callee, .. call.Arguments],
      GoSelector selector => [selector.Target],
      GoIndex index => [index.Target, index.Index],
      GoInstance instance => [instance.Target, .. instance.Arguments],
      GoSliceExpr slice => [slice.Target, slice.Low, slice.High, slice.Max],
      GoComposite composite => [composite.LiteralType, .. composite.Elements],
      GoKeyValue pair => [pair.Key, pair.Value],
      GoFuncLit literal => [literal.Signature, literal.Body],
      GoArrayType array => [array.Length, array.Element],
      GoMapType map => [map.Key, map.Value],
      GoFuncType function => [.. function.Parameters, .. function.Results],
      GoStructType structure => structure.Fields,
      GoInterfaceType type => type.Methods,
      GoTypeAssert assertion => [assertion.Target, assertion.AssertedType],
      GoField field => [field.FieldType],
      GoBlock block => block.Statements,
      GoExprStmt statement => [statement.Expression],
      GoAssign assignment => [.. assignment.Left, .. assignment.Right],
      GoIncDec step => [step.Target],
      GoValueSpec spec => [spec.SpecType, .. spec.Values],
      GoVarStmt variable => [variable.Spec],
      GoReturn result => result.Results,
      GoBlockStmt block => [block.Body],
      GoIf conditional => [conditional.Init, conditional.Condition, conditional.Then, conditional.Else],
      GoFor loop => [loop.Init, loop.Condition, loop.Post, loop.Body],
      GoRange range => [range.Key, range.Value, range.Over, range.Body],
      GoSwitch choice => [choice.Init, choice.Tag, .. choice.Clauses],
      GoCaseClause clause => [.. clause.Values ?? [], .. clause.Body],
      GoLabeled labeled => [labeled.Statement],
      GoDefer deferred => [deferred.Call],
      GoFuncDecl function => [function.Receiver, .. function.TypeParameters, function.Signature, function.Body],
      GoConstDecl constant => [constant.Spec],
      GoVarDecl variable => [variable.Spec],
      GoTypeDecl type => [.. type.TypeParameters, type.Declared],
      GoFile file => file.Declarations,
      _ => []
    };
    return children.OfType<GoNode>();
  }

  /// <summary>A tree with other expressions in the place of some of its own.</summary>
  /// <param name="node">The tree: a statement, a block, a clause or an expression, without declarations of a package.</param>
  /// <param name="replacement">What stands in the place of an expression, or <see langword="null"/> where the expression stays and its parts are asked for.</param>
  /// <param name="lists">What stands in the place of the statements of a block or a clause, themselves rebuilt before; <see langword="null"/> where they stay.</param>
  /// <returns>The tree rebuilt.</returns>
  public static GoNode Replace(GoNode node, Func<GoExpr, GoExpr?> replacement, Func<IReadOnlyList<GoStmt>, IReadOnlyList<GoStmt>>? lists = null) {
    ArgumentNullException.ThrowIfNull(node);
    ArgumentNullException.ThrowIfNull(replacement);
    T Of<T>(T part) where T : GoNode => (T)Replace(part, replacement, lists);
    T? Maybe<T>(T? part) where T : GoNode => part is null ? null : Of(part);
    IReadOnlyList<T> All<T>(IReadOnlyList<T> parts) where T : GoNode => [.. parts.Select(Of)];
    IReadOnlyList<GoStmt> Body(IReadOnlyList<GoStmt> statements) => lists is null ? All(statements) : lists(All(statements));

    if (node is GoExpr expression && replacement(expression) is { } other)
      return other;

    return node switch {
      GoBinary binary => binary with { Left = Of(binary.Left), Right = Of(binary.Right) },
      GoUnary unary => unary with { Operand = Of(unary.Operand) },
      GoStar star => star with { Operand = Of(star.Operand) },
      GoCall call => call with { Callee = Of(call.Callee), Arguments = All(call.Arguments) },
      GoSelector selector => selector with { Target = Of(selector.Target) },
      GoIndex index => index with { Target = Of(index.Target), Index = Of(index.Index) },
      GoInstance instance => instance with { Target = Of(instance.Target), Arguments = All(instance.Arguments) },
      GoSliceExpr slice => slice with { Target = Of(slice.Target), Low = Maybe(slice.Low), High = Maybe(slice.High), Max = Maybe(slice.Max) },
      GoComposite composite => composite with { Elements = All(composite.Elements) },
      GoKeyValue pair => pair with { Key = Of(pair.Key), Value = Of(pair.Value) },
      GoFuncLit literal => literal with { Body = Of(literal.Body) },
      GoTypeAssert assertion => assertion with { Target = Of(assertion.Target) },
      GoBlock block => block with { Statements = Body(block.Statements) },
      GoExprStmt statement => statement with { Expression = Of(statement.Expression) },
      GoAssign assignment => assignment with { Left = All(assignment.Left), Right = All(assignment.Right) },
      GoIncDec step => step with { Target = Of(step.Target) },
      GoVarStmt variable => variable with { Spec = Of(variable.Spec) },
      GoValueSpec spec => spec with { Values = All(spec.Values) },
      GoReturn result => result with { Results = All(result.Results) },
      GoBlockStmt block => block with { Body = Of(block.Body) },
      GoIf conditional => conditional with { Init = Maybe(conditional.Init), Condition = Of(conditional.Condition), Then = Of(conditional.Then), Else = Maybe(conditional.Else) },
      GoFor loop => loop with { Init = Maybe(loop.Init), Condition = Maybe(loop.Condition), Post = Maybe(loop.Post), Body = Of(loop.Body) },
      GoRange range => range with { Key = Maybe(range.Key), Value = Maybe(range.Value), Over = Of(range.Over), Body = Of(range.Body) },
      GoSwitch choice => choice with { Init = Maybe(choice.Init), Tag = Maybe(choice.Tag), Clauses = All(choice.Clauses) },
      GoCaseClause clause => clause with { Values = clause.Values is { } values ? All(values) : null, Body = Body(clause.Body) },
      GoLabeled labeled => labeled with { Statement = Of(labeled.Statement) },
      GoDefer deferred => deferred with { Call = Of(deferred.Call) },
      _ => node
    };
  }

  /// <summary>Every name a tree reads, calls or selects from: identifiers, and the package of a selector.</summary>
  /// <param name="node">The tree.</param>
  /// <returns>The names.</returns>
  public static IEnumerable<string> Names(GoNode node) => DescendantsAndSelf(node).OfType<GoIdent>().Select(name => name.Name);

  /// <summary>The names a tree declares: variables, the names of a range and of a type switch, the parameters and results of closures.</summary>
  /// <param name="node">The tree.</param>
  /// <param name="within">Whether the nodes below count too, or the node alone.</param>
  /// <returns>The names.</returns>
  public static IEnumerable<string> Declared(GoNode node, bool within = true) => (within ? DescendantsAndSelf(node) : [node]).SelectMany(part => part switch {
    GoAssign { Op: ":=" } assignment => assignment.Left.OfType<GoIdent>().Select(name => name.Name),
    GoValueSpec spec => spec.Names,
    GoVarStmt variable when !within => variable.Spec.Names,
    GoRange { Define: true } range => new[] { range.Key, range.Value }.OfType<GoIdent>().Select(name => name.Name),
    GoSwitch { Bound: { } bound } => [bound],
    GoField field => field.Names,
    _ => []
  });

  /// <summary>
  /// The shape of a tree: its nodes and what they mean, as text, without the properties that only
  /// say how the tree is laid out (blank lines, comments, elements per line) and without the IR types.
  /// </summary>
  /// <param name="node">The tree.</param>
  /// <returns>The shape.</returns>
  public static string Shape(GoNode node) {
    ArgumentNullException.ThrowIfNull(node);
    var text = new StringBuilder();
    Write(node, text);
    return text.ToString();
  }

  private static void Write(GoNode? node, StringBuilder text) {
    if (node is null) {
      text.Append('_');
      return;
    }

    text.Append(node.GetType().Name[2..]);
    var detail = node switch {
      GoIdent name => name.Name,
      GoInt literal => literal.Value + (literal.Hex ? "h" : ""),
      GoFloat literal => literal.Text,
      GoString literal => literal.Value,
      GoBinary binary => binary.Op,
      GoUnary unary => unary.Op,
      GoCall call => call.Spread ? "..." : null,
      GoSelector selector => selector.Name,
      GoField field => string.Join(",", field.Names),
      GoAssign assignment => assignment.Op,
      GoIncDec step => step.Increment ? "++" : "--",
      GoValueSpec spec => string.Join(",", spec.Names),
      GoRange range => range.Define ? ":=" : "=",
      GoCaseClause clause => clause.Values is null ? "default" : null,
      GoSwitch choice => choice.Bound,
      GoBranch branch => branch.Keyword + " " + branch.Label,
      GoLabeled labeled => labeled.Label,
      GoFuncDecl function => function.Name,
      GoTypeDecl type => type.Name,
      GoFile file => file.Package + "[" + string.Join(",", file.Imports.Order(StringComparer.Ordinal)) + "]",
      _ => null
    };
    if (detail is not null)
      text.Append('<').Append(detail).Append('>');

    text.Append('(');
    var first = true;
    GoNode?[] children = node switch {
      GoSliceExpr slice => [slice.Target, slice.Low, slice.High, slice.Max],
      GoIf conditional => [conditional.Init, conditional.Condition, conditional.Then, conditional.Else],
      GoFor loop => [loop.Init, loop.Condition, loop.Post, loop.Body],
      GoRange range => [range.Key, range.Value, range.Over, range.Body],
      GoSwitch choice => [choice.Init, choice.Tag, .. choice.Clauses],
      GoArrayType array => [array.Length, array.Element],
      GoComposite composite => [composite.LiteralType, .. composite.Elements],
      GoValueSpec spec => [spec.SpecType, .. spec.Values],
      GoFuncDecl function => [function.Receiver, .. function.TypeParameters, function.Signature, function.Body],
      _ => [.. Children(node)]
    };
    foreach (var child in children) {
      if (!first)
        text.Append(',');

      first = false;
      Write(child, text);
    }

    text.Append(')');
  }

}
