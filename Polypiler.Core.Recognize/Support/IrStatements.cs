using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Recognize;

/// <summary>The parts of a statement a rule looks into: its own expressions, its blocks, and what it writes.</summary>
public static class IrStatements {

  /// <summary>The expressions a statement evaluates itself, in order, without those of its blocks.</summary>
  /// <param name="statement">The statement.</param>
  /// <returns>The expressions.</returns>
  public static IReadOnlyList<IrExpr> Expressions(IrStmt statement) => IrTree.Expressions(statement);

  /// <summary>The blocks a statement holds directly.</summary>
  /// <param name="statement">The statement.</param>
  /// <returns>The blocks, in the order they appear.</returns>
  public static IReadOnlyList<IrBlock> Blocks(IrStmt statement) => statement switch {
    IrBlock block => [block],
    IrIf { Else: { } otherwise } conditional => [conditional.Then, otherwise],
    IrIf conditional => [conditional.Then],
    IrWhile loop => [loop.Body],
    IrDoWhile loop => [loop.Body],
    IrFor loop => [loop.Body, loop.Step],
    IrSwitch choice => [.. choice.Sections.Select(section => section.Body)],
    IrTry attempt => [attempt.Body, .. attempt.Catches.Select(clause => clause.Body), .. attempt.Finally is { } final ? [final] : (IrBlock[])[]],
    IrUsing scope => [scope.Body],
    IrMonitor monitor => [monitor.Body],
    IrForEachCollection loop => [loop.Body],
    IrForEachSequence loop => [loop.Body],
    // What is read or written is asked of both parts (ADR 0400).
    IrAlternativeStmt alternative => [alternative.Chosen, alternative.Original],
    _ => []
  };

  /// <summary>Every statement within a statement, the statement first.</summary>
  /// <param name="statement">The statement.</param>
  /// <returns>The statements in pre-order.</returns>
  public static IEnumerable<IrStmt> All(IrStmt statement) {
    yield return statement;
    var inner = statement is IrBlock block ? block.Statements : Blocks(statement).SelectMany(nested => nested.Statements);
    foreach (var nested in inner.SelectMany(All))
      yield return nested;
  }

  /// <summary>
  /// Every statement that runs as part of a statement: those of <see cref="All"/>, and those of the bodies
  /// of the block values its expressions hold, at any depth (#2019).
  /// </summary>
  /// <param name="statement">The statement.</param>
  /// <returns>The statements, those of the blocks first.</returns>
  public static IEnumerable<IrStmt> Executed(IrStmt statement) => All(statement).Concat(AllExpressions(statement).SelectMany(IrShape.Nodes)
    .OfType<IrBlockValue>().SelectMany(block => All(block.Body)));

  /// <summary>Every expression a statement evaluates, those of its blocks included.</summary>
  /// <param name="statement">The statement.</param>
  /// <returns>The top-level expressions.</returns>
  public static IEnumerable<IrExpr> AllExpressions(IrStmt statement) => All(statement).SelectMany(Expressions);

  /// <summary>Whether a statement reads or writes a variable anywhere, in the body of a block value too.</summary>
  /// <param name="statement">The statement.</param>
  /// <param name="local">The variable.</param>
  /// <returns><see langword="true"/> when it names the variable.</returns>
  public static bool Mentions(IrStmt statement, IrLocal local)
    => Executed(statement).Any(inner => inner is IrAssign assign && assign.Local == local || inner is IrDeclare declare && declare.Local == local
        || inner is IrUsing scope && scope.Resource == local || inner is IrForEachSequence loop && loop.Element == local)
      || AllExpressions(statement).Any(expression => IrShape.Reads(expression, local));

  /// <summary>
  /// The variables a statement writes anywhere, in the body of a block value too: by assignment,
  /// declaration, step, or a store into one of their fields.
  /// </summary>
  /// <param name="statement">The statement.</param>
  /// <returns>Each variable once.</returns>
  public static IReadOnlyCollection<IrLocal> Writes(IrStmt statement) {
    var written = new List<IrLocal>();
    foreach (var inner in Executed(statement))
      if (inner is IrAssign assign)
        written.Add(assign.Local);
      else if (inner is IrDeclare declare)
        written.Add(declare.Local);
      else if (inner is IrUsing scope)
        written.Add(scope.Resource);
      else if (inner is IrForEachSequence loop)
        written.Add(loop.Element);
      else if (inner is IrFieldStore { Target: var target } && Root(target) is { } root)
        written.Add(root);

    written.AddRange(AllExpressions(statement).SelectMany(IrShape.Nodes).OfType<IrStep>()
      .Select(step => step.Target).OfType<IrLocalRef>().Select(reference => reference.Local));
    written.AddRange(AllExpressions(statement).SelectMany(IrShape.Nodes).OfType<IrBind>().Select(bind => bind.Local));
    // A variable bound to a reference may be written through it by the call it is passed to (ADR 0013).
    written.AddRange(AllExpressions(statement).SelectMany(IrReferences.Passed).Where(local => !local.IsReference));
    return written.Distinct().ToList();
  }

  /// <summary>
  /// The variable a place of a field store is a part of: the variable itself, or the one whose field
  /// holds the place; <see langword="null"/> for an array element, whose array is shared by reference.
  /// </summary>
  /// <param name="place">The target of a field store.</param>
  /// <returns>The variable, or <see langword="null"/>.</returns>
  public static IrLocal? Root(IrExpr place) => place switch {
    IrLocalRef reference => reference.Local,
    IrFieldLoad load => Root(load.Target),
    _ => null
  };

  /// <summary>Whether a statement may leave its block other than by running to its end: a break, a continue or a return anywhere in it.</summary>
  /// <param name="statement">The statement.</param>
  /// <returns><see langword="true"/> when it holds a jump.</returns>
  public static bool Jumps(IrStmt statement) => Executed(statement).Any(inner => inner is IrBreak or IrContinue or IrReturn);

}
