using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// Variables of one name and type in scopes beside each other (#3200). The IR has one local for them, and the
/// writer asks of a local whether anything reads it, while Go refuses each declaration nothing reads. So a
/// declaration whose scope does not read it gets a local of its own, which the writer leaves out as any other
/// nothing reads.
/// </summary>
internal static class GoUnreadLocals {

  /// <summary>The module with every declaration its scope does not read on a local that nothing reads.</summary>
  /// <param name="module">The module, verified: no local is declared again where it is visible.</param>
  /// <returns>The module to write.</returns>
  public static IrModule Separate(IrModule module) => module with { Functions = [.. module.Functions.Select(Separate)] };

  private static IrFunction Separate(IrFunction function) {
    var repeated = Declared(function.Body).GroupBy(local => local).Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet();
    if (repeated.Count == 0)
      return function;

    var separating = new Separating(function, repeated);
    var body = separating.Block(function.Body);
    return separating.Own.Count == 0 ? function : function with { Locals = [.. function.Locals, .. separating.Own.Values], Body = body };
  }

  /// <summary>The locals of every declaration of a body, those of its closures included.</summary>
  private static IEnumerable<IrLocal> Declared(IrStmt statement) {
    if (statement is IrBlock block)
      return block.Statements.SelectMany(Declared);

    var closures = IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Select(node => node switch { IrLambda lambda => lambda.Body, IrBlockValue value => value.Body, _ => null }).OfType<IrBlock>();
    return Bound(statement).Concat(IrTree.Blocks(statement).Concat(closures).SelectMany(Declared));
  }

  /// <summary>The locals a statement other than a block declares, for what follows it or for a block it holds.</summary>
  private static IEnumerable<IrLocal> Bound(IrStmt statement) => statement switch {
    IrDeclare declaration => [declaration.Local],
    IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
    IrForEachSequence loop => [loop.Element],
    IrTry attempt => attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>(),
    _ => []
  };

  /// <summary>Whether statements read a local; a write is none.</summary>
  private static bool Reads(IEnumerable<IrStmt> statements, IrLocal local)
    => statements.SelectMany(IrTree.Nodes).Any(node => node is IrLocalRef reference && reference.Local == local);

  private sealed class Separating(IrFunction function, HashSet<IrLocal> repeated) {

    private readonly HashSet<string> _names = [.. function.Parameters.Concat(function.Locals).Select(local => local.Name)];

    /// <summary>The locals that stand for others where the statement being rewritten is.</summary>
    private Dictionary<IrLocal, IrLocal> _here = [];

    /// <summary>The local nothing reads of each that has such a scope.</summary>
    public Dictionary<IrLocal, IrLocal> Own { get; } = [];

    private IrLocal Of(IrLocal local) => this._here.GetValueOrDefault(local, local);

    /// <summary>Runs a rewrite where some locals may stand for others, and forgets them behind it.</summary>
    private T Within<T>(Func<T> rewrite) {
      var outer = this._here;
      this._here = new(outer);
      var rewritten = rewrite();
      this._here = outer;
      return rewritten;
    }

    /// <summary>Lets a local declared for some statements stand for another where they do not read it.</summary>
    private void Declare(IrLocal? local, IEnumerable<IrStmt> scope) {
      if (local is null || !repeated.Contains(local) || Reads(scope, local))
        return;

      if (!this.Own.TryGetValue(local, out var own)) {
        own = local with { Name = GoNaming.Free(local.Name + "Unread", name => !this._names.Add(name)) };
        this.Own.Add(local, own);
      }

      this._here[local] = own;
    }

    public IrBlock Block(IrBlock block) => this.Scope(block, null).Body;

    /// <summary>A block and the value evaluated in the scope of its declarations, which only that of a block value has.</summary>
    private (IrBlock Body, IrExpr? Value) Scope(IrBlock block, IrExpr? value) => this.Within(() => {
      IReadOnlyList<IrStmt> scope = value is null ? block.Statements : [.. block.Statements, new IrExprStmt(value)];
      var statements = new List<IrStmt>();
      foreach (var (index, statement) in block.Statements.Index()) {
        if (statement is IrDeclare declaration)
          this.Declare(declaration.Local, scope.Skip(index));

        statements.Add(this.Statement(statement));
      }

      return (block with { Statements = statements }, value is null ? null : this.Expression(value));
    });

    private IrStmt Statement(IrStmt statement) => statement switch {
      IrBlock block => this.Block(block),
      IrDeclare declaration => ((IrDeclare)this.Parts(declaration)) with { Local = this.Of(declaration.Local) },
      IrAssign assignment => assignment with { Local = this.Of(assignment.Local), Value = this.Expression(assignment.Value) },
      IrForEachCollection loop => this.Within(() => {
        var collection = this.Expression(loop.Collection);
        this.Declare(loop.Element, [loop.Body]);
        this.Declare(loop.Value, [loop.Body]);
        return loop with { Collection = collection, Element = loop.Element is { } element ? this.Of(element) : null, Value = loop.Value is { } value ? this.Of(value) : null, Body = this.Block(loop.Body) };
      }),
      IrForEachSequence loop => this.Within(() => {
        var sequence = this.Expression(loop.Sequence);
        this.Declare(loop.Element, [loop.Body]);
        return new IrForEachSequence(this.Of(loop.Element), sequence, this.Block(loop.Body));
      }),
      IrTry attempt => attempt with { Body = this.Block(attempt.Body), Catches = [.. attempt.Catches.Select(this.Clause)], Finally = attempt.Finally is { } final ? this.Block(final) : null },
      _ => this.Parts(statement)
    };

    private IrStmt Parts(IrStmt statement) => IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)]);

    private IrCatch Clause(IrCatch clause) => this.Within(() => {
      this.Declare(clause.Local, clause.Filter is { } read ? [new IrExprStmt(read), clause.Body] : [clause.Body]);
      return clause with { Local = clause.Local is { } local ? this.Of(local) : null, Filter = clause.Filter is { } filter ? this.Expression(filter) : null, Body = this.Block(clause.Body) };
    });

    /// <summary>An expression with the locals its assignments and closures name; the same object where they name none that changes.</summary>
    private IrExpr Expression(IrExpr expression) {
      switch (expression) {
        case IrBind bind:
          return bind with { Local = this.Of(bind.Local), Value = this.Expression(bind.Value) };
        case IrBlockValue block: {
          var (body, value) = this.Scope(block.Body, block.Value);
          return new IrBlockValue(body, value!) { Origins = block.Origins };
        }
        case IrLambda lambda:
          return this.Within(() => {
            // What the closure does not capture is a variable of its own, whatever its name.
            this._here = this._here.Where(pair => lambda.Captures.Contains(pair.Key)).ToDictionary();
            return lambda with { Captures = [.. lambda.Captures.Select(this.Of)], Body = this.Block(lambda.Body) };
          });
      }

      var operands = IrTree.Operands(expression);
      var rewritten = operands.Select(this.Expression).ToList();
      return operands.Zip(rewritten).All(pair => ReferenceEquals(pair.First, pair.Second)) ? expression : IrTree.With(expression, rewritten);
    }

  }

}
