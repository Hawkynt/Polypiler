using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

public static partial class GoBigWords {

  private sealed partial class Body {

    /// <summary>The variables that hold a later value of another one, by the ones that hold it, in the order of the assignments (#3945).</summary>
    private readonly Dictionary<IrLocal, IrLocal> _own = [];

    /// <summary>Those that are the same variable as an earlier one again.</summary>
    private readonly HashSet<IrLocal> _merged = [];

    /// <summary>
    /// The function with a variable of its own for every value a block gives one of any size that it declares, and the
    /// body one of its parameters: <c>value = value &amp; mask</c> says nothing about the values before, but all about what follows.
    /// </summary>
    /// <param name="function">The function.</param>
    /// <param name="own">Takes the new variables with the ones they were.</param>
    private static IrFunction Split(IrFunction function, Dictionary<IrLocal, IrLocal> own) {
      var scopes = new Scopes(function);
      return scopes.Splittable.Count == 0 ? function : new Splitting(function, scopes.Splittable, own).Run();
    }

    /// <summary>Takes the values of one variable for one again, those that are words and those that are not.</summary>
    private void Merge() {
      var kinds = new Dictionary<(IrLocal First, bool IsWord), IrLocal>();
      foreach (var (own, first) in this._own) {
        _ = kinds.TryAdd((first, this.IsWord(first)), this.Now(first));
        if (kinds.TryAdd((first, this.IsWord(own)), this.Now(own)))
          continue;

        this._words[own] = kinds[(first, this.IsWord(own))];
        _ = this._merged.Add(own);
      }
    }

  }

  /// <summary>Finds the variables of any size that a statement of the very block that declares them assigns, and that nothing else sees change.</summary>
  private sealed class Scopes {

    /// <summary>The variables that are declared, a parameter by the function.</summary>
    private readonly HashSet<IrLocal> _declared;

    /// <summary>Those that are declared twice: two scopes have a variable of the same name.</summary>
    private readonly HashSet<IrLocal> _twice = [];

    public HashSet<IrLocal> Splittable { get; } = [];

    public Scopes(IrFunction function) {
      this._declared = [.. function.Parameters.Where(IsOfAnySize)];
      this.Walk(function.Body, [.. this._declared]);
      this.Splittable.ExceptWith(this._twice);
      if (this.Splittable.Count > 0)
        this.Splittable.ExceptWith(SeenElsewhere(function));
    }

    private static bool IsOfAnySize(IrLocal local) => local is { Type.IsBigInt: true, IsReference: false };

    /// <summary>Goes through a block.</summary>
    /// <param name="block">The block.</param>
    /// <param name="own">The variables that are declared in it so far.</param>
    private void Walk(IrBlock block, HashSet<IrLocal> own) {
      foreach (var statement in block.Statements) {
        if (statement is IrBlock inner) {
          this.Walk(inner, []);
          continue;
        }

        if (statement is IrDeclare { Local: var declared } && IsOfAnySize(declared)) {
          if (!this._declared.Add(declared))
            _ = this._twice.Add(declared);
          _ = own.Add(declared);
        } else if (statement is IrAssign { Local: var assigned } && own.Contains(assigned))
          _ = this.Splittable.Add(assigned);

        foreach (var body in IrTree.Blocks(statement))
          this.Walk(body, []);
      }
    }

  }

  /// <summary>The variables a lambda captures or a reference is bound to: they change where no assignment stands.</summary>
  private static IEnumerable<IrLocal> SeenElsewhere(IrFunction function)
    => IrReferences.Bound(function).Concat(IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Captures));

  /// <summary>Writes a function with a new variable for every assignment to some.</summary>
  /// <param name="function">The function.</param>
  /// <param name="split">The variables.</param>
  /// <param name="own">Takes the new ones with the ones they were.</param>
  private sealed class Splitting(IrFunction function, HashSet<IrLocal> split, Dictionary<IrLocal, IrLocal> own) {

    private readonly HashSet<string> _names = [.. function.Parameters.Concat(function.Locals).Select(local => local.Name)];

    /// <summary>The variables that hold the present values, by the ones the function has.</summary>
    private readonly Dictionary<IrLocal, IrLocal> _now = [];

    public IrFunction Run() {
      var body = this.Block(function.Body, [.. function.Parameters]);
      return function with { Locals = [.. function.Locals, .. own.Keys], Body = body };
    }

    /// <summary>A block.</summary>
    /// <param name="block">The block.</param>
    /// <param name="declared">The variables that are declared in it so far.</param>
    private IrBlock Block(IrBlock block, HashSet<IrLocal> declared) {
      var statements = new List<IrStmt>(block.Statements.Count);
      foreach (var statement in block.Statements) {
        if (statement is IrDeclare { Local: var local })
          _ = declared.Add(local);
        statements.Add(statement is IrAssign { Local: var assigned } assignment && split.Contains(assigned) && declared.Contains(assigned) ? this.Anew(assignment) : this.Statement(statement));
      }

      return new(statements) { Origins = block.Origins };
    }

    /// <summary>An assignment as the declaration of a variable of its own.</summary>
    private IrDeclare Anew(IrAssign assignment) {
      var value = this.Expression(assignment.Value);
      var number = 2;
      while (!this._names.Add($"{assignment.Local.Name}${number}"))
        ++number;
      var local = new IrLocal($"{assignment.Local.Name}${number}", assignment.Local.Type);
      own.Add(local, assignment.Local);
      this._now[assignment.Local] = local;
      return new(local, value) { Origins = assignment.Origins };
    }

    private IrStmt Statement(IrStmt statement) {
      if (statement is IrBlock block)
        return this.Block(block, []);

      var written = IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(body => this.Block(body, []))]);
      return written is IrAssign assignment && this._now.TryGetValue(assignment.Local, out var assigned) ? assignment with { Local = assigned } : written;
    }

    private IrExpr Expression(IrExpr expression) => expression switch {
      IrLocalRef reference => this._now.TryGetValue(reference.Local, out var read) ? new IrLocalRef(read) { Origins = reference.Origins } : reference,
      IrBind bind => new IrBind(this._now.GetValueOrDefault(bind.Local, bind.Local), this.Expression(bind.Value)) { Origins = bind.Origins },
      IrBlockValue value => new IrBlockValue(this.Block(value.Body, []), this.Expression(value.Value)) { Origins = value.Origins },
      IrLambda => expression,
      _ => IrTree.Operands(expression) is { Count: > 0 } operands ? IrTree.With(expression, [.. operands.Select(this.Expression)]) : expression
    };

  }

}
