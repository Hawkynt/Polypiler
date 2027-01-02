using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>How C++ passes a parameter.</summary>
internal enum ParamMode {

  /// <summary>By value.</summary>
  Value,

  /// <summary>By a reference that only reads.</summary>
  ConstRef,

  /// <summary>By a reference the function writes through.</summary>
  MutRef

}

/// <summary>
/// The form of every place of a module that holds a container or a string (<see cref="CppForm"/>):
/// variables, parameters, results, fields, globals, constants and the values of expressions. The places a
/// container flows between are united, as the PowerBASIC backend does for its handles (#2546); the
/// <c>null</c> of a string goes the way the string flows, as in the Go and the Rust backend (#2965, #1422).
/// The methods of a virtual slot, and those that implement a method of an interface, have one form for
/// each parameter and for the result, and pass their parameters alike.
/// </summary>
internal sealed partial class CppForms {

  private sealed class ByFunctionAndNode : IEqualityComparer<(string Function, object Node)> {

    public static ByFunctionAndNode Instance { get; } = new();

    public bool Equals((string Function, object Node) left, (string Function, object Node) right)
      => ReferenceEquals(left.Node, right.Node) && left.Function == right.Function;

    public int GetHashCode((string Function, object Node) value) => HashCode.Combine(value.Function, RuntimeHelpers.GetHashCode(value.Node));

  }

  private readonly Dictionary<string, IrFunction> _functions = new(StringComparer.Ordinal);
  private readonly Dictionary<(string Function, IrLocal Local), CppForm?> _locals = [];
  private readonly Dictionary<string, CppForm?> _results = new(StringComparer.Ordinal);
  private readonly Dictionary<object, CppForm?> _members = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<(string Function, object Node), CppForm?> _values = new(ByFunctionAndNode.Instance);
  private readonly Dictionary<IrVariantTag, CppForm?> _payloads = [];
  private readonly Dictionary<string, ParamMode[]> _modes = new(StringComparer.Ordinal);

  private readonly Dictionary<string, IrForeignFunction> _foreign = new(StringComparer.Ordinal);
  private readonly Dictionary<(string Function, IrLocal Parameter), bool> _reassigned = [];

  /// <summary>The containers a function writes in place.</summary>
  private readonly List<(string Function, IrExpr Container)> _writes = [];

  /// <summary>The calls of a function: what it passes, and to which parameter of which function.</summary>
  private readonly List<(string Function, IrExpr Argument, string Called, int Parameter)> _passed = [];

  /// <summary>The functions a caller outside the module may call.</summary>
  private readonly HashSet<string> _open = new(StringComparer.Ordinal);

  /// <summary>The functions that share their parameters and their result, by pairs.</summary>
  private readonly List<(string First, string Second)> _slots = [];

  private readonly HashSet<string> _constructors = new(StringComparer.Ordinal);

  /// <summary>The places arguments are read from, and which calls may give them another value.</summary>
  private CppLentPlaces _places = null!;

  /// <summary>The views that end with the operation that reads them.</summary>
  private readonly HashSet<IrExpr> _passing = new(ReferenceEqualityComparer.Instance);

  /// <summary>The forms of the containers whose rows are taken out for good, by the loads that take them (#4055).</summary>
  private readonly Dictionary<(string Function, object Load), CppForm> _taken = new(ByFunctionAndNode.Instance);

  /// <summary>The variables whose container a value gives away for the last time (#4588), by the values.</summary>
  private readonly Dictionary<(string Function, object Value), IrLocalRef> _last = new(ByFunctionAndNode.Instance);

  /// <summary>The variables that are references to rows (#4075), and the rows that are taken out.</summary>

  /// <summary>The functions that join views (<see cref="CppJoins"/>) or copy one (<see cref="CppElementCopies"/>).</summary>
  private HashSet<string> _joins = [];

  /// <summary>The returns of each function whose variable a pending block works on (#4948).</summary>
  private readonly Dictionary<string, CppPendingReturns> _pending = new(StringComparer.Ordinal);

  private string _function = "";
  private HashSet<IrLocal> _captured = [];
  private HashSet<IrLocal> _parameters = [];

  /// <summary>Whether the body of a closure is walked, which may run after the function around it returned.</summary>
  private bool _isInClosure;

  /// <summary>The variables of the function that the lambda called in place being walked names: they live on after its <c>return</c>.</summary>
  private HashSet<IrLocal> _outer = [];

  /// <summary>The lambda the call being walked makes and calls in place.</summary>
  private IrLambda? _called;

  /// <summary>Where a <c>return</c> gives its value to: the result of the function or of the lambda being walked.</summary>
  private CppForm? _result;

  /// <summary>The arrays that are constants of the C++ program, which nothing has to hold.</summary>
  private readonly CppTables _tables;

  /// <summary>What the functions of the module write, for the loops that walk a container.</summary>
  private Lazy<CppCalledWrites> _walks = null!;

  private CppForms(CppTables tables) => this._tables = tables;

  /// <summary>Decides the forms of a module.</summary>
  /// <param name="module">The legalized module.</param>
  /// <param name="tables">The arrays that are constants of the C++ program.</param>
  /// <param name="slices">The variables that are views of elements nothing writes before their last use (<see cref="CppReadSlices"/>).</param>
  public static CppForms Of(IrModule module, CppTables tables, CppReadPlaces? slices = null) {
    var forms = new CppForms(tables);
    foreach (var function in slices is { Variables.Count: > 0 } ? module.Functions : [])
      foreach (var declare in IrBodies.Statements(function.Body).OfType<IrDeclare>().Where(declare => slices!.Variables.Contains((function.Name, declare.Local))))
        forms._passing.UnionWith(IrTree.Nodes(declare.Initializer!).OfType<IrIntrinsic>().Where(node => node.Op == IrIntrinsicOp.ViewOf));
    // A parameter shows what it is given while the call runs.
    foreach (var call in slices is { Parameters.Count: > 0 } ? module.Functions.SelectMany(function => IrTree.Nodes(function.Body)) : [])
      foreach (var argument in Shown(call, slices!.Parameters))
        forms._passing.UnionWith(CppReadViews.Views(argument));
    forms._walks = new(() => new(module));
    forms.Find(module);
    return forms;
  }

