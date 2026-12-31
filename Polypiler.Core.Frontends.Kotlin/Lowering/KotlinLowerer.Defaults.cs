using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The default arguments of a function as a caller in another language sees them (#2601). Kotlin's own
/// calls are lowered with every argument, the defaults filled in where they are called; for the others
/// the last parameters with defaults are given in the IR: those from the last one back that are
/// constants as the function's <see cref="IrFunction.Defaults"/>, which C# writes as optional
/// parameters; for each one before them that is computed, an overload without it and those after it
/// (<see cref="IrFunction.OverloadOf"/>), which computes their defaults where it is called, with the
/// parameters before them and the receiver in scope, and calls the function.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>An overload of a function that leaves out its last parameters from <paramref name="Kept"/> on and computes their defaults.</summary>
  /// <param name="Of">The function.</param>
  /// <param name="Kept">How many of its parameters the overload takes.</param>
  /// <param name="IrName">The name of the overload in the IR.</param>
  private sealed record Overload(Signature Of, int Kept, string IrName);

  /// <summary>The overloads to lower once the functions are, in the order they were planned.</summary>
  private readonly List<Overload> _overloads = [];

  /// <summary>The constant defaults of the last parameters of a function, by its signature.</summary>
  private readonly Dictionary<Signature, IReadOnlyList<IrExpr>> _constantDefaults = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// Plans the defaults of every function a caller outside the module can call: a function of the file
  /// or an object, a method, an extension and a constructor, each public. A method of an interface and a
  /// constructor get the constant ones only, since neither can have an overload with a body here.
  /// </summary>
  private void PlanDefaults() {
    foreach (var container in this.AllContainers(this._file)) {
      var signatures = container.Functions.Values.Concat(container.Methods.Values).SelectMany(overloads => overloads)
        .Concat(container.Constructor is { } constructor ? [constructor] : []).ToList();
      foreach (var signature in signatures.Where(signature => signature.Kind is Callable.Function or Callable.Method or Callable.Constructor && signature.IsPublic && !Enclosed(signature.Owner)))
        this.Guard(signature.Declaration, () => this.PlanDefaults(signature));
    }

    foreach (var signature in this._extensions.Values.SelectMany(overloads => overloads).Where(signature => signature.IsPublic))
      this.Guard(signature.Declaration, () => this.PlanDefaults(signature));
  }

  /// <summary>Whether a container or one around it is private, which keeps its functions from callers outside the module.</summary>
  private static bool Enclosed(Container container) {
    for (var step = container; step is not null; step = step.Outer)
      if (step.IsPrivate)
        return true;

    return false;
  }

  private void PlanDefaults(Signature signature) {
    var parameters = signature.Declaration.Parameters;
    var first = parameters.Count;
    while (first > 0 && signature.Defaults[first - 1] is not null && !parameters[first - 1].Vararg)
      --first;

    if (first == parameters.Count)
      return;

    // A default that lowers to a constant without statements before it is one, whatever it reads.
    var constants = new IrExpr?[parameters.Count];
    this.Aside(() => {
      var (receiver, own) = this.BindDefaults(signature);
      var values = own.Select(local => (IrExpr?)new IrLocalRef(local)).ToArray();
      for (var index = first; index < parameters.Count; ++index) {
        var at = index;
        constants[at] = this.Probe(() => {
          try {
            var pending = this._pending.Count;
            var value = this.Default(signature, at, values, receiver, this._dispatch);
            return value is IrConst or IrStrConst or IrNone or IrNull && this._pending.Count == pending ? value : null;
          } catch (KotlinRefusal) {
            return null;
          }
        });
      }
    });

    var constant = parameters.Count;
    while (constant > first && constants[constant - 1] is not null)
      --constant;

    if (constant < parameters.Count)
      this._constantDefaults[signature] = [.. constants.Skip(constant).Select(value => value!)];

    if (signature.Kind == Callable.Constructor || signature.Owner.Interface is not null)
      return;

    // A function of an object is kept with its methods, so the table is the one that holds it.
    var table = signature.Kind == Callable.Extension ? this._extensions[signature.Name]
      : signature.Owner.Functions.TryGetValue(signature.Name, out var functions) && functions.Contains(signature) ? functions
      : signature.Owner.Methods[signature.Name];
    for (var kept = constant - 1; kept >= first; --kept) {
      var taken = signature.Parameters.Take(kept).ToList();
      // An overload that takes what another one of the name takes would be the same function to a caller.
      if (table.Any(other => other.Parameters.SequenceEqual(taken))
          || this._overloads.Any(other => other.Of.Name == signature.Name && ReferenceEquals(other.Of.Owner, signature.Owner) && other.Of.Kind == signature.Kind && other.Of.Parameters.Take(other.Kept).SequenceEqual(taken)))
        continue;

      // An overload whose defaults do not lower where it stands is left out: Kotlin's calls never needed it.
      var planned = new Overload(signature, kept, "");
      var lowers = true;
      this.Aside(() => {
        var bound = this.BindDefaults(signature);
        try {
          this.Probe(() => this.OverloadFunction(planned, bound));
        } catch (KotlinRefusal) {
          lowers = false;
        }
      });
      if (!lowers)
        continue;

      var before = this._overloads.Count(other => ReferenceEquals(other.Of, signature));
      var overload = planned with { IrName = this.TakeName($"{signature.IrName}_{kept}") };
      this._overloads.Add(overload);
      // The method of an overload follows the method and the overloads before it.
      if (signature.Method is { } method)
        signature.Owner.IrMethods.Insert(signature.Owner.IrMethods.IndexOf(method) + 1 + before, new IrMethod(method.Name, overload.IrName, method.IsStatic) { Visibility = method.Visibility });
    }
  }

  /// <summary>Starts a function with the receiver and the parameters of a signature in scope; the receiver as a value, or <see langword="null"/> for none.</summary>
  private (IrExpr? Receiver, List<IrLocal> Own) BindDefaults(Signature signature) {
    var (parameters, own) = this.BindFunction(signature);
    return (parameters.Count > own.Count ? new IrLocalRef(this._this!) : null, own);
  }

  /// <summary>
  /// The function of an overload: the receiver and the parameters it keeps, the defaults of the others
  /// computed in order, each into a temporary that the later ones may read, and the call of the function.
  /// </summary>
  private IrFunction LowerOverload(Overload overload) => this.OverloadFunction(overload, this.BindDefaults(overload.Of));

  private IrFunction OverloadFunction(Overload overload, (IrExpr? Receiver, List<IrLocal> Own) bound) {
    var signature = overload.Of;
    var (receiver, own) = bound;
    var dispatch = this._dispatch;
    var values = new IrExpr?[own.Count];
    for (var index = 0; index < overload.Kept; ++index)
      values[index] = new IrLocalRef(own[index]);

    for (var index = overload.Kept; index < own.Count; ++index) {
      var value = this.Default(signature, index, values, receiver, dispatch);
      if (value is IrConst or IrStrConst or IrNone or IrNull || index == own.Count - 1) {
        values[index] = value;
        continue;
      }

      var temporary = this.NewLocal(signature.Declaration.Parameters[index].Name, value.Type);
      this._pending.Add(new IrDeclare(temporary, value));
      values[index] = new IrLocalRef(temporary);
    }

    var call = this.Invoke(signature, receiver, [.. values.Select(value => value!)], signature.Declaration, dispatch is null ? null : new IrLocalRef(dispatch));
    var body = new List<IrStmt>();
    this.Flush(body);
    body.Add(signature.Result == IrType.Void ? new IrExprStmt(call) : new IrReturn(call));
    body.InsertRange(0, this._flags.Select(flag => (IrStmt)new IrDeclare(flag, new IrConst(IrType.Bool, 0))));
    IReadOnlyList<IrLocal> parameters = [.. dispatch is null ? (IrLocal[])[] : [dispatch], .. receiver is IrLocalRef { Local: var self } ? [self] : (IrLocal[])[], .. own.Take(overload.Kept)];
    return new IrFunction(overload.IrName, true, signature.Result, parameters, [.. this._locals], new IrBlock(body)) { OverloadOf = signature.IrName };
  }

}
