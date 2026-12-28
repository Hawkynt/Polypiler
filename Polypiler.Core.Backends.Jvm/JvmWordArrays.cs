using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The arrays and lists of arbitrary-precision integers of a module (#3420). Every variable, parameter and result that
/// holds one is a place; those between which the program carries a reference are one group. A group whose arrays only
/// functions of the module see may hold its elements in <c>long</c>, as long as each is a word. One of an exported
/// function is known as well, but keeps its type; and one that is also kept in a field or given to a method is no longer
/// told apart from any other array of the module.
/// </summary>
internal sealed class JvmWordArrays {

  /// <summary>Places that may hold the same array.</summary>
  private sealed class Group {

    private Group? _joined;

    /// <summary>Whether something else than the places of the group can see its arrays, so that they keep their type.</summary>
    public bool IsSeen { get; private set; }

    /// <summary>Whether others than the module make some of the arrays, with any numbers in them.</summary>
    public bool IsTaken { get; private set; }

    /// <summary>Whether the arrays are where the module may find them again without a place: in a field, for example.</summary>
    public bool IsGone { get; private set; }

    /// <summary>Whether a function others can call too gets arrays of the module here, which it may write to.</summary>
    public bool IsShared { get; private set; }

    /// <summary>Whether an element may be no word.</summary>
    public bool IsWide { get; set; }

    public Group Root => this._joined is null ? this : this._joined = this._joined.Root;

    public void See() => this.Root.IsSeen = true;

    public void Take() => this.Root.IsSeen = this.Root.IsTaken = true;

    public void Go() => this.Root.IsSeen = this.Root.IsGone = true;

    public void Share() => this.Root.IsShared = true;

    public void Join(Group other) {
      var (from, to) = (this.Root, other.Root);
      if (from == to)
        return;
      from._joined = to;
      to.IsSeen |= from.IsSeen;
      to.IsTaken |= from.IsTaken;
      to.IsGone |= from.IsGone;
      to.IsShared |= from.IsShared;
    }

  }

  /// <summary>The functions of which every call is known.</summary>
  private readonly IReadOnlySet<string> _own;

  /// <summary>The fields of arrays that no code outside of the module is meant to name, and whose type can change (#3588).</summary>
  private readonly IReadOnlySet<string> _internal;

  private readonly Dictionary<string, IrFunction> _functions;
  private readonly Dictionary<(string Function, IrLocal Local), Group> _places = [];
  private readonly Dictionary<string, Group> _results = new(StringComparer.Ordinal);

  /// <summary>
  /// The fields and globals: of a number, whether it is a word, of an array, its group. Fields of one name are one
  /// place, whatever class has them. A caller can write to a field too, so its arrays keep their type, but for those of
  /// an internal field (#3588).
  /// </summary>
  private readonly Dictionary<(bool IsGlobal, string Name), Group> _fields = [];

  /// <summary>The arrays the module gives functions that others can call too, each with the parameter and the function that gives it.</summary>
  private readonly List<(Group Given, Group Parameter, string By)> _given = [];

  /// <summary>The groups of the expressions that give an array, by function: a function and its copy share expressions.</summary>
  private readonly Dictionary<string, Dictionary<IrExpr, Group>> _expressions = new(StringComparer.Ordinal);

  /// <summary>The function that is looked at.</summary>
  private string _name = "";

  /// <summary>How many closures are around what is looked at; they run at any time, so what they use is gone.</summary>
  private int _closures;

  /// <summary>Finds the groups.</summary>
  /// <param name="module">The module.</param>
  /// <param name="own">The functions only calls in functions of the module reach.</param>
  /// <param name="loose">The functions something else than a call in a function reaches: methods, function values, those a first value calls.</param>
  /// <param name="internal">The names of the fields whose arrays may change their type.</param>
  public JvmWordArrays(IrModule module, IReadOnlySet<string> own, IReadOnlySet<string> loose, IReadOnlySet<string> @internal) {
    this._own = own;
    this._internal = @internal;
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    this._expressions[""] = new(ReferenceEqualityComparer.Instance);
    foreach (var global in module.Globals)
      if (global.Initializer is { } initializer)
        this.Put(initializer, this.Global(global));
    foreach (var function in module.Functions) {
      this._name = function.Name;
      this._expressions[function.Name] = new(ReferenceEqualityComparer.Instance);
      foreach (var local in function.Parameters.Concat(function.Locals).Where(local => local.IsReference))
        this.Leave(local);
      if (!own.Contains(function.Name))
        foreach (var group in function.Parameters.Where(parameter => IsArray(parameter.Type)).Select(parameter => this.Place(function.Name, parameter))) {
          group.See();
          if (function.IsPublic)
            group.Take();
          if (loose.Contains(function.Name))
            group.Go();
        }

      if (IsArray(function.ReturnType) && !own.Contains(function.Name)) {
        this.Result(function.Name).See();
        if (loose.Contains(function.Name))
          this.Result(function.Name).Go();
      }

      this.Block(function.Body);
    }

    // What an exported function gives another one is theirs in both where others gave it, or where only they call it. Any
    // other array is one of the module: its numbers are known, but the function that gets it may write to it.
    var called = module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrCall>().Select(call => call.Function).Where(name => name != function.Name)).ToHashSet(StringComparer.Ordinal);
    while (this._given.FindIndex(pair => pair.Given.Root.IsTaken || this._functions.TryGetValue(pair.By, out var giver) && giver.IsPublic && !loose.Contains(pair.By) && !called.Contains(pair.By)) is >= 0 and var index) {
      this._given[index].Given.Join(this._given[index].Parameter);
      this._given.RemoveAt(index);
    }

    foreach (var (given, parameter, _) in this._given) {
      given.Go();
      parameter.Share();
      // Of a function that takes no numbers of others, the parameter would seem to have none but its own.
      if (!parameter.Root.IsTaken)
        parameter.Go();
    }
  }

  /// <summary>Whether an array others than the module have made may be where the module finds it again, so that nothing it finds is known.</summary>
  public bool IsMixed => this._places.Values.Concat(this._results.Values).Concat(this._fields.Values).Any(group => group.Root is { IsTaken: true, IsGone: true });

  /// <summary>Whether a type is an array or a list whose elements are arbitrary-precision integers.</summary>
  public static bool IsArray(IrType type) => (type.IsArray || type.IsList) && type.Element == IrType.BigInt;

  /// <summary>The array or list of words in place of one of arbitrary-precision integers.</summary>
  public static IrType Narrow(IrType type) => type.IsArray ? IrType.Array(IrType.U64) : IrType.List(IrType.U64);

  /// <summary>The array an expression reads, writes or makes.</summary>
  public static IrExpr Holder(IrExpr expression) => expression switch {
    IrArrayLoad load => load.Array,
    IrCollection { Arguments: [var first, ..] } => first,
    _ => expression
  };

  /// <summary>Whether a variable or parameter of a function holds words.</summary>
  public bool IsHeld(string function, IrLocal local) => IsArray(local.Type) && IsHeld(this._places.GetValueOrDefault((function, local)));

  /// <summary>Whether an expression of a function gives an array of words.</summary>
  public bool IsHeld(string function, IrExpr array) => this._expressions.TryGetValue(function, out var groups) && IsHeld(groups.GetValueOrDefault(array));

  /// <summary>Whether a function gives an array of words.</summary>
  public bool ReturnsHeld(string function) => IsHeld(this._results.GetValueOrDefault(function));

  /// <summary>Whether a field holds an array of words, and is no part of the interface of its class (#3588).</summary>
  public bool IsHeld(IrField field) => IsArray(field.Type) && IsHeld(this.Field(field));

  private static bool IsHeld(Group? group) => group?.Root is { IsSeen: false, IsWide: false };

  /// <summary>Whether every number that is put into an array is known, as it is not <see cref="Group.IsGone"/>.</summary>
  public bool IsKnown(string function, IrExpr array) => this.Known(function, array) is not null;

  /// <summary>Whether every number of an array that <see cref="IsKnown"/> is a word.</summary>
  public bool HasWords(string function, IrExpr array) => this.Known(function, array) is { IsTaken: false, IsWide: false };

  /// <summary>Whether every number the module puts into a field is a word, and it knows them all.</summary>
  public bool HasWords(IrField field) => this.Field(field).Root is { IsGone: false, IsWide: false };

  /// <summary>What stands for an array that <see cref="IsKnown"/> where a fact about it is noted: the same for all that may be that array.</summary>
  public object KeyOf(string function, IrExpr array) => this.Known(function, array)!;

  /// <summary>Whether an array that <see cref="IsKnown"/> may also be one of the module that it does not know there.</summary>
  public bool IsShared(string function, IrExpr array) => this.Known(function, array) is { IsShared: true };

  /// <summary>Takes a number that may be no word into an array that <see cref="IsKnown"/>.</summary>
  /// <returns>Whether that is the first one.</returns>
  public bool Widen(string function, IrExpr array) {
    var group = this.Known(function, array)!;
    var isFirst = !group.IsWide;
    group.IsWide = true;
    return isFirst;
  }

  private Group? Known(string function, IrExpr array) {
    var group = array switch {
      IrFieldLoad load => this.Field(load.Field),
      IrGlobalRef reference => this.Global(reference.Global),
      _ => this._expressions[function].GetValueOrDefault(array)
    };
    return group?.Root is { IsGone: false } known ? known : null;
  }

  // The places.

  private Group Used(Group group) {
    if (this._closures > 0)
      group.Go();
    return group;
  }

  private Group Place(string function, IrLocal local) {
    if (!this._places.TryGetValue((function, local), out var group))
      this._places[(function, local)] = group = new();
    return this.Used(group);
  }

  private Group Field(IrField field) => this.Named((false, field.Name));

  private Group Global(IrGlobal global) => this.Named((true, global.Name));

  private Group Named((bool IsGlobal, string Name) name) {
    if (!this._fields.TryGetValue(name, out var group)) {
      this._fields[name] = group = new();
      if (name.IsGlobal || !this._internal.Contains(name.Name))
        group.See();
    }

    return group;
  }

  /// <summary>What a function gives.</summary>
  private Group Result(string function) {
    if (!this._results.TryGetValue(function, out var group))
      this._results[function] = group = new();
    return this.Used(group);
  }

  private void Leave(IrLocal? local) {
    if (local is not null && IsArray(local.Type))
      this.Place(this._name, local).Go();
  }

  // The statements.

  private void Block(IrBlock block) {
    foreach (var statement in block.Statements)
      this.Statement(statement);
  }

  private void Statement(IrStmt statement) {
    switch (statement) {
      case IrBlock block:
        this.Block(block);
        return;
      case IrDeclare { Initializer: { } initial } declare when IsArray(declare.Local.Type):
        this.Flow(initial, this.Place(this._name, declare.Local));
        return;
      case IrDeclare declare when IsArray(declare.Local.Type):
        this.Place(this._name, declare.Local);
        return;
      case IrAssign assign when IsArray(assign.Local.Type):
        this.Flow(assign.Value, this.Place(this._name, assign.Local));
        return;
      case IrReturn { Value: { } value } when IsArray(value.Type):
        // What a closure returns is not what the function does.
        this.Flow(value, this._closures > 0 ? null : this.Result(this._name));
        return;
      case IrStore store when IsArray(store.Array.Type):
        this.Flow(store.Array, new());
        this.Visit(store.Index);
        this.Visit(store.Value);
        return;
      case IrFieldStore store:
        this.Visit(store.Target);
        this.Put(store.Value, this.Field(store.Field));
        return;
      case IrGlobalAssign assign:
        this.Put(assign.Value, this.Global(assign.Global));
        return;
      case IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListRemoveLast, Arguments: [var list] } } when IsArray(list.Type):
        // Only here is the element not used: a value may be absent, an optional BigInt no word stands for (#2850).
        this.Flow(list, new());
        return;
      case IrForEachCollection loop:
        this.Leave(loop.Element);
        this.Leave(loop.Value);
        break;
      case IrForEachSequence loop:
        this.Leave(loop.Element);
        break;
    }

    foreach (var expression in IrTree.Expressions(statement))
      this.Visit(expression);
    foreach (var block in IrTree.Blocks(statement))
      this.Block(block);
  }

  // The expressions.

  /// <summary>Looks at a value that a field or a global gets.</summary>
  private void Put(IrExpr value, Group place) {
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
      case IrCall call:
        this.Arguments(call);
        break;
      case IrLambda lambda:
        ++this._closures;
        this.Block(lambda.Body);
        --this._closures;
        break;
      case IrBlockValue value:
        this.Block(value.Body);
        this.Visit(value.Value);
        break;
      case IrArrayLoad or IrArrayLength
        or IrCollection { Op: IrCollectionOp.ListCount or IrCollectionOp.ListGet or IrCollectionOp.ListSet or IrCollectionOp.ListAdd or IrCollectionOp.ListRemoveAt or IrCollectionOp.ListClear }: {
        // The array comes first; one that is put into another one is seen.
        var operands = IrTree.Operands(expression);
        if (IsArray(operands[0].Type))
          this.Flow(operands[0], new());
        else
          this.Visit(operands[0]);
        foreach (var operand in operands.Skip(1))
          this.Visit(operand);
        break;
      }
      case IrReferenceEquals or IrIsNull when IrTree.Operands(expression).All(operand => IsArray(operand.Type)): {
        // Both sides have one type; that they are compared does not let anything see them.
        var compared = new Group();
        foreach (var operand in IrTree.Operands(expression))
          this.Flow(operand, compared);
        break;
      }
      case IrRef { Place: IrArrayLoad element }:
        // Whoever has the address of an element writes any number to it.
        this.Visit(element.Array);
        this.Visit(element.Index);
        break;
      case IrRef { Place: IrFieldLoad load }:
        this.Visit(load.Target);
        this.Field(load.Field).Go();
        break;
      case IrRef { Place: IrGlobalRef reference }:
        this.Global(reference.Global).Go();
        break;
      default:
        foreach (var operand in IrTree.Operands(expression))
          this.Visit(operand);
        break;
    }
  }

  private void Arguments(IrCall call) {
    for (var index = 0; index < call.Arguments.Count; ++index)
      if (!IsArray(call.Arguments[index].Type))
        this.Visit(call.Arguments[index]);
      else if (this.Place(call.Function, this._functions[call.Function].Parameters[index]) is var parameter && this._own.Contains(call.Function))
        this.Flow(call.Arguments[index], parameter);
      else {
        var given = new Group();
        this.Flow(call.Arguments[index], given);
        this._given.Add((given, parameter, this._name));
      }
  }

  /// <summary>Follows an array to where it goes.</summary>
  /// <param name="array">The expression that gives it.</param>
  /// <param name="into">The group of the place; <see langword="null"/> for one outside of every group.</param>
  private void Flow(IrExpr array, Group? into) {
    Group group;
    switch (array) {
      case IrLocalRef reference:
        group = this.Place(this._name, reference.Local);
        break;
      case IrBind bind:
        group = this.Place(this._name, bind.Local);
        this.Flow(bind.Value, group);
        break;
      case IrCall call:
        this.Arguments(call);
        group = this.Result(call.Function);
        break;
      case IrConditional choice:
        this.Visit(choice.Condition);
        group = new();
        this.Flow(choice.WhenTrue, group);
        this.Flow(choice.WhenFalse, group);
        break;
      case IrBlockValue value:
        this.Block(value.Body);
        group = new();
        this.Flow(value.Value, group);
        break;
      case IrNull:
        // No array at all.
        group = this.Used(new());
        break;
      case IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } or IrCollection { Op: IrCollectionOp.ListNew }:
        group = this.Used(new());
        foreach (var operand in IrTree.Operands(array))
          this.Visit(operand);
        break;
      case IrCollection { Op: IrCollectionOp.ListFromArray, Arguments: [var source] } when IsArray(source.Type):
        // The list has the elements of the array: one group is enough for both.
        group = this.Used(new());
        this.Flow(source, group);
        break;
      case IrFieldLoad load:
        this.Visit(load.Target);
        group = this.Used(this.Field(load.Field));
        break;
      case IrGlobalRef reference:
        group = this.Used(this.Global(reference.Global));
        break;
      default:
        foreach (var operand in IrTree.Operands(array))
          this.Visit(operand);
        group = new();
        group.Go();
        break;
    }

    // A node the tree has twice is one array for both.
    if (this._expressions[this._name].TryGetValue(array, out var before))
      group.Join(before);
    this._expressions[this._name][array] = group;
    if (into is null)
      group.Go();
    else
      group.Join(into);
  }

}
