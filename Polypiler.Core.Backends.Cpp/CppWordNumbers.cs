using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The part of O0030 for numbers nothing but words is read of, or nothing but words written to (#3605): variables,
/// parameters and results of type <c>f64</c>, the fields nobody else names (#4292) and the elements of arrays and lists of
/// them, those in variables of the module among them (#4840), followed through the calls of the module. <c>ToInt32</c> and <c>ToUint32</c> depend on a number modulo 2^32 alone, so a number only they read may be
/// held as what they make of it, whatever it is; and one that is only ever given integers of one type is that integer to
/// every reader. Arrays and lists that may be the same object are one. What is read and written is collected first; then
/// what does not hold is given up until all that is left holds together, and saves conversions.
/// </summary>
internal static partial class CppWordNumbers {

  /// <summary>The most times a module is gone through; one is enough for nearly all.</summary>
  private const int Rounds = 8;

  /// <summary>The most loops around a place that make it count for more.</summary>
  private const int Deepest = 5;

  /// <summary>The expressions a copy of a function may have for every conversion it saves.</summary>
  private const int Size = 16;

  /// <summary>How a number is read.</summary>
  private enum Use {

    /// <summary>By nobody: the statement leaves it.</summary>
    None,

    /// <summary>As the word <c>ToInt32</c> or <c>ToUint32</c> makes of it.</summary>
    Word,

    /// <summary>Converted to an integer, which does something else with a number that is none.</summary>
    Integer,

    /// <summary>Compared with an integer or a constant, which integers do as well.</summary>
    Compared,

    /// <summary>As the float it is.</summary>
    Float

  }

  /// <summary>What a number may hold, apart from 0 to 2^31 - 1.</summary>
  [Flags]
  private enum Held {

    None = 0,

    /// <summary>Integers from -2^31 to -1.</summary>
    Negative = 1,

    /// <summary>Integers from 2^31 to 2^32 - 1.</summary>
    Large = 2,

    /// <summary>Anything else: a fraction, a larger number, <c>-0</c>, a NaN.</summary>
    Any = 4

  }

  /// <summary>Where a number is read or written: the body, and the loops around it there.</summary>
  private sealed record Place(Body Body, int Depth) {

    /// <summary>How much a conversion there counts: 8 times as much for every loop, those around the calls of the function among them.</summary>
    public long Weight => 1L << (3 * Math.Min(this.Body.Depth + this.Depth, Deepest));

  }

  /// <summary>A read of a number: written to another one, or used.</summary>
  private sealed record Read(Number? Target, Use Use, Place Place);

  /// <summary>A value written to a number: that of another one, or what an expression may give; and the conversions it costs as a float.</summary>
  private sealed record Write(Number? Source, Held Held, long Cost, Place Place);

  /// <summary>A variable, a parameter or a result, or all the elements of the arrays that may be one.</summary>
  private sealed class Number {

    private Number? _same;

    public Number Root => this._same is null ? this : this._same = this._same.Root;

    /// <summary>Whether something the walk does not follow reads or writes it.</summary>
    public bool IsPinned { get; set; }

    /// <summary>Leaves it as it is, with all it is one with.</summary>
    public void Pin() => this.Root.IsPinned = true;

    /// <summary>Whether it is what a parameter that keeps its type holds in the function: a variable more, which has to save something.</summary>
    public bool IsEntered { get; init; }

    public List<Read> Reads { get; private set; } = [];

    public List<Write> Writes { get; private set; } = [];

    /// <summary>The bodies it is a parameter or the result of.</summary>
    public HashSet<Body> Signatures { get; private set; } = [];

    /// <summary>What it may hold, as far as it is settled.</summary>
    public Held Held { get; set; }

    /// <summary>The integer type it becomes; <see langword="null"/> where it stays.</summary>
    public IrType? Type { get; set; }

    /// <summary>Whether every value is one of <see cref="Integer"/>.</summary>
    public bool IsExact => this.Held is Held.None or Held.Negative or Held.Large;

    /// <summary>Whether it may be of either type: every value fits both, or it is only read as a word.</summary>
    public bool IsOfEither => this.Held is Held.None || !this.IsExact;

    /// <summary>The type of the integers among the values.</summary>
    public IrType Integer => this.Held is Held.None || (this.Held & (Held.Negative | Held.Large)) == Held.Negative ? IrType.I32 : IrType.U32;

    /// <summary>Takes two for one.</summary>
    public static Number Join(Number first, Number second) {
      var (kept, other) = (first.Root, second.Root);
      if (ReferenceEquals(kept, other))
        return kept;

      kept.IsPinned |= other.IsPinned;
      kept.Reads.AddRange(other.Reads);
      kept.Writes.AddRange(other.Writes);
      kept.Signatures.UnionWith(other.Signatures);
      (other.Reads, other.Writes, other.Signatures, other._same) = ([], [], [], kept);
      return kept;
    }

  }

  /// <summary>The module with the numbers that are words held in integers.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    // What became an integer may make the next change worth it, which it did not before.
    for (var round = 0; round < Rounds && (module.Functions.Any(function => function.Locals.Concat(function.Parameters).Any(local => IsFollowed(local.Type))) || module.Types.Any(type => type.Fields.Any(field => IsFollowed(field.Type))) || module.Globals.Any(global => IsList(global.Type))); ++round) {
      var lowered = new Calls(module).Lowered();
      if (ReferenceEquals(lowered, module))
        break;

      module = lowered;
    }

    return module;
  }

  /// <summary>Whether a type is an array or a list of floats, or one of such (#4842): the floats of all its rows are one number.</summary>
  private static bool IsList(IrType type) => (type.IsArray || type.IsList) && IsFollowed(type.Element!);

  /// <summary>Whether the elements of an array or a list are its numbers, and no rows of them.</summary>
  private static bool IsFlat(IrType type) => type.Element == IrType.F64;

  private static bool IsFollowed(IrType type) => type == IrType.F64 || IsList(type);

  /// <summary>The type of what a number was, with integers in it.</summary>
  private static IrType Of(IrType type, IrType integer) => type.IsArray ? IrType.Array(Of(type.Element!, integer)) : type.IsList ? IrType.List(Of(type.Element!, integer)) : integer;

  /// <summary>The functions of a module and which body a call goes to.</summary>
  private sealed class Calls {

    private readonly IrModule _module;

    /// <summary>The whole numbers the floats made of integers can be.</summary>
    public CppWholeTrees Whole { get; }

    /// <summary>The functions that give back their argument, or throw where it has a fraction (#4751).</summary>
    public HashSet<string> Tests { get; }

    /// <summary>The functions that copy an array into one of another type.</summary>
    public Copies Copies { get; }

    /// <summary>The numbers whose values are copied into a new array, and those they are copied to.</summary>
    public List<(Number From, Number To)> Flows { get; } = [];

    /// <summary>The functions by name, each with the body that is there anyway.</summary>
    private readonly Dictionary<string, Body> _originals = new(StringComparer.Ordinal);

    /// <summary>The copies of the functions that have to stay, by the name of the function.</summary>
    private readonly Dictionary<string, Body> _copies = new(StringComparer.Ordinal);

    /// <summary>The functions a copy may be made of.</summary>
    private readonly HashSet<string> _copied = new(StringComparer.Ordinal);

    /// <summary>The fields only the module reads and writes.</summary>
    private readonly Dictionary<IrField, Number> _fields = new(ReferenceEqualityComparer.Instance);

    /// <summary>The fields that hold integers, by what they were.</summary>
    private readonly Dictionary<IrField, IrField> _retyped = new(ReferenceEqualityComparer.Instance);

    /// <summary>The numbers in the arrays and lists of the variables only the module names, by the name of the variable (#4840).</summary>
    private readonly Dictionary<string, Number> _globals = new(StringComparer.Ordinal);

    /// <summary>The variables of the module that changed, by their names.</summary>
    private readonly Dictionary<string, IrGlobal> _changed = new(StringComparer.Ordinal);

    /// <summary>The first values of the variables of the module, each as a function that assigns it, in the order of the variables.</summary>
    private readonly IReadOnlyList<Body> _first;

    /// <summary>What <see cref="IsSmall"/> found, by the function and its arguments.</summary>
    private readonly Dictionary<(string Function, string Arguments), bool> _small = [];

    /// <summary>The copies something calls that are still to be walked.</summary>
    private readonly Queue<Body> _pending = [];

    public Calls(IrModule module) {
      this._module = module;
      this.Whole = new(module);
      this.Copies = new(module);
      this.Tests = module.Functions.Where(CppWordFacts.IsIntegerTest).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
      var classes = module.Types.OfType<IrClassType>().ToList();
      foreach (var field in classes.Where(type => type is { IsRecord: false, IsLibrary: false, IsShape: false, HasValue: false }).SelectMany(type => type.Fields.Where(field => IsFollowed(field.Type) && type.PropertyOf(field) is null && CppWordFacts.IsInternal(field.Visibility, field.Name))))
        if (CppWordClasses.CanChange(module, other => ReferenceEquals(other, field)))
          this._fields.Add(field, new());
      var methods = classes.SelectMany(type => type.Methods).ToLookup(method => method.Function, StringComparer.Ordinal);
      // The code of a library stays what its notices name, and a constructor is called by what makes an object.
      var left = module.Implementations.Select(pair => pair.Function).Concat(classes.SelectMany(type => type.Constructors).Select(constructor => constructor.Function)).ToHashSet(StringComparer.Ordinal);
      var named = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).SelectMany(Elsewhere).Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).SelectMany(Elsewhere)).ToHashSet(StringComparer.Ordinal);
      var ofClasses = classes.SelectMany(type => type.StaticFields).Select(global => global.Name).ToHashSet(StringComparer.Ordinal);
      foreach (var global in module.Globals.Where(global => IsList(global.Type) && !global.IsPublic && !ofClasses.Contains(global.Name)))
        this._globals.Add(global.Name, new());
      this._first = [.. module.Globals.Select(global => new Body(new("", false, IrType.Void, [], [], new(global.Initializer is { } value ? [new IrGlobalAssign(global, value)] : [])), this, false, false, false))];
      foreach (var function in module.Functions) {
        var isMethod = methods.Contains(function.Name);
        // What copies an array is asked for by the types of each call.
        var isFixed = this.Copies.Widened(function.Name) is not null || function.IsPublic || function.Defaults.Count > 0 || left.Contains(function.Name) || named.Contains(function.Name) || methods[function.Name].Any(method => method.IsVirtual || method.Kind != IrMethodKind.Method || method.Implements.Count > 0);
        var isCopied = isFixed && this.Copies.Widened(function.Name) is null && !isMethod && !left.Contains(function.Name) && Signature(function).Any(IsFollowed);
        if (isCopied)
          this._copied.Add(function.Name);
        this._originals.Add(function.Name, new(function, this, isFixed, left.Contains(function.Name), isCopied && Signature(function).Any(IsList)));
      }
    }

    /// <summary>What a field holds; <see langword="null"/> for one that stays.</summary>
    public Number? Field(IrField field) => this._fields.GetValueOrDefault(field)?.Root;

    /// <summary>The field that holds integers in place of another one, or that one.</summary>
    public IrField Now(IrField field) => this._retyped.GetValueOrDefault(field, field);

    /// <summary>What the array or the list of a variable of the module holds; <see langword="null"/> for one that stays.</summary>
    public Number? Table(IrGlobal global) => this._globals.GetValueOrDefault(global.Name)?.Root;

    /// <summary>What a variable of the module is now: one of integers, or with another first value.</summary>
    public IrGlobal Now(IrGlobal global) => this._changed.GetValueOrDefault(global.Name, global);

    private static IEnumerable<IrType> Signature(IrFunction function) => function.Parameters.Select(parameter => parameter.Type).Append(function.ReturnType);

    /// <summary>The functions a node names in another way than by a direct call the walk sees.</summary>
    private static IEnumerable<string> Elsewhere(IrExpr node) => node switch {
      IrLambda lambda => IrTree.Nodes(lambda.Body).Select(Name).OfType<string>(),
      IrCall or IrMethodCall { Kind: IrMethodCallKind.Direct } => [],
      _ => Name(node) is { } name ? [name] : []
    };

    public static string? Name(IrExpr node) => node switch {
      IrCall call => call.Function,
      IrMethodCall call => call.Method.Function,
      IrFunctionRef reference => reference.Function,
      IrBoundMethod bound => bound.Method.Function,
      _ => null
    };

    /// <summary>
    /// The body a call goes to; <see langword="null"/> for a function of the library. One that stays for the callers of the
    /// package calls what stays as well: the arrays they give it hold floats.
    /// </summary>
    /// <param name="caller">The body of the call.</param>
    /// <param name="name">The function.</param>
    public Body? Called(Body caller, string name) {
      if (!this._originals.TryGetValue(name, out var original))
        return null;

      if (!this._copied.Contains(name) || caller.IsKept)
        return original;

      if (!this._copies.TryGetValue(name, out var copy)) {
        this._copies.Add(name, copy = new(original.Function, this, false, false, false));
        this._pending.Enqueue(copy);
      }

      return copy;
    }

    public IrModule Lowered() {
      foreach (var body in this._originals.Values.Concat(this._first))
        body.Walk();
      while (this._pending.TryDequeue(out var copy))
        copy.Walk();
      this.Deepen();

      this.Choose([.. this._originals.Values.Concat(this._copies.Values).Concat(this._first).SelectMany(body => body.Numbers).Concat(this._fields.Values).Concat(this._globals.Values).Select(number => number.Root).Distinct()]);
      foreach (var (field, number) in this._fields)
        if (number.Root.Type is { } type)
          this._retyped.Add(field, field with { Type = Of(field.Type, type) });

      var names = this._module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
      foreach (var (function, copy) in this._copies.Where(pair => pair.Value.IsChanged)) {
        copy.Name = $"{function}$words";
        for (var number = 2; !names.Add(copy.Name); ++number)
          copy.Name = $"{function}$words{number}";
      }

      // A first value reads only the variables in front of its own.
      var first = new List<IrFunction>();
      foreach (var (global, body) in this._module.Globals.Zip(this._first)) {
        var value = body.Lowered();
        first.Add(value);
        if (this.Table(global)?.Type is { } type)
          this._changed.Add(global.Name, global with { Type = Of(global.Type, type), Initializer = Value(value) });
        else if (!ReferenceEquals(value, body.Function))
          this._changed.Add(global.Name, global with { Initializer = Value(value) });
      }

      // A copy only the copy of a function calls that has none in the end is called by nobody.
      var written = this._originals.Values.ToDictionary(body => body, body => body.Lowered());
      var pending = new Queue<IrFunction>(written.Values.Concat(first));
      var copies = this._copies.Values.Where(copy => copy.IsChanged).ToDictionary(copy => copy.Name, StringComparer.Ordinal);
      while (pending.TryDequeue(out var function))
        foreach (var name in IrTree.Nodes(function.Body).OfType<IrCall>().Select(call => call.Function))
          if (copies.TryGetValue(name, out var copy) && !written.ContainsKey(copy)) {
            written.Add(copy, copy.Lowered() with { Name = name, IsPublic = false, Defaults = [], OverloadOf = null });
            pending.Enqueue(written[copy]);
          }

      if (this._changed.Count == 0 && this._originals.Values.All(body => ReferenceEquals(written[body], body.Function)))
        return this._module;

      IReadOnlyList<IrGlobal> globals = [.. this._module.Globals.Select(this.Now)];
      return CppWordClasses.Run(this._module with { Globals = globals, Functions = this.Copies.Called(globals, [.. this._module.Functions.SelectMany(function => new[] { this._originals[function.Name], this._copies.GetValueOrDefault(function.Name) }).Where(body => body is not null && written.ContainsKey(body)).Select(body => written[body!])]) }, this._retyped);
    }

    private static IrExpr? Value(IrFunction first) => first.Body.Statements is [IrGlobalAssign assignment] ? assignment.Value : null;

    /// <summary>Counts the loops around the calls of every body.</summary>
    private void Deepen() {
      var pending = new Queue<Body>(this._originals.Values.Concat(this._copies.Values).Concat(this._first));
      while (pending.TryDequeue(out var caller))
        foreach (var (callee, depth) in caller.Sites)
          if (Math.Min(caller.Depth + depth, Deepest) is var around && around > callee.Depth) {
            callee.Depth = around;
            pending.Enqueue(callee);
          }
    }

    /// <summary>Whether a function returns nothing but numbers from 0 to 2^31 - 1 for arguments some of which are such numbers.</summary>
    /// <param name="name">The function.</param>
    /// <param name="arguments">Which of the arguments are.</param>
    public bool IsSmall(string name, IReadOnlyList<bool> arguments) {
      var key = (name, string.Concat(arguments.Select(argument => argument ? '1' : '0')));
      if (this._small.TryGetValue(key, out var known) || !this._originals.TryGetValue(name, out var body))
        return known;

      // A function that calls itself meets this.
      this._small[key] = false;
      return this._small[key] = body.IsSmall(arguments);
    }

    /// <summary>Chooses the numbers that become integers.</summary>
    private void Choose(IReadOnlyList<Number> numbers) {
      var chosen = numbers.Where(number => !number.IsPinned).ToHashSet();
      while (true) {
        Settle(chosen);
        var given = chosen.Where(number => !Holds(number, chosen) || Kept(number, chosen) < (number.IsEntered ? 1 : 0)).ToList();
        if (given.Count == 0)
          given = [.. Groups(chosen).Where(group => group.Sum(number => Saved(number, chosen)) <= group.SelectMany(number => number.Signatures).Distinct().Where(this._copies.ContainsValue).Sum(copy => copy.Size / Size)).SelectMany(group => group)];
        if (given.Count == 0)
          break;

        chosen.ExceptWith(given);
      }

      foreach (var number in chosen)
        number.Type = number.Integer;

      // A copy between two types of integers converts them: where one of both fits either type, it takes that of the other.
      while (this.Flows.Select(flow => (From: flow.From.Root, To: flow.To.Root)).FirstOrDefault(flow => flow.From.Type is { } from && flow.To.Type is { } to && from != to && (from == IrType.I32 ? flow.From : flow.To).IsOfEither) is ( { } first, { } second))
        first.Type = second.Type = IrType.U32;
    }

    /// <summary>Finds what the numbers may hold: what is written to them, found to a fixed point.</summary>
    private static void Settle(HashSet<Number> chosen) {
      foreach (var number in chosen)
        number.Held = Held.None;

      bool more;
      do {
        more = false;
        foreach (var number in chosen) {
          var held = number.Writes.Aggregate(number.Held, (all, write) => all | (write.Source?.Root is not { } source ? write.Held : chosen.Contains(source) ? source.Held : Held.Any));
          more |= held != number.Held;
          number.Held = held;
        }
      } while (more);
    }

    private static bool Holds(Number number, HashSet<Number> chosen)
      => number.IsExact || number.Reads.All(read => read.Target is { } target ? chosen.Contains(target.Root) : read.Use is Use.None or Use.Word);

    /// <summary>
    /// The conversions a number saves as an integer, those of loops counted higher: one of an integer to a float is 1,
    /// one of a float to an integer 2, a function in Go.
    /// </summary>
    private static long Saved(Number number, HashSet<Number> chosen)
      => number.Reads.Sum(read => read.Target is { } target ? chosen.Contains(target.Root) ? 0 : -read.Place.Weight : read.Use switch { Use.Word or Use.Integer => 2, Use.Float => -1, _ => 0 } * read.Place.Weight)
        + number.Writes.Sum(write => write.Source is { } source ? chosen.Contains(source.Root) ? 0 : -2 * write.Place.Weight : write.Cost * write.Place.Weight);

    /// <summary>What a number saves, and what it would cost those it is written to and from to do without it.</summary>
    private static long Kept(Number number, HashSet<Number> chosen)
      => Saved(number, chosen)
        + number.Reads.Where(read => read.Target is { } target && chosen.Contains(target.Root)).Sum(read => 2 * read.Place.Weight)
        + number.Writes.Where(write => write.Source is { } source && chosen.Contains(source.Root)).Sum(write => write.Place.Weight);

    /// <summary>The numbers that are written to one another.</summary>
    private static IEnumerable<List<Number>> Groups(HashSet<Number> chosen) {
      var seen = new HashSet<Number>();
      foreach (var first in chosen.Where(seen.Add)) {
        var group = new List<Number> { first };
        for (var index = 0; index < group.Count; ++index)
          group.AddRange(group[index].Reads.Select(read => read.Target).Concat(group[index].Writes.Select(write => write.Source)).OfType<Number>().Select(number => number.Root).Where(number => chosen.Contains(number) && seen.Add(number)));
        yield return group;
      }
    }

  }

}
