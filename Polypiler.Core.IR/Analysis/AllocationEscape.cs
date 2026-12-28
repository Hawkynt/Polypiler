using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// Which functions of a module are regions (#3815): calls whose allocations - the function's own and
/// those of everything it calls - all die when the call returns, so a target that keeps objects and
/// lists in pools may release everything allocated after the call began once it returns.
/// <para>
/// An allocation made during a call escapes it when a reference that reaches it is returned, stored
/// into a field, an element or a list of an object older than the call or into a global, captured,
/// or passed where its fate is unknown. The analysis is whole-module and conservative: a value is
/// <em>young</em> - allocated during the current call - only when that is proven (an allocation, a
/// local assigned nothing else, a call whose every result is young, or a field of a young object
/// that every store anywhere fills with a young value); any store of a reference, and any growth of
/// a list, into what is not young is an escape. Where the analysis cannot prove the absence of an
/// escape, the function is no region.
/// </para>
/// </summary>
public sealed class AllocationEscape {

  /// <summary>Where a function may let an allocation reach: nowhere, objects reachable from some of its parameters, or anywhere.</summary>
  private sealed class Sinks {

    public HashSet<int> Parameters { get; } = [];

    public string? Global { get; set; }

    public bool Allocates { get; set; }

    public bool Merge(Sinks other) {
      var changed = false;
      if (this.Global is null && other.Global is not null) {
        this.Global = other.Global;
        changed = true;
      }

      if (!this.Allocates && other.Allocates) {
        this.Allocates = true;
        changed = true;
      }

      foreach (var parameter in other.Parameters)
        changed |= this.Parameters.Add(parameter);
      return changed;
    }

  }

  private readonly Dictionary<string, IrFunction> _functions;

  private readonly IReadOnlyList<IrClassType> _classes;

  /// <summary>The fields every store anywhere fills with a young value.</summary>
  private readonly HashSet<IrField> _owned = new(ReferenceEqualityComparer.Instance);

  /// <summary>The functions whose every result is young.</summary>
  private readonly HashSet<string> _returnsYoung = new(StringComparer.Ordinal);

  /// <summary>The young locals of each function.</summary>
  private readonly Dictionary<string, HashSet<IrLocal>> _young = new(StringComparer.Ordinal);

  private readonly Dictionary<string, Sinks> _sinks = new(StringComparer.Ordinal);

  private AllocationEscape(IrModule module) {
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    this._classes = [.. module.Types.OfType<IrClassType>()];
  }

  /// <summary>Analyses a module.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The regions of the module and the reasons of the functions that are none.</returns>
  public static AllocationEscape Of(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var analysis = new AllocationEscape(module);
    analysis.Ages(module);
    analysis.Escapes(module);
    return analysis;
  }

  /// <summary>
  /// Whether a function is a region: it allocates, directly or through a call, returns no reference
  /// (an async function returns a task, which is one), and nothing allocated during a call of it
  /// outlives the call.
  /// </summary>
  /// <param name="function">The name of a function of the module.</param>
  /// <returns><see langword="true"/> for a region.</returns>
  public bool IsRegion(string function) => this.Reason(function) is null;

  /// <summary>Why a function is no region: the first escape found, or what else rules it out; <see langword="null"/> for a region.</summary>
  /// <param name="function">The name of a function of the module.</param>
  /// <returns>The reason, or <see langword="null"/>.</returns>
  public string? Reason(string function) {
    if (!this._functions.TryGetValue(function, out var declared))
      return "not a function of the module";
    var sinks = this._sinks[function];
    if (sinks.Global is { } global)
      return global;
    if (sinks.Parameters.Count > 0)
      return $"stores into an object reachable from parameter '{declared.Parameters[sinks.Parameters.Min()].Name}', which is older than the call";
    // An async function returns its task, which carries a reference, so it is never a region.
    if (Carries(declared.ReturnType))
      return "returns a reference";
    return sinks.Allocates ? null : "allocates nothing";
  }

