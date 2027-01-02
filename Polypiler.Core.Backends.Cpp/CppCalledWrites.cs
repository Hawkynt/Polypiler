using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>What code writes that an array may be kept in, or what an array is read from: variables, globals, fields and the elements of arrays, lists and maps.</summary>
internal sealed class CppWritten {

  public HashSet<IrLocal> Locals { get; } = [];
  public HashSet<IrGlobal> Globals { get; } = [];
  public HashSet<IrField> Fields { get; } = [];

  /// <summary>The types of the arrays, and of what they are part of, given to an element of an array.</summary>
  public HashSet<IrType> Elements { get; } = [];

  /// <summary>The types of the lists and maps an element is taken from or replaced in.</summary>
  public HashSet<IrType> Containers { get; } = [];

  /// <summary>The types of the lists an element is added to, which moves the others and replaces none.</summary>
  public HashSet<IrType> Grown { get; } = [];

  /// <summary>Adds what other code writes, its variables aside, which are its own.</summary>
  /// <param name="other">What the other code writes.</param>
  public void Add(CppWritten other) {
    this.Globals.UnionWith(other.Globals);
    this.Fields.UnionWith(other.Fields);
    this.Elements.UnionWith(other.Elements);
    this.Containers.UnionWith(other.Containers);
    this.Grown.UnionWith(other.Grown);
  }

  /// <summary>Whether something other than a variable is in both.</summary>
  /// <param name="other">The places read.</param>
  public bool Overlaps(CppWritten other) => this.Globals.Overlaps(other.Globals) || this.Fields.Overlaps(other.Fields)
    || this.Elements.Overlaps(other.Elements) || this.Containers.Overlaps(other.Containers);

}

/// <summary>
/// What statements write, with everything the functions they may call write (#3884): a virtual call runs any override
/// of its slot, a call through an interface any implementation, a function value any function, method or lambda the
/// module makes one of, and the steps of a sequence or of an asynchronous function any function of the module.
/// </summary>
internal sealed class CppCalledWrites {

  /// <summary>A function that may run. One that runs on an object that is being made replaces nothing in what was there before.</summary>
  /// <param name="Function">The name; empty for a function value, <see langword="null"/> for any function.</param>
  /// <param name="IsOnNew">Whether its first parameter is an object that is being made.</param>
  /// <param name="Reason">Why any function may run, where none is named.</param>
  private readonly record struct Run(string? Function, bool IsOnNew, Reason Reason = Reason.Unknown);

  /// <summary>Why a statement may run any function.</summary>
  private enum Reason {

    /// <summary>It waits, or nothing more is known.</summary>
    Unknown,

    /// <summary>It gives an element to whoever goes through the sequence.</summary>
    Consumer,

    /// <summary>It goes through a sequence, whose steps run.</summary>
    Steps

  }

  private static readonly Run _value = new("", false);
  private static readonly Run _any = new(null, false);
  private static readonly Run _consumer = new(null, false, Reason.Consumer);
  private static readonly Run _steps = new(null, false, Reason.Steps);

  private readonly Dictionary<string, IrFunction> _functions;
  private readonly List<IrClassType> _classes;
  private readonly List<IrMethod> _methods;
  private readonly Dictionary<Run, (CppWritten Written, List<Run> Calls)> _direct = [];
  private readonly Dictionary<Run, CppWritten> _all = [];

  public CppCalledWrites(IrModule module) {
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    this._classes = [.. module.Types.OfType<IrClassType>()];
    this._methods = [.. this._classes.SelectMany(type => type.Methods)];
  }

  /// <summary>What statements write, in blocks, in lambdas and in the functions they may call.</summary>
  /// <param name="statements">The statements.</param>
  public CppWritten Of(IReadOnlyList<IrStmt> statements) {
    var (written, calls) = this.Direct(statements, null);
    foreach (var call in calls)
      written.Add(this.All(call));
    return written;
  }

  /// <summary>The functions statements may run, or <see langword="null"/> where a function value or a sequence may run any.</summary>
  /// <param name="statements">The statements.</param>
  public IReadOnlySet<string>? Reached(IReadOnlyList<IrStmt> statements) {
    var open = new Queue<Run>(this.Direct(statements, null).Calls);
    var seen = new HashSet<Run>(open);
    while (open.TryDequeue(out var next)) {
      if (string.IsNullOrEmpty(next.Function))
        return null;

      foreach (var call in this.Direct(next).Calls.Where(seen.Add))
        open.Enqueue(call);
    }

    return seen.Select(run => run.Function!).ToHashSet(StringComparer.Ordinal);
  }

