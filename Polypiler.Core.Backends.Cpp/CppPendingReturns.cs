using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The returns with a pending block that works on what they give away (#4948): a <c>finally</c> block or the <c>Dispose</c>
/// of a <c>using</c> runs behind the <c>return</c>, where C++ has moved the variable already, or made it the result itself.
/// </summary>
internal sealed class CppPendingReturns {

  /// <summary>The variables the pending blocks of a place use, and those they only give another value.</summary>
  private sealed record Pending(IReadOnlySet<IrLocal> Used, IReadOnlySet<IrLocal> Replaced) {

    public static Pending None { get; } = new(new HashSet<IrLocal>(), new HashSet<IrLocal>());

    public Pending With(IEnumerable<IrLocal> used, IEnumerable<IrLocal> replaced) => new(this.Used.Concat(used).ToHashSet(), this.Replaced.Concat(replaced).ToHashSet());

  }

  private readonly Dictionary<IrExpr, Pending> _found = new(ReferenceEqualityComparer.Instance);

  private CppPendingReturns() { }

  /// <summary>Finds the returns of a function and of its closures.</summary>
  /// <param name="function">The function.</param>
  public static CppPendingReturns Of(IrFunction function) {
    var returns = new CppPendingReturns();
    if (IrBodies.Statements(function.Body).Any(statement => statement is IrTry { Finally: not null } or IrUsing) || IrTree.Nodes(function.Body).Any(node => node is IrLambda))
      returns.Walk(function.Body, Pending.None);
    return returns;
  }

  /// <summary>Whether a pending block reads or writes what a returned variable holds.</summary>
  /// <param name="value">The value of the return.</param>
  /// <param name="local">The variable.</param>
  public bool Uses(IrExpr value, IrLocal local) => this._found.TryGetValue(value, out var pending) && pending.Used.Contains(local);

  /// <summary>Whether C++ must leave a returned variable alone: a pending block uses it or gives it another value.</summary>
  /// <param name="value">The value of the return.</param>
  /// <param name="local">The variable.</param>
  public bool Keeps(IrExpr value, IrLocal local) => this._found.TryGetValue(value, out var pending) && (pending.Used.Contains(local) || pending.Replaced.Contains(local));

  private void Walk(IrBlock block, Pending pending) {
    foreach (var statement in block.Statements)
      this.Walk(statement, pending);
  }

  private void Walk(IrStmt statement, Pending pending) {
    // The blocks around a closure do not wait for its returns.
    foreach (var lambda in IrTree.Expressions(statement).SelectMany(IrTree.Nodes).OfType<IrLambda>())
      this.Walk(lambda.Body, Pending.None);

    switch (statement) {
      case IrReturn { Value: { } value } when !ReferenceEquals(pending, Pending.None):
        this._found[value] = this._found.TryGetValue(value, out var other) ? pending.With(other.Used, other.Replaced) : pending;
        break;
      case IrTry { Finally: { } final } attempt:
        var inner = pending.With(IrTree.Nodes(final).OfType<IrLocalRef>().Select(reference => reference.Local), CppLookingParameters.Given(final));
        this.Walk(attempt.Body, inner);
        foreach (var clause in attempt.Catches)
          this.Walk(clause.Body, inner);
        this.Walk(final, pending);
        break;
      case IrUsing scope:
        this.Walk(scope.Body, pending.With([scope.Resource], []));
        break;
      default:
        foreach (var part in IrTree.Blocks(statement))
          this.Walk(part, pending);
        break;
    }
  }

}