  /// <summary>Whether a value of a type may reach an object, a list, an array or anything else a target keeps by reference.</summary>
  /// <param name="type">The type.</param>
  /// <returns><see langword="false"/> for nothing, a truth value, a number, a string and an enum.</returns>
  public static bool Carries(IrType type) {
    ArgumentNullException.ThrowIfNull(type);
    return !(type.Kind is IrTypeKind.Void or IrTypeKind.Bool || type.IsNumeric || type.IsString || type.IsEnum);
  }

  #region ages

  /// <summary>Every statement of a block, those of the blocks inside it included, in order.</summary>
  private static IEnumerable<IrStmt> Statements(IrBlock block) {
    foreach (var statement in block.Statements) {
      yield return statement;
      foreach (var inner in IrTree.Blocks(statement).Where(inner => !ReferenceEquals(inner, statement)))
        foreach (var nested in Statements(inner))
          yield return nested;
    }
  }

  /// <summary>Every expression node of a function's body.</summary>
  private static IEnumerable<IrExpr> Nodes(IrFunction function) => function.Body.Statements.SelectMany(IrTree.Nodes);

  /// <summary>Every statement of a function, then those an expression of it runs: the body of a block value or a lambda, which <see cref="IrTree.Blocks"/> leaves out.</summary>
  private static IEnumerable<IrStmt> Statements(IrFunction function)
    => Statements(function.Body).Concat(Nodes(function).SelectMany(node => node switch {
      IrBlockValue value => Statements(value.Body),
      IrLambda lambda => Statements(lambda.Body),
      _ => []
    }));

  /// <summary>Every value a function gives one of its locals after its declaration, by a statement or inside an expression.</summary>
  private static IEnumerable<(IrLocal Local, IrExpr Value)> Assignments(IrFunction function)
    => Statements(function).OfType<IrAssign>().Select(assign => (assign.Local, assign.Value))
      .Concat(Nodes(function).OfType<IrBind>().Select(bind => (bind.Local, bind.Value)));

  /// <summary>
  /// The greatest fixpoint of the young locals, the owned fields and the functions that return young
  /// values: everything starts young and owned and loses it at the first assignment, store or return
  /// of a value that is not.
  /// </summary>
  private void Ages(IrModule module) {
    foreach (var function in module.Functions) {
      var assignedOtherwise = new HashSet<IrLocal>(function.Parameters);
      foreach (var statement in Statements(function)) {
        switch (statement) {
          case IrForEachCollection loop:
            if (loop.Element is { } element)
              assignedOtherwise.Add(element);
            if (loop.Value is { } value)
              assignedOtherwise.Add(value);
            break;
          case IrForEachSequence loop:
            assignedOtherwise.Add(loop.Element);
            break;
          case IrUsing scope:
            assignedOtherwise.Add(scope.Resource);
            break;
          case IrTry attempt:
            assignedOtherwise.UnionWith(attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>());
            break;
        }
      }

      foreach (var node in Nodes(function))
        if (node is IrRef { Place: IrLocalRef { Local: var referenced } })
          assignedOtherwise.Add(referenced);
      this._young[function.Name] = [.. function.Locals.Where(local => Carries(local.Type) && !assignedOtherwise.Contains(local))];
      if (Carries(function.ReturnType))
        this._returnsYoung.Add(function.Name);
    }

    foreach (var type in this._classes)
      foreach (var field in type.Fields)
        this._owned.Add(field);

    bool changed;
    do {
      changed = false;
      foreach (var function in module.Functions) {
        var young = this._young[function.Name];
        foreach (var (local, value) in Assignments(function))
          if (young.Contains(local) && !this.IsYoung(function, value))
            changed |= young.Remove(local);
        foreach (var statement in Statements(function)) {
          switch (statement) {
            case IrDeclare { Initializer: { } value } declared when young.Contains(declared.Local) && !this.IsYoung(function, value):
              changed |= young.Remove(declared.Local);
              break;
            case IrFieldStore store when this._owned.Contains(store.Field) && !this.IsYoung(function, store.Value):
              changed |= this._owned.Remove(store.Field);
              break;
            case IrReturn { Value: { } value } when this._returnsYoung.Contains(function.Name) && !this.IsYoung(function, value):
              changed |= this._returnsYoung.Remove(function.Name);
              break;
          }
        }
      }
    } while (changed);
  }

