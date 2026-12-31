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
/// A field may also be given a table of the module or such a field of another object (#4581): it is that constant.
/// </summary>
internal sealed class CppFieldTables {

  /// <summary>The constant that stands for a field.</summary>
  /// <param name="Table">The constant.</param>
  /// <param name="IsShared">Whether it is a table of the module or of another field, which the class of this one does not declare.</param>
  internal sealed record Constant(IrGlobal Table, bool IsShared);

  /// <summary>A field that may be a constant, with what its stores give it: a table written down first, then one of the module, then a field.</summary>
  private sealed record Candidate(IrClassType Type, IrField Field, IReadOnlyList<IrExpr> Given);

  private readonly IrModule _module;
  private readonly Dictionary<string, IrFunction> _functions;
  private readonly CppCalledWrites _calls;

  /// <summary>The object each constructor and method of a class runs on.</summary>
  private readonly Dictionary<string, IrLocal> _self;

  /// <summary>The functions that read each field.</summary>
  private readonly ILookup<IrField, string> _readers;

  /// <summary>The fields that may be constants, by themselves.</summary>
  private readonly Dictionary<IrField, Candidate> _candidates = new(ReferenceEqualityComparer.Instance);

  /// <summary>The fields each field is given to through another object.</summary>
  private readonly ILookup<IrField, IrField> _takers;

