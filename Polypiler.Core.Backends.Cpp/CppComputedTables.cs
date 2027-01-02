using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The tables a module computes from constants when it is loaded (#4656), a part of O0002: <c>const K = hex32ToDWords("428a2f98…")</c>.
/// The first values of a module depend on nothing but the module and are computed once, in order, so the interpreter computes
/// them while translating. One that is written down makes its variable a table (<see cref="CppTables"/>), a <c>constexpr
/// std::array</c>; one whose variable has another use than to be read keeps its function.
/// </summary>
internal static class CppComputedTables {

  /// <summary>The most steps the first values of a module may take together.</summary>
  private const long Steps = 5_000_000;

  /// <summary>The most elements of a table that is written down, unless the text it is made from has more characters.</summary>
  internal const int Limit = 1024;

  private const string Nothing = "$loaded";

  /// <summary>The module with its computed tables written down.</summary>
  /// <param name="module">The module in front of the legalization.</param>
  /// <returns>The module without what only computed them; itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    var assigned = module.Functions.SelectMany(function => CppInPlace.Statements(function.Body).Concat(CppInPlace.Closures(function.Body).SelectMany(lambda => CppInPlace.Statements(lambda.Body))))
      .OfType<IrGlobalAssign>().Select(assign => assign.Global).ToHashSet<object>(ReferenceEqualityComparer.Instance);
    // A static field is declared in the header, whose types stay as they are, and has a copy of the table it names where nobody writes into either (#4807).
    var uses = CppTables.Uses.Of(module);
    foreach (var field in module.Types.OfType<IrClassType>().SelectMany(type => type.StaticFields))
      assigned.UnionWith((uses.IsCopy(field) ? [] : Named(field.Initializer)).Prepend(field));

    var holders = CppTableNames.Holders(module, assigned);
    while (holders.Count > 0) {
      var computed = Computed(CppTableNames.Joined(module, holders), assigned);
      var held = Held(TablesOf(computed, out var prepared), prepared);
      // Another name is gone: what it names is the table.
      if (holders.RemoveWhere(name => !held.Contains(CppTableNames.Named(module, name))) == 0)
        return computed;
    }

    return Computed(module, assigned);
  }

  /// <summary>The tables of a module as the writer has them.</summary>
  private static CppTables TablesOf(IrModule module, out IrModule prepared) {
    prepared = CppFieldTables.Run(module, CppTableCopies.Run, out _);
    return new(CppReadViews.Narrow(prepared));
  }

  private static HashSet<string> Held(CppTables tables, IrModule module) => module.Globals.Where(tables.Holds).Select(global => global.Name).ToHashSet(StringComparer.Ordinal);

  /// <summary>The module with its tables computed.</summary>
  private static IrModule Computed(IrModule module, HashSet<object> assigned) {
    var candidates = module.Globals.Where(global => !assigned.Contains(global) && IsComputed(global)).ToList();
    if (candidates.Count == 0)
      return module;

    var values = Values(module, candidates);
    while (values.Count > 0) {
      var writer = new Writer(module, values);
      var held = Held(TablesOf(writer.Module, out var prepared), prepared);
      var others = values.Keys.Where(name => !held.Contains(writer.NameOf(name))).ToList();
      if (others.Count == 0)
        return CppOperatorCalls.WithoutEmptied(module, writer.Module);

      others.ForEach(name => values.Remove(name));
    }

    return module;
  }

  /// <summary>Whether the first value of a variable is an array of numbers, or of rows of them (#4790), a function of the module makes.</summary>
  private static bool IsComputed(IrGlobal global) => global is { IsVolatile: false, Initializer: { } first } && IsTable(global.Type) && IrTree.Nodes(first).OfType<IrCall>().Any();

  /// <summary>Whether a type is an array or a list of numbers, or of rows of them.</summary>
  internal static bool IsTable(IrType type) => type is { IsArray: true } or { IsList: true }
    && type.Element is { IsEnum: false } element && (element.IsNumeric || element.Representation == IrType.Bool || IsTable(element));

  /// <summary>The variables a first value reads.</summary>
  internal static IEnumerable<IrGlobal> Named(IrExpr? first) => first is null ? [] : IrTree.Nodes(first).OfType<IrGlobalRef>().Select(reference => reference.Global);

  /// <summary>An array or a list and the rows in it, each the one object it is.</summary>
  private static IEnumerable<object> Lists(object? value) => value is IList list ? list.Cast<object?>().SelectMany(Lists).Prepend(list) : [];

  private static bool IsContainer(IrGlobal global) => global.Type.IsArray || global.Type.IsCollection || global.Type.IsObject;

  /// <summary>What the interpreter computes for variables, by their names; nothing where one of them throws, does something that is seen or changes a variable declared before it.</summary>
  private static Dictionary<string, IrExpr> Values(IrModule module, IReadOnlyList<IrGlobal> candidates) {
    var values = new Dictionary<string, IrExpr>(StringComparer.Ordinal);
    // What other first values are given may be changed by them, or by the objects that keep it.
    var given = module.Globals.Except(candidates).Where(global => global.Initializer is not null && IrTree.Nodes(global.Initializer).Any(node => node is IrCall or IrMethodCall or IrNew or IrInvoke))
      .SelectMany(global => Named(global.Initializer)).ToHashSet<object>(ReferenceEqualityComparer.Instance);
    var needed = new HashSet<IrGlobal>(ReferenceEqualityComparer.Instance);
    var computed = candidates.Select(candidate => (Candidate: candidate, Needs: Needs(candidate))).Where(each => !each.Needs.Any(global => given.Contains(global) && IsContainer(global))).ToList();
    foreach (var (_, needs) in computed)
      needed.UnionWith(needs);
    var globals = module.Globals.Where(needed.Contains).ToList();
    try {
      for (var index = 0; index < globals.Count; ++index)
        if (Named(globals[index].Initializer).Any(IsContainer)) {
          var before = Loaded(module, globals.Take(index));
          if (Loaded(module, globals.Take(index + 1)) is var after && !before.All(value => Same(value.Value, after[value.Key])))
            return values;
        }

      var loaded = Loaded(module, globals);
      // A variable that is, or has a row of, the array of another one may see what is written there.
      var shared = loaded.Values.SelectMany(value => Lists(value).Distinct(ReferenceEqualityComparer.Instance)).GroupBy(list => list, ReferenceEqualityComparer.Instance)
        .Where(lists => lists.Count() > 1).Select(lists => lists.Key).ToHashSet(ReferenceEqualityComparer.Instance);
      foreach (var (candidate, _) in computed)
        if (!Lists(loaded[candidate]).Any(shared.Contains) && Written(candidate.Type, loaded[candidate]) is { } written
            && CppTables.Lengths(written) is { } lengths && lengths.Aggregate(1L, (one, other) => one * other) is var count and > 0 && (count <= Limit || count <= Size(module, candidate.Initializer!)))
          values[candidate.Name] = written;
    } catch (Exception exception) when (exception is IrException or IrBudgetException or ArgumentException or InvalidOperationException) {
      // The program computes them when it is loaded, and fails then where they do.
    }

    return values;
  }

  /// <summary>A variable and those its first value reads, whose first values may read others.</summary>
  private static HashSet<IrGlobal> Needs(IrGlobal global) => new(Named(global.Initializer).SelectMany(Needs).Prepend(global), ReferenceEqualityComparer.Instance);

  /// <summary>The static fields of the classes, and the variables their first values need.</summary>
  internal static HashSet<IrGlobal> OfFields(IrModule module) => new(module.Types.OfType<IrClassType>().SelectMany(type => type.StaticFields).SelectMany(Needs), ReferenceEqualityComparer.Instance);

  /// <summary>The values of variables once the first ones are computed. The functions these call name no variable.</summary>
  private static IReadOnlyDictionary<IrGlobal, object?> Loaded(IrModule module, IEnumerable<IrGlobal> globals) {
    var nothing = new IrFunction(Nothing, false, IrType.Void, [], [], new IrBlock([]));
    IrInterpreter.Call(module with { Globals = [.. globals], Functions = [.. module.Functions, nothing], Initializer = null }, Nothing, Steps, out var loaded);
    return loaded;
  }

  private static bool Same(object? first, object? second)
    => first is IList left && second is IList right ? left.Count == right.Count && left.Cast<object?>().Zip(right.Cast<object?>()).All(pair => Same(pair.First, pair.Second)) : Equals(first, second);

  /// <summary>How many characters of text and numbers the source writes down for a value, also in the constants it names and the functions it calls.</summary>
  private static long Size(IrModule module, IrExpr value) {
    var functions = module.Functions.ToLookup(function => function.Name, StringComparer.Ordinal);
    var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
    long Of(IEnumerable<IrExpr> nodes) => nodes.Sum(node => node switch {
      IrStrConst text => text.Value.Length,
      IrConstRef { Constant: var constant } when seen.Add(constant) => constant.Values.Count + constant.Strings.Sum(text => (long)text.Length),
      IrCall call => functions[call.Function].Where(seen.Add).Sum(function => Of(IrTree.Nodes(function.Body))),
      _ => CppTables.Listed(node)?.Count(element => element is IrConst) ?? 0
    });
    return Of(IrTree.Nodes(value));
  }

  /// <summary>An array or a list of numbers, or of rows of them, as the source writes one down; nothing where a row is missing.</summary>
  private static IrExpr? Written(IrType type, object? value) {
    if (value is not IList elements)
      return null;

    var written = elements.Cast<object?>().Select(element => IsTable(type.Element!) ? Written(type.Element!, element) : new IrConst(type.Element!, element switch {
      bool truth => truth ? 1 : 0,
      double or float => IrOperators.Bits(type.Element!, Convert.ToDouble(element, CultureInfo.InvariantCulture)),
      ulong word => unchecked((long)word),
      _ => Convert.ToInt64(element, CultureInfo.InvariantCulture)
    })).OfType<IrExpr>().ToList();
    return written.Count < elements.Count ? null
      : type.IsArray ? new IrIntrinsic(IrIntrinsicOp.ArrayOf, type, written) : new IrCollection(IrCollectionOp.ListOf, type, written);
  }

  /// <summary>
  /// Writes the module with other first values: what reads a variable names the new one. One a static field names stays
  /// beside its table, with what its first value needs, as the class keeps the field it was declared with (#4807).
  /// </summary>
  private sealed class Writer : CppMapper {

    private readonly Dictionary<IrGlobal, IrGlobal> _globals = new(ReferenceEqualityComparer.Instance);

    public Writer(IrModule module, IReadOnlyDictionary<string, IrExpr> values) {
      var kept = OfFields(module);
      var names = module.Globals.Select(global => global.Name).Concat(module.Functions.Select(function => function.Name)).Concat(module.Constants.Select(constant => constant.Name)).ToHashSet(StringComparer.Ordinal);
      foreach (var global in module.Globals)
        this._globals[global] = values.TryGetValue(global.Name, out var written) ? global with { Name = kept.Contains(global) ? Unique(global.Name + "Table", names) : global.Name, Initializer = written }
          : !kept.Contains(global) && Named(global.Initializer).Any(named => !ReferenceEquals(this._globals[named], named)) ? global with { Initializer = this.Value(global.Initializer!) }
          : global;

      this.Module = module with {
        Globals = [.. module.Globals.SelectMany(global => kept.Contains(global) ? new[] { global, this._globals[global] }.Distinct<IrGlobal>(ReferenceEqualityComparer.Instance) : [this._globals[global]])],
        Functions = [.. module.Functions.Select(function => function with { Body = this.Block(function.Body) })]
      };
    }

    private static string Unique(string name, HashSet<string> names) => names.Add(name) ? name : Unique(name + "_", names);

    public IrModule Module { get; }

    /// <summary>The name of the table of a variable.</summary>
    public string NameOf(string variable) => this._globals.First(global => global.Key.Name == variable).Value.Name;

    protected override IrStmt Statement(IrStmt statement) => base.Statement(statement) switch {
      IrGlobalAssign assign => assign with { Global = this._globals[assign.Global] },
      var other => other
    };

    protected override IrExpr Value(IrExpr expression) => expression is IrGlobalRef reference ? new IrGlobalRef(this._globals[reference.Global]) { Origins = expression.Origins } : this.Inside(expression);

  }

}
