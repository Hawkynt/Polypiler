using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// What holds of the arbitrary-precision integers of a whole module: the values its functions get and give, and whether
/// every one an array, a list, a field or a global gets is a word. The facts begin with nothing at all and grow until
/// no function adds to them.
/// </summary>
internal sealed class JvmWordFacts {

  /// <summary>The most expressions the search visits in a module.</summary>
  public const int Budget = 1_500_000;

  /// <summary>After so many rounds the facts grow in large steps.</summary>
  private const int Patience = 6;

  /// <summary>The most nodes of a function whose result is found for each call.</summary>
  private const int Small = 60;

  private readonly int _budget;
  private readonly IrModule _module;
  private readonly Dictionary<string, IrFunction> _functions;

  /// <summary>The functions only calls in functions of the module reach, so that every argument they get is known and can be rewritten.</summary>
  private readonly HashSet<string> _own;

  /// <summary>The methods and constructors of the classes.</summary>
  private readonly HashSet<string> _members;

  /// <summary>The functions a function value may call.</summary>
  private readonly HashSet<string> _values;

  private readonly HashSet<string> _small;
  private readonly Dictionary<string, JvmWholeRange?[]> _arguments = new(StringComparer.Ordinal);
  private readonly Dictionary<string, JvmWholeRange?> _results = new(StringComparer.Ordinal);
  private readonly Dictionary<string, JvmWordWalk> _walks = new(StringComparer.Ordinal);
  private readonly Dictionary<string, HashSet<IrLocal>> _words = new(StringComparer.Ordinal);
  private int _visits;
  private int _round;
  private bool _changed;

