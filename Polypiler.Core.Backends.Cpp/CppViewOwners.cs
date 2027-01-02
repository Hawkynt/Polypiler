using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The arrays the views of a function are made of (#3870). A <c>std::span</c> owns nothing, so an array that nothing
/// else keeps while a view of it is in scope - a new one, what a call returns, a variable of an inner block or one
/// that is written meanwhile, by a function that is called too (#3884) - is held in a variable declared beside the
/// view. A view that is assigned another one takes over the array of that one as well. The array of a view that is an
/// argument is held where the call itself writes what keeps it. A memory keeps its array itself (#3894): a view of it is
/// one of the memory, as a view of an array is one of the array.
/// </summary>
internal sealed class CppViewOwners {

  /// <summary>What a view of an array of its own function is called where it is returned.</summary>
  public const string Returned = "a returned view of an array made in the function";

  /// <summary>What an assignment inside an expression is called that would have to take over an array.</summary>
  public const string Bound = "a view assigned inside an expression";

  /// <summary>What a call is called that may return a view of either of two arrays.</summary>
  public const string Several = "a view a call makes of several arrays";

  /// <summary>What a view a call returns is called where the array it is made of may be another one before the view ends.</summary>
  public const string Replaced = "a view a call makes of an array that is replaced meanwhile";

  private readonly Dictionary<IrLocal, List<Site>> _sites = [];
  private readonly Dictionary<IrBlock, Site> _around = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrLocal, List<IrExpr>> _values = [];
  private readonly Dictionary<IrLocal, List<IrExpr>> _others = [];
  private readonly Dictionary<IrLocal, CppWritten> _written = [];
  private readonly HashSet<IrLocal> _closed = [];
  private readonly Dictionary<IrLocal, List<IrLocal>> _owners = [];
  /// <summary>The variables a question about a returned value has met: one given itself ends there.</summary>
  private readonly HashSet<IrLocal> _asked = [];

  /// <summary>The variables that hold an array until the view has it.</summary>
  private readonly List<IrLocal> _passing = [];

  /// <summary>The variables that hold the arrays of arguments, of the function or the lambda whose statements are rewritten.</summary>
  private List<IrLocal> _lent = [];
  private readonly HashSet<string> _names;
  private readonly IrFunction _function;
  private readonly HashSet<IrLocal> _tables;
  private readonly Lasting _lasting;

  /// <summary>The views whose arrays stay where they are until the last use.</summary>
  private readonly HashSet<IrLocal> _read;

  private readonly CppCalledWrites _writes;
  private readonly Action<string> _refuse;

  /// <param name="function">The function.</param>
  /// <param name="tables">Its variables that <see cref="Tabled"/> made.</param>
  /// <param name="lasting">The functions of the module that return what lasts.</param>
  /// <param name="read">Its views whose arrays stay where they are until the last use.</param>
  /// <param name="refuse">Takes the name of what C++ cannot keep.</param>
  private CppViewOwners(IrFunction function, IEnumerable<IrLocal> tables, Lasting lasting, IEnumerable<IrLocal> read, Action<string> refuse) {
    this._read = [.. read];
    (this._function, this._tables, this._lasting, this._writes, this._refuse) = (function, [.. tables], lasting, lasting.Writes, refuse);
    this._names = [.. function.Parameters.Concat(function.Locals).Select(local => local.Name)];
    foreach (var parameter in function.Parameters)
      this._sites[parameter] = [new(function.Body, -1)];
    this.Enter(function.Body);
    foreach (var lambda in CppInPlace.Closures(function.Body))
      this._closed.UnionWith(this._writes.Of(lambda.Body.Statements).Locals);
  }

  /// <summary>A module whose views are made of arrays something keeps.</summary>
  /// <param name="module">The module as it is written.</param>
  /// <param name="refuse">Takes the function and the name of what C++ cannot keep.</param>
  /// <param name="read">The views nothing has to keep an array for, as <see cref="CppReadSlices"/> found it stays until their last use.</param>
  /// <returns>The module; one without such a view is the same one.</returns>
  public static IrModule Hold(IrModule module, Action<IrFunction, string> refuse, IReadOnlySet<(string Function, IrLocal Local)>? read = null) {
    var lasting = new Lasting(module);
    var kept = (read ?? CppReadPlaces.None.Variables).ToLookup(view => view.Function, view => view.Local);
    var functions = module.Functions.Select(function => Named(function).Any(IsWindow) || IsWindow(function.ReturnType) || IrTree.Nodes(function.Body).Any(node => IsWindow(node.Type))
      ? new CppViewOwners(Tabled(function, out var tables), tables, lasting, kept[function.Name], construct => refuse(function, construct)).Held() : function).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  private static IEnumerable<IrType> Named(IrFunction function) => function.Parameters.Concat(function.Locals)
    .Concat(function.Body.Statements.SelectMany(IrTree.Nodes).OfType<IrLambda>().SelectMany(lambda => lambda.Locals)).Select(local => local.Type);

  /// <summary>Whether a value of a type names elements it does not own.</summary>
  private static bool IsHolder(IrType type) => type.IsView;

  /// <summary>Whether a value of a type names elements, its own or not.</summary>
  private static bool IsWindow(IrType type) => type.IsView || type.IsMemory;

  /// <summary>Whether what a memory is made of outlives the function; an array of no elements has none that ends.</summary>
  private bool OutlivesOrIsEmpty(IrExpr part) => part is IrConditional choice ? this.OutlivesOrIsEmpty(choice.WhenTrue) && this.OutlivesOrIsEmpty(choice.WhenFalse)
    : IsEmpty(part) || this.IsTable(part) || this.Outlives(part);

  /// <summary>
  /// A function whose read-only views of constants written down in the source are made of a variable each, which is a
  /// table (<see cref="CppTables"/>): a <c>static constexpr std::array</c> is there for good. A view of what a
  /// condition chooses is chosen by the condition itself where one side has no elements.
  /// </summary>
  private static IrFunction Tabled(IrFunction function, out List<IrLocal> tables) {
    var (names, made) = (function.Parameters.Concat(function.Locals).Select(local => local.Name).ToHashSet(), new List<IrLocal>());

    // A choice between an array and none is a new array in C++, which ends with the statement.
    static bool MayBeNone(IrExpr value) => value is IrConditional choice ? MayBeNone(choice.WhenTrue) || MayBeNone(choice.WhenFalse) : IsEmpty(value);

    static bool AreTables(IrExpr value) => value is IrConditional choice ? AreTables(choice.WhenTrue) && AreTables(choice.WhenFalse) : CppTables.Elements(value) is { Count: > 0 };

    IrExpr Value(IrExpr value, string name, List<IrStmt> front) {
      if (value is not (IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.Reinterpret } or IrConditional))
        return value;
      // So is a view of the view a condition chooses, unless both are variables.
      if (value is IrIntrinsic { Arguments: [IrConditional { WhenTrue: not IrLocalRef } or IrConditional { WhenFalse: not IrLocalRef }, ..] } part && part.Arguments[0] is IrConditional viewed && IsWindow(viewed.Type)
        && part.Arguments.Skip(1).All(argument => argument is IrConst or IrLocalRef))
        value = new IrConditional(viewed.Condition, part with { Arguments = [viewed.WhenTrue, .. part.Arguments.Skip(1)] }, part with { Arguments = [viewed.WhenFalse, .. part.Arguments.Skip(1)] });
      // A view of the table or of the array, if any, a condition chooses is the view the condition chooses.
      if (value is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [IrConditional choice] } chosen && (MayBeNone(choice) || (CppReadViews.IsReadOnly(chosen.Type) && AreTables(choice))))
        value = new IrConditional(choice.Condition, chosen with { Arguments = [choice.WhenTrue] }, chosen with { Arguments = [choice.WhenFalse] });
      if (value is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var array, ..] } view && CppReadViews.IsReadOnly(view.Type) && CppTables.Elements(array) is { Count: > 0 }) {
        var table = new IrLocal(Unique(names, name + "Table"), array.Type);
        made.Add(table);
        front.Add(new IrDeclare(table, array));
        return view with { Arguments = [new IrLocalRef(table), .. view.Arguments.Skip(1)] };
      }

      var operands = IrTree.Operands(value);
      return Changed(operands, [.. operands.Select(operand => Value(operand, name, front))]) is { } changed ? IrTree.With(value, changed) : value;
    }

    IEnumerable<IrStmt> Statement(IrStmt statement) {
      if (statement is IrBlock inner)
        return [Block(inner)];

      var front = new List<IrStmt>();
      statement = statement switch {
        IrDeclare { Initializer: { } first } declare when IsWindow(first.Type) => Value(first, declare.Local.Name, front) is var value && ReferenceEquals(value, first) ? declare : declare with { Initializer = value },
        IrAssign assign when IsWindow(assign.Value.Type) => Value(assign.Value, assign.Local.Name, front) is var value && ReferenceEquals(value, assign.Value) ? assign : assign with { Value = value },
        IrReturn { Value: { } returned } result when IsWindow(returned.Type) => Value(returned, "result", front) is var value && ReferenceEquals(value, returned) ? result : result with { Value = value },
        _ => statement
      };
      var blocks = IrTree.Blocks(statement);
      return [.. front, Changed(blocks, [.. blocks.Select(Block)]) is { } changed ? IrTree.With(statement, IrTree.Expressions(statement), changed) : statement];
    }

    IrBlock Block(IrBlock block) => Changed(block.Statements, [.. block.Statements.SelectMany(Statement)]) is { } statements ? block with { Statements = statements } : block;

    var body = Block(function.Body);
    tables = made;
    return ReferenceEquals(body, function.Body) ? function : function with { Body = body, Locals = [.. function.Locals, .. made] };
  }

  private IrFunction Held() {
    this.Assign();
    foreach (var value in IrBodies.Statements(this._function.Body).OfType<IrReturn>().Select(statement => statement.Value).OfType<IrExpr>().Where(value => IsHolder(value.Type))) {
      var views = new HashSet<IrLocal>();
      this._asked.Clear();
      if (this.Roots(value, views).Any(root => !this.Outlives(root)) || views.SelectMany(this.OwnersOf).Any()) {
        this._refuse(Returned);
        return this._function;
      }
    }

    var body = this.Block(this._function.Body);
    if (ReferenceEquals(body, this._function.Body) && this._owners.Count == 0)
      return this._function;

    return this._function with {
      Locals = [.. this._function.Locals, .. this._function.Parameters.Concat(this._function.Locals).Distinct().SelectMany(this.OwnersOf), .. this._passing, .. this._lent],
      Body = Declaring([.. this._function.Parameters.SelectMany(this.OwnersOf), .. this._lent], body)
    };
  }

  /// <summary>A body with variables declared in front.</summary>
  private static IrBlock Declaring(IReadOnlyList<IrLocal> locals, IrBlock body)
    => locals.Count == 0 ? body : body with { Statements = [.. locals.Select(local => new IrDeclare(local, null)), .. body.Statements] };

  // Where the variables are declared, and what they are given.

  /// <summary>A place in a block: behind the statement of an index, -1 for the parameters.</summary>
  private sealed record Site(IrBlock Block, int Index);

  private void Enter(IrBlock block) {
    for (var index = 0; index < block.Statements.Count; ++index) {
      var (statement, site) = (block.Statements[index], new Site(block, index));
      if (statement is IrDeclare { Local: var declared, Initializer: var first }) {
        List(this._sites, declared).Add(site);
        if (first is not null)
          this.Give(declared, first);
      } else if (statement is IrAssign { Local: var assigned, Value: var next }) {
        this.Give(assigned, next);
      }

      foreach (var expression in IrTree.Expressions(statement))
        this.Enter(expression, site);
      foreach (var inner in IrTree.Blocks(statement)) {
        this._around[inner] = site;
        foreach (var variable in Declared(statement, inner))
          List(this._sites, variable).Add(new(inner, -1));
        this.Enter(inner);
      }
    }
  }

  /// <summary>The variables a statement declares for one of its blocks: the element of a loop, what a handler catches, a resource.</summary>
  private static IEnumerable<IrLocal> Declared(IrStmt statement, IrBlock inner) => statement switch {
    IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
    IrForEachSequence loop => [loop.Element],
    IrUsing scope => [scope.Resource],
    IrTry attempt => attempt.Catches.Where(clause => ReferenceEquals(clause.Body, inner)).Select(clause => clause.Local).OfType<IrLocal>(),
    _ => []
  };

  private void Enter(IrExpr expression, Site site) {
    foreach (var node in IrTree.Nodes(expression))
      if (node is IrBind { Local: var bound, Value: var value }) {
        this.Give(bound, value);
      } else if (node is IrLambda { Body: var body } lambda && !this._around.ContainsKey(body)) {
        this._around[body] = site;
        foreach (var parameter in lambda.Parameters)
          List(this._sites, parameter).Add(new(body, -1));
        this.Enter(body);
      } else if (node is IrBlockValue { Body: var front } && !this._around.ContainsKey(front)) {
        this._around[front] = site;
        this.Enter(front);
      }
  }

  private void Give(IrLocal local, IrExpr value) => List(IsHolder(local.Type) ? this._values : this._others, local).Add(value);

  private static List<T> List<T>(Dictionary<IrLocal, List<T>> lists, IrLocal local) => lists.TryGetValue(local, out var list) ? list : lists[local] = [];

  // What a view is made of.

  /// <summary>
  /// What a view may be made of: arrays, <c>stackalloc</c> aside where it is what a variable is declared with, which
  /// is written as an array in the scope of that variable. What comes from outside of the function is none.
  /// </summary>
  private IEnumerable<IrExpr> Roots(IrExpr value, HashSet<IrLocal> seen) => this.Sources(value).SelectMany(source
    => source is IrLocalRef { Local: var view } && IsHolder(view.Type)
      ? seen.Add(view) ? List(this._values, view).SelectMany(given => IsStack(given) ? [source] : this.Roots(given, seen)) : []
      : [source]);

  /// <summary>The arrays and the views a value is made of itself.</summary>
  private IEnumerable<IrExpr> Sources(IrExpr value) => value switch {
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.Reinterpret } made => IsHolder(made.Arguments[0].Type) ? this.Sources(made.Arguments[0]) : IsEmpty(made.Arguments[0]) || this.IsTable(made.Arguments[0]) ? [] : [made.Arguments[0]],
    IrIntrinsic { Op: IrIntrinsicOp.StackAlloc } => [value],
    IrLocalRef when IsHolder(value.Type) => [value],
    IrBind { Local: var bound } when IsHolder(value.Type) => [new IrLocalRef(bound)],
    IrConditional choice => this.Sources(choice.WhenTrue).Concat(this.Sources(choice.WhenFalse)),
    IrBlockValue block => this.Sources(block.Value),
    // What a call returns may be a view of any array or view it is given.
    IrCall or IrMethodCall => Given(value).SelectMany(argument => IsHolder(argument.Type) ? this.Sources(argument) : [argument]),
    _ => []
  };

  /// <summary>The calls a view is made of that return one themselves.</summary>
  private IEnumerable<IrExpr> Calls(IrExpr value) => value switch {
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.Reinterpret } made => IsHolder(made.Arguments[0].Type) ? this.Calls(made.Arguments[0]) : [],
    IrConditional choice => this.Calls(choice.WhenTrue).Concat(this.Calls(choice.WhenFalse)),
    IrBlockValue block => this.Calls(block.Value),
    IrCall or IrMethodCall => Given(value).Where(argument => IsHolder(argument.Type)).SelectMany(this.Calls).Append(value),
    _ => []
  };

  private static IEnumerable<IrExpr> Given(IrExpr call)
    => (call is IrMethodCall method ? method.Arguments : ((IrCall)call).Arguments).Where(argument => IsHolder(argument.Type) || argument.Type.IsArray || argument.Type.IsMemory);

  private bool IsTable(IrExpr array) => array is IrLocalRef { Local: var local } && this._tables.Contains(local);

  /// <summary>Whether an array has no element a view of it could read.</summary>
  private static bool IsEmpty(IrExpr array) => array is IrNull or IrNewArray { Length: IrConst { Value: 0 } } or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf, Arguments.Count: 0 };

  private static bool IsStack(IrExpr value) => value is IrIntrinsic { Op: IrIntrinsicOp.StackAlloc };

  // What is kept.

  /// <summary>Whether a value the function returns, or a view of it, was there before the function ran and is there behind it.</summary>
  private bool Outlives(IrExpr root) => root switch {
    // A parameter is of the caller; another variable a second name of what it is given.
    IrLocalRef { Local: var local } => !this._asked.Add(local) || (!IsHolder(local.Type) && !this._closed.Contains(local)
      && (this._function.Parameters.Contains(local) || this._others.ContainsKey(local)) && List(this._others, local).ToList().All(this.Outlives)),
    IrCall { Function: var called, Arguments: var given } => this._lasting.Contains(called) && given.All(this.IsLent),
    IrMethodCall { Kind: IrMethodCallKind.Direct, Method.Function: var called } call => this._lasting.Contains(called) && IrTree.Operands(call).All(this.IsLent),
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice, Type.IsMemory: true, Arguments: [var part, ..] } => this.OutlivesOrIsEmpty(part),
    IrFieldLoad { Target: var target } => this.Outlives(target),
    IrArrayLoad { Array: var array } => this.Outlives(array),
    IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.MapGet, Arguments: [var container, _] } => this.Outlives(container),
    IrUnwrap unwrap => this.Outlives(unwrap.Value),
    IrCast cast => this.Outlives(cast.Value),
    IrConditional choice => this.Outlives(choice.WhenTrue) && this.Outlives(choice.WhenFalse),
    _ => root is IrGlobalRef or IrConstRef or IrRefLoad
  };

  /// <summary>Whether what a call returns may be a part of an argument only where that outlives the function.</summary>
  private bool IsLent(IrExpr argument) => argument.Type.Integral.IsNumeric || argument.Type.Representation == IrType.Bool || this.Outlives(argument);

  /// <summary>Whether something keeps an array as long as a view is in scope.</summary>
  private bool IsKept(IrExpr array, IrLocal view) => this.IsKept(array, List(this._sites, view), this.WhileInScope(view));

  private bool IsKept(IrExpr array, IReadOnlyList<Site> sites, CppWritten written) => array switch {
    IrLocalRef { Local: var local } => !written.Locals.Contains(local) && !this._closed.Contains(local) && sites.All(site => this.IsVisible(local, site)),
    IrGlobalRef { Global: var global } => !written.Globals.Contains(global),
    IrConstRef => true,
    IrRefLoad { Reference: var reference } => !written.Locals.Contains(reference),
    IrFieldLoad { Field: var field, Target: var target } => !written.Fields.Contains(field) && this.IsKept(target, sites, written),
    IrArrayLoad load => !written.Elements.Contains(load.Type) && this.IsKept(load.Array, sites, written),
    IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.MapGet, Arguments: [var container, _] } => !written.Containers.Contains(container.Type) && this.IsKept(container, sites, written),
    IrUnwrap unwrap => this.IsKept(unwrap.Value, sites, written),
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice, Type.IsMemory: true, Arguments: [var part, ..] } => this.IsKept(part, sites, written),
    IrCast cast => this.IsKept(cast.Value, sites, written),
    IrConditional choice => this.IsKept(choice.WhenTrue, sites, written) && this.IsKept(choice.WhenFalse, sites, written),
    _ => false
  };

  /// <summary>Whether a variable is declared in the block of a place or in one around it.</summary>
  private bool IsVisible(IrLocal local, Site? site) {
    for (; site is not null; site = this._around.GetValueOrDefault(site.Block))
      if (List(this._sites, local).Any(declared => ReferenceEquals(declared.Block, site.Block)))
        return true;

    return false;
  }

  /// <summary>What the function and those it calls write from the declarations of a view on, in their blocks.</summary>
  private CppWritten WhileInScope(IrLocal view) => this._written.TryGetValue(view, out var written) ? written
    : this._written[view] = this._writes.Of([.. List(this._sites, view).SelectMany(site => site.Block.Statements.Skip(Math.Max(site.Index, 0)))]);

  // Which views hold an array beside them.

  private void Assign() {
    // Everyone who may read an array through a view: the view, and whatever is given that view.
    var readers = this._values.Keys.ToDictionary(view => view, view => new HashSet<IrLocal> { view });
    var given = this._values.SelectMany(entry => entry.Value.SelectMany(this.Sources).OfType<IrLocalRef>().Select(source => (To: entry.Key, From: source.Local)))
      .Where(edge => IsHolder(edge.From.Type) && edge.From != edge.To).Distinct().ToList();
    while (given.Count(edge => readers.TryGetValue(edge.From, out var from) && Grow(from, readers[edge.To])) > 0) { }
    foreach (var set in readers.Values)
      set.ExceptWith(this._read);

    foreach (var (view, values) in this._values)
      foreach (var array in values.Where(value => !IsStack(value) || !this.IsDeclaredWith(view, value)).SelectMany(this.Sources).Where(source => !IsHolder(source.Type) || IsStack(source)))
        if (readers[view].Any(reader => !this.IsKept(array, reader)))
          this.Hold(view, OwnedType(array));

    foreach (var (view, values) in this._values)
      if (values.SelectMany(this.Calls).ToList() is { Count: > 0 } calls && readers[view].Any(reader => calls.Any(call => this.WhileInScope(reader).Overlaps(this._lasting.Read(call)))))
        this._refuse(Replaced);

    while (given.Count(edge => this.TakesOver(edge.To, edge.From) && this.OwnersOf(edge.From).Select(owner => owner.Type).ToList().Count(type => this.Hold(edge.To, type)) > 0) > 0) { }
  }

  private static bool Grow(HashSet<IrLocal> set, HashSet<IrLocal> by) {
    var before = set.Count;
    set.UnionWith(by);
    return set.Count > before;
  }

  private bool IsDeclaredWith(IrLocal view, IrExpr stack) => List(this._sites, view).Any(site => site.Index >= 0 && site.Block.Statements[site.Index] is IrDeclare { Initializer: var first } && ReferenceEquals(first, stack));

  private static IrType OwnedType(IrExpr array) => IsStack(array) ? IrType.Array(array.Type.Element!) : array.Type;

  /// <summary>Whether a view given another one needs its array: that one ends before, or is given another array meanwhile.</summary>
  private bool TakesOver(IrLocal to, IrLocal from) => !this._read.Contains(to) && !this.IsKept(new IrLocalRef(from), to);

  private bool Hold(IrLocal view, IrType type) {
    var owners = List(this._owners, view);
    if (owners.Any(owner => owner.Type == type))
      return false;

    owners.Add(new(Unique(this._names, view.Name + "Array"), type));
    return true;
  }

  private static string Unique(HashSet<string> names, string name) {
    var unique = name;
    for (var number = 2; !names.Add(unique); ++number)
      unique = $"{name}{number}";
    return unique;
  }

  private IEnumerable<IrLocal> OwnersOf(IrLocal view) => this._owners.GetValueOrDefault(view) ?? [];

  // The statements.

  private IrBlock Block(IrBlock block) => Changed(block.Statements, [.. block.Statements.SelectMany(this.Statement)]) is { } statements ? block with { Statements = statements } : block;

  /// <summary>The new parts, or <see langword="null"/> where they are the old ones: a node nothing changes in stays the same one.</summary>
  private static List<T>? Changed<T>(IReadOnlyList<T> parts, List<T> rewritten) where T : class => rewritten.SequenceEqual(parts, ReferenceEqualityComparer.Instance) ? null : rewritten;

  private IEnumerable<IrStmt> Statement(IrStmt statement) {
    switch (statement) {
      case IrBlock inner:
        return [this.Block(inner)];
      case IrDeclare { Local: var declared } declare when this.OwnersOf(declared).Any():
        return this.Declaration(declare, [.. this.OwnersOf(declared)]);
      case IrAssign { Local: var assigned, Value: var value } when this.OwnersOf(assigned).Any():
        return this.Given(assigned, value);
      default:
        var (expressions, blocks) = (IrTree.Expressions(statement), IrTree.Blocks(statement));
        var (read, run) = (Changed(expressions, [.. expressions.Select(this.Expression)]), Changed(blocks, [.. blocks.Select(this.Block)]));
        return [read is null && run is null ? statement : IrTree.With(statement, read ?? expressions, run ?? blocks)];
    }
  }

  /// <summary>The declaration of a view and of the variables beside it, each with its value where one assignment gives it.</summary>
  private IEnumerable<IrStmt> Declaration(IrDeclare declare, IReadOnlyList<IrLocal> owners) {
    var given = declare.Initializer is { } first && !IsStack(first) ? this.Given(declare.Local, first) : [];
    var isDeclared = given.All(statement => statement is IrAssign);
    var assigned = isDeclared ? given.Cast<IrAssign>().Select(assign => assign.Local).ToHashSet() : [];
    foreach (var owner in owners.Where(owner => !assigned.Contains(owner)))
      yield return new IrDeclare(owner, null);
    if (given.Count == 0)
      yield return declare;
    else if (!isDeclared)
      yield return declare with { Initializer = null };
    foreach (var statement in given)
      yield return isDeclared && statement is IrAssign assign ? new IrDeclare(assign.Local, assign.Value) { Origins = declare.Origins } : statement;
  }

  /// <summary>The assignment of a value to a view, its array in front of it, or behind it where it is that of another view.</summary>
  private List<IrStmt> Given(IrLocal view, IrExpr value) {
    if (value is IrConditional choice && this.Sources(value).Any(source => this.Owner(view, source) is not null))
      return [new IrIf(this.Expression(choice.Condition), new([.. this.Given(view, choice.WhenTrue)]), new([.. this.Given(view, choice.WhenFalse)]))];

    var taken = this.Taken(view, value).ToList();
    var held = this.Sources(value).Where(source => !IsHolder(source.Type) || IsStack(source)).Select(source => this.Owner(view, source)).OfType<IrLocal>().ToList();
    if (held.Concat(taken.Select(copy => copy.To)).GroupBy(owner => owner).Any(group => group.Count() > 1))
      this._refuse(Several);

    var statements = new List<IrStmt>();
    var first = First(value);
    if (held.Count > 0 && Parts(value, first).SelectMany(IrClosures.Named).Contains(view)) {
      // The rest of the value reads the view, whose array has to stay until it is given the new one.
      var (owner, next) = (held[0], new IrLocal(Unique(this._names, held[0].Name + "Next"), held[0].Type));
      this._passing.Add(next);
      return [new IrBlock([
        new IrDeclare(next, null),
        new IrAssign(view, this.Expression(this.Owned(view, value, next))),
        new IrAssign(owner, new IrLocalRef(next))
      ])];
    }

    // The first thing a view is made of is evaluated first: it stands in front.
    if (first is not null && held is [var kept]) {
      statements.Add(new IrAssign(kept, this.Expression(Made(first, kept))));
      value = Over(value, first, new IrLocalRef(kept));
    } else if (held.Count > 0) {
      value = this.Owned(view, value);
    }

    statements.Add(new IrAssign(view, this.Expression(value)));
    statements.AddRange(taken.Select(copy => new IrAssign(copy.To, new IrLocalRef(copy.From))));
    return statements;
  }

  /// <summary>The variables of other views a view takes over with a value, each with its own.</summary>
  private IEnumerable<(IrLocal To, IrLocal From)> Taken(IrLocal view, IrExpr value) => this.Sources(value).OfType<IrLocalRef>().Select(source => source.Local)
    .Where(source => IsHolder(source.Type) && source != view && this.TakesOver(view, source)).Distinct()
    .SelectMany(source => this.OwnersOf(source).Select(owner => (this.OwnersOf(view).First(own => own.Type == owner.Type), owner)));

  /// <summary>The operands of a value other than the array it starts with.</summary>
  private static IEnumerable<IrExpr> Parts(IrExpr value, IrExpr? first) => ReferenceEquals(value, first) ? [] : first is null ? IrTree.Operands(value)
    : IrTree.Operands(value).Skip(1).Concat(Parts(IrTree.Operands(value)[0], first));

  /// <summary>The array a variable holds: one of the length for <c>stackalloc</c>.</summary>
  private static IrExpr Made(IrExpr array, IrLocal held) => IsStack(array) ? new IrNewArray(held.Type, ((IrIntrinsic)array).Arguments[0]) : array;

  /// <summary>The variable that holds an array for a view, or <see langword="null"/> where it is kept.</summary>
  private IrLocal? Owner(IrLocal view, IrExpr source) {
    if (source is IrLocalRef { Local: var from } && IsHolder(from.Type))
      return from != view && this.TakesOver(view, from) ? this.OwnersOf(from).FirstOrDefault() : null;

    return this.OwnersOf(view).FirstOrDefault(owner => owner.Type == OwnedType(source));
  }

  /// <summary>The array a chain of views starts with.</summary>
  private IrExpr? First(IrExpr value) => value switch {
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.Reinterpret } made => IsHolder(made.Arguments[0].Type) ? First(made.Arguments[0]) : IsEmpty(made.Arguments[0]) || this.IsTable(made.Arguments[0]) ? null : made.Arguments[0],
    IrIntrinsic { Op: IrIntrinsicOp.StackAlloc } => value,
    _ => null
  };

  /// <summary>A chain of views that starts with another array.</summary>
  private static IrExpr Over(IrExpr value, IrExpr array, IrExpr other) {
    if (IsStack(value))
      return new IrIntrinsic(IrIntrinsicOp.ViewOf, value.Type, [other]);

    var made = (IrIntrinsic)value;
    return made with { Arguments = [ReferenceEquals(made.Arguments[0], array) && !IsStack(array) ? other : Over(made.Arguments[0], array, other), .. made.Arguments.Skip(1)] };
  }

  /// <summary>A value whose arrays go into their variables where they stand.</summary>
  /// <param name="view">The view.</param>
  /// <param name="value">The value.</param>
  /// <param name="next">The variable to use instead, or <see langword="null"/>.</param>
  private IrExpr Owned(IrLocal view, IrExpr value, IrLocal? next = null) => this.Owned(value, array => this.Owner(view, array) is { } held ? next ?? held : null);

  /// <summary>A value whose arrays go into variables where they stand.</summary>
  /// <param name="value">The value.</param>
  /// <param name="owner">The variable of an array, or <see langword="null"/> where it is kept.</param>
  private IrExpr Owned(IrExpr value, Func<IrExpr, IrLocal?> owner) {
    if (First(value) is { } array)
      return owner(array) is { } held ? Over(value, array, new IrBind(held, Made(array, held))) : value;
    if (value is IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.Reinterpret, Arguments: [var viewed, ..] } part && IsHolder(viewed.Type))
      return part with { Arguments = [this.Owned(viewed, owner), .. part.Arguments.Skip(1)] };
    if (value is IrConditional choice)
      return choice with { WhenTrue = this.Owned(choice.WhenTrue, owner), WhenFalse = this.Owned(choice.WhenFalse, owner) };
    if (value is IrBlockValue block)
      return block with { Value = this.Owned(block.Value, owner) };
    if (value is not (IrCall or IrMethodCall))
      return value;

    IrExpr Argument(IrExpr argument) => IsHolder(argument.Type) ? this.Owned(argument, owner)
      : (argument.Type.IsArray || argument.Type.IsMemory) && owner(argument) is { } held ? new IrBind(held, argument) : argument;
    return IrTree.With(value, [.. IrTree.Operands(value).Select(Argument)]);
  }

  /// <summary>An expression whose assignments to views hold their arrays.</summary>
  private IrExpr Expression(IrExpr expression) {
    if (expression is IrLambda lambda) {
      var around = this._lent;
      this._lent = [];
      var (body, own) = (this.Block(lambda.Body), lambda.Locals.SelectMany(this.OwnersOf).Concat(this._lent).ToList());
      body = Declaring(this._lent, body);
      this._lent = around;
      return ReferenceEquals(body, lambda.Body) ? lambda : lambda with { Body = body, Locals = [.. lambda.Locals, .. own], Captures = IrClosures.Free(lambda.Parameters, [.. lambda.Locals, .. own], body) };
    }

    expression = this.Lending(expression);
    var operands = IrTree.Operands(expression);
    if (Changed(operands, [.. operands.Select(this.Expression)]) is { } changed)
      expression = IrTree.With(expression, changed);
    if (expression is IrBlockValue { Body: var front } block && this.Block(front) is var rewritten && !ReferenceEquals(rewritten, front))
      expression = block with { Body = rewritten };
    if (expression is not IrBind { Local: var bound, Value: var value } bind || !this.OwnersOf(bound).Any())
      return expression;

    if (this.Taken(bound, value).Any() || IrTree.Operands(value).SelectMany(IrClosures.Named).Contains(bound))
      this._refuse(Bound);
    return bind with { Value = this.Owned(bound, value) };
  }

  /// <summary>
  /// A call whose arguments that are views hold their arrays, where the call - the arguments behind them and the
  /// function - writes what keeps them. A new array lasts as long as the call in C++ as well.
  /// </summary>
  private IrExpr Lending(IrExpr call) {
    if (call is not (IrCall or IrMethodCall or IrNew or IrInvoke) || !IrTree.Operands(call).Any(argument => Viewed(argument) is not null))
      return call;

    var written = this._writes.Of([new IrExprStmt(call)]);
    if (IrTree.Operands(call).Select(Viewed).OfType<IrExpr>().SelectMany(this.Calls).Any(made => written.Overlaps(this._lasting.Read(made))))
      this._refuse(Replaced);

    var before = this._lent.Count;

    IrLocal? Held(IrExpr array) {
      if (!IsPlace(array) || this.IsKept(array, [], written))
        return null;

      var held = new IrLocal(Unique(this._names, "lentArray"), array.Type);
      this._lent.Add(held);
      return held;
    }

    var operands = IrTree.Operands(call);
    var lent = operands.Select(argument => Viewed(argument) is { } view ? Over(argument, this.Owned(view, Held)) : argument).ToList();
    return this._lent.Count == before ? call : IrTree.With(call, lent);
  }

  /// <summary>The view an argument is, or the one whose element it passes by reference (#4504); <see langword="null"/> for any other.</summary>
  private static IrExpr? Viewed(IrExpr argument) => (argument is IrRef { Place: var place } ? CppReferences.Holder(place) : argument) is { } value && IsHolder(value.Type) ? value : null;

  /// <summary>An argument whose view, <see cref="Viewed"/>, is another expression.</summary>
  private static IrExpr Over(IrExpr argument, IrExpr view) => argument is IrRef { Place: var place } reference
    ? reference with { Place = CppReferences.With(place, [view, .. CppReferences.Parts(place).Skip(1)]) } : view;

  /// <summary>Whether an array is read from where something else may be put, rather than made.</summary>
  private static bool IsPlace(IrExpr array) => array switch {
    IrUnwrap unwrap => IsPlace(unwrap.Value),
    IrConditional choice => IsPlace(choice.WhenTrue) || IsPlace(choice.WhenFalse),
    _ => array is IrLocalRef or IrGlobalRef or IrFieldLoad or IrArrayLoad or IrRefLoad or IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.MapGet }
  };

  /// <summary>The functions that return arrays of others: a field, a parameter, a global, never one of their own.</summary>
  private sealed class Lasting(IrModule module) {

    private readonly Dictionary<string, IrFunction> _functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _known = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (CppWritten Places, List<string> Calls)> _read = new(StringComparer.Ordinal);

    /// <summary>What the functions of the module write.</summary>
    public CppCalledWrites Writes { get; } = new(module);

    public bool Contains(string name) {
      if (this._known.TryGetValue(name, out var known))
        return known;

      // One that calls itself is as its other results are.
      this._known[name] = true;
      var function = this._functions[name];
      var owners = new CppViewOwners(function, [], this, [], static _ => { });
      return this._known[name] = IrBodies.Statements(function.Body).OfType<IrReturn>().All(statement => {
        owners._asked.Clear();
        return owners.Outlives(statement.Value!);
      });
    }

    /// <summary>The fields, globals and elements a view or an array a call returns may be read from.</summary>
    /// <param name="call">The call.</param>
    public CppWritten Read(IrExpr call) {
      var places = new CppWritten();
      var open = new Queue<string>(this.Called(call));
      var seen = new HashSet<string>(open, StringComparer.Ordinal);
      while (open.TryDequeue(out var next)) {
        var (own, calls) = this.Direct(next);
        places.Add(own);
        foreach (var called in calls.Where(seen.Add))
          open.Enqueue(called);
      }

      return places;
    }

    private IEnumerable<string> Called(IrExpr call) => call is IrMethodCall method ? this.Writes.Selected(method) : [((IrCall)call).Function];

    /// <summary>Where the results of a function are read from itself, and the functions whose results they are.</summary>
    private (CppWritten Places, List<string> Calls) Direct(string name) {
      if (this._read.TryGetValue(name, out var known))
        return known;

      var (places, calls, seen, function) = (new CppWritten(), new List<string>(), new HashSet<IrLocal>(), this._functions[name]);
      var open = new Stack<IrExpr>(IrBodies.Statements(function.Body).OfType<IrReturn>().Select(statement => statement.Value).OfType<IrExpr>());
      var given = IrBodies.Statements(function.Body).OfType<IrAssign>().Select(assign => (assign.Local, assign.Value))
        .Concat(IrBodies.Statements(function.Body).OfType<IrDeclare>().Where(declare => declare.Initializer is not null).Select(declare => (declare.Local, Value: declare.Initializer!)))
        .Concat(IrTree.Nodes(function.Body).OfType<IrBind>().Select(bind => (bind.Local, bind.Value))).ToLookup(pair => pair.Local, pair => pair.Value);
      while (open.TryPop(out var value)) {
        // Numbers and truth values lead to no array: where a view starts, what a condition asks.
        if (value.Type.IsNumeric || value.Type == IrType.Bool)
          continue;

        switch (value) {
          case IrLocalRef { Local: var local } when seen.Add(local):
            foreach (var one in given[local])
              open.Push(one);
            break;
          case IrFieldLoad { Field: var field }:
            places.Fields.Add(field);
            break;
          case IrGlobalRef { Global: var global }:
            places.Globals.Add(global);
            break;
          case IrArrayLoad load:
            places.Elements.Add(load.Type);
            break;
          case IrCollection { Arguments: [var container, ..] }:
            places.Containers.Add(container.Type);
            break;
          case IrCall or IrMethodCall:
            calls.AddRange(this.Called(value));
            break;
        }

        foreach (var operand in IrTree.Operands(value))
          open.Push(operand);
      }

      return this._read[name] = (places, calls);
    }

  }

}
