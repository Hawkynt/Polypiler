using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The part of O0030 that keeps variables apart that share a name (#4846): <c>for (let i = at; …)</c> behind
/// <c>for (let i = 0; …)</c> is another variable, but the IR knows a variable by its name and its type. What is found of the
/// numbers of one would hold for the other as well, so that a counter stays a <c>double</c> because of a loop it has nothing to
/// do with. No variable is declared where one of its name is in scope, so each declaration has a name of its own while the
/// numbers are looked at, and gets its name back behind that.
/// </summary>
internal static class CppScopedVariables {

  /// <summary>What no name of a source has in it.</summary>
  private const char Mark = '\'';

  /// <summary>The module with a variable of numbers for each declaration.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where no two share a name.</returns>
  public static IrModule Split(IrModule module) => Each(module, Split);

  /// <summary>The module with the names of before; two variables of one type that are in scope together keep two.</summary>
  /// <param name="module">A module of <see cref="Split(IrModule)"/>, whatever types its variables have now.</param>
  /// <returns>The module rebuilt, or itself where it has all its names.</returns>
  public static IrModule Join(IrModule module) => Each(module, Join);

  private static IrModule Each(IrModule module, Func<IrFunction, IrFunction> change) {
    IReadOnlyList<IrFunction> functions = [.. module.Functions.Select(change)];
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private static bool IsNumber(IrType type) => type == IrType.F64 || type.IsBigInt || ((type.IsArray || type.IsList) && IsNumber(type.Element!));

  private static IrFunction Split(IrFunction function) {
    var shared = Statements(function.Body).OfType<IrDeclare>().Select(declaration => declaration.Local).Where(local => !local.IsReference && IsNumber(local.Type)).GroupBy(local => local).Where(declared => declared.Count() > 1).Select(declared => declared.Key).ToHashSet();
    if (shared.Count == 0)
      return function;

    shared.ExceptWith(Elsewhere(function));
    return shared.Count == 0 ? function : new Splitting(shared).Run(function);
  }

  private static IrFunction Join(IrFunction function) {
    foreach (var own in function.Locals.Where(local => local.Name.Contains(Mark)).Distinct().ToList()) {
      var name = own.Name[..own.Name.IndexOf(Mark)];
      var taken = function.Parameters.Concat(Elsewhere(function)).ToHashSet();
      var local = own with { Name = name };
      for (var number = 2; taken.Contains(local) || Meet(function.Body, own, local, false); ++number)
        local = own with { Name = $"{name}${number}" };
      function = new Joining(own, local).Run(function);
    }

    return function;
  }

  /// <summary>The variables something else than a declaration, an assignment or an expression of the function itself names.</summary>
  private static IEnumerable<IrLocal> Elsewhere(IrFunction function) => CppWordFacts.Hidden(function).Concat(Statements(function.Body).SelectMany(statement => statement switch {
    IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
    IrForEachSequence loop => [loop.Element],
    _ => []
  }));

  /// <summary>Every statement of a body, those of the values with statements among them.</summary>
  private static IEnumerable<IrStmt> Statements(IrBlock body) => IrTree.Nodes(body).OfType<IrBlockValue>().Select(value => value.Body).Prepend(body).SelectMany(IrBodies.Statements);

  /// <summary>Whether one of two variables is declared in a block where one of them is in scope.</summary>
  private static bool Meet(IrBlock block, IrLocal one, IrLocal other, bool inScope) {
    foreach (var statement in block.Statements) {
      if (statement is IrBlock inner ? Meet(inner, one, other, inScope) : IrTree.Nodes(new IrBlock([.. IrTree.Expressions(statement).Select(value => (IrStmt)new IrExprStmt(value))])).OfType<IrBlockValue>().Select(value => value.Body).Concat(IrTree.Blocks(statement)).Any(nested => Meet(nested, one, other, inScope)))
        return true;
      if (statement is not IrDeclare { Local: var local } || (local != one && local != other))
        continue;
      if (inScope)
        return true;

      inScope = true;
    }

    return false;
  }

  /// <summary>Gives the variables of a function other names.</summary>
  private abstract class Renaming : CppMapper {

    /// <summary>The variable that stands for another one where the walk is.</summary>
    protected abstract IrLocal Now(IrLocal local);

    protected override IrStmt Statement(IrStmt statement) => base.Statement(statement) switch {
      IrAssign assignment => assignment with { Local = this.Now(assignment.Local) },
      IrDeclare declaration => declaration with { Local = this.Now(declaration.Local) },
      // The loops inside had their turn: the variables of this one are in scope around them.
      IrFor { PerIteration.Count: > 0 } loop => loop with { PerIteration = [.. loop.PerIteration.Select(this.Now)] },
      var other => other
    };

    protected override IrExpr Value(IrExpr expression) => expression is IrLocalRef { Local: var local } read ? this.Now(local) is var now && now != local ? read with { Local = now, Type = now.Type } : read : this.Inside(expression);

  }

  /// <summary>Names each declaration behind the first one of a variable anew. Where a variable is in scope, the last declaration of it is the one.</summary>
  private sealed class Splitting(HashSet<IrLocal> shared) : Renaming {

    private readonly Dictionary<IrLocal, IrLocal> _now = [];

    private readonly Dictionary<IrLocal, int> _declared = [];

    public IrFunction Run(IrFunction function) {
      var body = this.Block(function.Body);
      // The names C++ gives follow the order of the variables: a variable that is listed more than once keeps its places.
      var places = new Dictionary<IrLocal, int>();
      var locals = function.Locals.Select(local => shared.Contains(local) ? Own(local, places[local] = places.GetValueOrDefault(local) + 1) : local).ToList();
      return function with { Locals = [.. locals, .. shared.SelectMany(local => Enumerable.Range(1, this._declared[local]).Select(number => Own(local, number))).Except(locals)], Body = body };
    }

    private static IrLocal Own(IrLocal local, int number) => number == 1 ? local : local with { Name = $"{local.Name}{Mark}{number}" };

    protected override IrLocal Now(IrLocal local) => this._now.GetValueOrDefault(local, local);

    protected override IrStmt Statement(IrStmt statement) {
      if (statement is IrDeclare { Local: var local } && shared.Contains(local) && (this._declared[local] = this._declared.GetValueOrDefault(local) + 1) is > 1 and var number)
        this._now[local] = Own(local, number);
      return base.Statement(statement);
    }

  }

  /// <summary>Gives one variable the name of another one.</summary>
  private sealed class Joining(IrLocal own, IrLocal to) : Renaming {

    public IrFunction Run(IrFunction function) => function with { Locals = [.. function.Locals.Select(this.Now)], Body = this.Block(function.Body) };

    protected override IrLocal Now(IrLocal local) => local == own ? to : local;

  }

}