  public JvmWordFacts(IrModule module, int budget) {
    this._budget = budget;
    this._module = module;
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var initial = module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).ToList();
    var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Concat(initial).ToList();
    this._values = nodes.Select(node => node switch {
      IrFunctionRef reference => reference.Function,
      IrBoundMethod bound => bound.Method.Function,
      _ => null
    }).OfType<string>().ToHashSet(StringComparer.Ordinal);
    var called = nodes.OfType<IrCall>().Select(call => call.Function).ToHashSet(StringComparer.Ordinal);
    this._members = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods.Select(method => method.Function).Concat(type.Constructors.Select(constructor => constructor.Function))).ToHashSet(StringComparer.Ordinal);
    this._own = module.Functions.Where(function => !function.IsPublic && function.Defaults.Count == 0 && called.Contains(function.Name)).Select(function => function.Name).Except(this._values).Except(this._members).Except(initial.OfType<IrCall>().Select(call => call.Function)).ToHashSet(StringComparer.Ordinal);
    this._small = module.Functions.Where(function => IrTree.Nodes(function.Body).Take(Small + 1).Count() <= Small).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    // A caller of an exported function may give it an array of any numbers; an element an address leads to may get any.
    this.HoldsWords = !module.Functions.Any(function => function.IsPublic && function.Parameters.Any(parameter => Holds(parameter.Type))) && !nodes.Any(node => node is IrRef { Type.IsBigInt: true });
  }

  /// <summary>Whether every arbitrary-precision integer the module puts into an array, a list, a field or a global is a word.</summary>
  public bool HoldsWords { get; private set; }

  /// <summary>Whether only calls in functions of the module reach a function, so that its parameters and its result can change.</summary>
  public bool IsOwn(string function) => this._own.Contains(function);

  /// <summary>Whether a function is a method or a constructor of a class.</summary>
  public bool IsMember(string function) => this._members.Contains(function);

  /// <summary>Whether an expression reads what an array, a list, a map, a field or a global holds.</summary>
  public static bool IsLoad(IrExpr expression)
    => expression is IrArrayLoad or IrFieldLoad or IrGlobalRef or IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListRemoveLast or IrCollectionOp.MapGet };

  /// <summary>The walk over a function, or <see langword="null"/> for one that never runs.</summary>
  public JvmWordWalk? WalkOf(string function) => this._walks.GetValueOrDefault(function);

  /// <summary>Whether a function gives a word, which its calls get as a <c>u64</c>.</summary>
  public bool ReturnsWord(string function)
    => this._own.Contains(function) && this._functions[function].ReturnType.IsBigInt && this._walks.ContainsKey(function) && this._results.GetValueOrDefault(function) is { } range && range.IsIn(JvmWholeRange.Word);

  /// <summary>
  /// The variables and parameters of a function that are held in a <c>long</c>: at first all that can be, then without
  /// those of <see cref="Widen"/>.
  /// </summary>
  public IReadOnlySet<IrLocal> WordsOf(string function) => this._words.TryGetValue(function, out var words) ? words : ImmutableHashSet<IrLocal>.Empty;

  /// <summary>Takes a variable back that is read whole at a place where it may be no word.</summary>
  /// <returns>Whether it was held in a <c>long</c> until now.</returns>
  public bool Widen(string function, IrLocal local) => this._words[function].Remove(local);

  /// <summary>Whether an argument of a call goes to a parameter that is held in a <c>long</c>.</summary>
  public bool TakesWord(string function, int index) => this.WordsOf(function) is { Count: > 0 } words && words.Contains(this._functions[function].Parameters[index]);

  /// <summary>Looks for the facts.</summary>
  /// <returns>Whether they were found within the budget.</returns>
  public bool Find() {
    do {
      this._changed = false;
      ++this._round;
      foreach (var global in this._module.Globals)
        if (global.Initializer is { } initializer)
          new JvmWordWalk(this, null).Initialize(initializer);
      foreach (var function in this._module.Functions)
        if (!this._own.Contains(function.Name) || this._arguments.ContainsKey(function.Name))
          this.Walk(function);
    } while (this._changed && this._visits <= this._budget);

    foreach (var (name, walk) in this._walks)
      this._words[name] = [.. walk.Private().Where(local => this._own.Contains(name) || !this._functions[name].Parameters.Contains(local))];
    return this._visits <= this._budget;
  }

  private void Walk(IrFunction function) {
    var walk = this._walks[function.Name] = new JvmWordWalk(this, function);
    walk.Run(this._arguments.GetValueOrDefault(function.Name));
    if (!walk.Returns)
      return;

    var known = this._results.TryGetValue(function.Name, out var before);
    var after = known ? this.Joined(before, walk.Result) : walk.Result;
    if (known && after == before)
      return;

    this._results[function.Name] = after;
    this._changed = true;
    if (function.ReturnType.IsBigInt && this._values.Contains(function.Name))
      this.Store(after);
  }

  private JvmWholeRange? Joined(JvmWholeRange? before, JvmWholeRange? more)
    => before is not { } a || more is not { } b ? null : this._round > Patience ? a.Widened(b) : a.With(b);

  /// <summary>Counts an expression visited; <see langword="false"/> when there were too many.</summary>
  public bool Visit() => ++this._visits <= this._budget;

  /// <summary>Takes a number an array, a list, a field or a global gets.</summary>
  public void Store(JvmWholeRange? range) {
    if (!this.HoldsWords || range is { } known && known.IsIn(JvmWholeRange.Word))
      return;

    this.HoldsWords = false;
    this._changed = true;
  }

  /// <summary>Takes the arguments of a call.</summary>
  public void Enter(string function, IReadOnlyList<JvmWholeRange?> arguments) {
    if (!this._own.Contains(function))
      return;

    if (!this._arguments.TryGetValue(function, out var known)) {
      this._arguments[function] = [.. arguments];
      this._changed = true;
      return;
    }

    for (var index = 0; index < known.Length; ++index)
      if (this.Joined(known[index], arguments[index]) is var joined && joined != known[index]) {
        known[index] = joined;
        this._changed = true;
      }
  }

  /// <summary>What a call gives, and whether it comes back at all, as far as is known.</summary>
  /// <param name="function">The function.</param>
  /// <param name="arguments">The arguments.</param>
  /// <param name="depth">How many calls deep the walk is that asks.</param>
  public (bool Returns, JvmWholeRange? Result) Call(string function, IReadOnlyList<JvmWholeRange?> arguments, int depth) {
    if (!this._functions.TryGetValue(function, out var called))
      return (true, null);

    if (depth < 3 && this._small.Contains(function)) {
      var walk = new JvmWordWalk(this, called, depth + 1);
      walk.Run([.. arguments]);
      return (walk.Returns, walk.Result);
    }

    return (this._results.TryGetValue(function, out var result), result);
  }

  /// <summary>Whether a type is an array or a list of arbitrary-precision integers, or one of such.</summary>
  private static bool Holds(IrType type) => type.Element is { } element && (element.IsBigInt || Holds(element));

}