  /// <summary>The functions statements may run, and whether they may run the closures of the module (#4932): what a function value runs is no reason to take all functions.
  /// C++ computes a sequence at once: who goes through it runs behind the statements, and its steps are those of the iterators and of function values.</summary>
  /// <param name="statements">The statements.</param>
  public (IReadOnlySet<string> Functions, bool Closures) Runs(IReadOnlyList<IrStmt> statements) {
    var open = new Queue<Run>(this.Direct(statements, null).Calls);
    var seen = new HashSet<Run>(open);
    while (open.TryDequeue(out var next))
      foreach (var call in (next.Reason switch {
        Reason.Consumer => [],
        Reason.Steps => this._functions.Values.Where(IrSequences.IsIterator).Select(function => new Run(function.Name, false)).Append(_value),
        _ => this.Direct(next).Calls
      }).Where(seen.Add))
        open.Enqueue(call);

    return (seen.Select(run => run.Function).OfType<string>().ToHashSet(StringComparer.Ordinal), seen.Contains(_value));
  }

  /// <summary>
  /// Whether a function may run again before it returns (#4352). A function value runs one of those the module makes, so
  /// that a call of one is no reason by itself; the steps of a sequence or of an asynchronous function run any function.
  /// </summary>
  /// <param name="function">The function.</param>
  public bool MayRunAgain(IrFunction function) {
    var open = new Queue<Run>(this.Direct(function.Body.Statements, null).Calls);
    var seen = new HashSet<Run>(open);
    while (open.TryDequeue(out var next)) {
      // A lambda has a frame of its own and no name: one that is called as a value may be the one that calls.
      if (next.Function is null || next.Function == function.Name || (next == _value && CppInPlace.Closures(function.Body).Any()))
        return true;

      foreach (var call in this.Direct(next).Calls.Where(seen.Add))
        open.Enqueue(call);
    }

    return false;
  }

  /// <summary>The functions a call of a method may run.</summary>
  /// <param name="call">The call.</param>
  public IEnumerable<string> Selected(IrMethodCall call) => this.Selected(call.Method, call.Kind);

  /// <summary>The arguments of a call, each with the parameters it may be given to.</summary>
  /// <param name="node">The call of a function, a method or a constructor; any other node has none.</param>
  public IEnumerable<(IrExpr Value, List<(string Function, int Index)> To)> Arguments(IrExpr node) => node switch {
    IrCall call => call.Arguments.Select((value, index) => (value, new List<(string, int)> { (call.Function, index) })),
    IrNew creation => creation.Arguments.Select((value, index) => (value, new List<(string, int)> { (creation.Constructor.Function, index + 1) })),
    IrMethodCall call when this.Selected(call).Append(call.Method.Function).Distinct().ToList() is var run
      => call.Arguments.Select((value, index) => (value, run.Select(name => (name, index + (call.Target is null ? 0 : 1))).ToList())),
    _ => []
  };

  private IEnumerable<string> Selected(IrMethod method, IrMethodCallKind kind) => kind switch {
    IrMethodCallKind.Virtual => this.Overrides(method),
    IrMethodCallKind.Interface => this._classes.Select(type => type.Implementation(method)).OfType<IrMethod>().Distinct().SelectMany(this.Overrides).Distinct(),
    _ => [method.Function]
  };

  /// <summary>A method and what overrides it.</summary>
  private IEnumerable<string> Overrides(IrMethod method) => this._methods.Where(other => ReferenceEquals(other.Root, method.Root)).Select(other => other.Function);

  private CppWritten All(Run first) {
    if (this._all.TryGetValue(first, out var written))
      return written;

    written = this._all[first] = new();
    var seen = new HashSet<Run> { first };
    var open = new Queue<Run>(seen);
    while (open.TryDequeue(out var next)) {
      var (own, calls) = this.Direct(next);
      written.Add(own);
      foreach (var call in calls.Where(seen.Add))
        open.Enqueue(call);
    }

    return written;
  }

  private (CppWritten Written, List<Run> Calls) Direct(Run run) => this._direct.TryGetValue(run, out var known) ? known : this._direct[run] = run switch {
    { Function: null } => (new(), [.. this._functions.Keys.Select(name => new Run(name, false)), _value]),
    { Function: "" } => this.Values(),
    // A constructor of the library is none of the module.
    _ => this._functions.TryGetValue(run.Function, out var function) ? this.Direct(function.Body.Statements, run.IsOnNew ? function.Parameters[0] : null) : (new(), [])
  };

