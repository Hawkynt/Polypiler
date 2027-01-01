using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// Locals nothing reads (#3887), as the parameter of an inlined lambda whose uses were folded: C# warns of one that is only given
/// constants (CS0219). A declaration or an assignment of such a local is left out where its value has no effect and never
/// traps, and is the call alone where it is a call. A local with any other value keeps its declaration, of which C# does not warn.
/// </summary>
internal static class CSharpUnreadLocals {

  /// <summary>The module without the locals nothing reads.</summary>
  /// <param name="module">The module to write.</param>
  /// <returns>The module; the same object where every local is read.</returns>
  public static IrModule Drop(IrModule module) {
    var functions = module.Functions.Select(Drop).ToList();
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? module : module with { Functions = functions };
  }

  private static IrFunction Drop(IrFunction function) {
    // A value that is left out may have been the last to read another local.
    while (new Dropping(function.Body).Result is { } body)
      function = function with { Body = body, Locals = [.. function.Locals.Intersect(Statements(body).SelectMany(Named))] };

    return function;
  }

  /// <summary>Every statement within a statement, those in the bodies of its closures and block values included.</summary>
  private static IEnumerable<IrStmt> Statements(IrStmt statement) {
    if (statement is IrBlock block)
      return block.Statements.SelectMany(Statements);

    var closures = IrTree.Expressions(statement).SelectMany(Shallow).Select(node => node switch { IrLambda lambda => lambda.Body, IrBlockValue value => value.Body, _ => null }).OfType<IrBlock>();
    return new[] { statement }.Concat(IrTree.Blocks(statement).Concat(closures).SelectMany(Statements));
  }

  /// <summary>The nodes of an expression, without those of the statements within it.</summary>
  private static IEnumerable<IrExpr> Shallow(IrExpr expression) => new[] { expression }.Concat(expression switch {
    IrLambda => [],
    IrBlockValue value => Shallow(value.Value),
    _ => IrTree.Operands(expression).SelectMany(Shallow)
  });

  /// <summary>Every local a statement other than a block names itself, one it only declares or assigns too.</summary>
  private static IEnumerable<IrLocal> Named(IrStmt statement) => statement switch {
    IrDeclare declaration => Used(statement).Append(declaration.Local),
    IrAssign assignment => Used(statement).Append(assignment.Local),
    _ => Used(statement)
  };

  /// <summary>The locals a statement other than a block needs itself: all it names but the one it declares or assigns.</summary>
  private static IEnumerable<IrLocal> Used(IrStmt statement) => IrTree.Expressions(statement).SelectMany(Shallow).SelectMany<IrExpr, IrLocal>(node => node switch {
    IrLocalRef reference => [reference.Local],
    IrRefLoad load => [load.Reference],
    IrBind bind => [bind.Local],
    IrLambda lambda => lambda.Captures,
    _ => []
  }).Concat(statement switch {
    IrRefStore store => [store.Reference],
    IrFor loop => loop.PerIteration,
    IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
    IrForEachSequence loop => [loop.Element],
    IrUsing scope => [scope.Resource],
    IrTry attempt => attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>(),
    _ => []
  });

  /// <summary>Whether a value is left out, or is a call that stands alone.</summary>
  private static bool Goes(IrExpr? value) => value is null or IrCall or IrMethodCall { Method.Kind: IrMethodKind.Method } || IrPurity.IsPure(value);

  /// <summary>One pass over a body.</summary>
  private sealed class Dropping {

    /// <summary>The locals some statement of the body reads.</summary>
    private readonly HashSet<IrLocal> _used;

    /// <summary>The locals two scopes of the body declare: the IR has one local for them.</summary>
    private readonly HashSet<IrLocal> _repeated;

    private bool _changed;

    public Dropping(IrBlock body) {
      var statements = Statements(body).ToList();
      this._used = [.. statements.SelectMany(Used)];
      var declared = statements.OfType<IrDeclare>().Select(declaration => declaration.Local).ToList();
      this._repeated = [.. declared.GroupBy(local => local).Where(group => group.Skip(1).Any()).Select(group => group.Key)];
      var written = declared.All(this._used.Contains) && this._repeated.Count == 0 ? body : this.Block(body, []);
      this.Result = this._changed ? written : null;
    }

    /// <summary>The body without the locals nothing reads; <see langword="null"/> where there are none.</summary>
    public IrBlock? Result { get; }

    /// <summary>A block without the declarations nothing behind them reads, and without what is assigned to those and to the ones around it.</summary>
    private IrBlock Block(IrBlock block, HashSet<IrLocal> around) {
      var dropped = new HashSet<IrLocal>(around);
      var statements = new List<IrStmt>();
      foreach (var (index, statement) in block.Statements.Index())
        switch (statement) {
          case IrDeclare declaration when this.IsUnread(declaration, block.Statements.Skip(index + 1)):
            dropped.Add(declaration.Local);
            this.Leave(declaration.Initializer, statements);
            break;
          case IrDeclare declaration:
            dropped.Remove(declaration.Local);
            statements.Add(declaration);
            break;
          case IrAssign assignment when dropped.Contains(assignment.Local):
            this.Leave(assignment.Value, statements);
            break;
          case IrBlock inner:
            statements.Add(this.Block(inner, dropped));
            break;
          default:
            statements.Add(IrTree.Blocks(statement) is { Count: > 0 } blocks ? IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(inner => this.Block(inner, dropped))]) : statement);
            break;
        }

      return block with { Statements = statements };
    }

    private bool IsUnread(IrDeclare declaration, IEnumerable<IrStmt> scope) {
      if (this._used.Contains(declaration.Local) && !this._repeated.Contains(declaration.Local) || !Goes(declaration.Initializer))
        return false;

      var behind = scope.SelectMany(Statements).ToList();
      return !behind.SelectMany(Used).Contains(declaration.Local) && behind.OfType<IrAssign>().All(assignment => assignment.Local != declaration.Local || Goes(assignment.Value));
    }

    /// <summary>What is left of a value nothing reads: its call.</summary>
    private void Leave(IrExpr? value, List<IrStmt> statements) {
      this._changed = true;
      if (value is not null && !IrPurity.IsPure(value))
        statements.Add(new IrExprStmt(value));
    }

  }

}