  /// <summary>Whether an expression is a value allocated during the current call of a function, or <c>null</c>.</summary>
  private bool IsYoung(IrFunction function, IrExpr expression) => expression switch {
    IrNull or IrNew or IrNewArray => true,
    IrCollection { Op: IrCollectionOp.ListNew or IrCollectionOp.ListFromArray or IrCollectionOp.ListOf or IrCollectionOp.ListCopyToArray or IrCollectionOp.MapNew or IrCollectionOp.SetNew } => true,
    IrLocalRef { Local: var local } => this._young[function.Name].Contains(local),
    IrCall call => this._returnsYoung.Contains(call.Function),
    IrMethodCall call => this.Callees(call).All(callee => this._returnsYoung.Contains(callee)),
    IrFieldLoad load => this._owned.Contains(load.Field) && this.IsYoung(function, load.Target),
    IrConditional choice => this.IsYoung(function, choice.WhenTrue) && this.IsYoung(function, choice.WhenFalse),
    IrCast cast => this.IsYoung(function, cast.Value),
    IrAsCast cast => this.IsYoung(function, cast.Value),
    _ => false
  };

  /// <summary>The functions a call of a method may run: the one it names, and for a virtual or interface call every implementation in the module.</summary>
  private List<string> Callees(IrMethodCall call) {
    var named = new List<string>();
    if (call.Kind is IrMethodCallKind.Virtual or IrMethodCallKind.Interface) {
      foreach (var type in this._classes.Where(type => !type.IsAbstract)) {
        var implementation = call.Kind == IrMethodCallKind.Interface
          ? type.Implementation(call.Method) is { } found ? type.Select(found) : null
          : type.Lineage.Any(ancestor => ancestor.Methods.Contains(call.Method)) ? type.Select(call.Method) : null;
        if (implementation is not null)
          named.Add(implementation.Function);
      }
    }

    named.Add(call.Method.Function);
    return [.. named.Distinct(StringComparer.Ordinal)];
  }

  #endregion

  #region escapes

  /// <summary>The least fixpoint of the sinks of every function.</summary>
  private void Escapes(IrModule module) {
    foreach (var function in module.Functions)
      this._sinks[function.Name] = new();

    bool changed;
    do {
      changed = false;
      foreach (var function in module.Functions)
        changed |= this._sinks[function.Name].Merge(this.SinksOf(function));
    } while (changed);
  }

