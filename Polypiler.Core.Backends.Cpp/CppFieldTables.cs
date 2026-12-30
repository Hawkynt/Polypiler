using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The fields of classes that only hold a table (#4563): every store gives a field the same array or list written down in
/// the source, every constructor gives it before anything can read it, and the module as it is written only reads it. All
/// objects then share one constant, a <c>static constexpr std::array</c> of the class, and the stores are gone. A public
/// field may be a setting its callers replace, so it stays, unless its name is written in capitals, as that of a constant.
/// </summary>
internal sealed class CppFieldTables {

  /// <summary>A field that may be a constant, with the table its stores give it.</summary>
  private sealed record Candidate(IrClassType Type, IrField Field, IrExpr Table);

  private readonly IrModule _module;
  private readonly Dictionary<string, IrFunction> _functions;
  private readonly CppCalledWrites _calls;

  /// <summary>The object each constructor and method of a class runs on.</summary>
  private readonly Dictionary<string, IrLocal> _self;

  /// <summary>The functions that read each field.</summary>
  private readonly ILookup<IrField, string> _readers;

  private CppFieldTables(IrModule module) {
    this._module = module;
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    this._calls = new(module);
    this._self = Classes(module).SelectMany(type => type.Constructors.Select(constructor => constructor.Function).Concat(type.Methods.Where(method => !method.IsStatic).Select(method => method.Function)))
      .Distinct(StringComparer.Ordinal).ToDictionary(name => name, name => this._functions[name].Parameters[0], StringComparer.Ordinal);
    this._readers = module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrFieldLoad>().Select(load => (load.Field, function.Name)))
      .ToLookup(read => read.Field, read => read.Name, (IEqualityComparer<IrField>)ReferenceEqualityComparer.Instance);
  }

  /// <summary>Makes the fields that only hold a table constants.</summary>
  /// <param name="module">The legalized module.</param>
  /// <param name="prepare">What the writer does with the module next; it is asked again without the fields that turn out to have another use.</param>
  /// <param name="tables">The constant that stands for each such field, whose name the class declares.</param>
  /// <returns>The prepared module.</returns>
  public static IrModule Run(IrModule module, Func<IrModule, IrModule> prepare, out IReadOnlyDictionary<IrField, IrGlobal> tables) {
    var found = new Dictionary<IrField, IrGlobal>(ReferenceEqualityComparer.Instance);
    tables = found;
    if (Classes(module).SelectMany(type => type.Fields).Any(HoldsNumbers))
      foreach (var candidate in new CppFieldTables(module).Candidates())
        found[candidate.Field] = new(NameOf(module, candidate), candidate.Field.Type, candidate.Table) { Mutability = IrGlobalMutability.ReadOnly, Visibility = candidate.Field.Visibility };

    while (found.Count > 0) {
      var prepared = prepare(new Rewriter(found).In(module));
      var held = new CppTables(CppReadViews.Narrow(prepared));
      var others = found.Where(pair => !held.Holds(pair.Value)).Select(pair => pair.Key).ToList();
      if (others.Count == 0)
        return prepared;

      others.ForEach(field => found.Remove(field));
    }

    return prepare(module);
  }

  /// <summary>The classes of the program whose objects have an identity alone.</summary>
  private static IEnumerable<IrClassType> Classes(IrModule module)
    => module.Types.OfType<IrClassType>().Where(type => type is { IsLibrary: false, IsRecord: false, IsShape: false, HasValue: false } && !IrExceptionClass.IsException(type));

  private static bool HoldsNumbers(IrField field) => field is { IsVolatile: false, Type: { IsArray: true } or { IsList: true } };

  /// <summary>Whether no caller replaces what a field holds: it is no part of the interface, or named as a constant is.</summary>
  private static bool IsConstant(IrField field) => CppWordFacts.IsInternal(field.Visibility, field.Name) || (field.Name.Any(char.IsAsciiLetterUpper) && !field.Name.Any(char.IsLower));

  private static string NameOf(IrModule module, Candidate candidate) {
    var taken = module.Globals.Select(global => global.Name).Concat(module.Constants.Select(constant => constant.Name)).Concat(module.Functions.Select(function => function.Name)).ToHashSet(StringComparer.Ordinal);
    var name = $"{candidate.Type.Name}.{candidate.Field.Name}";
    while (taken.Contains(name))
      name += "_";
    return name;
  }

  private IEnumerable<Candidate> Candidates() {
    var stores = this._module.Functions.SelectMany(function => Statements(function).OfType<IrFieldStore>().Select(store => (Function: function.Name, Store: store)))
      .ToLookup(given => given.Store.Field, (IEqualityComparer<IrField>)ReferenceEqualityComparer.Instance);
    var elsewhere = this._module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrFieldLoad>().Where(load => !this.IsSelf(function.Name, load.Target)))
      .Concat(this._module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).OfType<IrFieldLoad>())
      .Select(load => load.Field).ToHashSet<object>(ReferenceEqualityComparer.Instance);
    foreach (var type in Classes(this._module).ToList())
      foreach (var field in type.Fields)
        if (HoldsNumbers(field) && IsConstant(field) && type.PropertyOf(field) is null && !elsewhere.Contains(field)
          && stores[field].Where(given => given.Store.Value is not IrNull).ToList() is [var first, ..] given && CppTables.Lengths(first.Store.Value) is not null
          && given.All(store => this.IsSelf(store.Function, store.Store.Target) && IsSame(store.Store.Value, first.Store.Value))
          && this.IsAlwaysGiven(type, field, new(stores[field].Select(store => store.Store).Where(store => store.Value is IrNull), ReferenceEqualityComparer.Instance)))
          yield return new(type, field, first.Store.Value);
  }

  /// <summary>The statements of a function, those of its lambdas and of the blocks inside of its expressions too.</summary>
  private static IEnumerable<IrStmt> Statements(IrFunction function) => CppInPlace.Statements(function.Body).Concat(CppInPlace.Closures(function.Body).SelectMany(lambda => CppInPlace.Statements(lambda.Body)));

  private bool IsSelf(string function, IrExpr? target) => target is IrLocalRef { Local: var local } && this._self.TryGetValue(function, out var self) && local.Equals(self);

  /// <summary>Whether two values are written down with the same elements.</summary>
  private static bool IsSame(IrExpr one, IrExpr other) => CppTables.Listed(one) is { } elements && CppTables.Listed(other) is { } others && elements.Count == others.Count
    && elements.Zip(others).All(pair => pair is (IrConst left, IrConst right) ? left.Value == right.Value : IsSame(pair.First, pair.Second));

  /// <summary>Whether every object of a class has the table before anything can read it, and keeps it.</summary>
  /// <param name="type">The class.</param>
  /// <param name="field">The field.</param>
  /// <param name="missing">The stores that give the field nothing, which only a constructor may do to its own object, ahead of the table.</param>
  private bool IsAlwaysGiven(IrClassType type, IrField field, HashSet<IrStmt> missing) {
    if (type.Constructors.Count == 0 || Classes(this._module).Any(other => other != type && other.DerivesFrom(type) && other.Constructors.Any(constructor => constructor.SkipsBase)))
      return false;

    foreach (var constructor in type.Constructors) {
      if (!this.Gives(constructor.Function, field, []))
        return false;

      missing.ExceptWith(this._functions[constructor.Function].Body.Statements.TakeWhile(statement => !this.GivesTable(constructor.Function, statement, field)).OfType<IrFieldStore>()
        .Where(store => this.IsSelf(constructor.Function, store.Target)));
    }

    return missing.Count == 0;
  }

  /// <summary>Whether a function that runs on the new object gives it the table, whatever it does, before anything it runs may read the field.</summary>
  private bool Gives(string function, IrField field, HashSet<string> open) {
    if (!open.Add(function))
      return false;

    foreach (var statement in this._functions[function].Body.Statements) {
      if (this.GivesTable(function, statement, field, open))
        return true;
      if (CppTables.Statements(new([statement])).Any(inner => inner is IrReturn) || (this.RunWithNothing(function, statement) ?? [[statement]]).Any(run => this.MayRead(run, field)))
        return false;
    }

    return false;
  }

  /// <summary>Whether a statement gives the field the table, itself or by what it calls on the object.</summary>
  private bool GivesTable(string function, IrStmt statement, IrField field, HashSet<string>? open = null) => statement switch {
    IrFieldStore store => ReferenceEquals(store.Field, field) && store.Value is not IrNull,
    IrExprStmt { Expression: var call } => this.CalledOnSelf(function, call) is { } called && !this.MayRead(IrTree.Operands(call), field) && this.Gives(called, field, open ?? [function]),
    _ => false
  };

  /// <summary>The method or the constructor a call certainly runs on the object of the caller.</summary>
  private string? CalledOnSelf(string caller, IrExpr call) => call switch {
    IrMethodCall { Kind: IrMethodCallKind.Direct or IrMethodCallKind.Base, Target: { } target } method when this.IsSelf(caller, target) => method.Method.Function,
    IrCall { Arguments: [var target, ..] } made when this._self.ContainsKey(made.Function) && this.IsSelf(caller, target) => made.Function,
    _ => null
  };

  /// <summary>
  /// What a statement runs that calls a method of the object with <c>null</c>, as <c>this.key = null</c> does: for each
  /// method it may select the statements up to the return a missing argument leads to; <see langword="null"/> for any other statement.
  /// </summary>
  private List<IReadOnlyList<IrStmt>>? RunWithNothing(string caller, IrStmt statement) => statement is IrExprStmt { Expression: IrMethodCall { Target: { } target, Arguments: [IrNull] } call } && this.IsSelf(caller, target)
    ? [.. this._calls.Selected(call).Select(selected => this._functions[selected]).Select(function
        => function.Body.Statements is [IrIf { Condition: var condition, Then.Statements: [.., IrReturn] run }, ..] && IsMissing(condition, function.Parameters[1]) ? run : function.Body.Statements)]
    : null;

  /// <summary>Whether a condition holds where a parameter is <c>null</c>.</summary>
  private static bool IsMissing(IrExpr condition, IrLocal parameter) => condition switch {
    IrUnary { Op: IrUnaryOp.LogicalNot, Operand: IrUnary { Op: IrUnaryOp.LogicalNot, Operand: var twice } } => IsMissing(twice, parameter),
    IrIsNull { Value: IrLocalRef value } => value.Local.Equals(parameter),
    _ => false
  };

  private bool MayRead(IReadOnlyList<IrExpr> values, IrField field) => this.MayRead([.. values.Select(value => new IrExprStmt(value))], field);

  private bool MayRead(IReadOnlyList<IrStmt> statements, IrField field) => IrTree.Nodes(new IrBlock(statements)).Any(node => node is IrFieldLoad load && ReferenceEquals(load.Field, field))
    || this._calls.Reached(statements) is not { } reached || this._readers[field].Any(reached.Contains);

  /// <summary>Reads the constants instead of the fields and gives the fields nothing.</summary>
  private sealed class Rewriter(IReadOnlyDictionary<IrField, IrGlobal> tables) : CppMapper {

    public IrModule In(IrModule module) => module with {
      Globals = [.. module.Globals, .. tables.Values],
      Functions = [.. module.Functions.Select(function => function with { Body = this.Block(function.Body) })]
    };

    protected override IrBlock Block(IrBlock block) => base.Block(block with { Statements = [.. block.Statements.Where(statement => statement is not IrFieldStore store || !tables.ContainsKey(store.Field))] });

    protected override IrExpr Value(IrExpr expression) => expression is IrFieldLoad load && tables.TryGetValue(load.Field, out var table) ? new IrGlobalRef(table) { Origins = expression.Origins } : this.Inside(expression);

  }

}
