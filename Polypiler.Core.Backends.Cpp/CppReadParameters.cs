using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The parameters that may be views of what they are given (#4664): their function only reads
/// elements and the length, or passes them on to such a parameter, and nothing it runs makes a list longer or shorter that
/// may be the one it is given. They are the largest set with this property, and the methods of a slot look alike.
/// </summary>
internal sealed class CppReadParameters {

  private readonly CppCalledWrites _calls;
  private readonly HashSet<(string Function, int Index)> _places = [];
  private readonly ILookup<string, string> _slots;

  /// <summary>Finds the parameters of a module.</summary>
  /// <param name="module">The module as it is written.</param>
  /// <param name="calls">What its calls run.</param>
  /// <param name="slices">The functions that slice.</param>
  /// <param name="isKept">Whether a parameter may be <c>null</c>, or what it is given may change its length while the function runs.</param>
  /// <param name="isResized">Whether an argument may change its length, or its place be given another container, by what the arguments beside it do.</param>
  public CppReadParameters(IrModule module, CppCalledWrites calls, IReadOnlyDictionary<string, CppSlice> slices, Func<IrFunction, IrLocal, bool> isKept, Func<IrFunction, IrExpr, List<IrExpr>, bool> isResized) {
    this._calls = calls;
    var methods = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).ToList();
    this._slots = methods.SelectMany(method => method.Implements.Append(method.Root).Select(slot => (First: slot.Function, Second: method.Function)))
      .Where(pair => pair.First != pair.Second).SelectMany(pair => new[] { pair, (First: pair.Second, Second: pair.First) }).ToLookup(pair => pair.First, pair => pair.Second);

    var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var called = Called(module, methods);
    var passes = new Dictionary<(string Function, int Index), List<(string Function, int Index)>>();
    foreach (var function in module.Functions.Where(function => called.Contains(function.Name) && !slices.ContainsKey(function.Name))) {
      var others = CppLookingParameters.Given(function.Body).Concat(CppWordFacts.Hidden(function)).Concat(CppInPlace.Captured(function.Body)).ToHashSet();
      foreach (var (index, parameter) in function.Parameters.Index().Where(parameter => CppTableViews.IsLookedInto(parameter.Item) && !others.Contains(parameter.Item))) {
        var passed = new List<(string, int)>();
        if (!IsAppended(function.Body, parameter) && CppReadSlices.OnlyRead(function.Body, parameter, node => this.Passed(node, slices, passed, parameter)) && !isKept(function, parameter))
          passes[(function.Name, index)] = passed;
      }
    }

    this._places.UnionWith(passes.Keys);
    foreach (var function in module.Functions)
      foreach (var node in IrTree.Nodes(function.Body))
        if (node is IrCall { Arguments.Count: > 1 } or IrMethodCall { Arguments.Count: > 1 })
          foreach (var (value, to) in this._calls.Arguments(node))
            if (to.Any(this._places.Contains) && isResized(function, value, [.. IrTree.Operands(node).Where(other => !ReferenceEquals(other, value))]))
              this._places.ExceptWith(to);
    while (this._places.RemoveWhere(place => !passes[place].All(this._places.Contains)
      || !this._slots[place.Function].All(other => functions.ContainsKey(other) && this._places.Contains((other, place.Index)))) > 0) { }
  }

  /// <summary>Whether a parameter may be a view.</summary>
  /// <param name="function">The name of the function.</param>
  /// <param name="index">The number of the parameter.</param>
  public bool Contains(string function, int index) => this._places.Contains((function, index));

  /// <summary>The other methods a call of one may run instead, and those whose calls may run it.</summary>
  /// <param name="function">The name of the method.</param>
  public IEnumerable<string> Slot(string function) => this._slots[function];

  /// <summary>What a node only reads as a call does: the list a slice is made of, and what is given to a parameter of a function of the module.</summary>
  private IEnumerable<IrExpr> Passed(IrExpr node, IReadOnlyDictionary<string, CppSlice> slices, List<(string, int)> passed, IrLocal local) {
    if (node is IrCall { Function: var name, Arguments: [var list, ..] } && slices.ContainsKey(name)) {
      yield return list;
      yield break;
    }

    foreach (var (value, to) in this._calls.Arguments(node))
      if (value is IrLocalRef { Local: var given } && given == local) {
        passed.AddRange(to);
        yield return value;
      }
  }

  /// <summary>Whether a loop appends a part of what a variable holds to a list: that is one <c>insert</c> of a container and none of a view (<see cref="CppAppends"/>).</summary>
  private static bool IsAppended(IrBlock body, IrLocal local) => CppTakenRows.Blocks(body).SelectMany(block => block.Statements)
    .Any(statement => CppCounters.CounterOf(statement) is { } counter && CppCounters.LoopOf(statement, counter) is { } loop
      && CppAppends.Of(counter, new IrLocalRef(counter), loop) is { Source: IrLocalRef { Local: var source } } && source == local);

  /// <summary>
  /// The functions whose parameters may change their types: those only calls of the module reach, and the methods of its
  /// classes, public ones too, as a caller gives a view what he gave the reference. None that is a value, that has a
  /// default, that the first value of a global calls or that is of a library.
  /// </summary>
  private static HashSet<string> Called(IrModule module, List<IrMethod> methods) {
    var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes)).ToList();
    var own = methods.Where(method => method.Kind == IrMethodKind.Method).Select(method => method.Function).ToHashSet();
    var others = module.Types.OfType<IrClassType>().SelectMany(type => type.Functions).Where(function => !own.Contains(function))
      .Concat(nodes.OfType<IrFunctionRef>().Select(reference => reference.Function))
      .Concat(nodes.OfType<IrBoundMethod>().Select(bound => bound.Method.Function))
      .Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).Select(node => node switch { IrCall call => call.Function, IrMethodCall call => call.Method.Function, _ => null }).OfType<string>())
      .Concat(module.Implementations.Select(pair => pair.Function)).ToHashSet();
    return [.. module.Functions.Where(function => (!function.IsPublic || own.Contains(function.Name)) && function.Defaults.Count == 0 && !function.IsAsync && !IrSequences.IsIterator(function) && !others.Contains(function.Name)).Select(function => function.Name)];
  }

}
