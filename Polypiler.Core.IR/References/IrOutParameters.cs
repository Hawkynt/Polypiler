using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// The definite assignment of the <c>out</c> parameters of a function (ADR 0013 decision 1): no read
/// through one before the function has certainly written it, and every path that returns has written
/// each - the rule of C# ("Definite assignment", ECMA-334), checked on the tree. A path is the set of
/// parameters it has certainly written; a path that has ended (a return, a throw, a break, a continue)
/// is <see langword="null"/>, which every set meets as itself. A loop counts none of the writes of its
/// body, which may run no pass, and a branch of a conditional expression none of its own.
/// </summary>
internal sealed class IrOutParameters {

  private readonly IReadOnlyList<IrLocal> _outs;
  private readonly Func<string, IrFunction?> _functions;
  private readonly List<string> _found = [];

  /// <summary>The sets the paths that leave by a break carry, one per switch and loop around the code walked.</summary>
  private readonly Stack<List<HashSet<IrLocal>>> _breaks = new();

  private IrOutParameters(IReadOnlyList<IrLocal> outs, Func<string, IrFunction?> functions) {
    this._outs = outs;
    this._functions = functions;
  }

  /// <summary>The rules broken in a function; empty for one without <c>out</c> parameters.</summary>
  /// <param name="function">The function.</param>
  /// <param name="functions">The functions of the module by name, for the parameters of the calls.</param>
  /// <returns>One message per rule broken.</returns>
  public static IReadOnlyList<string> Problems(IrFunction function, Func<string, IrFunction?> functions) {
    var outs = function.Parameters.Where(parameter => parameter.Mode == IrLocalMode.Out).ToList();
    if (outs.Count == 0)
      return [];

    var walk = new IrOutParameters(outs, functions);
    if (walk.Block(function.Body, []) is { } end)
      walk.Returned(end);

    return walk._found;
  }

  private void Report(string message) {
    if (!this._found.Contains(message))
      this._found.Add(message);
  }

  /// <summary>A path leaves the function: every <c>out</c> parameter is written.</summary>
  private void Returned(HashSet<IrLocal> written) {
    foreach (var parameter in this._outs.Where(parameter => !written.Contains(parameter)))
      this.Report($"the out parameter '{parameter.Name}' is not written on every path that returns");
  }

  /// <summary>The set two paths that meet have both written; an ended path is none.</summary>
  private static HashSet<IrLocal>? Meet(HashSet<IrLocal>? left, HashSet<IrLocal>? right) {
    if (left is null)
      return right;

    if (right is null)
      return left;

    var both = left.ToHashSet();
    both.IntersectWith(right);
    return both;
  }

  private HashSet<IrLocal>? Block(IrBlock block, HashSet<IrLocal> written) {
    HashSet<IrLocal>? path = written;
    foreach (var statement in block.Statements) {
      // Code after a return, a throw, a break or a continue runs on no path.
      if (path is null)
        break;

      path = this.Statement(statement, path);
    }

    return path;
  }

  private HashSet<IrLocal>? Statement(IrStmt statement, HashSet<IrLocal> written) {
    switch (statement) {
      case IrBlock block:
        return this.Block(block, written);
      case IrRefStore store:
        this.Expression(store.Value, written);
        if (store.Reference.Mode == IrLocalMode.Out)
          written.Add(store.Reference);

        return written;
      case IrReturn result:
        if (result.Value is { } value)
          this.Expression(value, written);

        this.Returned(written);
        return null;
      case IrThrow thrown:
        this.Expression(thrown.Exception, written);
        return null;
      case IrRethrow:
        return null;
      case IrBreak:
        if (this._breaks.Count > 0)
          this._breaks.Peek().Add(written);

        return null;
      case IrContinue:
        return null;
      case IrIf conditional:
        this.Expression(conditional.Condition, written);
        var then = this.Block(conditional.Then, written.ToHashSet());
        var otherwise = conditional.Else is null ? written : this.Block(conditional.Else, written.ToHashSet());
        return Meet(then, otherwise);
      case IrSwitch choice:
        return this.Switch(choice, written);
      case IrTry attempt:
        return this.Try(attempt, written);
      case IrWhile or IrDoWhile or IrFor or IrForEachCollection or IrForEachSequence:
        // A loop may run its body no time, and leaves with what was written before it.
        foreach (var expression in IrTree.Expressions(statement))
          this.Expression(expression, written);

        this._breaks.Push([]);
        foreach (var block in IrTree.Blocks(statement))
          this.Block(block, written.ToHashSet());

        this._breaks.Pop();
        return written;
      default:
        foreach (var expression in IrTree.Expressions(statement))
          this.Expression(expression, written);

        HashSet<IrLocal>? path = written;
        foreach (var block in IrTree.Blocks(statement))
          path = path is null ? null : this.Block(block, path);

        return path;
    }
  }