  private CppFieldTables(IrModule module) {
    this._module = module;
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    this._calls = new(module);
    this._self = Classes(module).SelectMany(type => type.Constructors.Select(constructor => constructor.Function).Concat(type.Methods.Where(method => !method.IsStatic).Select(method => method.Function)))
      .Distinct(StringComparer.Ordinal).ToDictionary(name => name, name => this._functions[name].Parameters[0], StringComparer.Ordinal);
    this._readers = module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrFieldLoad>().Select(load => (load.Field, function.Name)))
      .ToLookup(read => read.Field, read => read.Name, (IEqualityComparer<IrField>)ReferenceEqualityComparer.Instance);
    var stores = module.Functions.SelectMany(function => Statements(function).OfType<IrFieldStore>().Select(store => (Function: function.Name, Store: store))).ToList();
    this._takers = stores.Where(store => store.Store.Value is IrFieldLoad load && !this.IsSelf(store.Function, load.Target))
      .ToLookup(store => ((IrFieldLoad)store.Store.Value).Field, store => store.Store.Field, (IEqualityComparer<IrField>)ReferenceEqualityComparer.Instance);
    this.FindCandidates(stores);
  }

  /// <summary>Makes the fields that only hold a table constants.</summary>
  /// <param name="module">The legalized module.</param>
  /// <param name="prepare">What the writer does with the module next; it is asked again without the fields that turn out to have another use.</param>
  /// <param name="tables">The constant that stands for each such field.</param>
  /// <returns>The prepared module.</returns>
  public static IrModule Run(IrModule module, Func<IrModule, IrModule> prepare, out IReadOnlyDictionary<IrField, Constant> tables) {
    tables = new Dictionary<IrField, Constant>(ReferenceEqualityComparer.Instance);
    if (!Classes(module).SelectMany(type => type.Fields).Any(HoldsNumbers))
      return prepare(module);

    var fields = new CppFieldTables(module);
    while (fields.Constants() is { Count: > 0 } found) {
      var prepared = prepare(new Rewriter(found).In(module));
      var held = new CppTables(CppReadViews.Narrow(prepared));
      var others = found.Where(pair => !held.Holds(pair.Value.Table)).Select(pair => pair.Key).ToList();
      if (others.Count == 0) {
        tables = found;
        return prepared;
      }

      others.ForEach(field => fields._candidates.Remove(field));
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

  /// <summary>Finds the fields that hold a table by their own stores, whatever the fields these name turn out to be.</summary>
  /// <param name="stores">The stores into fields, with the function each stands in.</param>
  private void FindCandidates(IReadOnlyList<(string Function, IrFieldStore Store)> stores) {
    var given = stores.ToLookup(store => store.Store.Field, (IEqualityComparer<IrField>)ReferenceEqualityComparer.Instance);
    // What gives one field to another reads it through any object: the store goes with both fields, and a test of the object stays.
    var passed = stores.Select(store => store.Store.Value).ToHashSet<object>(ReferenceEqualityComparer.Instance);
    var elsewhere = this._module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrFieldLoad>().Where(load => !this.IsSelf(function.Name, load.Target) && !passed.Contains(load)))
      .Concat(this._module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).OfType<IrFieldLoad>())
      .Select(load => load.Field).ToHashSet<object>(ReferenceEqualityComparer.Instance);
    var ofClasses = this._module.Types.OfType<IrClassType>().SelectMany(type => type.StaticFields).ToHashSet<object>(ReferenceEqualityComparer.Instance);
    foreach (var type in Classes(this._module).ToList())
      foreach (var field in type.Fields)
        if (HoldsNumbers(field) && IsConstant(field) && type.PropertyOf(field) is null && !elsewhere.Contains(field)
          && given[field].Where(store => store.Store.Value is not IrNull).ToList() is [_, ..] tables
          && tables.All(store => this.IsSelf(store.Function, store.Store.Target) && RankOf(store.Store.Value, ofClasses) is not null)
          && this.IsAlwaysGiven(type, field, new(given[field].Select(store => store.Store).Where(store => store.Value is IrNull), ReferenceEqualityComparer.Instance)))
          this._candidates[field] = new(type, field, [.. tables.Select(store => store.Store.Value).OrderBy(value => RankOf(value, ofClasses))]);
  }

  /// <summary>Which kind of table a store gives: one written down, one of the module, the field of an object; <see langword="null"/> for any other value.</summary>
  private static int? RankOf(IrExpr value, IReadOnlySet<object> ofClasses) => value switch {
    IrGlobalRef { Global: var global } => !ofClasses.Contains(global) && CppTables.Lengths(global.Initializer) is not null ? 1 : null,
    IrFieldLoad load => IsPlace(load.Target) ? 2 : null,
    _ => CppTables.Lengths(value) is not null ? 0 : null
  };

  /// <summary>Whether an object is named by variables and fields alone, so that naming it does nothing.</summary>
  private static bool IsPlace(IrExpr target) => target is IrLocalRef || (target is IrFieldLoad load && IsPlace(load.Target));

  /// <summary>The constants of the candidates that are left once those are gone that depend on any other field.</summary>
  private Dictionary<IrField, Constant> Constants() {
    List<IrField> others;
    do {
      others = [.. this._candidates.Values.Where(candidate => !this.HoldsOneTable(candidate) || !this._takers[candidate.Field].All(this._candidates.ContainsKey)).Select(candidate => candidate.Field)];
      others.ForEach(field => this._candidates.Remove(field));
    } while (others.Count > 0);

    var homes = this._candidates.Keys.Select(field => (Field: field, Home: this.HomeOf(field)!)).ToList();
    var own = new Dictionary<object, IrGlobal>(ReferenceEqualityComparer.Instance);
    foreach (var (field, home) in homes)
      if (ReferenceEquals(field, home))
        own[field] = new(NameOf(this._module, this._candidates[field]), field.Type, this._candidates[field].Given[0]) { Mutability = IrGlobalMutability.ReadOnly, Visibility = field.Visibility };

    var found = new Dictionary<IrField, Constant>(ReferenceEqualityComparer.Instance);
    foreach (var (field, home) in homes)
      found[field] = new(home as IrGlobal ?? own[home], !ReferenceEquals(field, home));
    return found;
  }

  /// <summary>What declares the table of a field: the field itself where a store writes it down, else a global of the module or another field; <see langword="null"/> where nothing does.</summary>
  /// <param name="field">The field.</param>
  private object? HomeOf(IrField field) => this.HomeOf(field, new(ReferenceEqualityComparer.Instance));

  /// <param name="field">The field.</param>
  /// <param name="open">The fields on the way here, which may be given each other; two classes may have fields that are written alike.</param>
  private object? HomeOf(IrField field, HashSet<object> open) => !this._candidates.TryGetValue(field, out var candidate) || !open.Add(field) ? null : candidate.Given[0] switch {
    IrGlobalRef { Global: var global } => global,
    IrFieldLoad => candidate.Given.Select(value => this.HomeOf(((IrFieldLoad)value).Field, open)).FirstOrDefault(home => home is not null),
    _ => field
  };

  /// <summary>The table a store gives as it is written down; <see langword="null"/> for a field that holds none.</summary>
  private IrExpr? TableOf(IrExpr given) => given switch {
    IrGlobalRef { Global: var global } => global.Initializer,
    IrFieldLoad { Field: var field } => this.HomeOf(field) switch {
      IrGlobal global => global.Initializer,
      IrField home => this._candidates[home].Given[0],
      _ => null
    },
    _ => given
  };

  private bool HoldsOneTable(Candidate candidate) => this.TableOf(candidate.Given[0]) is { } table && candidate.Given.Skip(1).All(given => this.TableOf(given) is { } other && IsSame(other, table));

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
  private sealed class Rewriter(IReadOnlyDictionary<IrField, Constant> tables) : CppMapper {

    public IrModule In(IrModule module) => module with {
      Globals = [.. module.Globals, .. tables.Values.Where(constant => !constant.IsShared).Select(constant => constant.Table)],
      Functions = [.. module.Functions.Select(function => function with { Body = this.Block(function.Body) })]
    };

    protected override IrBlock Block(IrBlock block) => base.Block(block with { Statements = [.. block.Statements.Where(statement => statement is not IrFieldStore { Value: not IrFieldLoad } store || !tables.ContainsKey(store.Field))] });

    /// <summary>The field of an object given to another field leaves the read as a statement, which the writer writes as the test of the object.</summary>
    protected override IrStmt Statement(IrStmt statement) => statement is IrFieldStore { Field: var field, Value: IrFieldLoad load } && tables.ContainsKey(field)
      ? new IrExprStmt(load with { Target = this.Value(load.Target) }) { Origins = statement.Origins }
      : base.Statement(statement);

    protected override IrExpr Value(IrExpr expression) => expression is IrFieldLoad load && tables.TryGetValue(load.Field, out var constant) ? new IrGlobalRef(constant.Table) { Origins = expression.Origins } : this.Inside(expression);

  }

}
