using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Private copies of functions that others than the module can call (#3748): of a copy every argument is known, so it can
/// take and give words of 64 bits, while the function itself keeps its signature. A method that does not use its object has
/// one too, without the object. Procedure cloning after Cooper, Hall and Kennedy (ICCL 1992).
/// </summary>
internal sealed class CppWordCopies : CppMapper {

  /// <summary>The most nodes of a function that gets a copy: what a helper of a hash or a generator has, so that the copies stay small beside the module.</summary>
  internal const int Limit = 200;

  private readonly IrModule _module;

  /// <summary>The methods that are called without a look at the class of the object, by their functions.</summary>
  private readonly Dictionary<string, IrMethod> _methods;

  /// <summary>The names of the copies by the functions they are of.</summary>
  private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);

  /// <summary>The object of the method whose body is looked at.</summary>
  private IrLocal? _receiver;

  /// <summary>Chooses the functions.</summary>
  /// <param name="module">The module.</param>
  public CppWordCopies(IrModule module) {
    this._module = module;
    var types = module.Types.OfType<IrClassType>().ToList();
    var members = types.SelectMany(type => type.Functions).ToHashSet(StringComparer.Ordinal);
    this._methods = types.SelectMany(type => type.Methods).Where(method => !method.IsVirtual).ToDictionary(method => method.Function, StringComparer.Ordinal);
    var known = CppWordFacts.Internal(module);
    var library = module.Implementations.Select(pair => pair.Function).ToHashSet(StringComparer.Ordinal);
    var chosen = module.Functions.Where(function => (CppWordArrays.Holds(function.ReturnType) || function.Parameters.Any(parameter => CppWordArrays.Holds(parameter.Type)))
      && !known.ContainsKey(function.Name) && !library.Contains(function.Name) && (this._methods.ContainsKey(function.Name) || !members.Contains(function.Name))
      && !IrTree.Nodes(function.Body).Skip(Limit).Any()).ToDictionary(function => function.Name, StringComparer.Ordinal);
    // A method that calls another one on its object needs the object where that one has no copy.
    while (chosen.Values.FirstOrDefault(function => this.ReceiverOf(function) is { } receiver && this.Uses(function, receiver, chosen)) is { } using_)
      chosen.Remove(using_.Name);

    var taken = module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    foreach (var function in chosen.Keys) {
      var name = (this._methods.TryGetValue(function, out var method) ? method.Name : function) + "Words";
      this._names[function] = taken.Add(name) ? name : Enumerable.Range(2, taken.Count).Select(number => name + number).First(taken.Add);
    }
  }

  /// <summary>The module with the copies that hold a word and that something calls, each behind the function it is of, and the calls that go to them.</summary>
  /// <param name="facts">What is known of the module that is returned.</param>
  public IrModule Run(out CppWordFacts facts) {
    while (true) {
      var module = this._names.Count == 0 ? this._module : this._module with { Functions = [.. this._module.Functions.SelectMany(this.WithCopy)] };
      module = CppWordHelpers.Run(module, this._names.Values, out facts);
      var found = facts;
      var called = module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrCall>().Where(call => call.Function != function.Name)).Select(call => call.Function).ToHashSet(StringComparer.Ordinal);
      var useless = this._names.Where(pair => !called.Contains(pair.Value) || !found.Returns(pair.Value)
        && !module.Functions.Single(function => function.Name == pair.Value).Parameters.Any(parameter => found.Holds(pair.Value, parameter))).Select(pair => pair.Key).ToList();
      if (useless.Count == 0)
        return module;

      foreach (var function in useless)
        this._names.Remove(function);
    }
  }

  private IrLocal? ReceiverOf(IrFunction function) => this._methods.TryGetValue(function.Name, out var method) && !method.IsStatic ? function.Parameters[0] : null;

  /// <summary>Whether a method uses its object for anything else than to call methods that need none.</summary>
  private bool Uses(IrFunction function, IrLocal receiver, Dictionary<string, IrFunction> chosen) {
    var nodes = IrTree.Nodes(function.Body).ToList();
    return nodes.Count(node => node is IrLocalRef { Local: var local } && local == receiver || node is IrLambda lambda && lambda.Captures.Contains(receiver))
      != nodes.Count(node => IsOn(node, receiver) && chosen.ContainsKey(((IrMethodCall)node).Method.Function));
  }

  /// <summary>Whether an expression calls a method on an object that is there for sure: the one the caller was called on.</summary>
  private static bool IsOn(IrExpr expression, IrLocal? receiver) => expression is IrMethodCall { Kind: IrMethodCallKind.Direct, Target: IrLocalRef { Local: var target } } && target == receiver;

  private IEnumerable<IrFunction> WithCopy(IrFunction function) {
    this._receiver = this.ReceiverOf(function);
    if (!this._names.TryGetValue(function.Name, out var name))
      return [function with { Body = this.Block(function.Body) }];

    // Only others still call the function itself, with any numbers: what it calls stays as it is, so that the copies are given words.
    bool IsKept(IrLocal local) => local != this._receiver;
    return [function, function with {
      Name = name, IsPublic = false, Defaults = [], OverloadOf = null,
      Parameters = [.. function.Parameters.Where(IsKept)], Locals = [.. function.Locals.Where(IsKept)], Body = this.Block(function.Body)
    }];
  }

  protected override IrExpr Value(IrExpr expression) => this.Inside(expression) switch {
    IrCall call when this._names.TryGetValue(call.Function, out var name) => call with { Function = name },
    IrMethodCall { Kind: IrMethodCallKind.Direct } call when (call.Target is null || IsOn(call, this._receiver)) && this._names.TryGetValue(call.Method.Function, out var name)
      => new IrCall(name, call.Type, call.Arguments) { Origins = call.Origins },
    var inside => inside
  };

}
