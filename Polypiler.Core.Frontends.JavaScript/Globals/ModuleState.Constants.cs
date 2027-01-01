using System;
using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The constants of the module in the order the module evaluates (#3841). A <c>const</c> is in its temporal dead zone until the
/// module reaches its declaration (ECMA-262 §16.2, §14.3.1): an initializer or a statement of the top level before it that reads
/// it - itself or through the functions, methods and constructors it runs - throws a ReferenceError in JavaScript. The IR has the
/// value of a constant from the start, so the translation would read it where JavaScript throws; such a read is refused by name.
/// </summary>
internal static partial class ModuleState {

  /// <summary>
  /// Refuses an initializer of a variable of the module and a statement of the module's initializer that reads a constant of the
  /// module declared after it, directly or through the functions it calls, the overrides of the methods it calls, the constructors
  /// of the objects it makes and the functions it makes values of.
  /// </summary>
  public static void CheckConstants(IReadOnlyList<Variable> state, IReadOnlyList<IrFunction> functions, IEnumerable<IrClassType> classes,
    IReadOnlyList<ModuleConstant> constants, Lowering lowering, List<Diagnostic> diagnostics) {
    var declared = new Dictionary<IrModuleConst, int>(ReferenceEqualityComparer.Instance);
    foreach (var constant in constants)
      if (constant.Declaration is { } declaration)
        declared[constant.Constant] = declaration.Start;

    var read = ConstantsRead(functions, classes, lowering);
    IrModuleConst? Late(IEnumerable<IrExpr> nodes, int start)
      => Reached(nodes, read, classes).FirstOrDefault(constant => declared.GetValueOrDefault(constant, -1) > start);

    var deferred = lowering.Deferred.ToDictionary(each => each.Variable, each => each.Value);
    foreach (var global in state)
      if ((deferred.GetValueOrDefault(global) ?? global.Global?.Initializer) is { } value && Late(IrTree.Nodes(value), global.Declaration.Start) is { } late)
        diagnostics.Add(lowering.ReadEarly(global.Initializer!, late.Name));

    foreach (var (statement, node) in lowering.ModuleSites)
      if (Late(IrTree.Nodes(statement).Concat(LabelReads(node, lowering)), node.Start) is { } late)
        diagnostics.Add(lowering.ReadEarly(node, late.Name));
  }

  /// <summary>
  /// Refuses an initializer of a variable of the module and a statement of the module's initializer that reads another name of an
  /// array before the declaration of that name (#3810), directly or through the functions it runs: the array is there by then, its
  /// other name is not. The IR has one variable for the names, so the reads are found by the identifiers the binder bound; a
  /// function counts as a reader for what the functions within it read.
  /// </summary>
  public static void CheckAliases(IReadOnlyList<Variable> state, IReadOnlyList<FunctionModel> models, FunctionModel initializers, IReadOnlyList<ModuleAlias> aliases,
    Func<Candidate, IEnumerable<IrFunction>> lowered, IReadOnlyList<IrFunction> functions, IReadOnlyList<ClassModel> classes, Lowering lowering, List<Diagnostic> diagnostics) {
    if (aliases.Count == 0)
      return;

    // The classes get their methods and the constructors they do not write only after this check: both are taken from their models (#3839).
    var overriders = Overriders(classes.SelectMany(owner => owner.Methods.Values));
    var runs = functions.GroupBy(function => function.Name).ToDictionary(named => named.Key, named => Runs(named.SelectMany(function => IrTree.Nodes(function.Body)), overriders).ToHashSet());
    foreach (var owner in classes)
      if (owner is { Constructor: null, Base.Creator: { } inherited, Creator: { SkipsBase: false } creator })
        runs.TryAdd(creator.Function, [inherited.Function]);

    var deferred = lowering.Deferred.ToDictionary(each => each.Variable, each => each.Value);
    var bound = models.Append(initializers).SelectMany(model => model.Bindings).ToList();
    foreach (var alias in aliases) {
      var reads = bound.Where(binding => binding.Value == alias.Variable && binding.Key is Identifier { Name: var name } && name == alias.Name).Select(binding => binding.Key.Start).ToList();
      bool Within(Node node) => reads.Exists(read => node.Start <= read && read < node.End);
      var readers = models.Where(model => model.Candidate != lowering.ModuleInitializer && Within((Node)model.Candidate.Function)).SelectMany(model => lowered(model.Candidate)).Select(function => function.Name).ToHashSet();
      for (var count = -1; count != readers.Count;) {
        count = readers.Count;
        readers.UnionWith(runs.Where(each => each.Value.Overlaps(readers)).Select(each => each.Key));
      }

      bool Early(Node node, IEnumerable<IrExpr> nodes) => node.Start < alias.Declaration.Start && (Within(node) || Runs(nodes, overriders).Any(readers.Contains));
      foreach (var global in state)
        if (global.Initializer is { } initializer && Early(initializer, (deferred.GetValueOrDefault(global) ?? global.Global?.Initializer) is { } value ? IrTree.Nodes(value) : []))
          diagnostics.Add(lowering.ReadEarly(initializer, alias.Name));

      foreach (var (statement, node) in lowering.ModuleSites)
        if (Early(node, IrTree.Nodes(statement)))
          diagnostics.Add(lowering.ReadEarly(node, alias.Name));
    }
  }

  /// <summary>The constants each function reads, directly or through what it runs.</summary>
  private static Dictionary<string, HashSet<IrModuleConst>> ConstantsRead(IReadOnlyList<IrFunction> functions, IEnumerable<IrClassType> classes, Lowering lowering) {
    var overriders = Overriders(classes);
    return Closure<IrModuleConst>(functions, function => IrTree.Nodes(function.Body).Concat(LabelReads(function.Name, lowering)).OfType<IrConstRef>().Select(reference => reference.Constant),
      nodes => Runs(nodes, overriders), ReferenceEqualityComparer.Instance);
  }

  /// <summary>What each function has itself or through the functions it runs: the least fixed point over the calls.</summary>
  /// <param name="functions">The functions.</param>
  /// <param name="own">What a function has itself.</param>
  /// <param name="runs">The names of the functions a set of nodes runs.</param>
  /// <param name="comparer">How two of the things compare, or <see langword="null"/> for their own equality.</param>
  private static Dictionary<string, HashSet<T>> Closure<T>(IReadOnlyList<IrFunction> functions, Func<IrFunction, IEnumerable<T>> own,
    Func<IEnumerable<IrExpr>, IEnumerable<string>> runs, IEqualityComparer<T>? comparer = null) {
    var all = functions.GroupBy(function => function.Name).ToDictionary(named => named.Key, named => named.SelectMany(own).ToHashSet(comparer));
    var calls = functions.Select(function => (function.Name, Callees: runs(IrTree.Nodes(function.Body)).Where(all.ContainsKey).Distinct().ToList())).ToList();
    for (var changed = true; changed;) {
      changed = false;
      foreach (var (name, callees) in calls)
        foreach (var callee in callees)
          if (!all[callee].IsSubsetOf(all[name])) {
            all[name].UnionWith(all[callee]);
            changed = true;
          }
    }

    return all;
  }

  /// <summary>The constants a set of nodes reads: those it names and those of the functions it runs.</summary>
  private static IEnumerable<IrModuleConst> Reached(IEnumerable<IrExpr> nodes, Dictionary<string, HashSet<IrModuleConst>> read, IEnumerable<IrClassType> classes) {
    var list = nodes.ToList();
    return list.OfType<IrConstRef>().Select(reference => reference.Constant)
      .Concat(Runs(list, Overriders(classes)).SelectMany(function => read.GetValueOrDefault(function, [])));
  }

  /// <summary>The methods that override each method, by the function of the method they override.</summary>
  private static ILookup<string, string> Overriders(IEnumerable<IrClassType> classes) => Overriders(classes.SelectMany(type => type.Methods));

  /// <summary>The methods among some that override each method, by the function of the method they override.</summary>
  private static ILookup<string, string> Overriders(IEnumerable<IrMethod> methods)
    => methods.Where(method => method.Overrides is not null).ToLookup(method => method.Overrides!.Function, method => method.Function);

  /// <summary>The functions a set of nodes runs: those it calls, the overrides of the methods it calls, the constructors of what it makes and the functions it makes values of.</summary>
  private static IEnumerable<string> Runs(IEnumerable<IrExpr> nodes, ILookup<string, string> overriders) => nodes.SelectMany(node => node switch {
    IrCall call => [call.Function],
    IrMethodCall call => overriders[call.Method.Function].Prepend(call.Method.Function),
    IrNew creation => [creation.Constructor.Function],
    IrFunctionRef value => [value.Function],
    _ => Array.Empty<string>()
  });

}