  /// <summary>The arguments of a call that parameters show while it runs.</summary>
  /// <param name="call">The call; any other node has none.</param>
  /// <param name="parameters">The parameters by their numbers.</param>
  public static IEnumerable<IrExpr> Shown(IrExpr call, IReadOnlySet<(string Function, int Index)> parameters) => call switch {
    IrCall { Function: var name, Arguments: var arguments } => arguments.Where((_, index) => parameters.Contains((name, index))),
    IrMethodCall { Method.Function: var name, Target: var target, Arguments: var arguments } => arguments.Where((_, index) => parameters.Contains((name, index + (target is null ? 0 : 1)))),
    _ => []
  };

  /// <summary>The form of a variable or a parameter of a function.</summary>
  public CppForm? Of(string function, IrLocal local) => Get(this._locals, (function, local), local.Type);

  /// <summary>The form of the result of a function.</summary>
  public CppForm? ResultOf(IrFunction function) => Get(this._results, function.Name, function.ReturnType);

  /// <summary>The form of a field.</summary>
  public CppForm? Of(IrField field) => Get(this._members, field, field.Type);

  /// <summary>The form of a global.</summary>
  public CppForm? Of(IrGlobal global) => Get(this._members, global, global.Type);

  /// <summary>The form of a constant.</summary>
  public CppForm? Of(IrModuleConst constant) => Get(this._members, constant, constant.Type);

  /// <summary>The form of what every value of the dynamic type of one kind holds: containers two of them may hold (#4378).</summary>
  /// <param name="tag">The kind; one with a payload.</param>
  public CppForm? Payload(IrVariantTag tag) {
    if (!this._payloads.TryGetValue(tag, out var form)) {
      this._payloads[tag] = form = CppForm.Of(IrVariants.PayloadType(tag)!);
      form?.MarkContainers(CppUse.Identity);
    }

    return form;
  }

  /// <summary>The form of the value of an expression.</summary>
  /// <param name="function">The function the expression stands in; empty for the initializer of a global.</param>
  /// <param name="value">The expression.</param>
  public CppForm? Of(string function, IrExpr value) => this._values.GetValueOrDefault((function, value));

  /// <summary>The forms of all places and values of the module.</summary>
  public IEnumerable<CppForm> Every => this._locals.Values.Concat(this._results.Values).Concat(this._members.Values).Concat(this._values.Values).Concat(this._payloads.Values).OfType<CppForm>();

  /// <summary>The forms of the fields, the globals and the constants of the module.</summary>
  public IEnumerable<CppForm> Members => this._members.Values.OfType<CppForm>();

  /// <summary>Whether a branch of a conditional is a string its condition has just shown to be no <c>null</c>.</summary>
  /// <param name="function">The function the conditional stands in.</param>
  /// <param name="choice">The conditional.</param>
  /// <param name="whenTrue">Whether the branch is the first one.</param>
  public bool IsShownPresent(string function, IrConditional choice, bool whenTrue)
    => Shown(choice.Condition) is var (tested, present) && tested is not null && present == whenTrue
      && IsStable(tested) && tested.Equals(whenTrue ? choice.WhenTrue : choice.WhenFalse) && CppForm.IsText(tested.Type)
      && this.Of(function, tested) is { IsOptionalText: true };

  /// <summary>Whether a load takes a row out of a container nothing reads that row from afterwards: it may be moved.</summary>
  /// <param name="function">The function the load stands in.</param>
  /// <param name="load">The load.</param>
  public bool IsTaken(string function, IrExpr load) => this._taken.TryGetValue((function, load), out var container) && !HasOtherName(container);

  /// <summary>The variable whose container a value gives away for the last time (<see cref="CppLastUses"/>): the value itself, or what it copies; <see langword="null"/> for any other value.</summary>
  /// <param name="function">The function the value stands in.</param>
  /// <param name="value">The value.</param>
  public IrLocalRef? LastUseOf(string function, IrExpr value) => this._last.GetValueOrDefault((function, value));

  /// <summary>Whether a second name of a container may be there, which reaches its rows too.</summary>
  private static bool HasOtherName(CppForm container) => container.IsCopied || container.IsShared;

  /// <summary>The row a variable is a reference to; <see langword="null"/> for a variable that holds a value of its own.</summary>
  /// <param name="function">The function.</param>
  /// <param name="local">The variable.</param>
  public IrExpr? RowOf(string function, IrLocal local) => this._tables.Rows.Of(function, local);

  /// <summary>Whether a pending block uses a variable or gives it another value, so that C++ must not move it where it is returned (#4948).</summary>
  /// <param name="function">The function.</param>
  /// <param name="value">The value of the return.</param>
  /// <param name="local">The variable.</param>
  public bool KeepsReturned(string function, IrExpr value, IrLocal local) => this._pending.TryGetValue(function, out var returns) && returns.Keeps(value, local);

  /// <summary>How C++ passes the parameters of a function.</summary>
  public ParamMode[] Modes(IrFunction function) => this._modes[function.Name];

  private static CppForm? Get<TKey>(Dictionary<TKey, CppForm?> forms, TKey place, IrType type) where TKey : notnull {
    if (!forms.TryGetValue(place, out var form))
      forms[place] = form = CppForm.Of(type);
    return form;
  }

  private void Find(IrModule module) {
    foreach (var function in module.Functions)
      this._functions[function.Name] = function;
    foreach (var function in module.ForeignFunctions)
      this._foreign[function.Name] = function;

    this._joins = [.. CppJoins.Written(module), .. CppElementCopies.Written(module), .. CppFills.Written(module)];
    this.FindSlots(module);
    this._places = new(module, this._functions, this._slots);
    foreach (var global in module.Globals)
      this.Initialize(global);
    foreach (var type in module.Types.OfType<IrClassType>())
      this.FindUnset(type);
    foreach (var function in module.Functions)
      this.Walk(function);

    var every = this.Every.SelectMany(form => form.All).Distinct().ToList();
    do
      this.Settle(every);
    while (this.JoinValues());

    this.FindModes(module);
  }

