using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The arrays and lists of <c>bigint</c> of a module, and the arrays and lists of those (#4006), converted from the JVM
/// backend (#3420). Every variable, parameter, result, field and global that holds one is a place; those between which the
/// module carries a reference are one group, so that a number stored through one is known to be read through the others. A
/// group something else than the statements of the module can see keeps its types, and is none here.
/// </summary>
internal sealed class CppWordArrays {

  /// <summary>Places that may hold the same array.</summary>
  private sealed class Group {

    private Group? _joined;

    private bool _isSeen;

    public Group Root => this._joined is null ? this : this._joined = this._joined.Root;

    /// <summary>Whether something the pass does not follow can read or write its arrays.</summary>
    public bool IsSeen => this.Root._isSeen;

    public void See() => this.Root._isSeen = true;

    public void Join(Group other) {
      var (from, to) = (this.Root, other.Root);
      if (from == to)
        return;

      from._joined = to;
      to._isSeen |= from._isSeen;
    }

  }

  /// <summary>The functions of which every call is known.</summary>
  private readonly IReadOnlyDictionary<string, IrFunction> _internal;

  private readonly Dictionary<(string Function, IrLocal Local), Group> _locals = [];

  private readonly Dictionary<string, Group> _results = new(StringComparer.Ordinal);

  private readonly Dictionary<string, Group> _fields = new(StringComparer.Ordinal);

  private readonly Dictionary<string, Group> _globals = new(StringComparer.Ordinal);

  /// <summary>The groups of the expressions that give an array, by function: a function and its copy share expressions.</summary>
  private readonly Dictionary<string, Dictionary<IrExpr, Group>> _expressions = new(StringComparer.Ordinal);

  /// <summary>The function that is looked at; none for the first values of the globals.</summary>
  private string _name = "";

  /// <summary>How many closures are around what is looked at.</summary>
  private int _closures;

  /// <summary>Finds the groups.</summary>
  /// <param name="module">The module.</param>
  /// <param name="internal">The functions only calls of the module reach.</param>
  /// <param name="fields">The names of the fields whose type may change.</param>
  /// <param name="globals">The names of the globals whose type may change.</param>
  public CppWordArrays(IrModule module, IReadOnlyDictionary<string, IrFunction> @internal, IReadOnlyCollection<string> fields, IReadOnlyCollection<string> globals) {
    this._internal = @internal;
    foreach (var name in module.Types.SelectMany(type => type.Fields).Where(field => IsArray(field.Type)).Select(field => field.Name).Distinct())
      this._fields[name] = Named(fields.Contains(name));
    foreach (var global in module.Globals.Where(global => IsArray(global.Type)))
      this._globals[global.Name] = Named(globals.Contains(global.Name));

    this._expressions[""] = new(ReferenceEqualityComparer.Instance);
    foreach (var global in module.Globals)
      if (global.Initializer is { } first)
        this.Put(first, this._globals.GetValueOrDefault(global.Name));
    foreach (var function in module.Functions) {
      this._name = function.Name;
      this._expressions[function.Name] = new(ReferenceEqualityComparer.Instance);
      foreach (var local in IrReferences.Bound(function))
        this.See(local);
      if (!@internal.ContainsKey(function.Name)) {
        foreach (var parameter in function.Parameters)
          this.See(parameter);
        this.Result(function.Name).See();
      }

      this.Block(function.Body);
    }
  }

  private static Group Named(bool mayChange) {
    var group = new Group();
    if (!mayChange)
      group.See();
    return group;
  }

  /// <summary>Whether a type is an array or a list of <c>bigint</c>, or one of such.</summary>
  /// <param name="type">The type.</param>
  public static bool IsArray(IrType type) => (type.IsArray || type.IsList) && Holds(type.Element!);

  /// <summary>Whether a type is <c>bigint</c> or an array of them.</summary>
  /// <param name="type">The type.</param>
  public static bool Holds(IrType type) => type.IsBigInt || IsArray(type);

  /// <summary>A type with words in place of the integers of any size it <see cref="Holds(IrType)"/>.</summary>
  /// <param name="type">The type.</param>
  public static IrType Narrow(IrType type) => type.IsBigInt ? IrType.U64 : type.IsArray ? IrType.Array(Narrow(type.Element!)) : IrType.List(Narrow(type.Element!));

  // ---- what stands for the arrays of a place: the same object for all that may be one array, null for those that keep their type ----

  /// <summary>The arrays a variable of a function may hold.</summary>
  public object? Of(string function, IrLocal local) => Known(this._locals.GetValueOrDefault((function, local)));

  /// <summary>The arrays an expression of a function may give.</summary>
  public object? Of(string function, IrExpr array) => Known(this._expressions[function].GetValueOrDefault(array));

  /// <summary>The arrays a function may give.</summary>
  public object? OfResult(string function) => Known(this._results.GetValueOrDefault(function));

  /// <summary>The arrays a field may hold.</summary>
  public object? Of(IrField field) => Known(this._fields.GetValueOrDefault(field.Name));

  /// <summary>The arrays a global may hold.</summary>
  public object? Of(IrGlobal global) => Known(this._globals.GetValueOrDefault(global.Name));

  /// <summary>Every group that may change its type.</summary>
  public IEnumerable<object> All => this._locals.Values.Concat(this._results.Values).Concat(this._fields.Values).Concat(this._globals.Values)
    .Concat(this._expressions.Values.SelectMany(groups => groups.Values)).Select(Known).OfType<object>().Distinct();

  private static Group? Known(Group? group) => group is { IsSeen: false } ? group.Root : null;

  // ---- places ----

  private static Group In<TKey>(Dictionary<TKey, Group> groups, TKey key) where TKey : notnull {
    if (!groups.TryGetValue(key, out var group))
      groups[key] = group = new();
    return group;
  }

  private Group Place(string function, IrLocal local) => In(this._locals, (function, local));

  private Group Result(string function) => In(this._results, function);

  private void See(IrLocal? local) {
    if (local is not null && IsArray(local.Type))
      this.Place(this._name, local).See();
  }

  // ---- statements ----

  private void Block(IrBlock block) {
    foreach (var statement in block.Statements)
      this.Statement(statement);
  }

  private void Statement(IrStmt statement) {
    switch (statement) {
      case IrDeclare { Initializer: { } value } declaration when IsArray(value.Type):
        this.Flow(value, this.Place(this._name, declaration.Local));
        return;
      case IrAssign assignment when IsArray(assignment.Value.Type):
        this.Flow(assignment.Value, this.Place(this._name, assignment.Local));
        return;
      case IrReturn { Value: { } value } when IsArray(value.Type):
        // What a closure returns is not what the function does.
        this.Flow(value, this._closures > 0 ? null : this.Result(this._name));
        return;
      case IrStore store when IsArray(store.Array.Type):
        var stored = new Group();
        this.Flow(store.Array, stored);
        this.Visit(store.Index);
        this.Put(store.Value, stored);
        return;
      case IrFieldStore store:
        this.Visit(store.Target);
        this.Put(store.Value, this._fields.GetValueOrDefault(store.Field.Name));
        return;
      case IrGlobalAssign assignment:
        this.Put(assignment.Value, this._globals.GetValueOrDefault(assignment.Global.Name));
        return;
      case IrForEachCollection loop:
        this.See(loop.Element);
        this.See(loop.Value);
        break;
      case IrForEachSequence loop:
        this.See(loop.Element);
        break;
    }

    foreach (var expression in IrTree.Expressions(statement))
      this.Visit(expression);
    foreach (var block in IrTree.Blocks(statement))
      this.Block(block);
  }

  // ---- expressions ----

  /// <summary>Looks at a value that goes to a place, which has a group where it is an array.</summary>
  private void Put(IrExpr value, Group? place) {
    if (IsArray(value.Type))
      this.Flow(value, place);
    else
      this.Visit(value);
  }

  /// <summary>Looks at an expression whose value goes where no group follows it.</summary>
  private void Visit(IrExpr expression) {
    switch (expression) {
      case { Type: var type } when IsArray(type):
        this.Flow(expression, null);
        break;
      case IrCall or IrMethodCall:
        this.Arguments(expression);
        break;
      case IrLambda lambda:
        foreach (var local in lambda.Captures.Concat(lambda.Parameters).Concat(lambda.Locals))
          this.See(local);
        ++this._closures;
        this.Block(lambda.Body);
        --this._closures;
        break;
      case IrBlockValue value:
        this.Block(value.Body);
        this.Visit(value.Value);
        break;
      case IrRef { Place: IrArrayLoad element }:
        // Whoever has the address of an element writes any number to it.
        this.Visit(element.Array);
        this.Visit(element.Index);
        break;
      case IrArrayLoad or IrArrayLength or IrReferenceEquals or IrIsNull
        or IrCollection { Op: IrCollectionOp.ListCount or IrCollectionOp.ListGet or IrCollectionOp.ListSet or IrCollectionOp.ListAdd or IrCollectionOp.ListInsert or IrCollectionOp.ListRemoveAt or IrCollectionOp.ListClear }:
        this.Together(expression);
        break;
      default:
        foreach (var operand in IrTree.Operands(expression))
          this.Visit(operand);
        break;
    }
  }

  /// <summary>Looks at the operands of an expression, whose arrays are one group: that of what it gives, where that is one.</summary>
  private Group Together(IrExpr expression) {
    var group = new Group();
    foreach (var operand in IrTree.Operands(expression))
      this.Put(operand, group);
    return group;
  }

  private void Arguments(IrExpr call) {
    var parameters = CppWordFacts.Callee(call) is { } name && this._internal.TryGetValue(name, out var function) ? function.Parameters : null;
    foreach (var (argument, index) in IrTree.Operands(call).Select((argument, index) => (argument, index)))
      this.Put(argument, parameters is not null && IsArray(argument.Type) ? this.Place(CppWordFacts.Callee(call)!, parameters[index]) : null);
  }

  /// <summary>Follows an array to where it goes.</summary>
  /// <param name="array">The expression that gives it.</param>
  /// <param name="into">The group of the place; <see langword="null"/> for one the pass does not follow.</param>
  private void Flow(IrExpr array, Group? into) {
    Group group;
    switch (array) {
      case IrLocalRef { Local: var local }:
        group = this.Place(this._name, local);
        break;
      case IrFieldLoad load:
        this.Visit(load.Target);
        group = this._fields[load.Field.Name];
        break;
      case IrGlobalRef { Global.Name: var name }:
        group = this._globals[name];
        break;
      case IrBind bind:
        group = this.Place(this._name, bind.Local);
        this.Flow(bind.Value, group);
        break;
      case IrCall or IrMethodCall when CppWordFacts.Callee(array) is { } callee:
        this.Arguments(array);
        group = this.Result(callee);
        break;
      case IrBlockValue value:
        this.Block(value.Body);
        group = new();
        this.Flow(value.Value, group);
        break;
      case IrNull or IrConditional or IrNewArray or IrArrayLoad or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf }
        or IrCollection { Op: IrCollectionOp.ListNew or IrCollectionOp.ListOf or IrCollectionOp.ListGet or IrCollectionOp.ListFromArray or IrCollectionOp.ListCopyToArray }:
        group = this.Together(array);
        break;
      default:
        foreach (var operand in IrTree.Operands(array))
          this.Visit(operand);
        group = new();
        group.See();
        break;
    }

    // A node the tree has twice is one array for both.
    if (this._expressions[this._name].TryGetValue(array, out var before))
      group.Join(before);
    this._expressions[this._name][array] = group;
    if (into is null)
      group.See();
    else
      group.Join(into);
  }

}
