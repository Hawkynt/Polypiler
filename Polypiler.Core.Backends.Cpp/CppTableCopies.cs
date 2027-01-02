using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Private copies of functions that others than the module can call, for the calls that give them tables (#4536): the
/// parameters of a copy are views of the tables (<see cref="CppTableViews"/>), or references to those that have rows
/// (<see cref="CppTableParameters"/>, #4799), while the function itself keeps its signature.
/// So has a function only the module calls that some calls give a table and others an array of their own.
/// </summary>
internal sealed class CppTableCopies : CppCopies {

  /// <summary>The most nodes of a function that gets a copy: what the round of a cipher has.</summary>
  internal const int Limit = 1000;

  /// <summary>What the name of a copy ends in.</summary>
  private const string Suffix = "Tables";

  /// <summary>The views of the module last looked at.</summary>
  private CppTableViews _views = null!;

  /// <summary>Its tables, once what looks into them does.</summary>
  private CppTables? _tables;

  private CppTableCopies(IrModule module, IReadOnlySet<string> given)
    : base(module, Suffix, Limit, function => !function.IsAsync && !IrSequences.IsIterator(function) && given.Contains(function.Name), Inner(module, given)) { }

  /// <summary>The module with the places that only look into its tables as views of them.</summary>
  /// <param name="module">The legalized module.</param>
  /// <returns>The module; itself where nothing is given a table.</returns>
  public static IrModule Run(IrModule module) {
    var functions = module.Functions.ToDictionary(function => function.Name);
    var given = Given(functions);
    if (given.Count == 0 && !module.Functions.Any(HasVariable))
      return module;

    module = CppReadViews.Narrow(module);
    return new CppTableViews(given.Count == 0 ? module : Named(module, new CppTableCopies(module, given).Run())).Run();
  }

  /// <summary>The module with the name of each function that is gone, as all its calls went to its copy, on that copy.</summary>
  private static IrModule Named(IrModule module, IrModule copied) {
    var left = copied.Functions.Select(function => function.Name).ToHashSet();
    var names = module.Functions.Where(function => !left.Contains(function.Name) && left.Contains(function.Name + Suffix)).ToDictionary(function => function.Name + Suffix, function => function.Name);
    return names.Count == 0 ? copied : copied with { Functions = [.. copied.Functions.Select(function => function with { Name = names.GetValueOrDefault(function.Name, function.Name), Body = new Renamer(names).In(function.Body) })] };
  }

  private sealed class Renamer(IReadOnlyDictionary<string, string> names) : CppMapper {

    public IrBlock In(IrBlock block) => this.Block(block);

    protected override IrExpr Value(IrExpr expression) => this.Inside(expression) switch {
      IrCall call when names.TryGetValue(call.Function, out var name) => call with { Function = name },
      var inside => inside
    };

  }

  /// <summary>The functions only the module calls that are given tables, but not by every call. A method stays in its class.</summary>
  private static HashSet<string> Inner(IrModule module, IReadOnlySet<string> given) {
    var views = new CppTableViews(module);
    var tables = TablesOf(module, views);
    var members = module.Types.OfType<IrClassType>().SelectMany(type => type.Functions).ToHashSet();
    return [.. CppTableViews.Called(module).Where(name => given.Contains(name) && !members.Contains(name) && !views.Takes(name) && tables?.Takes(name) is not true)];
  }

  protected override bool TellsCallsApart => true;

  /// <summary>Finds the views as the writer has them.</summary>
  protected override IrModule Look(IrModule module) {
    this._views = new(module);
    this._tables = TablesOf(module, this._views);
    return module;
  }

  /// <summary>The tables of a module where a function has a parameter for one of rows.</summary>
  private static CppTables? TablesOf(IrModule module, CppTableViews views) => module.Functions.Any(function => function.Parameters.Any(CppTableParameters.HasRows)) ? new(views.Run()) : null;

  protected override bool IsUseful(IrFunction copy) => this._views.Takes(copy.Name) || this._tables?.Takes(copy.Name) is true;

  /// <summary>Whether a variable of a function is given a table the module holds.</summary>
  private static bool HasVariable(IrFunction function) => CppTables.Statements(function.Body).Any(statement => statement is IrDeclare { Local: var local, Initializer: { } first } && CppTableViews.IsLookedInto(local) && CppTableViews.Choices(first).Any(IsWritten));

  /// <summary>Whether a value is an array or a list the module writes down, or a row of one.</summary>
  private static bool IsWritten(IrExpr value) => (value is IrGlobalRef { Global: var global } && CppTables.Listed(global.Initializer) is not null) || (CppTables.HolderOf(value) is { } holder && IsWritten(holder));

  /// <summary>The functions a call may give a table: one the module or the caller writes down, or one the caller itself is given.</summary>
  private static HashSet<string> Given(Dictionary<string, IrFunction> functions) {
    var calls = functions.Values.Select(function => {
      var tables = CppTables.Statements(function.Body).OfType<IrDeclare>().Where(declare => CppTableViews.Choices(declare.Initializer).Any(value => IsWritten(value) || CppTables.Listed(value) is not null)).Select(declare => declare.Local).ToHashSet();
      return (function.Name, Arguments: IrTree.Nodes(function.Body)
        .Where(node => CppWordFacts.Callee(node) is { } name && functions.TryGetValue(name, out var called) && called.Parameters.Any(parameter => CppTableViews.IsLookedInto(parameter) || CppTableParameters.HasRows(parameter)))
        .SelectMany(call => IrTree.Operands(call).SelectMany(CppTableViews.Choices).Select(value => (Called: CppWordFacts.Callee(call)!, IsTable: IsWritten(value) || (value is IrLocalRef { Local: var local } && tables.Contains(local)), IsPassed: value is IrLocalRef { Local: var passed } && function.Parameters.Contains(passed)))).ToList());
    }).ToList();

    var given = new HashSet<string>(StringComparer.Ordinal);
    while (calls.Sum(caller => caller.Arguments.Count(argument => (argument.IsTable || (argument.IsPassed && given.Contains(caller.Name))) && given.Add(argument.Called))) > 0) { }
    return given;
  }

}
