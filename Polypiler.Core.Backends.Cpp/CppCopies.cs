using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Private copies of functions that others than the module can call: of a copy every argument is known, so its types may
/// change, while the function itself keeps its signature. A method that does not use its object has one too, without the
/// object. Procedure cloning after Cooper, Hall and Kennedy (ICCL 1992).
/// </summary>
internal abstract class CppCopies : CppMapper {

  /// <summary>The most nodes of all copies that are made to tell the calls of a module apart.</summary>
  internal const int Budget = 20000;

  private readonly IrModule _module;
  private readonly string _suffix;

  /// <summary>The methods that are called without a look at the class of the object, by their functions.</summary>
  private readonly Dictionary<string, IrMethod> _methods;

  /// <summary>The names of the copies by the functions they are of.</summary>
  private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);

  /// <summary>The object of the method whose body is looked at.</summary>
  private IrLocal? _receiver;

  /// <summary>The functions whose copy would need the object it does not have: for a field, or to call a method that has no copy.</summary>
  private readonly HashSet<string> _bound = new(StringComparer.Ordinal);

  /// <summary>The function whose body is rebuilt, and whether that is the body of a copy.</summary>
  private (string Function, bool IsCopy) _body;

  /// <summary>The number of calls found in the body so far: with the function it names a call, as every body is rebuilt from the same function.</summary>
  private int _call;

  /// <summary>The calls that stay with the function itself, as a copy for them alone was not useful.</summary>
  private readonly HashSet<((string Function, bool IsCopy) Body, int Call)> _refused = [];

  /// <summary>The functions that get a copy for each call while the calls are told apart.</summary>
  private readonly Dictionary<string, IrFunction> _apart = new(StringComparer.Ordinal);

  /// <summary>The copies for one call each, and the call.</summary>
  private readonly List<(IrFunction Copy, ((string Function, bool IsCopy) Body, int Call) Site)> _single = [];

  /// <summary>The names of the copies for one call that are being made, by their functions: one that calls itself calls the same copy.</summary>
  private readonly Dictionary<string, string> _open = new(StringComparer.Ordinal);

  private int _size;

  /// <summary>The functions only the module calls that have a copy, each gone once nothing calls it.</summary>
  private readonly IReadOnlySet<string> _inner;

  /// <summary>Chooses the functions.</summary>
  /// <param name="module">The module.</param>
  /// <param name="suffix">What the name of a copy ends in.</param>
  /// <param name="limit">The most nodes of a function that gets a copy.</param>
  /// <param name="mayGain">Whether a copy of a function may be worth it, by its signature.</param>
  /// <param name="inner">The functions only the module calls that may have a copy as well: their types are settled for all calls together.</param>
  protected CppCopies(IrModule module, string suffix, int limit, Func<IrFunction, bool> mayGain, IReadOnlySet<string>? inner = null) {
    (this._module, this._suffix, this._inner) = (module, suffix, inner ?? new HashSet<string>());
    var types = module.Types.OfType<IrClassType>().ToList();
    var members = types.SelectMany(type => type.Functions).ToHashSet(StringComparer.Ordinal);
    this._methods = types.SelectMany(type => type.Methods).Where(method => !method.IsVirtual).ToDictionary(method => method.Function, StringComparer.Ordinal);
    var known = CppWordFacts.Internal(module);
    var library = module.Implementations.Select(pair => pair.Function).ToHashSet(StringComparer.Ordinal);
    this.Name([.. module.Functions.Where(function => mayGain(function)
      && (!known.ContainsKey(function.Name) || this._inner.Contains(function.Name)) && !library.Contains(function.Name) && (this._methods.ContainsKey(function.Name) || !members.Contains(function.Name))
      && !IrTree.Nodes(function.Body).Skip(limit).Any()).Select(function => function.Name)]);
  }

  /// <summary>Gives the copies of some functions, and of no others, their names.</summary>
  private void Name(IReadOnlyList<string> functions) {
    this._names.Clear();
    var taken = this._module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    foreach (var function in functions) {
      var name = (this._methods.TryGetValue(function, out var method) ? method.Name : function) + this._suffix;
      this._names[function] = taken.Add(name) ? name : Enumerable.Range(2, taken.Count).Select(number => name + number).First(taken.Add);
    }
  }

  /// <summary>The names of the copies.</summary>
  protected IReadOnlyCollection<string> Names => this._names.Values;

  /// <summary>Looks at the module with its copies, before <see cref="IsUseful"/> is asked.</summary>
  /// <param name="module">The module with the copies.</param>
  /// <returns>The module to go on with.</returns>
  protected abstract IrModule Look(IrModule module);

  /// <summary>Whether a copy has better types than the function it is of.</summary>
  /// <param name="copy">The copy, as it is in the module last looked at.</param>
  protected abstract bool IsUseful(IrFunction copy);

  /// <summary>Whether a function whose one copy is not useful for all calls together has one for those calls it is useful for.</summary>
  protected virtual bool TellsCallsApart => false;

  /// <summary>The module with the copies that are useful and that something calls, each behind the function it is of, and the calls that go to them.</summary>
  public IrModule Run() {
    while (true) {
      var module = this._names.Count == 0 ? this._module : this._module with { Functions = [.. this._module.Functions.SelectMany(this.WithCopy)] };
      if (this._bound.Count > 0) {
        this.Drop(this._bound);
        continue;
      }

      module = this.Look(module);
      var called = Called(module);
      var useless = this._names.Where(pair => !called.Contains(pair.Value) || !this.IsUseful(module.Functions.Single(function => function.Name == pair.Value))).Select(pair => pair.Key).ToList();
      if (useless.Count == 0)
        return this.WithoutEmptied(module);

      if (this.TellsCallsApart && this.TellApart(useless))
        continue;

      this.Drop(useless);
    }
  }

  /// <summary>The module without the functions only the module calls whose calls all went to their copies, and without those only such a function called.</summary>
  private IrModule WithoutEmptied(IrModule module) {
    while (this._inner.Count > 0) {
      var called = Called(module);
      var kept = module.Functions.Where(function => !this._inner.Contains(function.Name) || called.Contains(function.Name)).ToList();
      if (kept.Count == module.Functions.Count)
        break;

      module = module with { Functions = kept };
    }

    return module;
  }

  /// <summary>The names of the functions that another one calls.</summary>
  private static HashSet<string> Called(IrModule module)
    => module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrCall>().Where(call => call.Function != function.Name)).Select(call => call.Function).ToHashSet(StringComparer.Ordinal);

  private void Drop(IEnumerable<string> functions) {
    this.Name([.. this._names.Keys.Except(functions)]);
    this._bound.Clear();
  }

  /// <summary>Finds the calls a copy of some functions is useful for, by a copy for each call.</summary>
  /// <returns>Whether a call was found that goes back to the function itself while another one stays with the copy.</returns>
  private bool TellApart(List<string> functions) {
    foreach (var function in this._module.Functions.Where(function => functions.Contains(function.Name)))
      this._apart[function.Name] = function;
    this._single.Clear();
    this._size = 0;
    var split = this._module with { Functions = [.. this._module.Functions.SelectMany(this.WithCopy)] };
    this._apart.Clear();
    this._bound.Clear();
    if (this._size > Budget)
      return false;

    split = this.Look(split with { Functions = [.. split.Functions, .. this._single.Select(single => single.Copy)] });
    var useful = this._single.ToLookup(single => this.IsUseful(split.Functions.Single(function => function.Name == single.Copy.Name)), single => single.Site);
    var refused = this._refused.Count;
    this._refused.UnionWith(useful[false].Except(useful[true]));
    return useful[true].Any() && this._refused.Count > refused;
  }

  private IrLocal? ReceiverOf(IrFunction function) => this._methods.TryGetValue(function.Name, out var method) && !method.IsStatic ? function.Parameters[0] : null;

  /// <summary>Whether an expression calls a method on an object that is there for sure: the one the caller was called on.</summary>
  private static bool IsOn(IrExpr expression, IrLocal? receiver) => expression is IrMethodCall { Kind: IrMethodCallKind.Direct, Target: IrLocalRef { Local: var target } } && target == receiver;

  private IEnumerable<IrFunction> WithCopy(IrFunction function) {
    if (!this._names.TryGetValue(function.Name, out var name)) {
      (this._receiver, this._body, this._call) = (this.ReceiverOf(function), (function.Name, false), 0);
      return [function with { Body = this.Block(function.Body) }];
    }

    // Only others still call the function itself, with any arguments: what it calls stays as it is, so that the copies are given better ones.
    return this._apart.ContainsKey(function.Name) ? [function] : [function, this.Copy(function, name)];
  }

  private IrFunction Copy(IrFunction function, string name) {
    var receiver = this.ReceiverOf(function);
    (this._receiver, this._body, this._call) = (receiver, (function.Name, true), 0);
    var body = this.Block(function.Body);
    if (receiver is not null && IrTree.Nodes(body).Any(node => node is IrLocalRef { Local: var local } && local == receiver || node is IrLambda lambda && lambda.Captures.Contains(receiver)))
      this._bound.Add(function.Name);
    bool IsKept(IrLocal local) => local != receiver;
    return function with {
      Name = name,
      IsPublic = false,
      Defaults = [],
      OverloadOf = null,
      Parameters = [.. function.Parameters.Where(IsKept)],
      Locals = [.. function.Locals.Where(IsKept)],
      Body = body
    };
  }

  /// <summary>The name of the function a call goes to, or <see langword="null"/> where it stays as it is.</summary>
  private string? Called(string function) {
    var site = (this._body, this._call++);
    if (!this._names.TryGetValue(function, out var name) || this._refused.Contains(site))
      return null;
    if (!this._apart.TryGetValue(function, out var whole))
      return name;
    if (this._open.TryGetValue(function, out var current))
      return current;

    // No name of the module has a space in it.
    var single = $"{name} {++this._size}";
    this._size += IrTree.Nodes(whole.Body).Count();
    if (this._size > Budget)
      return null;

    var around = (this._receiver, this._body, this._call);
    this._open[function] = single;
    var copy = this.Copy(whole, single);
    this._open.Remove(function);
    (this._receiver, this._body, this._call) = around;
    this._single.Add((copy, site));
    return single;
  }

  protected override IrExpr Value(IrExpr expression) => this.Inside(expression) switch {
    IrCall call => this.Called(call.Function) is { } name ? call with { Function = name } : call,
    IrMethodCall { Kind: IrMethodCallKind.Direct } call when call.Target is null || IsOn(call, this._receiver)
      => this.Called(call.Method.Function) is { } name ? new IrCall(name, call.Type, call.Arguments) { Origins = call.Origins } : call,
    // What the writer knows of an expression it knows of that one node: a copy shares none with the function it is of.
    var inside when this._body.IsCopy && ReferenceEquals(inside, expression) => inside with { },
    var inside => inside
  };

}
