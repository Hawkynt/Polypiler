using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// A recovered operation that keeps the expression it replaced (ADR 0400): <see cref="Chosen"/> is what a
/// rule of the optimizer made, <see cref="Original"/> is the expression the rule was offered, which its
/// proof showed equal. Only the chosen part is evaluated; legalization selects one part per target and
/// leaves no alternative behind. An analysis takes its facts from the chosen part; a walk that asks which
/// variables are read visits both.
/// </summary>
/// <param name="Chosen">The recovered operation.</param>
/// <param name="Original">The expression it replaced, of the same type and holding no alternative.</param>
public sealed record IrAlternative(IrExpr Chosen, IrExpr Original) : IrExpr(Chosen.Type);

/// <summary>
/// A recovered operation of statements that keeps the statements it replaced (ADR 0400): <see cref="Chosen"/>
/// is what a statement rule of the optimizer made, <see cref="Original"/> the statements it was offered.
/// Only the chosen part runs. Both parts are blocks, so neither declares a local the code after it reads;
/// the optimizer records no alternative where a rule's statements declare one.
/// </summary>
/// <param name="Chosen">The recovered statements.</param>
/// <param name="Original">The statements they replaced, holding no alternative.</param>
public sealed record IrAlternativeStmt(IrBlock Chosen, IrBlock Original) : IrStmt;

/// <summary>The alternatives of a module (ADR 0400): whether it holds any, and the module with each replaced by its chosen or its original part.</summary>
public static class IrAlternatives {

  /// <summary>Whether a function holds an alternative anywhere.</summary>
  /// <param name="function">The function.</param>
  /// <returns><see langword="true"/> when it holds one.</returns>
  public static bool Holds(IrFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    return Holds(function.Body);
  }

  /// <summary>Whether a statement holds an alternative anywhere, in itself, its expressions or its blocks.</summary>
  /// <param name="statement">The statement.</param>
  /// <returns><see langword="true"/> when it holds one.</returns>
  public static bool Holds(IrStmt statement) => Statements(statement).Any(inner => inner is IrAlternativeStmt)
    || IrTree.Nodes(statement).Any(Marks);

  /// <summary>Whether an expression holds an alternative anywhere.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns><see langword="true"/> when it holds one.</returns>
  public static bool Holds(IrExpr expression) => IrTree.Nodes(expression).Any(Marks);

  /// <summary>The functions of a module that hold an alternative, in module order.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The functions.</returns>
  public static IReadOnlyList<IrFunction> Holding(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return [.. module.Functions.Where(Holds)];
  }

  /// <summary>The module with every alternative replaced by its chosen part; the module itself when it holds none.</summary>
  /// <param name="module">The module.</param>
  /// <returns>A module without alternatives.</returns>
  public static IrModule Chosen(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return module.Functions.Any(Holds) ? module with { Functions = [.. module.Functions.Select(Chosen)] } : module;
  }

  /// <summary>The function with every alternative replaced by its chosen part; the function itself when it holds none.</summary>
  /// <param name="function">The function.</param>
  /// <returns>A function without alternatives.</returns>
  public static IrFunction Chosen(IrFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    return Holds(function) ? function with { Body = (IrBlock)Chosen(function.Body) } : function;
  }

  /// <summary>An expression with every alternative replaced by its chosen part.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns>The expression without alternatives; itself when it holds none.</returns>
  public static IrExpr Chosen(IrExpr expression) => Collapse(expression, original: false);

  /// <summary>A statement with every alternative replaced by its chosen part: a statement alternative by its chosen block.</summary>
  /// <param name="statement">The statement.</param>
  /// <returns>The statement without alternatives; itself when it holds none.</returns>
  public static IrStmt Chosen(IrStmt statement) => Collapse(statement, original: false);

  /// <summary>An expression with every alternative replaced by its original part: the code as it was before any rule.</summary>
  /// <param name="expression">The expression.</param>
  /// <returns>The expression without alternatives; itself when it holds none.</returns>
  public static IrExpr Original(IrExpr expression) => Collapse(expression, original: true);

  /// <summary>A statement with every alternative replaced by its original part: a statement alternative by its original block.</summary>
  /// <param name="statement">The statement.</param>
  /// <returns>The statement without alternatives; itself when it holds none.</returns>
  public static IrStmt Original(IrStmt statement) => Collapse(statement, original: true);

  /// <summary>
  /// The statements of a block with each statement alternative replaced by the statements of the part
  /// named, spliced in where it stands, and every expression alternative collapsed alike.
  /// </summary>
  /// <param name="statements">The statements.</param>
  /// <param name="original">Whether the original part replaces an alternative, else the chosen part.</param>
  /// <returns>The statements without alternatives.</returns>
  public static IReadOnlyList<IrStmt> Spliced(IEnumerable<IrStmt> statements, bool original) {
    ArgumentNullException.ThrowIfNull(statements);
    var spliced = new List<IrStmt>();
    foreach (var statement in statements)
      if (statement is IrAlternativeStmt alternative)
        spliced.AddRange(Spliced((original ? alternative.Original : alternative.Chosen).Statements, original));
      else
        spliced.Add(Collapse(statement, original));

    return spliced;
  }

  private static IrExpr Collapse(IrExpr expression, bool original) {
    ArgumentNullException.ThrowIfNull(expression);
    if (!Holds(expression))
      return expression;

    if (expression is IrAlternative alternative)
      return Collapse(original ? alternative.Original : alternative.Chosen, original);

    if (expression is IrLambda lambda)
      return lambda with { Body = (IrBlock)Collapse(lambda.Body, original) };

    var collapsed = IrTree.With(expression, [.. IrTree.Operands(expression).Select(operand => Collapse(operand, original))]);
    return collapsed is IrBlockValue block ? block with { Body = (IrBlock)Collapse(block.Body, original) } : collapsed;
  }

  private static IrStmt Collapse(IrStmt statement, bool original) {
    ArgumentNullException.ThrowIfNull(statement);
    if (!Holds(statement))
      return statement;

    return statement switch {
      IrAlternativeStmt alternative => Collapse(original ? alternative.Original : alternative.Chosen, original),
      IrBlock block => block with { Statements = Spliced(block.Statements, original) },
      _ => IrTree.With(statement, [.. IrTree.Expressions(statement).Select(expression => Collapse(expression, original))],
        [.. IrTree.Blocks(statement).Select(block => (IrBlock)Collapse(block, original))])
    };
  }

  /// <summary>Whether an expression node is an alternative or has one among the statements of its own body.</summary>
  private static bool Marks(IrExpr node) => node switch {
    IrAlternative => true,
    IrBlockValue block => Statements(block.Body).Any(inner => inner is IrAlternativeStmt),
    IrLambda lambda => Statements(lambda.Body).Any(inner => inner is IrAlternativeStmt),
    _ => false
  };

  /// <summary>Every statement within a statement, the statement first, both parts of an alternative included.</summary>
  private static IEnumerable<IrStmt> Statements(IrStmt statement) {
    var pending = new Stack<IrStmt>();
    pending.Push(statement);
    while (pending.Count > 0) {
      var current = pending.Pop();
      yield return current;
      var inner = current is IrBlock block ? block.Statements : IrTree.Blocks(current);
      for (var index = inner.Count - 1; index >= 0; --index)
        pending.Push(inner[index]);
    }
  }

}
