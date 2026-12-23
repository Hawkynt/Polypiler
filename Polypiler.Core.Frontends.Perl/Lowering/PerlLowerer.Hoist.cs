using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// A scalar assignment whose value is used (#1905): <c>(my $q = 3) * 2</c>, <c>my $p = shift or die</c>,
/// <c>while (my $x = shift @a)</c>, <c>return ($s = f()) &gt;&gt; 16</c>. perl assigns, then gives the
/// variable. The IR has no assignment that is an expression, so the lowering moves the assignment in
/// front of the statement that holds it and reads the variable where the assignment stood. That keeps
/// perl's order only where nothing the statement evaluates comes first: the assignment must lie on the
/// path perl evaluates first - the left operand of an operator, the condition of a short-circuit or a
/// conditional, the first argument - with only variables and constants evaluated before it, none of them
/// the variable it assigns. A loop's condition is evaluated at the top of each iteration.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>Where the assignments of the statement being lowered go, and which of its assignments may go there.</summary>
  private (List<IrStmt> Sink, HashSet<PerlAssign> Assignments)? _hoisting;

  /// <summary>
  /// Lowers with the assignments of an expression that may move going in front, into a list of statements:
  /// those of a condition, itself one included, or those inside the value of an assignment that is a statement.
  /// </summary>
  private T Hoisting<T>(PerlExpr expression, List<IrStmt> sink, Func<T> lower) {
    var saved = this._hoisting;
    var assignments = new HashSet<PerlAssign>(ReferenceEqualityComparer.Instance);
    Hoistable(expression, assignments, []);
    this._hoisting = assignments.Count > 0 ? (sink, assignments) : null;
    try {
      return lower();
    } finally {
      this._hoisting = saved;
    }
  }

  private void Hoisting(PerlExpr expression, List<IrStmt> sink, Action lower) => this.Hoisting(expression, sink, () => {
    lower();
    return true;
  });

  /// <summary>Whether an assignment of the statement being lowered moves in front of it.</summary>
  private bool IsHoisted(PerlAssign assign) => this._hoisting is { } hoisting && hoisting.Assignments.Contains(assign);

  /// <summary>An assignment that moved: assigned in front of the statement, read where it stood.</summary>
  private IrExpr LowerHoisted(PerlAssign assign) {
    var sink = this._hoisting!.Value.Sink;
    if (!this.TryLowerAssignmentStatement(assign, sink))
      throw this.Fail(PerlFrontend.ScalarUnsupported, "assignment as an expression");
    return this.LiftExpr(assign.Target is PerlDeclaration { Variables: [var only] } ? only : assign.Target, PerlWant.Scalar);
  }

  /// <summary>
  /// The assignments on the path perl evaluates first, from a node: those of a scalar target are taken,
  /// a child is visited while every child before it is pure and reads none of <paramref name="before"/>'s
  /// names, and a short-circuit or a conditional continues into its condition only.
  /// </summary>
  private static void Hoistable(PerlExpr node, HashSet<PerlAssign> assignments, HashSet<string> before) {
    if (node is PerlAssign assign) {
      if (!IsScalarTarget(assign.Target) || TargetName(assign.Target) is not { } name || before.Contains(name))
        return;
      Hoistable(assign.Value, assignments, before);
      assignments.Add(assign);
      return;
    }
    IEnumerable<PerlNode> children = node switch {
      PerlBinary { Operator: "&&" or "||" or "//" or "and" or "or" } logical => [logical.Left],
      PerlTernary ternary => [ternary.Condition],
      PerlAnonSub or PerlDoBlock or PerlEvalBlock => [],
      _ when IsListBlockCall(node) => [],
      _ => PerlWalk.Children(node)
    };
    var read = new HashSet<string>(before, StringComparer.Ordinal);
    foreach (var child in children) {
      if (child is not PerlExpr expression)
        return;
      Hoistable(expression, assignments, read);
      if (!IsPure(expression))
        return;
      foreach (var variable in PerlWalk.Descendants(expression).OfType<PerlVariable>())
        read.Add(variable.Name);
    }
  }

  /// <summary>Whether a target is one scalar: a variable, a declaration of one, an element.</summary>
  private static bool IsScalarTarget(PerlExpr target)
    => target is PerlVariable { Sigil: '$' } or PerlElement or PerlDeclaration { Parenthesized: false, Variables: [{ Sigil: '$' }] };

  private static string? TargetName(PerlExpr target) => target switch {
    PerlVariable variable => variable.Name,
    PerlDeclaration { Variables: [var only] } => only.Name,
    PerlElement { Aggregate: PerlVariable aggregate } => aggregate.Name,
    _ => null
  };

  /// <summary>Whether an expression only reads: variables, constants and the operators of them.</summary>
  private static bool IsPure(PerlExpr expression)
    => PerlWalk.Descendants(expression).All(node => node is PerlVariable or PerlNumber or PerlString or PerlInterpolation or PerlElement
      or PerlBinary or PerlUnary or PerlList or PerlTernary);

}
