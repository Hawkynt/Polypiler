using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Interprocedural;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0062 the Go backend runs over a whole module (#3924): integers of any size that are words of 64 bits, as a
/// hash in JavaScript has them that computes with <c>BigInt</c> under a mask, are <c>uint64</c>. Two kinds of places hold one:
/// <list type="bullet">
/// <item>One whose every value is in <c>[0, 2^64)</c>, by the masks, the types, the ranges and the counted loops that make it.</item>
/// <item>One of which every read needs the low 64 bits alone: they depend on the low 64 bits of the operands of
/// <c>+ - *</c>, <c>&amp; | ^</c>, <c>-</c>, <c>~</c> and a shift to the left (the lemma of demanded bits, O0062).</item>
/// </list>
/// A place is a variable, a parameter, a result, an unexported field, a global (#3936), or all elements of the arrays and lists that may be one object. Both kinds
/// are the largest set that agrees with itself: all places at first, less every one a write or a read refutes. Converted
/// from the words of the C++ backend (#3626); arrays are followed as in <see cref="GoWordNumbers"/>.
/// </summary>
public static partial class GoBigWords {

  /// <summary>The most statements the range analysis of a function visits.</summary>
  private const long Budget = 20_000;

  /// <summary>The bits of a word.</summary>
  private const int WordBits = 64;

  /// <summary>A variable, a parameter or a result, or all the elements of the arrays that may be one.</summary>
  private sealed class Place {

    private Place? _same;

    public Place Root => this._same is null ? this : this._same = this._same.Root;

    /// <summary>Whether something the walk does not follow reads or writes it.</summary>
    public bool IsPinned { get; set; }

    /// <summary>Whether every value is a word.</summary>
    public bool IsExact { get; set; }

    /// <summary>Whether every read needs the low 64 bits alone.</summary>
    public bool IsLow { get; set; }

    /// <summary>Whether it is held in a <c>uint64</c>.</summary>
    public bool IsWord => this.IsExact || this.IsLow;

    /// <summary>The values written to it, with the function they stand in.</summary>
    public List<(Body Body, IrExpr Value)> Writes { get; private set; } = [];

    /// <summary>Takes two for one.</summary>
    public static void Join(Place first, Place second) {
      var (kept, other) = (first.Root, second.Root);
      if (ReferenceEquals(kept, other))
        return;

      kept.IsPinned |= other.IsPinned;
      kept.Writes.AddRange(other.Writes);
      (other.Writes, other._same) = ([], kept);
    }

  }

  /// <summary>The module with its words in <c>u64</c>.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it computes nothing of any size that is a word.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Any(IsOperator) ? new Calls(module).Lowered() : module;
  }

  private static bool IsOperator(IrExpr node) => node is IrBinary { Left.Type.IsBigInt: true } or IrUnary { Type.IsBigInt: true };

  /// <summary>Whether a type is <c>bigint</c>, or an array or a list of such.</summary>
  private static bool IsFollowed(IrType type) => type.IsBigInt || IsArray(type);

  private static bool IsArray(IrType type) => (type.IsArray || type.IsList) && type.Element is { } element && IsFollowed(element);

  /// <summary>The type of what is followed, with words in it.</summary>
  private static IrType Of(IrType type) => type.IsArray ? IrType.Array(Of(type.Element!)) : type.IsList ? IrType.List(Of(type.Element!)) : IrType.U64;

  /// <summary>
  /// The integer or the <c>number</c> behind the conversions that keep it, and behind the function that throws where a
  /// <c>number</c> has a fraction, as <c>BigInt(64 - n)</c> has it. One of 64 bits may have been rounded on the way.
  /// </summary>
  private static IrExpr Carried(IrExpr value, IReadOnlyDictionary<string, IrFunction> functions) => value switch {
    IrConvert { Operand: { Type: { IsInteger: true } or { IsFloat: true } or { IsBigInt: true } } operand } => Carried(operand, functions),
    IrCall { Arguments: [var argument] } call when functions.GetValueOrDefault(call.Function) is { } function && IsIntegerTest(function) => Carried(argument, functions),
    _ => value
  };

  /// <summary>An integer of 32 bits or fewer without conversions that lead back to its own type; any other expression as it is.</summary>
  /// <param name="value">The expression.</param>
  /// <param name="functions">The functions of the module by name.</param>
  internal static IrExpr Unconverted(IrExpr value, IReadOnlyDictionary<string, IrFunction> functions)
    => Carried(value, functions) is { Type: { IsInteger: true, Bits: <= 32 } type } carried && type == value.Type && IsKept(value, carried) ? carried : value;

  /// <summary>Whether every type an integer goes through holds all values of its own.</summary>
  private static bool IsKept(IrExpr value, IrExpr carried) => ReferenceEquals(value, carried) || (value switch {
    IrConvert { Type: var type, Operand: var operand } => (type.IsBigInt || type == IrType.F64 || (type.IsInteger && ValueRange.Of(type).Covers(ValueRange.Of(carried.Type)))) && IsKept(operand, carried),
    IrCall { Arguments: [var argument] } => IsKept(argument, carried),
    _ => false
  });

  /// <summary>Whether a function gives its argument back, or throws where that has a fraction; where every caller hands it an integer, the test is gone (#4307).</summary>
  internal static bool IsIntegerTest(IrFunction function) {
    if (function is not { Parameters: [var number], Body.Statements: { Count: 1 or 2 } body } || body[^1] is not IrReturn { Value: { } given } || !Is(given))
      return false;

    return body.Count == 1 || (body[0] is IrIf { Condition: IrBinary { Op: IrBinaryOp.NotEqual, Left: IrIntrinsic { Op: IrIntrinsicOp.Truncate, Arguments: [var cut] }, Right: var whole }, Then.Statements: [IrThrow], Else: null } && Is(cut) && Is(whole));

    bool Is(IrExpr value) => value is IrLocalRef { Local: var read } ? read == number : value is IrConvert { Type.Kind: IrTypeKind.F64, Operand: var operand } && Is(operand);
  }

  /// <summary>The functions of a module and which body a call goes to.</summary>
  private sealed partial class Calls {

    private readonly IrModule _module;

    /// <summary>The functions by name, each with the body that is there anyway.</summary>
    private readonly Dictionary<string, Body> _originals = new(StringComparer.Ordinal);

    /// <summary>The copies of the functions that have to stay, by the name of the function.</summary>
    private readonly Dictionary<string, Body> _copies = new(StringComparer.Ordinal);

    /// <summary>The functions a copy may be made of.</summary>
    private readonly HashSet<string> _copied = new(StringComparer.Ordinal);

    /// <summary>The copies something calls that are still to be walked.</summary>
    private readonly Queue<Body> _pending = [];

    /// <summary>The methods that are called on an object, and the constructors: their first parameter is the object.</summary>
    private readonly HashSet<string> _receiving;

    /// <summary>Whether a function of the module works on an object.</summary>
    public bool HasReceiver(string function) => this._receiving.Contains(function);

    /// <summary>The functions by name.</summary>
    public IReadOnlyDictionary<string, IrFunction> Functions { get; }

    /// <summary>Whether a place turned out to be none that is read low since this was last asked.</summary>
    public bool IsRefuted { get; set; }

    public Calls(IrModule module) {
      this._module = module;
      this.Functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
      var classes = module.Types.OfType<IrClassType>().ToList();
      this._receiving = classes.SelectMany(type => type.Methods.Where(method => !method.IsStatic).Select(method => method.Function).Concat(type.Constructors.Select(constructor => constructor.Function))).ToHashSet(StringComparer.Ordinal);
      var methods = classes.SelectMany(type => type.Methods).ToLookup(method => method.Function, StringComparer.Ordinal);
      // The code of a library stays what its notices name, and a constructor is called by what makes an object.
      var left = module.Implementations.Select(pair => pair.Function).Concat(classes.SelectMany(type => type.Constructors).Select(constructor => constructor.Function)).ToHashSet(StringComparer.Ordinal);
      var named = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).SelectMany(Elsewhere).Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).Select(Name).OfType<string>()).ToHashSet(StringComparer.Ordinal);
      foreach (var function in module.Functions) {
        var isMethod = methods.Contains(function.Name);
        var isFixed = function.IsPublic || function.Defaults.Count > 0 || left.Contains(function.Name) || named.Contains(function.Name)
          || methods[function.Name].Any(method => method.IsVirtual || GoEmitter.IsExported(method.Name, method.Visibility) || method.Kind != IrMethodKind.Method || method.Implements.Count > 0);
        var signature = function.Parameters.Select(parameter => parameter.Type).Append(function.ReturnType).ToList();
        var isCopied = isFixed && !isMethod && !left.Contains(function.Name) && signature.Any(IsFollowed);
        if (isCopied)
          this._copied.Add(function.Name);
        this._originals.Add(function.Name, new(function, this, isFixed, isCopied && signature.Any(IsArray)));
      }

      this.Share(classes);
    }

    /// <summary>The functions a node names in another way than by a direct call the walk sees.</summary>
    private static IEnumerable<string> Elsewhere(IrExpr node) => node switch {
      IrLambda lambda => IrTree.Nodes(lambda.Body).Select(Name).OfType<string>(),
      IrCall or IrMethodCall { Kind: IrMethodCallKind.Direct } => [],
      _ => Name(node) is { } name ? [name] : []
    };

    private static string? Name(IrExpr node) => node switch {
      IrCall call => call.Function,
      IrMethodCall call => call.Method.Function,
      IrFunctionRef reference => reference.Function,
      IrBoundMethod bound => bound.Method.Function,
      _ => null
    };

    /// <summary>
    /// The body a call goes to; <see langword="null"/> for a function of the library. One that stays for the callers of the
    /// package calls what stays as well where an array is given: the ones they give it hold numbers of any size.
    /// </summary>
    /// <param name="caller">The body of the call.</param>
    /// <param name="call">The call.</param>
    public Body? Called(Body caller, IrExpr call) {
      var name = call switch { IrCall { Function: var function } => function, IrMethodCall { Kind: IrMethodCallKind.Direct } method => method.Method.Function, _ => null };
      if (name is null || !this._originals.TryGetValue(name, out var original))
        return null;

      if (!this._copied.Contains(name) || caller.IsKept)
        return original;

      if (!this._copies.TryGetValue(name, out var copy)) {
        this._copies.Add(name, copy = new(this.Functions[name], this, false, false));
        this._pending.Enqueue(copy);
      }

      return copy;
    }

    public IrModule Lowered() {
      foreach (var body in this._originals.Values.Concat(this._initializers.Values))
        body.Walk();
      while (this._pending.TryDequeue(out var copy))
        copy.Walk();
      this.Choose();

      var names = this.Functions.Keys.ToHashSet(StringComparer.Ordinal);
      foreach (var (function, copy) in this._copies.Where(pair => pair.Value.IsChanged)) {
        copy.Name = $"{function}$words";
        for (var number = 2; !names.Add(copy.Name); ++number)
          copy.Name = $"{function}$words{number}";
      }

      // A copy only the copy of a function calls that has none in the end is called by nobody.
      var written = this._originals.Values.ToDictionary(body => body, body => body.Lowered());
      var initializers = this._initializers.ToDictionary(pair => pair.Key, pair => pair.Value.Lowered(), StringComparer.Ordinal);
      var pending = new Queue<IrFunction>(written.Values.Concat(initializers.Values));
      var copies = this._copies.Values.Where(copy => copy.IsChanged).ToDictionary(copy => copy.Name, StringComparer.Ordinal);
      while (pending.TryDequeue(out var function))
        foreach (var name in IrTree.Nodes(function.Body).OfType<IrCall>().Select(call => call.Function))
          if (copies.TryGetValue(name, out var copy) && !written.ContainsKey(copy)) {
            written.Add(copy, copy.Lowered() with { Name = name, IsPublic = false, Defaults = [], OverloadOf = null });
            pending.Enqueue(written[copy]);
          }

      if (this._originals.Values.All(body => ReferenceEquals(written[body], body.Function)))
        return this.Shared(initializers, this._module);

      return this.Shared(initializers, this._module with { Functions = [.. this._module.Functions.SelectMany(function => new[] { this._originals[function.Name], this._copies.GetValueOrDefault(function.Name) }).Where(body => body is not null && written.ContainsKey(body)).Select(body => written[body!])] });
    }

    /// <summary>Finds the places that hold words.</summary>
    private void Choose() {
      var bodies = this._originals.Values.Concat(this._copies.Values).Concat(this._initializers.Values).ToList();
      var places = bodies.SelectMany(body => body.Places).Concat(this._fields.Values).Concat(this._globals.Values).Select(place => place.Root).Distinct().Where(place => !place.IsPinned).ToList();
      foreach (var place in places)
        place.IsExact = true;
      List<Place> refuted;
      do {
        refuted = [.. places.Where(place => place.IsExact && !place.Writes.TrueForAll(write => write.Body.IsWord(write.Value)))];
        refuted.ForEach(place => place.IsExact = false);
      } while (refuted.Count > 0);

      foreach (var place in places)
        place.IsLow = !place.IsExact;
      do {
        this.IsRefuted = false;
        bodies.ForEach(body => body.Read());
      } while (this.IsRefuted);
    }

  }

  /// <summary>The module without the functions of <c>bigint</c> whose last call is written as an operator or goes to a copy.</summary>
  /// <param name="before">The module before.</param>
  /// <param name="after">The module after.</param>
  /// <returns>The module rebuilt, or the one given where nothing lost its last call.</returns>
  public static IrModule WithoutEmptied(IrModule before, IrModule after) {
    var reached = ModuleReachability.Compute(before).LiveFunctions;
    var roots = before.Functions.Where(function => !reached.Contains(function)).Select(function => function.Name);
    var kept = ModuleReachability.Compute(after, roots).LiveFunctions;
    return kept.Count == after.Functions.Count ? after : after with { Functions = [.. after.Functions.Where(kept.Contains)] };
  }

}
