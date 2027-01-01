using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Copies of the helpers of a module (#4006): one that every call shares, as <c>slice</c> and <c>fill</c> of JavaScript are,
/// holds words for no call as soon as one gives it something else. Each call gets a copy at first, those inside a copy too;
/// of the copies that hold the same places as words one is left, and calls that gain nothing go to the helper itself again.
/// A function others can call has copies as well (#4750) and stays itself, for them and for the calls that gain nothing.
/// Procedure cloning after Cooper, Hall and Kennedy (ICCL 1992), as in <see cref="CppCopies"/>.
/// </summary>
internal sealed class CppWordHelpers : CppMapper {

  /// <summary>The most nodes of all copies together that are looked at; a module with more keeps its helpers.</summary>
  internal const int Budget = 40_000;

  /// <summary>The most nodes of a function that gets copies: what the rounds of a cipher written out have, <c>threefish512Encrypt</c> of Skein.</summary>
  internal const int Limit = 2000;

  /// <summary>A copy, the helper it is of, and the copies its body calls, in order.</summary>
  private sealed record Copy(IrFunction Function, string Helper, IReadOnlyList<string> Calls);

  private readonly Dictionary<string, (IrFunction Function, int Size)> _helpers;

  /// <summary>The copies, each behind those its body calls.</summary>
  private readonly List<Copy> _copies = [];

  /// <summary>The names the calls get: at first of a copy for each, by the helper that is copied; then of what is left, by the copy.</summary>
  private Dictionary<string, string> _names = new(StringComparer.Ordinal);

  /// <summary>The helpers others than the module can call.</summary>
  private readonly HashSet<string> _exported;

  /// <summary>Whether the body that is rebuilt is one of a copy.</summary>
  private bool _isCopy;

  /// <summary>The copies the body that is rebuilt calls; <see langword="null"/> once every copy is made.</summary>
  private List<string>? _calls = [];

  private int _size;

  private CppWordHelpers(Dictionary<string, (IrFunction Function, int Size)> helpers, HashSet<string> exported) => (this._helpers, this._exported) = (helpers, exported);

  /// <summary>Copies the helpers of a module where that makes words.</summary>
  /// <param name="module">The module.</param>
  /// <param name="others">The functions that are none of the helpers.</param>
  /// <param name="withExported">Whether the functions others can call are helpers too.</param>
  /// <param name="facts">What is known of the module that is returned.</param>
  /// <returns>The module with the copies behind the helpers they are of, without the helpers nothing calls any more; or the module itself. <see langword="null"/> where the copies with those of exported functions are too many.</returns>
  public static IrModule? Run(IrModule module, IReadOnlyCollection<string> others, bool withExported, out CppWordFacts facts) {
    var known = facts = new(module);
    var members = module.Types.OfType<IrClassType>().SelectMany(type => type.Functions).Concat(others).ToHashSet(StringComparer.Ordinal);
    var inner = CppWordFacts.Internal(module);
    var library = module.Implementations.Select(pair => pair.Function).ToHashSet(StringComparer.Ordinal);
    var helpers = (withExported ? module.Functions.Where(function => !library.Contains(function.Name)) : inner.Values)
      .Where(function => !members.Contains(function.Name) && (CppWordArrays.Holds(function.ReturnType) && !known.Returns(function.Name) || function.Parameters.Any(parameter => CppWordArrays.Holds(parameter.Type) && !known.Holds(function.Name, parameter))))
      .Select(function => (Function: function, Size: IrTree.Nodes(function.Body).Take(Limit + 1).Count())).Where(helper => helper.Size <= Limit)
      .ToDictionary(helper => helper.Function.Name, StringComparer.Ordinal);
    return helpers.Count == 0 ? module : new CppWordHelpers(helpers, [.. helpers.Keys.Where(name => !inner.ContainsKey(name))]).Copied(module, ref facts);
  }

  private IrModule? Copied(IrModule module, ref CppWordFacts facts) {
    var others = module.Functions.Where(function => !this._helpers.ContainsKey(function.Name) || this._exported.Contains(function.Name)).Select(this.Kept).ToList();
    if (this._size > Budget && this._exported.Count > 0)
      return null;
    if (this._copies.Count == 0 || this._size > Budget)
      return module;

    var known = new CppWordFacts(module with { Functions = [.. others, .. this._copies.Select(copy => copy.Function), .. this._helpers.Values.Select(helper => helper.Function).Where(helper => !this._exported.Contains(helper.Name))] });
    var taken = module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    var left = new Dictionary<string, string>(StringComparer.Ordinal);
    var kept = new List<Copy>();
    this._names = new(StringComparer.Ordinal);
    foreach (var copy in this._copies) {
      var places = known.Places(copy.Function);
      var calls = copy.Calls.Select(call => this._names[call]).ToList();
      // An exported function calls the same copies for any argument itself.
      if (places.All(place => place == CppWordPlace.None) && (this._exported.Contains(copy.Helper) || calls.All(this._helpers.ContainsKey))) {
        this._names[copy.Function.Name] = copy.Helper;
        continue;
      }

      var key = $"{copy.Helper} {string.Join(',', places)} {string.Join(' ', calls)}";
      if (!left.TryGetValue(key, out var name)) {
        name = copy.Helper + "Words";
        left[key] = name = taken.Add(name) ? name : Enumerable.Range(2, taken.Count).Select(number => copy.Helper + "Words" + number).First(taken.Add);
        kept.Add(copy);
      }

      this._names[copy.Function.Name] = name;
    }

    if (kept.Count == 0)
      return module;

    this._calls = null;
    var functions = others.Concat(kept.Select(copy => copy.Function)).ToDictionary(function => function.Name, function => function with { Name = this._names.GetValueOrDefault(function.Name, function.Name), Body = this.Block(function.Body) }, StringComparer.Ordinal);
    var called = new HashSet<string>(StringComparer.Ordinal);
    var pending = new Queue<IrFunction>(functions.Values);
    while (pending.TryDequeue(out var caller))
      foreach (var call in IrTree.Nodes(caller.Body).OfType<IrCall>())
        if (this._helpers.TryGetValue(call.Function, out var helper) && !this._exported.Contains(call.Function) && called.Add(call.Function))
          pending.Enqueue(helper.Function);

    var copies = kept.ToLookup(copy => copy.Helper, copy => functions[copy.Function.Name], StringComparer.Ordinal);
    module = module with { Functions = [.. module.Functions.SelectMany(function => functions.TryGetValue(function.Name, out var other) ? copies[function.Name].Prepend(other) : called.Contains(function.Name) ? copies[function.Name].Prepend(function) : copies[function.Name])] };
    facts = new(module);
    return module;
  }

  protected override IrExpr Value(IrExpr expression) => this.Inside(expression) switch {
    IrCall call when this._calls is null => this._names.TryGetValue(call.Function, out var name) ? call with { Function = name } : call,
    IrCall call when this._helpers.TryGetValue(call.Function, out var helper) => call with { Function = this.Named(helper.Function, helper.Size) },
    // What the writer knows of an expression it knows of that one node: a copy shares none with the function it is of.
    var inside when this._isCopy && ReferenceEquals(inside, expression) => inside with { },
    var inside => inside
  };

  /// <summary>A function that stays, with calls of copies; one others can call goes on calling itself.</summary>
  private IrFunction Kept(IrFunction function) {
    this._names[function.Name] = function.Name;
    var kept = function with { Body = this.Block(function.Body) };
    this._names.Remove(function.Name);
    return kept;
  }

  /// <summary>The name of a new copy of a helper; of the one that is being made where a helper calls itself.</summary>
  private string Named(IrFunction helper, int size) {
    if (this._names.TryGetValue(helper.Name, out var current))
      return current;

    this._size += size;
    if (this._size > Budget)
      return helper.Name;

    // No name of the module has a space in it.
    var name = $"{helper.Name} {this._size}";
    var around = (this._calls!, this._isCopy);
    this._names[helper.Name] = name;
    (this._calls, this._isCopy) = ([], true);
    var body = this.Block(helper.Body);
    this._copies.Add(new(helper with { Name = name, IsPublic = false, Defaults = [], OverloadOf = null, Body = body }, helper.Name, this._calls));
    this._names.Remove(helper.Name);
    (this._calls, this._isCopy) = around;
    this._calls.Add(name);
    return name;
  }

}