  private HashSet<IrLocal>? Switch(IrSwitch choice, HashSet<IrLocal> written) {
    this.Expression(choice.Value, written);
    this._breaks.Push([]);
    HashSet<IrLocal>? after = choice.Sections.Any(section => section.IsDefault) ? null : written;
    foreach (var section in choice.Sections)
      after = Meet(after, this.Block(section.Body, written.ToHashSet()));

    foreach (var broken in this._breaks.Pop())
      after = Meet(after, broken);

    return after;
  }

  private HashSet<IrLocal>? Try(IrTry attempt, HashSet<IrLocal> written) {
    // A catch may start before the body wrote anything; a finally runs after either.
    var after = this.Block(attempt.Body, written.ToHashSet());
    foreach (var clause in attempt.Catches) {
      if (clause.Filter is { } filter)
        this.Expression(filter, written.ToHashSet());

      after = Meet(after, this.Block(clause.Body, written.ToHashSet()));
    }

    if (attempt.Finally is not { } final)
      return after;

    var finished = this.Block(final, written.ToHashSet());
    if (finished is null || after is null)
      return null;

    after.UnionWith(finished);
    return after;
  }

  /// <summary>An expression, its operands in the order they are evaluated: a read through an <c>out</c> parameter needs it written.</summary>
  private void Expression(IrExpr expression, HashSet<IrLocal> written) {
    switch (expression) {
      case IrRefLoad load:
        if (load.Reference.Mode == IrLocalMode.Out && this._outs.Contains(load.Reference) && !written.Contains(load.Reference))
          this.Report($"the out parameter '{load.Reference.Name}' is read before it is written");

        return;
      case IrCall call:
        this.Call(call, written);
        return;
      case IrConditional choice:
        this.Expression(choice.Condition, written);
        this.Expression(choice.WhenTrue, written.ToHashSet());
        this.Expression(choice.WhenFalse, written.ToHashSet());
        return;
      case IrLambda:
        // A lambda captures no reference (ADR 0013 decision 2), so it reads no out parameter.
        return;
      default:
        foreach (var operand in IrTree.Operands(expression))
          this.Expression(operand, written);

        return;
    }
  }

  /// <summary>A call: the arguments in order, then the <c>out</c> parameters passed on to an <c>out</c> parameter are written.</summary>
  private void Call(IrCall call, HashSet<IrLocal> written) {
    var parameters = this._functions(call.Function)?.Parameters;
    var passed = new List<IrLocal>();
    for (var index = 0; index < call.Arguments.Count; ++index) {
      var argument = call.Arguments[index];
      var mode = parameters is not null && index < parameters.Count ? parameters[index].Mode : IrLocalMode.Value;
      if (argument is IrRef { Place: IrRefLoad { Reference.Mode: IrLocalMode.Out } forwarded } && mode == IrLocalMode.Out) {
        passed.Add(forwarded.Reference);
        continue;
      }

      this.Expression(argument is IrRef reference ? reference.Place : argument, written);
    }

    written.UnionWith(passed);
  }

}
