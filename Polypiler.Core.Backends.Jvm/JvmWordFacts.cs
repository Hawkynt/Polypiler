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
  public const int Budget = 2_500_000;

  /// <summary>After so many rounds the facts grow in large steps.</summary>
  private const int Patience = 6;

  /// <summary>After it has grown so often, the range of a field grows in large steps.</summary>
  private const int Growths = 8;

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

  /// <summary>The names of the fields that no code outside of the module is meant to name.</summary>
  private readonly HashSet<string> _internal;

  /// <summary>Those of them no reference is bound to, which a write through it would change unseen.</summary>
  private readonly HashSet<string> _followed;

  /// <summary>Those of them of which, as far as is known, no read needs more than the low 64 bits (#3611).</summary>
  private readonly HashSet<string> _low;

  /// <summary>Those that are held in two <c>long</c>, as one was not enough (#3630).</summary>
  private readonly HashSet<string> _pairFields = new(StringComparer.Ordinal);

  /// <summary>The numbers the module puts into a field that go beyond a word, and how often they have grown (#3866).</summary>
  private readonly Dictionary<string, (JvmWholeRange Range, int Times)> _ranges = new(StringComparer.Ordinal);

  /// <summary>The fields two others can stand for.</summary>
  private readonly Lazy<IReadOnlySet<string>> _splittable;

  /// <summary>What the functions of the module write.</summary>
  private readonly IrEffectTable _effects;

  private readonly Dictionary<IrExpr, IrEffects> _writes = new(ReferenceEqualityComparer.Instance);

  private readonly Dictionary<string, JvmWholeRange?[]> _arguments = new(StringComparer.Ordinal);
  private readonly Dictionary<string, JvmWholeRange?> _results = new(StringComparer.Ordinal);
  private readonly Dictionary<string, JvmWordWalk> _walks = new(StringComparer.Ordinal);
  private readonly Dictionary<string, HashSet<IrLocal>> _words = new(StringComparer.Ordinal);
  private readonly Dictionary<string, HashSet<IrLocal>> _pairs = new(StringComparer.Ordinal);
  private readonly Dictionary<IrBlock, bool> _gathers = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrModuleConst, JvmWholeRange?> _constants = new(ReferenceEqualityComparer.Instance);
  private int _visits;
  private int _round;

  /// <summary>How many facts have changed, and the number of the last change of each: of a result, of arguments, of what is stored.</summary>
  private int _version;

  private readonly Dictionary<object, int> _changes = [];

  /// <summary>The facts each function read when it was walked last, and how many had changed before that.</summary>
  private readonly Dictionary<string, (int Version, HashSet<object> Facts)> _reads = new(StringComparer.Ordinal);

  /// <summary>The facts the function that is walked has read.</summary>
  private HashSet<object> _read = [];

  public JvmWordFacts(IrModule module, int budget) {
    this._budget = budget;
    this._module = module;
    this._internal = JvmWordFields.Internal(module);
    this._splittable = new(() => JvmWordFields.Splittable(module));
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var initial = module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).ToList();
    var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Concat(initial).ToList();
    this._followed = [.. this._internal.Except(nodes.OfType<IrRef>().Select(reference => reference.Place).OfType<IrFieldLoad>().Select(place => place.Field.Name))];
    // A field the module never reads is there for somebody else.
    this._low = [.. this._followed.Intersect(nodes.OfType<IrFieldLoad>().Select(load => load.Field.Name))];
    this._effects = IrEffectQuery.Of(module);
    this._values = nodes.Select(node => node switch {
      IrFunctionRef reference => reference.Function,
      IrBoundMethod bound => bound.Method.Function,
      _ => null
    }).OfType<string>().ToHashSet(StringComparer.Ordinal);
    var called = nodes.OfType<IrCall>().Select(call => call.Function).ToHashSet(StringComparer.Ordinal);
    this._members = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods.Select(method => method.Function).Concat(type.Constructors.Select(constructor => constructor.Function))).ToHashSet(StringComparer.Ordinal);
    var first = initial.OfType<IrCall>().Select(call => call.Function).ToHashSet(StringComparer.Ordinal);
    this._own = module.Functions.Where(function => !function.IsPublic && function.Defaults.Count == 0 && called.Contains(function.Name)).Select(function => function.Name).Except(this._values).Except(this._members).Except(first).ToHashSet(StringComparer.Ordinal);
    this.Arrays = new(module, this._own, first.Union(this._values).Union(this._members).ToHashSet(StringComparer.Ordinal), JvmWordFields.InternalArrays(module));
    this._small = module.Functions.Where(function => IrTree.Nodes(function.Body).Take(Small + 1).Count() <= Small).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    // A caller of an exported function may give it arrays of any numbers; an element an address leads to may get any.
    this.HoldsWords = !this.Arrays.IsMixed && !module.Functions.Any(function => function.IsPublic && function.Parameters.Any(parameter => Holds(parameter.Type) && !JvmWordArrays.IsArray(parameter.Type))) && !nodes.Any(node => node is IrRef { Type.IsBigInt: true });
  }

  /// <summary>The arrays and lists, the fields and the globals; what one that is known holds does not count for <see cref="HoldsWords"/>.</summary>
  public JvmWordArrays Arrays { get; }

  /// <summary>Whether every arbitrary-precision integer the module puts where <see cref="Arrays"/> does not follow it is a word.</summary>
  public bool HoldsWords { get; private set; }

  /// <summary>Whether only calls in functions of the module reach a function, so that its parameters and its result can change.</summary>
  public bool IsOwn(string function) => this._own.Contains(function);

  /// <summary>Whether a field holds words alone and is no part of the interface of its class, so that it can be a <c>long</c> (#3577).</summary>
  public bool IsWordField(IrField field) => field.Type.IsBigInt && this._internal.Contains(field.Name) && this.Arrays.HasWords(field);

  /// <summary>
  /// Whether a field is a <c>long</c>: one of words, or one that gets other numbers too, of which every read gives a word at
  /// that place or needs the low 64 bits alone (#3611). Of the latter there are at first all that can be, then those without
  /// the ones of <see cref="Widen(IrField)"/>.
  /// </summary>
  public bool IsHeldField(IrField field) => this.IsWordField(field) || field.Type.IsBigInt && this._low.Contains(field.Name);

  /// <summary>Whether a field is two <c>long</c>, the number it gets modulo 2^128 (#3630).</summary>
  public bool IsPairField(IrField field) => field.Type.IsBigInt && this._pairFields.Contains(field.Name);

  /// <summary>Whether a field is two <c>long</c>, or becomes that when one is not enough.</summary>
  public bool MayBePair(IrField field) => this.IsPairField(field) || this.IsHeldField(field) && !this.IsWordField(field) && this._splittable.Value.Contains(field.Name);

  /// <summary>
  /// Takes a field back that is read whole at a place where it may be no word: from one <c>long</c> to two, where others
  /// can stand for it, and from there to an arbitrary-precision integer.
  /// </summary>
  /// <returns>Whether it was held in one or two until now, though it is none of words.</returns>
  public bool Widen(IrField field) {
    if (this.IsWordField(field))
      return false;
    if (!this._low.Remove(field.Name))
      return this._pairFields.Remove(field.Name);
    if (this._splittable.Value.Contains(field.Name))
      this._pairFields.Add(field.Name);
    return true;
  }

  /// <summary>Whether the numbers of a field are known where the function that writes it goes on (#3607).</summary>
  public bool IsFollowed(IrField field) => field.Type.IsBigInt && this._followed.Contains(field.Name);

  /// <summary>What evaluating an expression may write, its operands aside; <see langword="null"/> for nothing but what the walk sees itself.</summary>
  public IrEffects? WritesOf(IrExpr expression) {
    // Neither runs code of the module, though a collection is the worst case to the analysis.
    if (expression is IrStep or IrBind or IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListCount })
      return null;
    if (!this._writes.TryGetValue(expression, out var writes))
      this._writes[expression] = writes = this._effects.Node(expression);
    return writes;
  }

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

  /// <summary>The variables of a function that are held in two <c>long</c>, as one was not enough (#3629).</summary>
  public IReadOnlySet<IrLocal> PairsOf(string function) => this._pairs.TryGetValue(function, out var pairs) ? pairs : ImmutableHashSet<IrLocal>.Empty;

  /// <summary>
  /// Takes a variable back that is read whole at a place where it may be no word: from one <c>long</c> to two, a parameter
  /// too (#3645), and from there to an arbitrary-precision integer.
  /// </summary>
  /// <returns>Whether it was held in one or two until now.</returns>
  public bool Widen(string function, IrLocal local) {
    if (!this._words[function].Remove(local))
      return this._pairs[function].Remove(local);
    this._pairs[function].Add(local);
    return true;
  }

  /// <summary>Whether a variable is a parameter of a function.</summary>
  public bool IsParameter(string function, IrLocal local) => this._functions[function].Parameters.Contains(local);

  /// <summary>Whether an argument of a call goes to a parameter that is held in a <c>long</c>.</summary>
  public bool TakesWord(string function, int index) => this.WordsOf(function) is { Count: > 0 } words && words.Contains(this._functions[function].Parameters[index]);

  /// <summary>The parameter an argument of a call goes to as two <c>long</c> (#3645); <see langword="null"/> where it does not.</summary>
  public IrLocal? PairTaking(string function, int index)
    => this.PairsOf(function) is { Count: > 0 } pairs && this._functions[function].Parameters[index] is var parameter && pairs.Contains(parameter) ? parameter : null;

  /// <summary>Whether only the module calls a function and every number it gives is in <c>[0, 2^128)</c>, but not every one a word.</summary>
  public bool ReturnsDouble(string function)
    => this._own.Contains(function) && this._functions[function].ReturnType.IsBigInt && !this.ReturnsWord(function) && this._results.GetValueOrDefault(function) is { } range && range.IsIn(JvmWholeRange.Double);

  /// <summary>Looks for the facts.</summary>
  /// <returns>Whether they were found within the budget.</returns>
  public bool Find() {
    int before;
    do {
      before = this._version;
      ++this._round;
      foreach (var global in this._module.Globals)
        if (global.Initializer is { } initializer)
          new JvmWordWalk(this, null).Initialize(global, initializer);
      foreach (var function in this._module.Functions)
        if ((!this._own.Contains(function.Name) || this._arguments.ContainsKey(function.Name)) && this.IsStale(function.Name))
          this.Walk(function);
    } while (this._version != before && this._visits <= this._budget);

    foreach (var (name, walk) in this._walks) {
      this._words[name] = [.. walk.Private().Where(local => this._own.Contains(name) || !this._functions[name].Parameters.Contains(local))];
      this._pairs[name] = [];
    }
    return this._visits <= this._budget;
  }

  private void Changed(object fact) => this._changes[fact] = ++this._version;

  /// <summary>Whether a function was not walked yet, or a fact it read has changed since.</summary>
  private bool IsStale(string function)
    => !this._reads.TryGetValue(function, out var last) || last.Facts.Any(fact => this._changes.GetValueOrDefault(fact) > last.Version);

  private static (string Function, bool IsResult) ResultOf(string function) => (function, true);

  private static (string Function, bool IsResult) ArgumentsOf(string function) => (function, false);

  private void Walk(IrFunction function) {
    this._read = [ArgumentsOf(function.Name)];
    this._reads[function.Name] = (this._version, this._read);
    var walk = this._walks[function.Name] = new JvmWordWalk(this, function);
    walk.Run(this._arguments.GetValueOrDefault(function.Name));
    if (!walk.Returns)
      return;

    var known = this._results.TryGetValue(function.Name, out var before);
    var after = known ? this.Joined(before, walk.Result) : walk.Result;
    if (known && after == before)
      return;

    this._results[function.Name] = after;
    this.Changed(ResultOf(function.Name));
    if (function.ReturnType.IsBigInt && this._values.Contains(function.Name))
      this.Store(after);
  }

  private JvmWholeRange? Joined(JvmWholeRange? before, JvmWholeRange? more)
    => before is not { } a || more is not { } b ? null : this._round > Patience ? a.Widened(b) : a.With(b);

  /// <summary>The integers a constant of the module holds, as a value or in its table; <see langword="null"/> for one of another type.</summary>
  public JvmWholeRange? Constant(IrModuleConst constant) {
    if (!this._constants.TryGetValue(constant, out var range))
      this._constants[constant] = range = (constant.Type.Element ?? constant.Type).Integral is { IsInteger: true } type && constant.Values.Count > 0
        ? constant.Values.Select(value => JvmWholeRange.Of(IrOperators.Number(type, value))).Aggregate((all, value) => all.With(value))
        : null;
    return range;
  }

  /// <summary>Whether the body of a loop writes a variable or a followed field of an arbitrary-precision integer, which more passes may show to be a word.</summary>
  public bool Gathers(IrBlock body) {
    if (!this._gathers.TryGetValue(body, out var gathers))
      this._gathers[body] = gathers = JvmWordWalk.Written([body]).Any(local => local.Type.IsBigInt) || JvmWordWalk.Statements(body).OfType<IrFieldStore>().Any(store => this.IsFollowed(store.Field));
    return gathers;
  }

  /// <summary>Counts an expression visited; <see langword="false"/> when there were too many.</summary>
  public bool Visit() => ++this._visits <= this._budget;

  /// <summary>Takes a number an array, a list, a field or a global gets.</summary>
  public void Store(JvmWholeRange? range) {
    if (!this.HoldsWords || range is { } known && known.IsIn(JvmWholeRange.Word))
      return;

    this.HoldsWords = false;
    this.Changed(nameof(this.HoldsWords));
  }

  /// <summary>Whether what an expression reads is taken as a word: every number the module puts there is one.</summary>
  /// <param name="function">The function; empty for the first value of a global.</param>
  /// <param name="expression">The expression.</param>
  public bool IsWordLoad(string function, IrExpr expression) {
    if (!IsLoad(expression))
      return false;
    var holder = JvmWordArrays.Holder(expression);
    var isKnown = this.Arrays.IsKnown(function, holder);
    this._read.Add(isKnown ? this.Arrays.KeyOf(function, holder) : nameof(this.HoldsWords));
    return isKnown ? this.Arrays.HasWords(function, holder) : this.HoldsWords;
  }

  /// <summary>The numbers the module puts into the field an expression reads, a word at least; <see langword="null"/> for a field that is not followed.</summary>
  public JvmWholeRange? RangeOf(IrFieldLoad load) {
    if (!this.IsFollowed(load.Field))
      return null;
    this._read.Add(RangeFactOf(load.Field.Name));
    return this.RangeOf(load.Field.Name).Range;
  }

  private (JvmWholeRange Range, int Times) RangeOf(string field) => this._ranges.GetValueOrDefault(field, (JvmWholeRange.Word, 0));

  private static (string Field, string Fact) RangeFactOf(string field) => (field, nameof(_ranges));

  /// <summary>
  /// Takes a number a field gets. The step of a generator that masks its state and shifts it goes over 64 bits by as many
  /// as it is shifted, but no further: that shows after a few rounds.
  /// </summary>
  private void Store(string field, JvmWholeRange range) {
    var (known, times) = this.RangeOf(field);
    var grown = times < Growths ? known.With(range) : known.Widened(range);
    if (grown == known)
      return;

    this._ranges[field] = (grown, times + 1);
    this.Changed(RangeFactOf(field));
  }

  /// <summary>Takes a number an array, a field or a global gets that may be one of <see cref="Arrays"/>.</summary>
  /// <param name="function">The function that writes it.</param>
  /// <param name="array">The expression that gives the array, or reads the field or global.</param>
  /// <param name="range">The number.</param>
  public void Store(string function, IrExpr array, JvmWholeRange? range) {
    if (array is IrFieldLoad { Field: var field } && this.IsFollowed(field))
      this.Store(field.Name, range ?? JvmWholeRange.All);
    var isKnown = this.Arrays.IsKnown(function, array);
    if (isKnown && (range is not { } number || !number.IsIn(JvmWholeRange.Word)))
      if (this.Arrays.Widen(function, array))
        this.Changed(this.Arrays.KeyOf(function, array));
    if (!isKnown || this.Arrays.IsShared(function, array))
      this.Store(range);
  }

  /// <summary>Takes the arguments of a call.</summary>
  public void Enter(string function, IReadOnlyList<JvmWholeRange?> arguments) {
    if (!this._own.Contains(function))
      return;

    if (!this._arguments.TryGetValue(function, out var known)) {
      this._arguments[function] = [.. arguments];
      this.Changed(ArgumentsOf(function));
      return;
    }

    for (var index = 0; index < known.Length; ++index)
      if (this.Joined(known[index], arguments[index]) is var joined && joined != known[index]) {
        known[index] = joined;
        this.Changed(ArgumentsOf(function));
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

    this._read.Add(ResultOf(function));
    return (this._results.TryGetValue(function, out var result), result);
  }

  /// <summary>Whether a type is an array or a list of arbitrary-precision integers, or one of such.</summary>
  private static bool Holds(IrType type) => type.Element is { } element && (element.IsBigInt || Holds(element));

}
