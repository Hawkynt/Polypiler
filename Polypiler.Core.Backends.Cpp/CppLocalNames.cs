using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The C++ names of the variables of a function (#4856). Two variables share a name where neither is in scope with the
/// other: the counter of a second loop is <c>i</c> again. Where they meet, the later one in the list has a number. Every
/// block of the IR is one in C++, so a variable counts as in scope in all of the block that declares it; the number a
/// frontend or a pass put behind a <c>$</c> is no part of a name.
/// </summary>
internal sealed class CppLocalNames {

  /// <summary>A stretch of the walk over a body, from the first statement of a block to its last one.</summary>
  private sealed class Scope(int start) {

    public int End { get; set; } = int.MaxValue;

    public bool Holds(int time) => time >= start && time <= this.End;

    public bool Meets(Scope other) => this.Holds(other.Start) || other.Holds(this.Start);

    private int Start => start;

  }

  private readonly Scope _function = new(0);

  private readonly Dictionary<IrLocal, HashSet<Scope>> _declared = [];

  private readonly Dictionary<IrLocal, List<int>> _named = [];

  private int _time;

  private CppLocalNames() { }

  /// <summary>Names the variables of a function or of a lambda.</summary>
  /// <param name="parameters">The parameters, which are in scope everywhere.</param>
  /// <param name="locals">The variables in their order.</param>
  /// <param name="body">The body.</param>
  /// <param name="around">The names of the variables around a lambda, which none of it takes.</param>
  /// <returns>The name of each parameter and variable.</returns>
  public static IReadOnlyDictionary<IrLocal, string> Of(IEnumerable<IrLocal> parameters, IEnumerable<IrLocal> locals, IrBlock body, IEnumerable<string>? around = null) {
    var scopes = new CppLocalNames();
    scopes.Walk(body, scopes._function);
    var taken = (around ?? []).Distinct().ToDictionary(name => name, _ => new List<Scope> { scopes._function }, StringComparer.Ordinal);
    var names = new Dictionary<IrLocal, string>();
    foreach (var parameter in parameters)
      names[parameter] = Take(taken, CppNaming.Identifier(parameter.Name, "p"), [scopes._function]);
    // A variable is listed as often as it is declared.
    foreach (var local in locals.Distinct())
      names[local] = Take(taken, CppNaming.Identifier(Plain(local.Name), "v"), scopes.Of(local));
    return names;
  }

  private static string Take(Dictionary<string, List<Scope>> taken, string name, IReadOnlyCollection<Scope> scopes) {
    var free = CppNaming.Free(name, candidate => taken.TryGetValue(candidate, out var others) && others.Any(other => scopes.Any(other.Meets)));
    if (!taken.TryGetValue(free, out var held))
      taken[free] = held = [];
    held.AddRange(scopes);
    return free;
  }

  /// <summary>A name without the number behind its last <c>$</c>; one with nothing in front of it stays.</summary>
  private static string Plain(string name)
    => name.LastIndexOf('$') is > 0 and var mark && mark < name.Length - 1 && name.AsSpan(mark + 1).IndexOfAnyExceptInRange('0', '9') < 0 ? name[..mark] : name;

  /// <summary>Where a variable is in scope: in the blocks that declare it, or everywhere if it is named outside of them.</summary>
  private IReadOnlyCollection<Scope> Of(IrLocal local)
    => this._declared.TryGetValue(local, out var scopes) && this._named.GetValueOrDefault(local, []).All(time => scopes.Any(scope => scope.Holds(time))) ? scopes : [this._function];

  private void Declare(IrLocal local, Scope scope) {
    if (!this._declared.TryGetValue(local, out var scopes))
      this._declared[local] = scopes = [];
    scopes.Add(scope);
  }

  private void Name(IrLocal local) {
    if (!this._named.TryGetValue(local, out var times))
      this._named[local] = times = [];
    times.Add(this._time);
  }

  private void Within(Action<Scope> walk) {
    var scope = new Scope(++this._time);
    walk(scope);
    scope.End = this._time++;
  }

  private void Walk(IrBlock block, Scope scope) {
    foreach (var statement in block.Statements)
      this.Walk(statement, scope);
  }

  private void Walk(IrStmt statement, Scope scope) {
    switch (statement) {
      case IrDeclare declaration:
        this.Declare(declaration.Local, scope);
        break;
      case IrAssign assignment:
        this.Name(assignment.Local);
        break;
      case IrRefStore store:
        this.Name(store.Reference);
        break;
      // What the statement itself declares is in scope in all of it.
      case IrForEachCollection or IrForEachSequence or IrUsing or IrTry:
        this.Within(own => {
          foreach (var local in Own(statement))
            this.Declare(local, own);
          this.Parts(statement, own);
        });
        return;
      case IrFor loop:
        loop.PerIteration.ToList().ForEach(this.Name);
        break;
    }

    this.Parts(statement, scope);
  }

  private static IEnumerable<IrLocal> Own(IrStmt statement) => (statement switch {
    IrForEachCollection loop => [loop.Element, loop.Value],
    IrForEachSequence loop => [loop.Element],
    IrUsing held => [held.Resource],
    _ => (IEnumerable<IrLocal?>)((IrTry)statement).Catches.Select(clause => clause.Local)
  }).OfType<IrLocal>();

  private void Parts(IrStmt statement, Scope scope) {
    foreach (var value in IrTree.Expressions(statement))
      this.Walk(value, scope);
    foreach (var block in IrTree.Blocks(statement))
      this.Within(own => this.Walk(block, own));
  }

  private void Walk(IrExpr expression, Scope scope) {
    switch (expression) {
      case IrLocalRef read:
        this.Name(read.Local);
        break;
      case IrRefLoad read:
        this.Name(read.Reference);
        break;
      case IrBind bind:
        this.Name(bind.Local);
        break;
      case IrLambda lambda:
        lambda.Captures.ToList().ForEach(this.Name);
        this.Within(own => this.Walk(lambda.Body, own));
        break;
      // Its statements may stand in front of the statement it is in.
      case IrBlockValue block:
        this.Walk(block.Body, scope);
        break;
    }

    foreach (var operand in IrTree.Operands(expression))
      this.Walk(operand, scope);
  }

}