  private void Settle(List<CppForm> every) {
    for (var changed = true; changed;) {
      changed = this.SettleCalls();
      foreach (var form in every)
        changed |= form.Settle();
      foreach (var ((function, load), container) in this._taken)
        if (HasOtherName(container))
          changed |= this._values[(function, load)]!.MarkContainers(CppUse.Copied);
      // What a call may let go depends on what is written.
      if (!changed)
        changed = this.ShareLent() | this.ShareBound();
    }
  }

  private void FindSlots(IrModule module) {
    var methods = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods)
      .Concat(module.Types.OfType<IrInterfaceType>().SelectMany(type => type.Methods)).ToList();
    foreach (var method in methods) {
      this._open.Add(method.Function);
      foreach (var slot in method.Implements.Append(method.Root))
        if (slot.Function != method.Function)
          this._slots.Add((slot.Function, method.Function));
    }

    foreach (var constructor in module.Types.OfType<IrClassType>().SelectMany(type => type.Constructors)) {
      this._open.Add(constructor.Function);
      this._constructors.Add(constructor.Function);
    }

    this._selves.UnionWith(methods.Where(method => !method.IsStatic).Select(method => method.Function).Concat(this._constructors).Where(this._functions.ContainsKey).Select(name => this._functions[name].Parameters[0]));
    foreach (var (first, second) in this._slots) {
      if (!this._functions.TryGetValue(first, out var slot) || !this._functions.TryGetValue(second, out var function))
        continue;

      Unite(this.ResultOf(slot), this.ResultOf(function));
      for (var index = 0; index < slot.Parameters.Count && index < function.Parameters.Count; ++index)
        Unite(this.Of(first, slot.Parameters[index]), this.Of(second, function.Parameters[index]));
    }
  }

  private static void Unite(CppForm? left, CppForm? right) {
    if (left is not null && right is not null)
      left.Unite(right);
  }

  private void Initialize(IrGlobal global) {
    this._function = "";
    // A static field has a copy of a table (#4807), which nobody else holds.
    if (global.Initializer is IrGlobalRef { Global: var table } && this._tables.Holds(table))
      return;
    if (global.Initializer is { } value)
      this.Give(value, this.Of(global));
    else
      this.Of(global)?.Mark(CppUse.Null);
  }

  /// <summary>A field a constructor does not set in every run holds <c>null</c> after it. The fields of a shape are stored right after it is made.</summary>
  private void FindUnset(IrClassType type) {
    if (type.IsLibrary || type.IsShape)
      return;

    foreach (var field in type.Fields)
      if (type.Constructors.Count == 0 || type.Constructors.Any(constructor => !this.Sets(type, constructor.Function, field)))
        this.MarkUnset(field);
  }

  private void MarkUnset(IrField field) {
    if (CppForm.IsContainer(field.Type) || CppForm.IsText(field.Type))
      this.Of(field)!.Mark(CppUse.Null);
  }

  /// <summary>Whether a constructor stores a field in every run: itself, or through the constructor of its class it calls.</summary>
  private bool Sets(IrClassType type, string constructor, IrField field) {
    var function = this._functions[constructor];
    return function.Body.Statements.Any(statement => statement switch {
      IrFieldStore { Target: IrLocalRef { Local: var target } } store => ReferenceEquals(store.Field, field) && target == function.Parameters[0],
      IrExprStmt { Expression: IrCall call } => call.Function != constructor && type.Constructors.Any(other => other.Function == call.Function) && this.Sets(type, call.Function, field),
      _ => false
    });
  }

  private void Walk(IrFunction function) {
    this._function = function.Name;
    this._captured = CppInPlace.Captured(function.Body);
    this._parameters = [.. function.Parameters];
    this._pending[function.Name] = CppPendingReturns.Of(function);
    foreach (var (load, container) in this._tables.Rows.Taken(function.Name))
      this._taken[(function.Name, load)] = this.Local(container)!;
    foreach (var (value, source) in CppLastUses.Of(function, this._captured, local => this.RowOf(function.Name, local) is not null || this._tables.Holds(function.Name, local)))
      this._last[(function.Name, value)] = source;
    var result = this.ResultOf(function);
    this._result = function.IsAsync || IrSequences.IsIterator(function) ? result?.Element : result;
    // The body of an iterator runs when it is enumerated, on what its parameters held at the call; a parameter a closure captures moves into a cell.
    foreach (var parameter in function.Parameters)
      if (IrSequences.IsIterator(function) || this._captured.Contains(parameter))
        this.Of(function.Name, parameter)?.MarkContainers(CppUse.Copied);

    this.Walk(function.Body);
  }

  private void Walk(IrBlock block) {
    for (var index = 0; index < block.Statements.Count; ++index)
      if (CppSwaps.At(block.Statements, index) is { } swap) {
        this.Exchange(swap);
        index += swap.Length - 1;
      } else
        this.Walk(block.Statements[index]);
  }

  /// <summary>Two places give each other what they hold: neither container has a second name before, while or after they do.</summary>
  private void Exchange(CppSwap swap) {
    foreach (var place in new[] { swap.First, swap.Second }) {
      var form = this.Visit(place);
      // std::swap takes the place itself, not what a move gives of it.
      this._taken.Remove((this._function, place));
      this._last.Remove((this._function, place));
      switch (place) {
        case IrLocalRef { Local: var local }:
          this.Replace(local);
          break;
        case IrGlobalRef { Global: var global }:
          form?.MarkContainers(CppUse.Replaced);
          this._places.Replace(global);
          break;
        case IrFieldLoad load:
          form?.MarkContainers(CppUse.Replaced);
          this._places.Replace(load.Field);
          break;
        case IrArrayLoad or IrCollection:
          form?.MarkContainers(CppUse.Replaced);
          this.Write(IrTree.Operands(place)[0]);
          break;
      }
    }

    if (this.Visit(swap.First) is not { } first || this.Visit(swap.Second) is not { } second)
      return;

    first.FlowInto(second);
    second.FlowInto(first);
  }

  private void Walk(IrStmt statement) {
    switch (statement) {
      case IrDeclare declare:
        this.Declare(declare);
        break;
      case IrAssign assign:
        this.Give(assign.Value, this.Local(assign.Local));
        this.Replace(assign.Local);
        break;
      case IrRefStore store:
        this.Give(store.Value, this.Local(store.Reference));
        break;
      case IrGlobalAssign assign:
        this.Give(assign.Value, this.Of(assign.Global));
        this.Of(assign.Global)?.MarkContainers(CppUse.Replaced);
        this._places.Replace(assign.Global);
        break;
      case IrStore store:
        this.Store(store.Array, this.Visit(store.Array)?.Element, store.Value);
        this.Visit(store.Index);
        break;
      case IrFieldStore store:
        this.Walk(store);
        break;
      case IrReturn { Value: { } value }:
        this.Give(value, this._result, isLast: value is IrLocalRef { Local: var returned } && !this._captured.Contains(returned) && !this._parameters.Contains(returned) && !this._outer.Contains(returned)
          && !this._pending[this._function].Uses(value, returned));
        break;
      case IrYield produced:
        this.Give(produced.Value, this._result);
        break;
      case IrYieldFrom delegated when this._result is { } element:
        this.Visit(delegated.Sequence)?.Element?.Unite(element);
        break;
      case IrForEachCollection loop:
        this.Walk(loop);
        break;
      case IrForEachSequence loop:
        this.Take(this.Visit(loop.Sequence)?.Element, this.Local(loop.Element));
        this.Walk(loop.Body);
        break;
      default:
        // A variable a closure captures has a cell of its own in each run of the loop.
        if (statement is IrFor { PerIteration: var kept })
          foreach (var local in kept)
            this.Local(local)?.MarkContainers(CppUse.Copied);
        foreach (var expression in IrTree.Expressions(statement))
          this.Visit(expression);
        foreach (var block in IrTree.Blocks(statement))
          this.Walk(block);
        break;
    }
  }

  private void Declare(IrDeclare declare) {
    if (declare.Initializer is IrRef { Place: var place })
      this.Bind(place, this.Local(declare.Local), true);
    else if (this.RowOf(this._function, declare.Local) is { } row)
      Unite(this.Visit(row), this.Local(declare.Local));
    // A constant has the numbers of the tables its first value names (#4807), not the tables themselves.
    else if (!this._tables.Holds(this._function, declare.Local) && declare.Initializer is { } initial)
      this.Give(initial, this.Local(declare.Local));
  }

  /// <summary>A value stored into an element of a container.</summary>
  private void Store(IrExpr container, CppForm? element, IrExpr value) {
    this.Give(value, element);
    element?.MarkContainers(CppUse.Replaced);
    this.Write(container);
  }

  private void Walk(IrFieldStore store) {
    this.Visit(store.Target);
    this.Give(store.Value, this.Of(store.Field));
    if (!store.Target.Type.IsObject) {
      // A struct in an array is changed in the array.
      this.WriteThrough(store.Target);
      this.Of(store.Field)?.MarkContainers(CppUse.Replaced | CppUse.Copied);
      this._places.Replace(store.Field);
    } else if (!this.IsMade(store.Target)) {
      this.Of(store.Field)?.MarkContainers(CppUse.Replaced);
      this._places.Replace(store.Field);
    }
  }

  /// <summary>Whether an object is the one the constructor being walked makes; a closure of it may run later.</summary>
  private bool IsMade(IrExpr target)
    => !this._isInClosure && this._constructors.Contains(this._function) && target is IrLocalRef { Local: var local } && local == this._functions[this._function].Parameters[0];

  private void Walk(IrForEachCollection loop) {
    var collection = this.Visit(loop.Collection);
    // The loop goes through the container it began with (#4677): held by value, that would be gone with the first other one.
    if (loop.Collection is IrLocalRef or IrGlobalRef or IrFieldLoad or IrArrayLoad or IrCollection { Op: IrCollectionOp.ListGet }
        && !CppRowReferences.Stays(loop.Collection, new HashSet<IrLocal>([.. CppLookingParameters.Given(loop.Body), .. this._captured]), this._walks.Value.Of(loop.Body.Statements)))
      collection?.Mark(CppUse.Lent | CppUse.Replaced);
    var isMap = loop.Collection.Type.Kind == IrTypeKind.Map;
    if (loop.Element is { } element)
      this.Take(isMap ? collection?.Key : collection?.Element, this.Local(element));
    if (loop.Value is { } value)
      this.Take(collection?.Element, this.Local(value));
    this.Walk(loop.Body);
  }

  private CppForm? Local(IrLocal local) => this.Of(this._function, local);

  /// <summary>A variable is given another container: one a closure captures while a function called with it may still read the old one.</summary>
  private void Replace(IrLocal local) {
    if (!this._captured.Contains(local))
      return;

    this.Local(local)?.MarkContainers(CppUse.Replaced);
    this._places.Replace(this._function, local);
  }

  /// <summary>An element a container keeps is given to a variable as well.</summary>
  private void Take(CppForm? element, CppForm? place) {
    if (element is null || place is null)
      return;

    element.FlowInto(place);
    place.MarkContainers(CppUse.Copied);
  }

  /// <summary>A value enters a place.</summary>
  /// <param name="value">The value.</param>
  /// <param name="place">The form of the place.</param>
  /// <param name="isLast">Whether the place the value is read from is not used afterwards.</param>
  private void Give(IrExpr value, CppForm? place, bool isLast = false) {
    if (this.Visit(value) is not { } form || place is null)
      return;

    form.FlowInto(place);
    if (!isLast && IsPlace(value) && !this._taken.ContainsKey((this._function, value)) && !this._last.ContainsKey((this._function, value)))
      form.MarkContainers(CppUse.Copied);
  }

  /// <summary>Whether a value is read from a place that keeps it.</summary>
  private static bool IsPlace(IrExpr value) => value switch {
    IrLocalRef or IrGlobalRef or IrConstRef or IrRefLoad or IrFieldLoad or IrArrayLoad or IrBind or IrAwait => true,
    IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.MapGet } => true,
    IrConditional choice => IsPlace(choice.WhenTrue) || IsPlace(choice.WhenFalse),
    IrCoalesce choice => IsPlace(choice.Value) || IsPlace(choice.Fallback),
    IrUnwrap unwrap => IsPlace(unwrap.Value),
    IrSome some => IsPlace(some.Value),
    IrUnionOf made => IsPlace(made.Value),
    IrUnionValue part => IsPlace(part.Value),
    IrVariantValue part => IsPlace(part.Value),
    _ => false
  };

  /// <summary>A container is written in place.</summary>
  private void Write(IrExpr container) {
    this.View(container);
    this._writes.Add((this._function, container));
  }

  /// <summary>A view of the storage of a container is taken: what is written into the container is seen in it.</summary>
  private void View(IrExpr container) => this.Visit(container)?.MarkContainers(CppUse.Written);

  /// <summary>The container a place inside a value of its elements lies in is written.</summary>
  private void WriteThrough(IrExpr place) {
    switch (place) {
      case IrArrayLoad load:
        this.Write(load.Array);
        break;
      case IrFieldLoad { Target.Type.IsStruct: true } load:
        this.WriteThrough(load.Target);
        break;
    }
  }

  /// <summary>The form of an expression, with what it does recorded once.</summary>
  private CppForm? Visit(IrExpr expression) {
    var key = (this._function, (object)expression);
    if (!this._values.TryGetValue(key, out var form)) {
      form = this.Find(expression);
      this._values[key] = form;
    }

    return form;
  }

  private CppForm? VisitAll(IrExpr expression) {
    foreach (var operand in IrTree.Operands(expression))
      this.Visit(operand);
    return CppForm.Of(expression.Type);
  }

  private CppForm? Find(IrExpr expression) {
    switch (expression) {
      case IrLocalRef reference:
        return this.Local(reference.Local);
      case IrRefLoad load:
        return this.Local(load.Reference);
      case IrGlobalRef reference:
        return this.Of(reference.Global);
      case IrConstRef reference:
        return this.Of(reference.Constant);
      case IrFieldLoad load:
        this.Visit(load.Target);
        // The message of an exception is no field of a C++ class.
        return load.Field == IrExceptionClass.Message ? CppForm.Of(load.Type) : this.Of(load.Field);
      case IrNull:
        return this.Null(expression);
      case IrIsNull { Value: var tested }:
        this.Visit(tested);
        this.Test(tested);
        return null;
      case IrReferenceEquals { Left: var left, Right: var right }:
        this.Compare(left, right);
        return null;
      case IrStructEquals equality:
        this.VisitAll(equality);
        this.CompareFields(equality.Left.Type, []);
        return null;
      case IrGenericEquals equality:
        this.VisitAll(equality);
        this.CompareFields(equality.Left.Type, []);
        return null;
      case IrConditional choice:
        return this.Choose(choice);
      case IrBind bind:
        this.Give(bind.Value, this.Local(bind.Local));
        this.Replace(bind.Local);
        this.Local(bind.Local)?.MarkContainers(CppUse.Copied);
        return this.Local(bind.Local);
      // Operands held in front of the value that takes them (CppOperandOrder).
      case IrBlockValue block:
        foreach (var declare in block.Body.Statements.OfType<IrDeclare>())
          this.Declare(declare);
        return this.Visit(block.Value);
      case IrArrayLoad load:
        this.Visit(load.Index);
        return this.Visit(load.Array)?.Element;
      case IrStep step:
        this.Visit(step.Target);
        this.WriteThrough(step.Target);
        return null;
      case IrNewArray creation: {
        this.Visit(creation.Length);
        var form = CppForm.Of(creation.Type);
        // Verified IR creates no array of strings without its elements.
        if (CppForm.IsContainer(creation.Type.Element!))
          form!.Element!.Mark(CppUse.Null);
        return form;
      }
      case IrStructNew creation:
        for (var index = 0; index < creation.Arguments.Count; ++index)
          this.GiveField(creation.Arguments[index], creation.Type.StructType!.Fields[index]);
        return null;
      default:
        return this.FindCall(expression);
    }
  }

  private CppForm Null(IrExpr expression) {
    var form = CppForm.Of(expression.Type);
    form?.Mark(CppUse.Null);
    return form!;
  }

  private void GiveField(IrExpr value, IrField field) {
    this.Give(value, this.Of(field));
    // A struct is copied with every assignment, and its fields with it.
    this.Of(field)?.MarkContainers(CppUse.Copied);
  }

  /// <summary>A parameter tested for <c>null</c> is one a caller outside the module may pass it to.</summary>
  private void Test(IrExpr tested) {
    if ((tested is IrRefLoad load ? load.Reference : (tested as IrLocalRef)?.Local) is { } local && this._parameters.Contains(local) && (this._open.Contains(this._function) || this._functions[this._function].IsPublic))
      this.Local(local)?.Mark(CppUse.Null);
  }

  private void Compare(IrExpr left, IrExpr right) {
    var (first, second) = (this.Visit(left), this.Visit(right));
    if (right is IrNull)
      this.Test(left);
    else if (left is IrNull)
      this.Test(right);
    else {
      first?.MarkContainers(CppUse.Identity);
      second?.MarkContainers(CppUse.Identity);
    }
  }

  /// <summary>Two records are equal where their containers are the same ones, those of the records in them too (#4540).</summary>
  private void CompareFields(IrType type, HashSet<IrClassType> seen) {
    if (type.ClassType is { } record && !(record.IsRecord && seen.Add(record)))
      return;

    foreach (var field in type.StructType?.Fields ?? type.ClassType?.AllFields ?? [])
      if (field.Type.IsStruct || field.Type.IsObject)
        this.CompareFields(field.Type, seen);
      else
        this.Of(field)?.MarkContainers(CppUse.Identity);
  }

  private CppForm? Choose(IrConditional choice) {
    this.Visit(choice.Condition);
    var form = CppForm.Of(choice.Type);
    var (tested, present) = Shown(choice.Condition);
    foreach (var (branch, isPresent) in new[] { (choice.WhenTrue, present), (choice.WhenFalse, !present) })
      if (isPresent && tested is not null && IsStable(tested) && CppForm.IsText(branch.Type) && tested.Equals(branch))
        this.Visit(branch);
      else
        this.Give(branch, form);
    return form;
  }

  /// <summary>What a condition tests for <c>null</c>, and whether it is present where the condition holds.</summary>
  private static (IrExpr? Tested, bool WhenTrue) Shown(IrExpr condition) => condition switch {
    IrIsNull test => (test.Value, false),
    IrUnary { Op: IrUnaryOp.LogicalNot, Operand: IrIsNull test } => (test.Value, true),
    _ => (null, false)
  };

  /// <summary>Whether reading an expression twice in a row gives one value.</summary>
  private static bool IsStable(IrExpr value) => value is IrLocalRef or IrGlobalRef or IrRefLoad or IrFieldLoad { Target: IrLocalRef };

  private CppForm? FindCall(IrExpr expression) {
    switch (expression) {
      case IrCall call:
        // A join or a copy has read its parts when it returns.
        if (this._joins.Contains(call.Function))
          this._passing.UnionWith(call.Arguments.SelectMany(CppReadViews.Views));
        return this.Pass(call, call.Function, call.Arguments, 0);
      case IrNew creation:
        this.Pass(creation, creation.Constructor.Function, creation.Arguments, 1);
        return null;
      case IrMethodCall call:
        if (call.Target is not null)
          this.Visit(call.Target);
        return this.Pass(call, call.Method.Function, call.Arguments, call.Target is null ? 0 : 1);
      case IrForeignCall call:
        this.VisitAll(call);
        for (var index = 0; index < call.Arguments.Count; ++index)
          if (call.Arguments[index] is { Type.IsArray: true } array) {
            if (this._foreign[call.Function].Parameters[index].Marshal.Direction == IrMarshalDirection.In)
              this.View(array);
            else
              this.Write(array);
          }

        return CppForm.Of(call.Type);
      case IrInvoke invoke: {
        this._called = CppInPlace.Of(invoke);
        var callee = this.Visit(invoke.Callee);
        for (var index = 0; index < invoke.Arguments.Count; ++index)
          this.Give(invoke.Arguments[index], callee?.Part(index + 1));
        return callee?.Element;
      }
      case IrLambda lambda:
        return this.Enter(lambda, ReferenceEquals(lambda, this._called));
      case IrFunctionRef reference:
        return this.Refer(reference.Type, reference.Function, 0);
      case IrBoundMethod bound:
        if (bound.Receiver is not null)
          this.Visit(bound.Receiver);
        return this.Refer(bound.Type, bound.Method.Function, bound.Receiver is null ? 0 : 1);
      case IrSome some: {
        var form = CppForm.Of(some.Type);
        this.Give(some.Value, form?.Element);
        return form;
      }
      case IrUnwrap unwrap:
        return this.Visit(unwrap.Value)?.Element;
      case IrCoalesce choice: {
        var form = CppForm.Of(choice.Type);
        this.Give(choice.Fallback, form);
        if (this.Visit(choice.Value)?.Element is { } held && form is not null)
          held.FlowInto(choice.Type.IsOptional ? form.Element! : form);
        return form;
      }
      case IrUnionOf made: {
        var form = CppForm.Of(made.Type);
        this.Give(made.Value, form?.Part(made.Member));
        return form;
      }
      case IrUnionValue part:
        return this.Visit(part.Value)?.Part(part.Member);
      case IrVariantOf { Value: { } held } made:
        this.Give(held, this.Payload(made.Tag));
        return null;
      case IrVariantValue part:
        this.Visit(part.Value);
        return this.Payload(part.Tag);
      case IrAwait awaited:
        return this.Visit(awaited.Operand)?.Element;
      case IrAsync { Op: IrAsyncOp.WhenAll } all: {
        var form = CppForm.Of(all.Type);
        foreach (var argument in all.Arguments)
          Unite(form?.Element?.Element, this.Visit(argument)?.Element);
        return form;
      }
      case IrAsync made: {
        var form = CppForm.Of(made.Type);
        foreach (var argument in made.Arguments)
          this.Give(argument, form?.Element);
        return form;
      }
      case IrArraySequence sequence: {
        var form = CppForm.Of(sequence.Type);
        var array = this.Visit(sequence.Array);
        Unite(form?.Element, array?.Element);
        // The array is read when the sequence is enumerated.
        array?.Mark(CppUse.Copied);
        return form;
      }
      case IrIntrinsic intrinsic:
        return this.Apply(intrinsic);
      case IrCollection operation:
        return this.Apply(operation);
      default:
        return this.VisitAll(expression);
    }
  }

  private CppForm? Pass(IrExpr call, string called, IReadOnlyList<IrExpr> arguments, int first) {
    if (!this._functions.TryGetValue(called, out var function)) {
      foreach (var argument in arguments)
        this.Visit(argument);
      return CppForm.Of(call.Type);
    }

    for (var index = 0; index < arguments.Count; ++index) {
      var (argument, parameter) = (arguments[index], function.Parameters[index + first]);
      if (parameter.IsReference) {
        this.PassReference(argument, function, index + first);
        continue;
      }

      var form = this.Visit(argument);
      if (form is null && !IsCopiedWhereReplaced(parameter.Type))
        continue;

      this._passed.Add((this._function, argument, called, index + first));
      if (form is null)
        continue;

      this.Lend(form, arguments, index, function, index + first);
      var isLent = this.IsLent(argument);
      if (isLent)
        form.MarkContainers(CppUse.Lent);
      // C++ passes a variable by reference; a parameter given another value is a variable of its own, a copy of what is passed.
      if (IsPlace(argument) && (this.IsReassigned(function, parameter) || (argument is not (IrLocalRef or IrRefLoad) && !isLent)))
        form.MarkContainers(CppUse.Copied);
    }

    return this.Receive(call, function);
  }

  /// <summary>Whether C++ passes the place itself, which may be given another container during the call.</summary>
  private bool IsLent(IrExpr argument) => argument is IrFieldLoad or IrGlobalRef or IrArrayLoad or IrCollection { Op: IrCollectionOp.ListGet }
    || (argument is IrLocalRef { Local: var local } && this._captured.Contains(local));

  /// <summary>A function used as a value: <c>std::function</c> passes a container by value.</summary>
  private CppForm? Refer(IrType type, string function, int first) {
    var form = CppForm.Of(type);
    if (form is null)
      return null;

    var target = this._functions[function];
    Unite(form.Element, this.ResultOf(target));
    for (var index = first; index < target.Parameters.Count; ++index) {
      Unite(form.Part(index - first + 1), this.Of(function, target.Parameters[index]));
      form.Part(index - first + 1)?.MarkContainers(CppUse.Copied);
    }

    return form;
  }

  private CppForm? Enter(IrLambda lambda, bool isInPlace) {
    var form = CppForm.Of(lambda.Type);
    for (var index = 0; index < lambda.Parameters.Count; ++index)
      Unite(form?.Part(index + 1), this.Local(lambda.Parameters[index]));

    var (result, parameters, outer, isInClosure) = (this._result, this._parameters, this._outer, this._isInClosure);
    this._result = form?.Element;
    if (isInPlace)
      this._outer = [.. lambda.Captures];
    else
      (this._parameters, this._isInClosure) = ([.. lambda.Parameters], true);
    this.Walk(lambda.Body);
    (this._result, this._parameters, this._outer, this._isInClosure) = (result, parameters, outer, isInClosure);
    return form;
  }

  private CppForm? Apply(IrIntrinsic intrinsic) {
    var form = CppForm.Of(intrinsic.Type);
    var arguments = intrinsic.Arguments;
    // Nobody sees what is written into the container after a view that ends with the operation reading it.
    this._passing.UnionWith(CppReadViews.Read(intrinsic));
    foreach (var argument in arguments)
      this.Visit(argument);

    switch (intrinsic.Op) {
      case IrIntrinsicOp.ArrayOf:
        foreach (var argument in arguments)
          this.Give(argument, form!.Element);
        break;
      case IrIntrinsicOp.ArrayCopy:
        this.Write(arguments[2]);
        break;
      case IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear:
        this.Write(arguments[0]);
        break;
      case IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig:
        this.Write(arguments[0]);
        break;
      case IrIntrinsicOp.ViewOf when !CppReadViews.IsReadOnly(intrinsic.Type):
        this.Write(arguments[0]);
        this.Hold(intrinsic);
        break;
      case IrIntrinsicOp.ViewOf when this._passing.Contains(intrinsic):
        break;
      case IrIntrinsicOp.ViewOf or IrIntrinsicOp.Pin:
        this.View(arguments[0]);
        this.Hold(intrinsic);
        break;
      case IrIntrinsicOp.AddressOf:
        this.WriteThrough(arguments[0]);
        break;
    }

    return form;
  }

  /// <summary>A memory shares the array it is made of; a constant table is there for good.</summary>
  private void Hold(IrIntrinsic made) {
    if (made.Type.IsMemory && !this._tables.Holds(this._function, made.Arguments[0]))
      this.Visit(made.Arguments[0])?.MarkContainers(CppUse.Identity);
  }

  private CppForm? Apply(IrCollection operation) {
    var arguments = operation.Arguments;
    var form = CppForm.Of(operation.Type);
    var collection = arguments.Count > 0 ? this.Visit(arguments[0]) : null;
    foreach (var argument in arguments)
      this.Visit(argument);

    if (IrCollections.Mutates(operation.Op)) {
      this.Write(arguments[0]);
      collection!.Element?.MarkContainers(CppUse.Replaced);
    }

    switch (operation.Op) {
      case IrCollectionOp.ListOf:
        foreach (var argument in arguments)
          this.Give(argument, form!.Element);
        return form;
      case IrCollectionOp.ListFromArray or IrCollectionOp.ListCopyToArray:
        Unite(form!.Element, collection!.Element);
        form.Element?.MarkContainers(CppUse.Copied);
        return form;
      case IrCollectionOp.ListGet:
        // A view of a table (#4536) has no form, nor have the numbers in it.
        return collection?.Element;
      case IrCollectionOp.MapGet:
        this.Give(arguments[1], collection!.Key);
        return collection.Element;
      case IrCollectionOp.ListContains or IrCollectionOp.ListIncludesSameValueZero or IrCollectionOp.ListIndexOfEquals or IrCollectionOp.ListIndexOfStrict:
        // A table that is a view (#4536) has no form.
        this.Give(arguments[1], collection?.Element);
        collection?.Element?.MarkContainers(CppUse.Identity);
        this.CompareFields(arguments[0].Type.Element!, []);
        return form;
      case IrCollectionOp.ListSet or IrCollectionOp.ListInsert:
        this.Give(arguments[2], collection!.Element);
        return form;
      case IrCollectionOp.ListAdd or IrCollectionOp.SetAdd or IrCollectionOp.SetContains or IrCollectionOp.SetRemove:
        this.Give(arguments[1], collection!.Element);
        return form;
      case IrCollectionOp.MapPut or IrCollectionOp.MapAdd or IrCollectionOp.MapTryAdd:
        this.Give(arguments[2], collection!.Element);
        break;
    }

    if (operation.Op is >= IrCollectionOp.MapTryGet and <= IrCollectionOp.MapRemove)
      this.Give(arguments[1], collection!.Key);

    return form;
  }

  // --- how parameters are passed ---------------------------------------------------------------

  /// <summary>
  /// Whether a call may let go what it is made on (#3297): the object of a method or the function value, whose
  /// place, or what holds it, is given another value while the call runs.
  /// </summary>
  /// <param name="function">The function that calls.</param>
  /// <param name="callee">What the call is made on.</param>
  /// <param name="called">The method called; <c>null</c> for a function value.</param>
  public bool MayBeLetGo(string function, IrExpr callee, string? called) => this.MayBeReplaced(function, callee, called);

  /// <summary>Whether a call may give the place an argument is read from, or what holds that place, another value.</summary>
  private bool MayBeReplaced(string function, IrExpr argument, string? called)
    => this._places.MayBeReplaced(function, argument, called, container => this.Of(function, container) is not { IsWritten: false, IsChanged: false });

  /// <summary>A container a call may let go with the object that holds it is shared with the parameter.</summary>
  /// <returns>Whether that was not known.</returns>
  private bool ShareLent() {
    var changed = false;
    foreach (var (function, argument, called, parameter) in this._passed)
      if (CppForm.IsContainer(argument.Type) && this.MayBeReplaced(function, argument, called)) {
        var form = this.Of(function, argument)!;
        changed |= form.Mark(CppUse.Lent | CppUse.Replaced);
        if (this.LoanOf(function, argument, called, parameter) is { } loan && !ReferenceEquals(loan.Argument.Whole, loan.Parameter.Whole)) {
          form.Unite(loan.Parameter);
          changed = true;
        }
      }

    return changed;
  }

  /// <summary>
  /// A container C++ holds by value is passed by reference, one the function writes through where it writes
  /// it or passes it on to one that does; a parameter given another value is a variable of its own, and so is
  /// a string or an integer of any size (#3350) whose place may be given another one during a call.
  /// </summary>
  private void FindModes(IrModule module) {
    foreach (var function in module.Functions)
      this._modes[function.Name] = [.. function.Parameters.Select(parameter => {
        if (parameter.IsReference)
          return parameter.Mode == IrLocalMode.In ? ParamMode.ConstRef : ParamMode.MutRef;

        return (IsCopiedWhereReplaced(parameter.Type) || CppForm.IsContainer(parameter.Type)) && !this.IsReassigned(function, parameter) ? ParamMode.ConstRef : ParamMode.Value;
      })];

    foreach (var (function, argument, called, parameter) in this._passed)
      if (this._modes[called][parameter] == ParamMode.ConstRef && this.IsCopiedWhereReplaced(this._functions[called], parameter) && this.MayBeReplaced(function, argument, called))
        this._modes[called][parameter] = ParamMode.Value;

    foreach (var (function, container) in this._writes)
      this.PassForWriting(function, container);

    for (var changed = true; changed;) {
      changed = false;
      foreach (var (function, argument, called, parameter) in this._passed)
        if (this._modes[called][parameter] == ParamMode.MutRef)
          changed |= this.PassForWriting(function, argument);
      foreach (var (function, place, called, parameter) in this._bound)
        if (this._modes[called][parameter] == ParamMode.MutRef)
          changed |= this.PassForWriting(function, place);

      foreach (var (first, second) in this._slots)
        if (this._modes.TryGetValue(first, out var slot) && this._modes.TryGetValue(second, out var method))
          for (var index = 0; index < slot.Length && index < method.Length; ++index) {
            var mode = Common(slot[index], method[index]);
            changed |= mode != slot[index] || mode != method[index];
            slot[index] = method[index] = mode;
          }
    }
  }

  /// <summary>Whether C++ holds values of a type by themselves, and a copy costs more than a reference: a parameter is a copy only where its place may be replaced.</summary>
  private static bool IsCopiedWhereReplaced(IrType type) => CppForm.IsText(type) || type.IsBigInt || type.IsObject || type.IsMemory || type.IsVariant || type.Kind == IrTypeKind.Function;

  /// <summary>Whether a parameter is a copy where its place may be replaced: a container is where its pointer is passed (#3578).</summary>
  private bool IsCopiedWhereReplaced(IrFunction function, int parameter)
    => IsCopiedWhereReplaced(function.Parameters[parameter].Type) || this.Of(function.Name, function.Parameters[parameter]) is { IsShared: true };

  private static ParamMode Common(ParamMode left, ParamMode right)
    => left == ParamMode.Value || right == ParamMode.Value ? ParamMode.Value : (ParamMode)Math.Max((int)left, (int)right);

  /// <summary>The parameter a container written in place is, or lies in, is passed by a reference that writes.</summary>
  private bool PassForWriting(string function, IrExpr container) {
    while (true) {
      // What a shared pointer points to is not part of the parameter.
      if (this.Of(function, container) is { IsShared: true })
        return false;

      switch (container) {
        case IrArrayLoad load:
          container = load.Array;
          continue;
        case IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.MapGet } load:
          container = load.Arguments[0];
          continue;
        case IrFieldLoad { Target.Type.IsStruct: true } load:
          container = load.Target;
          continue;
        case IrLocalRef { Local: var name } when this.RowOf(function, name) is { } row:
          container = row;
          continue;
        case IrLocalRef or IrRefLoad when this._functions.TryGetValue(function, out var owner): {
          var local = container is IrRefLoad through ? through.Reference : ((IrLocalRef)container).Local;
          var index = owner.Parameters.TakeWhile(parameter => parameter != local).Count();
          if (index == owner.Parameters.Count || this._modes[function][index] != ParamMode.ConstRef)
            return false;

          this._modes[function][index] = ParamMode.MutRef;
          return true;
        }
        default:
          return false;
      }
    }
  }

  /// <summary>Whether a parameter is given another value, in its function or, as C++ passes them alike, in any method of its slot (#4109).</summary>
  private bool IsReassigned(IrFunction function, IrLocal parameter) {
    if (this._reassigned.TryGetValue((function.Name, parameter), out var isReassigned))
      return isReassigned;

    var index = function.Parameters.TakeWhile(other => other != parameter).Count();
    var alike = this.Slot(function.Name).Where(this._functions.ContainsKey).Select(name => this._functions[name]).Select(method => (Function: method, Parameter: method.Parameters[index])).ToList();
    isReassigned = alike.Any(method => this.IsAssigned(method.Function, method.Parameter));
    foreach (var method in alike)
      this._reassigned[(method.Function.Name, method.Parameter)] = isReassigned;
    return isReassigned;
  }

  /// <summary>A function and every method that shares a slot with it, by way of others too.</summary>
  private HashSet<string> Slot(string function) {
    HashSet<string> found = [function];
    while (this._slots.Any(slot => found.Contains(slot.First) != found.Contains(slot.Second) && found.Add(found.Contains(slot.First) ? slot.Second : slot.First))) { }
    return found;
  }

  private bool IsAssigned(IrFunction function, IrLocal parameter) => Statements(function.Body).Any(statement => (statement is IrAssign assign && assign.Local == parameter)
    || IrTree.Expressions(statement).SelectMany(IrTree.Nodes).Any(node => node is IrBind bind && bind.Local == parameter)) || this.IsPassedForWriting(function, parameter);

  private static IEnumerable<IrStmt> Statements(IrBlock block) => block.Statements.SelectMany(statement
    => IrTree.Blocks(statement).SelectMany(Statements).Prepend(statement));

}