  /// <summary>Where one function lets allocations reach, given what is known of its callees.</summary>
  private Sinks SinksOf(IrFunction function) {
    var sinks = new Sinks();
    // A parameter given another value than a young one no longer names only what the caller passed.
    var redirected = Assignments(function).Where(assignment => !this.IsYoung(function, assignment.Value)).Select(assignment => assignment.Local).ToHashSet();

    // Where a write into the object an expression names lands: nowhere older for a young one, a parameter's objects for one reached from it by owned fields, anywhere else otherwise.
    void Into(IrExpr target, string what) {
      var root = target;
      while (true) {
        if (this.IsYoung(function, root))
          return;
        if (root is IrFieldLoad load && this._owned.Contains(load.Field))
          root = load.Target;
        else if (root is IrCast cast)
          root = cast.Value;
        else if (root is IrAsCast asCast)
          root = asCast.Value;
        else
          break;
      }

      if (root is IrLocalRef { Local: var local } && !redirected.Contains(local) && IndexOf(function.Parameters, local) is var index and >= 0)
        sinks.Parameters.Add(index);
      else
        sinks.Global ??= what;
    }

    void Escape(string what) => sinks.Global ??= what;

    // A callee outside the module - which a verified module does not have - may do anything with what it is given.
    void Call(string callee, IReadOnlyList<IrExpr> arguments, int skipped, string name) {
      if (!this._sinks.TryGetValue(callee, out var known)) {
        Escape($"calls '{name}', which is not in the module");
        return;
      }

      if (known.Global is not null)
        Escape($"calls '{name}', which {known.Global}");
      if (known.Allocates)
        sinks.Allocates = true;
      foreach (var parameter in known.Parameters)
        if (parameter - skipped >= 0 && parameter - skipped < arguments.Count)
          Into(arguments[parameter - skipped], $"passes a value older than the call to '{name}', which stores into it");
    }

    foreach (var statement in Statements(function)) {
      switch (statement) {
        case IrFieldStore store:
          if (Carries(store.Value.Type))
            Into(store.Target, $"stores a reference into the field '{store.Field.Name}' of an object older than the call");
          if (store.Field.Type.IsArray)
            sinks.Allocates = true;
          break;
        case IrStore store when Carries(store.Value.Type):
          Into(store.Array, "stores a reference into an array older than the call");
          break;
        case IrGlobalAssign assign when Carries(assign.Value.Type):
          Escape($"stores a reference into the global '{assign.Global.Name}'");
          break;
        case IrRefStore store when Carries(store.Value.Type):
          Escape("stores a reference through a reference parameter");
          break;
        case IrThrow { Exception: var thrown } when !(thrown is IrNew created && created.Arguments.All(argument => !Carries(argument.Type))):
          Escape("throws an exception that carries a reference");
          break;
        case IrUsing:
          Escape("disposes a resource");
          break;
        case IrYield or IrYieldFrom or IrYieldBreak:
          Escape("is a generator");
          break;
      }
    }

    foreach (var node in Nodes(function)) {
      switch (node) {
        case IrNew created:
          sinks.Allocates = true;
          if (this._functions.ContainsKey(created.Constructor.Function))
            Call(created.Constructor.Function, created.Arguments, 1, created.Type.ToString());
          else if (created.Arguments.Any(argument => Carries(argument.Type)))
            Escape($"passes a reference to the constructor of '{created.Type.ToString()}', which is not in the module");
          break;
        case IrNewArray:
          sinks.Allocates = true;
          break;
        case IrCollection operation:
          switch (operation.Op) {
            case IrCollectionOp.ListNew or IrCollectionOp.ListFromArray or IrCollectionOp.ListOf or IrCollectionOp.MapNew or IrCollectionOp.SetNew:
              sinks.Allocates = true;
              break;
            case IrCollectionOp.ListAdd or IrCollectionOp.ListInsert:
              sinks.Allocates = true;
              Into(operation.Arguments[0], "grows a list older than the call");
              break;
            case IrCollectionOp.ListSet when Carries(operation.Arguments[^1].Type):
              Into(operation.Arguments[0], "stores a reference into a list older than the call");
              break;
            case IrCollectionOp.MapPut or IrCollectionOp.MapAdd or IrCollectionOp.MapTryAdd or IrCollectionOp.SetAdd:
              sinks.Allocates = true;
              Into(operation.Arguments[0], "grows a map or a set older than the call");
              break;
          }

          break;
        case IrCall call:
          Call(call.Function, call.Arguments, 0, call.Function);
          break;
        case IrMethodCall call:
          IReadOnlyList<IrExpr> passed = call.Target is { } receiver ? [receiver, .. call.Arguments] : call.Arguments;
          foreach (var callee in this.Callees(call))
            Call(callee, passed, 0, call.Method.Name);
          break;
        case IrLambda or IrFunctionRef or IrBoundMethod or IrInvoke:
          Escape("makes or calls a function value, which may capture or receive a reference");
          break;
        case IrForeignCall or IrHost or IrAsync or IrAwait or IrSequence or IrCursor or IrArraySequence or IrIntrinsic when IrTree.Operands(node).Any(operand => Carries(operand.Type)):
          Escape($"passes a reference to '{node.GetType().Name}', whose effect on it is not known");
          break;
        case IrRef { Place: var place } when Carries(place.Type):
          Escape("takes a reference to a variable that holds a reference");
          break;
      }
    }

    return sinks;
  }

  /// <summary>The position of a local among the parameters, by reference; -1 for none.</summary>
  private static int IndexOf(IReadOnlyList<IrLocal> parameters, IrLocal local) {
    for (var index = 0; index < parameters.Count; ++index)
      if (ReferenceEquals(parameters[index], local))
        return index;
    return -1;
  }

  #endregion

}
