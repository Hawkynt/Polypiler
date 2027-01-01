using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// The operands of an expression run left to right, as Microsoft's cscript and Visual Basic run them
/// (#1925). A statement's side work, such as the temporary of a <c>Variant</c> a built-in function
/// converts or the receiver of a method, runs before the statement, while a call lowered earlier can
/// stay inside it. So where an operand lowered later adds side work, every operand lowered before it
/// that calls something is kept in a temporary declared at the point it was evaluated. A variable is
/// read later in a script: cscript takes a variable operand by reference and reads it only when the
/// operator or the call takes it, after the calls to its right ran (<c>v &amp; Bump()</c>, where
/// <c>Bump</c> sets <c>v</c> to 2, is <c>2x</c>). So in a script a call to the right of a variable runs
/// in a temporary, before the statement reads the variable; in parentheses the variable is a value,
/// read where it stands.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>Whether evaluating an expression calls something: a procedure, a method, a constructor or the host.</summary>
  private static bool Calls(IrExpr expression)
    => IrTree.Nodes(expression).Any(node => node is IrCall or IrMethodCall or IrInvoke or IrForeignCall or IrNew or IrHost);

  /// <summary>
  /// <paramref name="earlier"/>, which was lowered when the side work stood at <paramref name="mark"/>
  /// statements: kept in a temporary declared there where the side work grew since and it calls something.
  /// </summary>
  private IrExpr Settled(IrExpr earlier, int mark) {
    if (this._pending.Count == mark || !Calls(earlier))
      return earlier;
    var local = new IrLocal($"ply{++this._temporaries}", earlier.Type);
    this._declared.Add(local);
    this._pending.Insert(mark, new IrDeclare(local, earlier));
    return new IrLocalRef(local);
  }

  /// <summary><paramref name="earlier"/> settled as <see cref="Settled(IrExpr, int)"/> settles its expression.</summary>
  private VbaValue Settled(VbaValue earlier, int mark) => earlier with { Expr = this.Settled(earlier.Expr, mark) };

  /// <summary>Whether an operand is a variable of a script, which cscript reads only when the operator or the call takes it.</summary>
  private bool IsVariable(VbaExpr expression)
    => this.Script && expression is VbaName { Name: var name }
      && (this._locals.ContainsKey(name) || this._globals.ContainsKey(name) || this._held.ContainsKey(name) || this._class is { } info && info.Fields.ContainsKey(name));

  /// <summary>An operand to the right of a variable of a script: kept in a temporary where it calls something, so that the call runs before the variable is read.</summary>
  private IrExpr AfterVariable(IrExpr value) => Calls(value) ? new IrLocalRef(this.Temporary(value.Type, value)) : value;

  /// <summary><paramref name="value"/> kept as <see cref="AfterVariable(IrExpr)"/> keeps its expression.</summary>
  private VbaValue AfterVariable(VbaValue value) => value with { Expr = this.AfterVariable(value.Expr) };

  /// <summary>
  /// The expressions lowered by <paramref name="lower"/> left to right, each kept in a temporary where one
  /// to its right adds side work. A variable of a script with a call to its right is lowered last, and
  /// the calls to its right run in temporaries, so that the variable is read after them.
  /// </summary>
  private List<IrExpr> InOrder(IReadOnlyList<VbaExpr> expressions, Func<VbaExpr, IrExpr> lower) {
    var lowered = new IrExpr?[expressions.Count];
    var deferred = new List<int>();
    for (var index = 0; index < expressions.Count; ++index) {
      if (this.IsVariable(expressions[index]) && expressions.Skip(index + 1).Any(this.MayAddWork)) {
        deferred.Add(index);
        continue;
      }

      var mark = this._pending.Count;
      var value = lower(expressions[index]);
      if (deferred.Count > 0)
        value = this.AfterVariable(value);
      // From the last to the first: each is declared at the mark, ahead of the ones declared there before it.
      for (var earlier = index - 1; earlier >= 0; --earlier)
        if (lowered[earlier] is { } before)
          lowered[earlier] = this.Settled(before, mark);
      lowered[index] = value;
    }

    foreach (var index in deferred)
      lowered[index] = lower(expressions[index]);
    return [.. lowered.Select(value => value!)];
  }

  /// <summary>The values of <paramref name="expressions"/>, lowered as <see cref="InOrder(IReadOnlyList{VbaExpr}, Func{VbaExpr, IrExpr})"/> lowers them.</summary>
  private List<VbaValue> InOrder(IReadOnlyList<VbaExpr> expressions) {
    var values = new Dictionary<VbaExpr, VbaValue>(ReferenceEqualityComparer.Instance);
    var lowered = this.InOrder(expressions, expression => {
      var value = this.Expression(expression);
      values[expression] = value;
      return value.Expr;
    });
    return [.. expressions.Select((expression, index) => values[expression] with { Expr = lowered[index] })];
  }

  /// <summary>
  /// Whether an argument of a built-in function may add side work: anything but a literal, a variable or
  /// a constant, and the operators over them. An argument to its left that calls something is then kept
  /// in a temporary before it is lowered, since the built-in holds the values it was given.
  /// </summary>
  private bool MayAddWork(VbaExpr expression) => Expressions(expression).Any(node => node switch {
    VbaInteger or VbaFloat or VbaString or VbaDate or VbaBoolean or VbaEmpty or VbaNull or VbaNothing or VbaUnary or VbaBinary or VbaParenthesized => false,
    VbaName name => !this._locals.ContainsKey(name.Name) && !this._globals.ContainsKey(name.Name) && !this._localConstants.ContainsKey(name.Name) && !this._constants.ContainsKey(name.Name),
    _ => true
  });

}