  /// <summary>What a function value runs: whatever the module makes one of, and what it offers a caller who gives it one.</summary>
  private (CppWritten Written, List<Run> Calls) Values() {
    var nodes = this._functions.Values.SelectMany(function => IrTree.Nodes(function.Body)).ToList();
    var (written, calls) = this.Direct([.. this._functions.Values.SelectMany(function => CppInPlace.Closures(function.Body)).Select(lambda => lambda.Body)], null);
    calls.AddRange(nodes.OfType<IrFunctionRef>().Select(reference => new Run(reference.Function, false)));
    calls.AddRange(nodes.OfType<IrBoundMethod>().SelectMany(bound => this.Selected(bound.Method, bound.Kind)).Select(name => new Run(name, false)));
    var offered = this._functions.Values.Where(function => function.IsPublic).ToList();
    if (offered.Any(function => function.Parameters.Any(parameter => IsFunction(parameter.Type))))
      calls.AddRange(offered.Select(function => new Run(function.Name, false)));
    return (written, calls);
  }

  private static bool IsFunction(IrType type) => type.IsFunction || type.Underlying is { IsFunction: true };

  /// <summary>What statements write themselves and what they call.</summary>
  /// <param name="statements">The statements.</param>
  /// <param name="made">The variable of an object that is being made, whose own fields are left out.</param>
  private (CppWritten Written, List<Run> Calls) Direct(IReadOnlyList<IrStmt> statements, IrLocal? made) {
    var (written, calls, body) = (new CppWritten(), new List<Run>(), new IrBlock(statements));
    // A store into a field of an object leaves the variable that names the object as it is.
    var given = CppLookingParameters.Given(body).ToHashSet();
    written.Locals.UnionWith(IrBodies.Writes(body).Keys.Where(local => !local.Type.IsObject || given.Contains(local)));
    foreach (var statement in CppInPlace.Statements(body).Concat(CppInPlace.Closures(body).SelectMany(lambda => CppInPlace.Statements(lambda.Body))))
      switch (statement) {
        case IrAssign { Local: var local }:
          written.Locals.Add(local);
          break;
        case IrRefStore { Reference: var reference }:
          written.Locals.Add(reference);
          break;
        case IrGlobalAssign { Global: var global }:
          written.Globals.Add(global);
          break;
        case IrFieldStore { Field: var field, Target: var target } when !Is(target, made):
          written.Fields.Add(field);
          break;
        case IrStore { Value.Type: var type }:
          written.Elements.Add(type);
          break;
        case IrUsing scope:
          calls.AddRange(this.Selected(scope.DisposeCall).Select(name => new Run(name, false)));
          break;
        case IrYield:
          calls.Add(_consumer);
          break;
        case IrForEachSequence or IrYieldFrom:
          calls.Add(_steps);
          break;
      }

    foreach (var node in statements.SelectMany(IrTree.Nodes))
      switch (node) {
        case IrRef { Place: IrFieldLoad { Field: var field } }:
          written.Fields.Add(field);
          break;
        case IrRef { Place: IrGlobalRef { Global: var global } }:
          written.Globals.Add(global);
          break;
        case IrRef { Place: IrArrayLoad { Type: var type } }:
          written.Elements.Add(type);
          break;
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy or IrIntrinsicOp.ViewCopy or IrIntrinsicOp.ViewTryCopy or IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.ViewFill } fill
          when CppForm.IsContainer(fill.Arguments[0].Type.Element!):
          written.Elements.Add(fill.Arguments[0].Type.Element!);
          break;
        case IrNew created:
          calls.Add(new(created.Constructor.Function, true));
          break;
        case IrCall call:
          calls.Add(new(call.Function, call.Arguments is [var first, ..] && Is(first, made)));
          break;
        case IrMethodCall call:
          calls.AddRange(this.Selected(call).Select(name => new Run(name, Is(call.Target, made))));
          break;
        case IrSequence or IrCursor:
          calls.Add(_steps);
          break;
        case IrAwait or IrAsync:
          calls.Add(_any);
          break;
        case IrInvoke when CppInPlace.Of(node) is null:
          calls.Add(_value);
          break;
        case IrCollection { Op: IrCollectionOp.ListAdd, Arguments: [var list, ..] }:
          written.Grown.Add(list.Type);
          break;
        case IrCollection { Op: var op, Arguments: [var container, ..] }
          when op is not (IrCollectionOp.ListGet or IrCollectionOp.ListCount or IrCollectionOp.MapGet or IrCollectionOp.MapCount or IrCollectionOp.MapContainsKey):
          written.Containers.Add(container.Type);
          break;
      }

    return (written, calls);
  }

  private static bool Is(IrExpr? value, IrLocal? made) => made is not null && value is IrLocalRef { Local: var local } && local == made;

}
