using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>A loop that takes blocks from the front of a list nothing else in it can see (#3749).</summary>
/// <param name="List">The list: a variable, or a field of the object a variable holds.</param>
/// <param name="Takes">The calls that take a block, by reference.</param>
internal sealed record CppFront(IrExpr List, IReadOnlySet<IrExpr> Takes);

/// <summary>
/// The loops that read a list from an offset and shorten it once, when they are left (#3749): JavaScript's
/// <c>splice(0, n)</c> in a <c>while</c>, which would move the rest of the list for every block. That is no
/// difference where the loop asks the list for its length and its blocks alone and no other name of it is used
/// meanwhile: a field that is only ever given new lists and never handed to anything that keeps them, and that no
/// function the loop may call names; or a variable with a new list of its own.
/// </summary>
internal sealed class CppFronts {

  /// <summary>What a function that takes from the front does with its arguments.</summary>
  /// <param name="List">The position of the list.</param>
  /// <param name="Count">The position of the number of elements, or none.</param>
  /// <param name="Always">The number of elements where every call asks for the same.</param>
  private sealed record Taking(int List, int Count, IrConst? Always);

  private readonly Dictionary<string, IrFunction> _functions;
  private readonly Dictionary<string, Taking> _takings = new(StringComparer.Ordinal);
  private readonly CppCalledWrites _called;
  private readonly Dictionary<(string Function, int Parameter), bool> _lent = [];
  private readonly Dictionary<IrField, bool> _alone = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrStmt, CppFront> _fronts = new(ReferenceEqualityComparer.Instance);
  private readonly HashSet<string> _emptied = new(StringComparer.Ordinal);
  private readonly HashSet<(string Function, IrLocal Name)> _followed = [];

  /// <summary>Finds the loops of a module.</summary>
  /// <param name="module">The module as it is written.</param>
  public CppFronts(IrModule module) {
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    this._called = new(module);
    foreach (var function in module.Functions)
      if (TakingOf(function) is { } taking)
        this._takings[function.Name] = taking;

    if (this._takings.Count == 0)
      return;

    foreach (var function in module.Functions)
      foreach (var loop in Statements(function).OfType<IrWhile>())
        if (this.FrontOf(function, loop) is { } front && !this._fronts.Values.Any(outer => outer.Takes.Overlaps(front.Takes)))
          this._fronts[loop] = front;

    var taken = this._fronts.Values.SelectMany(front => front.Takes).ToHashSet<IrExpr>(ReferenceEqualityComparer.Instance);
    var named = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes))
      .Where(node => !taken.Contains(node))
      .Select(node => node is IrFunctionRef reference ? reference.Function : CalledBy(node)?.Function).ToHashSet();
    this._emptied.UnionWith(taken.Select(take => CalledBy(take)!.Value.Function).Where(name => !named.Contains(name)));
  }

  /// <summary>What a loop takes from the front of, or <see langword="null"/>.</summary>
  /// <param name="loop">The loop.</param>
  public CppFront? Of(IrStmt loop) => this._fronts.GetValueOrDefault(loop);

  /// <summary>Whether nothing calls a function but these loops, which do no longer.</summary>
  /// <param name="function">The function.</param>
  public bool IsEmptied(IrFunction function) => !function.IsPublic && this._emptied.Contains(function.Name);

  /// <summary>The number of elements a call that takes a block asks for.</summary>
  /// <param name="take">The call.</param>
  public IrExpr CountOf(IrExpr take) {
    var (function, arguments) = CalledBy(take)!.Value;
    return this._takings[function] is { Always: { } always } ? always : arguments[this._takings[function].Count];
  }

  /// <summary>The function without an object an expression calls.</summary>
  private static (string Function, IReadOnlyList<IrExpr> Arguments)? CalledBy(IrExpr node) => node switch {
    IrCall call => (call.Function, call.Arguments),
    IrMethodCall { Kind: IrMethodCallKind.Direct, Target: null } call => (call.Method.Function, call.Arguments),
    _ => null
  };

  /// <summary>Every statement of a function, those of its lambdas too.</summary>
  private static IEnumerable<IrStmt> Statements(IrFunction function)
    => CppInPlace.Statements(function.Body).Concat(CppInPlace.Closures(function.Body).SelectMany(lambda => CppInPlace.Statements(lambda.Body)));

  private static bool Is(IrExpr? value, IrLocal local) => value is IrLocalRef { Local: var read } && read == local;

  /// <summary>The function JavaScript's <c>splice(0, n)</c> becomes: <c>n = l.Count; i = min(0, n); k = min(max(c, 0), n - i)</c>, where <c>max(c, 0)</c> may be a number, a new list, the loop of #3610 and its result.</summary>
  private static Taking? TakingOf(IrFunction function) {
    if (function.Body.Statements is not [
      IrDeclare { Local: var length, Initializer: IrCollection { Op: IrCollectionOp.ListCount, Arguments: [IrLocalRef { Local: var list }] } },
      IrDeclare { Local: var from, Initializer: IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [IrConst { Value: 0 }, var least] } },
      IrDeclare { Local: var left, Initializer: IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [var asked, IrBinary { Op: IrBinaryOp.Subtract, Left: var whole, Right: var skipped }] } },
      IrDeclare { Local: var block, Initializer: IrCollection { Op: IrCollectionOp.ListNew } },
      var loop,
      IrReturn { Value: var result }]
      || !Is(least, length) || !Is(whole, length) || !Is(skipped, from) || !Is(result, block)
      || list.Type.Element is not { } element || !(element.IsInteger || element.IsFloat || element == IrType.Bool))
      return null;

    var parameters = function.Parameters.ToList();
    var always = asked as IrConst;
    var count = asked is IrIntrinsic { Op: IrIntrinsicOp.Max, Arguments: [IrLocalRef { Local: var given }, IrConst { Value: 0 }] } ? parameters.IndexOf(given) : -1;
    return (count >= 0 || always is not null) && parameters.IndexOf(list) is var position and >= 0
      && CppCounters.LoopOf(loop, left) is { } moved && CppRemovals.Of(left, moved) is { } removal
      && Is(removal.Into, block) && Is(removal.List, list) && Is(removal.Index, from) ? new(position, count, always) : null;
  }

  private CppFront? FrontOf(IrFunction function, IrWhile loop) {
    // The length is what the condition reads first, so a list that is null throws where it did.
    if (FirstOf(loop.Condition) is not IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var list] }
      || list is not (IrLocalRef or IrFieldLoad { Target: IrLocalRef { Type.IsObject: true } }))
      return null;

    var nodes = IrTree.Nodes(loop).ToList();
    var takes = nodes.Where(node => CalledBy(node) is var (called, arguments) && this._takings.TryGetValue(called, out var taking) && arguments[taking.List] == list
      && arguments.Where((_, index) => index != taking.List && index != taking.Count).All(IrPurity.IsPure)).ToHashSet<IrExpr>(ReferenceEqualityComparer.Instance);
    var lengths = nodes.Count(node => node is IrCollection { Op: IrCollectionOp.ListCount, Arguments: [var measured] } && measured == list);
    var holder = list is IrFieldLoad { Target: IrLocalRef { Local: var target } } ? target : ((IrLocalRef)list).Local;
    var body = CppInPlace.Statements(loop.Body).ToList();
    if (takes.Count == 0 || nodes.Count(node => IsSame(node, list)) != takes.Count + lengths || IsWritten(function, holder))
      return null;

    // Another variable may hold the list, unless it was given a new one that is not stored in the field. Variables of
    // one name and type in two blocks are equal, so one of the loop counts as its own where nothing else declares it.
    var inside = body.OfType<IrDeclare>().Select(declare => declare.Local).ToHashSet();
    inside.ExceptWith(function.Parameters);
    inside.ExceptWith(Statements(function).OfType<IrDeclare>().Except(body.OfType<IrDeclare>(), ReferenceEqualityComparer.Instance).Cast<IrDeclare>().Select(declare => declare.Local));
    var others = nodes.OfType<IrLocalRef>().Select(read => read.Local).Where(local => local.Type == list.Type && local != holder && !inside.Contains(local)).Distinct();
    var field = (list as IrFieldLoad)?.Field;
    if (!others.All(local => this.IsNew(function, local) && !Statements(function).Any(statement => statement is IrFieldStore { Value: var value } store && ReferenceEquals(store.Field, field) && Is(value, local))))
      return null;

    return (field is null ? this.IsNew(function, holder) && this.IsKept(function, node => Is(node, holder), null) : this.IsAlone(field) && !this.Names(loop, field)) ? new(list, takes) : null;
  }

  /// <summary>The operand of a condition that is evaluated first.</summary>
  private static IrExpr FirstOf(IrExpr condition) => condition switch {
    IrBinary binary => FirstOf(binary.Left),
    IrConvert convert => FirstOf(convert.Operand),
    _ => condition
  };

  /// <summary>Whether a node reads the place of a list; a field counts whatever object it is of.</summary>
  private static bool IsSame(IrExpr node, IrExpr list) => list is IrFieldLoad { Field: var field } ? node is IrFieldLoad load && ReferenceEquals(load.Field, field) : node == list;

  /// <summary>Whether a function the loop may call names the field, or cannot be known.</summary>
  private bool Names(IrWhile loop, IrField field)
    => Stores([loop], field) || this._called.Reached([loop]) is not { } reached || reached.Any(name => this._functions.TryGetValue(name, out var function)
      && (Stores(function.Body.Statements, field) || IrTree.Nodes(function.Body).Any(node => node is IrFieldLoad load && ReferenceEquals(load.Field, field))));

  private static bool Stores(IReadOnlyList<IrStmt> statements, IrField field) => CppInPlace.Statements(new(statements)).Any(statement => statement is IrFieldStore store && ReferenceEquals(store.Field, field));

  /// <summary>Whether a variable, and every other one of its name, is given a new list where it is declared and keeps it.</summary>
  private bool IsNew(IrFunction function, IrLocal local) => IsGiven(function, local, this.IsMade);

  private static bool IsGiven(IrFunction function, IrLocal local, Func<IrExpr, bool> isMade)
    => !function.Parameters.Contains(local) && !IsWritten(function, local)
      && Statements(function).OfType<IrDeclare>().Where(declare => declare.Local == local).ToList() is { Count: > 0 } declared
      && declared.All(declare => declare.Initializer is { } made && isMade(made));

  /// <summary>Whether an expression makes a list nobody else has.</summary>
  private bool IsMade(IrExpr value) => value switch {
    IrCollection { Op: IrCollectionOp.ListNew or IrCollectionOp.ListOf or IrCollectionOp.ListFromArray } => true,
    _ => CalledBy(value) is var (called, _) && this._functions.TryGetValue(called, out var function) && this.GivesNew(function)
  };

  /// <summary>Whether a function returns a list it made and gave to nothing else.</summary>
  private bool GivesNew(IrFunction function)
    => Statements(function).OfType<IrReturn>().ToList() is [{ Value: IrLocalRef { Local: var returned } }]
      && IsGiven(function, returned, made => made is IrCollection { Op: IrCollectionOp.ListNew })
      && this.IsKept(function, node => Is(node, returned), null, isReturned: true);

  private static bool IsWritten(IrFunction function, IrLocal local) => CppInPlace.Captured(function.Body).Contains(local) || IrReferences.Bound(function).Contains(local)
    || IrTree.Nodes(function.Body).Any(node => node is IrBind bind && bind.Local == local) || Statements(function).Any(statement => statement is IrAssign assign && assign.Local == local);

  /// <summary>Whether the lists of a field have no other name that lasts: what is stored in it is new, and every use of it only works with the list.</summary>
  private bool IsAlone(IrField field) {
    if (!this._alone.TryGetValue(field, out var alone))
      this._alone[field] = alone = this._functions.Values.All(function => this.IsKept(function, node => node is IrFieldLoad load && ReferenceEquals(load.Field, field), field)
        && Statements(function).OfType<IrFieldStore>().Where(store => ReferenceEquals(store.Field, field)).All(store => this.IsGivable(function, store.Value, field)));
    return alone;
  }

  private bool IsGivable(IrFunction function, IrExpr value, IrField field) => value is IrNull || this.IsMade(value)
    || (value is IrFieldLoad load && ReferenceEquals(load.Field, field))
    || (value is IrLocalRef { Local: var local } && this.IsNew(function, local) && this.IsKept(function, node => Is(node, local), field));

  /// <summary>Whether every use of a list in a function works with it and hands it to nothing that keeps it.</summary>
  /// <param name="function">The function.</param>
  /// <param name="names">Whether a node is the list.</param>
  /// <param name="field">The field the list may be stored in, or none.</param>
  /// <param name="isReturned">Whether the function may return it.</param>
  private bool IsKept(IrFunction function, Func<IrExpr, bool> names, IrField? field, bool isReturned = false) {
    var nodes = IrTree.Nodes(function.Body).ToList();
    // A use no parent or statement below accounts for is one that is not known.
    return nodes.Count(names) == nodes.Sum(node => IrTree.Operands(node).Where((operand, index) => names(operand) && this.IsWork(node, index)).Count())
      + Statements(function).Count(statement => statement switch {
        IrDeclare { Initializer: { } value } declare => names(value) && !IsWritten(function, declare.Local) && this.IsFollowed(function, declare.Local, field),
        IrForEachCollection each => names(each.Collection),
        IrFieldStore store => field is not null && ReferenceEquals(store.Field, field) && names(store.Value),
        IrReturn { Value: { } value } => isReturned && names(value),
        _ => false
      });
  }

  /// <summary>Whether every use of a second name of a list only works with it. Names that are given each other, in two blocks, do not count.</summary>
  private bool IsFollowed(IrFunction function, IrLocal name, IrField? field) {
    if (!this._followed.Add((function.Name, name)))
      return false;

    var kept = this.IsKept(function, node => Is(node, name), field);
    this._followed.Remove((function.Name, name));
    return kept;
  }

  /// <summary>Whether a node only works with the list that is its operand.</summary>
  private bool IsWork(IrExpr node, int operand) => node switch {
    IrCollection {
      Op: IrCollectionOp.ListCount or IrCollectionOp.ListGet or IrCollectionOp.ListSet or IrCollectionOp.ListAdd or IrCollectionOp.ListInsert or IrCollectionOp.ListRemoveAt
      or IrCollectionOp.ListRemoveLast or IrCollectionOp.ListClear or IrCollectionOp.ListCopyToArray
    } => operand == 0,
    IrIsNull => true,
    IrCall call => this.IsLent(call.Function, operand),
    // The object is the first operand and the first parameter; a static method has neither.
    IrMethodCall call => this._called.Selected(call).ToList() is { Count: > 0 } selected && selected.All(name => this.IsLent(name, operand)),
    _ => false
  };

  /// <summary>Whether a function only works with a list it is given. One that passes it on to itself does not count, and neither does one whose body runs later.</summary>
  private bool IsLent(string name, int parameter) {
    if (this._lent.TryGetValue((name, parameter), out var lent) || !this._functions.TryGetValue(name, out var function))
      return lent;

    this._lent[(name, parameter)] = false;
    var local = function.Parameters[parameter];
    return this._lent[(name, parameter)] = !function.IsAsync && !IrSequences.IsIterator(function) && !IsWritten(function, local) && this.IsKept(function, node => Is(node, local), null);
  }

}
