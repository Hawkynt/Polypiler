using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0030 that reads the fields of classes (#4059): an <c>f64</c> field no caller of the package sees, every
/// value of which is a whole number, is an <c>i32</c> or an <c>i64</c>, and so are the variables that move with it.
/// The block a hash fills, <c>take = min(blockSize - this.pending, total - offset)</c>, needs more than intervals for that:
/// <c>take + pending</c> is at most the size of the block, and <c>take + offset</c> the length. Such sums are kept as
/// comparisons of places, and <c>pending &lt;= blockSize</c> is shown of every object: each value written keeps it.
/// <see cref="GoFloatCounters"/> runs behind it and finds integers where it read a float.
/// </summary>
public static partial class GoWholeFields {

  /// <summary>The bound no value reaches: from here on a double skips integers.</summary>
  private static readonly Int128 _limit = (Int128)1 << 53;

  /// <summary>The rounds after which an interval that still grows takes the next step at once: the end of an <c>i32</c>, then nothing.</summary>
  private const int Rounds = 4;

  /// <summary>How often the values are looked at once more when nothing grows any longer: a bound goes from a field to a variable and on to a counter.</summary>
  private const int Narrowings = 3;

  /// <summary>Makes the fields that hold whole numbers integers.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var fields = new Fields(module);
    return fields.IsNone ? module : fields.Lowered();
  }

  /// <summary>The whole numbers a place ever holds, found from below; <see langword="null"/> where one of them may be none.</summary>
  private sealed class Held(Interval? first) {

    private readonly Interval? _first = first;

    private int _grown;

    /// <summary>The values seen since <see cref="Again"/>; <see langword="null"/> while they are added to what is known.</summary>
    private Held? _seen;

    public Interval? Interval { get; private set; } = first;

    /// <summary>Begins to look at the values once more: what grew in large steps may have gone too far.</summary>
    public void Again() => this._seen = this.Interval is null ? null : new(this._first);

    /// <summary>Keeps what was seen since then.</summary>
    public void Narrow() {
      if (this._seen is { Interval: { } less })
        this.Interval = less;
      this._seen = null;
    }

    /// <summary>Takes another value.</summary>
    /// <returns>Whether that is more than was known.</returns>
    public bool With(Interval? value) {
      if (this._seen is { } seen) {
        seen.Interval = value is { } more ? seen.Interval?.With(more) : null;
        return false;
      }

      if (this.Interval is not { } before)
        return false;

      Interval? all = value is { } other ? before.With(other) : null;
      if (all == before)
        return false;

      this.Interval = all is { } grown && ++this._grown > Rounds ? this._grown > 2 * Rounds ? null : grown.With(new(grown.Low < before.Low ? int.MinValue : grown.Low, grown.High > before.High ? int.MaxValue : grown.High)) : all;
      return true;
    }

  }

  /// <summary>The fields of a module no caller of the package can name, and what they hold.</summary>
  private sealed partial class Fields {

    private readonly IrModule _module;
    private readonly IReadOnlyList<Body> _bodies;
    private readonly Dictionary<IrField, Held> _held = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Interval> _globals = new(StringComparer.Ordinal);

    /// <summary>The integer fields nothing but the constructors of their class write.</summary>
    private readonly HashSet<IrField> _settled = new(ReferenceEqualityComparer.Instance);

    /// <summary>The settled fields of the same object no value of a field is above, as far as every write seen keeps that.</summary>
    private readonly Dictionary<IrField, List<IrField>> _bounds = new(ReferenceEqualityComparer.Instance);

    /// <summary>The functions that are one <c>return</c>.</summary>
    private readonly Dictionary<string, Body> _operators = new(StringComparer.Ordinal);

    /// <summary>How many calls of them are being looked into.</summary>
    private int _asked;

    private readonly Dictionary<string, Body> _named = new(StringComparer.Ordinal);

    private readonly Dictionary<IrField, IrField> _retyped = new(ReferenceEqualityComparer.Instance);

    public Fields(IrModule module) {
      this._module = module;
      var classes = module.Types.OfType<IrClassType>().ToList();
      var bases = classes.Select(type => type.Base).OfType<IrClassType>().ToHashSet();
      var own = classes.Where(type => !type.IsLibrary && !type.IsRecord && (bases.Contains(type) || !GoEmitter.IsPlainClass(type)))
        .SelectMany(type => type.Fields.Where(field => IsNumber(field.Type) && !GoEmitter.IsExported(field.Name, field.Visibility) && type.PropertyOf(field) is null).Select(field => (Type: type, Field: field))).ToList();
      var bodies = module.Functions.Select(function => function.Body).ToList();
      foreach (var field in bodies.SelectMany(IrTree.Nodes).OfType<IrRef>().Select(reference => reference.Place).OfType<IrFieldLoad>().Select(load => load.Field))
        own.RemoveAll(pair => ReferenceEquals(pair.Field, field));
      if (!own.Any(pair => pair.Field.Type.Kind == IrTypeKind.F64) || !GoRetypedClasses.CanChange(module, field => own.Any(pair => ReferenceEquals(pair.Field, field)), _ => false)) {
        this._bodies = [];
        return;
      }

      this.Steps(bodies);
      foreach (var (_, field) in own)
        this._held.Add(field, new(Interval.Of(0)));
      this.Constants(classes, bodies);

      // The constructors nothing but the making of an object runs, of a class that begins with them.
      var called = bodies.SelectMany(IrTree.Nodes).OfType<IrCall>().Select(call => call.Function).ToHashSet(StringComparer.Ordinal);
      var first = classes.Where(type => type.Base is null).SelectMany(type => type.Constructors.Select(constructor => (constructor.Function, Type: type))).Where(pair => !called.Contains(pair.Function)).ToDictionary(pair => pair.Function, pair => pair.Type, StringComparer.Ordinal);
      this.Settle(own, first);
      this._bodies = [.. module.Functions.Select(function => new Body(this, function, first.GetValueOrDefault(function.Name)))];
      foreach (var (function, body) in module.Functions.Zip(this._bodies)) {
        this._named.TryAdd(function.Name, body);
        if (body.Result is not null)
          this._operators.TryAdd(function.Name, body);
      }
    }

    /// <summary>Whether the module has no field to look at.</summary>
    public bool IsNone => this._bodies.Count == 0;

    /// <summary>What a field holds; <see langword="null"/> where that need not be a whole number.</summary>
    public Interval? Of(IrField field) => this._held.TryGetValue(field, out var held) ? held.Interval : Interval.Of(field.Type);

    /// <summary>What a global nothing writes holds; <see langword="null"/> where that is not known.</summary>
    public Interval? Of(IrGlobal global) => this._globals.TryGetValue(global.Name, out var value) ? value : Interval.Of(global.Type);

    /// <summary>Whether a field keeps the value its constructor gave it.</summary>
    public bool IsSettled(IrField field) => this._settled.Contains(field);

    /// <summary>The settled fields of the same object no value of a field is above.</summary>
    public IReadOnlyList<IrField> Bounds(IrField field) => this._bounds.TryGetValue(field, out var bounds) ? bounds : [];

    /// <summary>The fields a settled one bounds.</summary>
    public IEnumerable<IrField> Bounded(IrField bound) => this._bounds.Where(pair => pair.Value.Contains(bound, ReferenceEqualityComparer.Instance)).Select(pair => pair.Key);

    /// <summary>What a call gives whose function is one <c>return</c>; <see langword="null"/> where that need not be a whole number, or is not known.</summary>
    /// <param name="call">The call.</param>
    /// <param name="arguments">What the arguments are.</param>
    public Interval? Of(IrCall call, Func<IrExpr, Interval?> arguments) {
      if (this._operators.GetValueOrDefault(call.Function) is not { } body || this._asked >= Depth)
        return null;

      ++this._asked;
      var known = new Known();
      foreach (var (parameter, argument) in body.Parameters.Zip(call.Arguments))
        if (IsNumber(parameter.Type) && arguments(argument) is { } value)
          known.Set(new(parameter), value);
      var result = body.Of(body.Result!, known);
      --this._asked;
      return result;
    }

    /// <summary>What a method leaves in the fields of its object; <see langword="null"/> where that is not known.</summary>
    public Body? Leaving(IrExpr call) => call is IrMethodCall { Kind: IrMethodCallKind.Direct } direct && this._named.GetValueOrDefault(direct.Method.Function) is { IsPlain: true } body ? body : null;

    public bool Write(IrField field, Interval? value) => this._held.TryGetValue(field, out var held) && held.With(value);

    /// <summary>Gives up that a field is never above another one.</summary>
    public bool Exceeds(IrField field, IrField bound) => this._bounds.TryGetValue(field, out var bounds) && bounds.RemoveAll(other => ReferenceEquals(other, bound)) > 0;

    /// <summary>The field in the place of another one; the field itself where it stays.</summary>
    public IrField Now(IrField field) => this._retyped.GetValueOrDefault(field, field);

    /// <summary>The numbers of the globals no function writes and no caller of the package can.</summary>
    private void Constants(IEnumerable<IrClassType> classes, IReadOnlyList<IrBlock> bodies) {
      var written = bodies.SelectMany(AllStatements).OfType<IrGlobalAssign>().Select(assignment => assignment.Global.Name)
        .Concat(bodies.SelectMany(IrTree.Nodes).Select(node => node switch { IrStep step => step.Target, IrRef reference => reference.Place, _ => null }).OfType<IrGlobalRef>().Select(reference => reference.Global.Name))
        .Concat(classes.SelectMany(type => type.StaticFields).Where(field => field is { Mutability: IrGlobalMutability.Mutable, Visibility: IrVisibility.Public }).Select(field => field.Name)).ToHashSet(StringComparer.Ordinal);
      var body = new Body(this, new("", false, IrType.Void, [], [], new([])), null);
      foreach (var global in this._module.Globals.Where(global => IsNumber(global.Type) && !written.Contains(global.Name)))
        if (global.Initializer is { } value && body.Of(value, new()) is { } number)
          this._globals.Add(global.Name, number);
    }

    /// <summary>Finds the settled fields, and takes every float of their class to stay below them until a write says otherwise.</summary>
    private void Settle(IReadOnlyList<(IrClassType Type, IrField Field)> own, Dictionary<string, IrClassType> first) {
      var written = new HashSet<IrField>(ReferenceEqualityComparer.Instance);
      foreach (var function in this._module.Functions) {
        written.UnionWith(IrTree.Nodes(function.Body).OfType<IrStep>().Select(step => step.Target).OfType<IrFieldLoad>().Select(load => load.Field));
        // A closure of the constructor may run long behind it.
        var making = first.TryGetValue(function.Name, out var type) ? IrBodies.Statements(function.Body).OfType<IrFieldStore>().Where(store => store.Target is IrLocalRef target && target.Local == function.Parameters[0] && type.Fields.Contains(store.Field, ReferenceEqualityComparer.Instance)).ToHashSet<object>(ReferenceEqualityComparer.Instance) : [];
        written.UnionWith(AllStatements(function.Body).OfType<IrFieldStore>().Where(store => !making.Contains(store)).Select(store => store.Field));
      }

      foreach (var (owner, field) in own.Where(pair => pair.Field.Type.IsInteger && !written.Contains(pair.Field))) {
        this._settled.Add(field);
        foreach (var (_, bounded) in own.Where(pair => ReferenceEquals(pair.Type, owner) && pair.Field.Type.Kind == IrTypeKind.F64))
          (this._bounds.TryGetValue(bounded, out var bounds) ? bounds : this._bounds[bounded] = []).Add(field);
      }
    }

    public IrModule Lowered() {
      var writers = this._bodies.Where(body => body.Writes(this._held.ContainsKey)).ToList();
      Settle();
      for (var round = 0; round < Narrowings; ++round) {
        IReadOnlyList<Held> all = [.. this._held.Values, .. writers.SelectMany(body => body.Variables)];
        foreach (var held in all)
          held.Again();
        _ = writers.Count(body => body.Settle());
        foreach (var held in all)
          held.Narrow();
      }

      // What is left has to hold once more.
      Settle();

      foreach (var (field, held) in this._held)
        if (field.Type.Kind == IrTypeKind.F64 && held.Interval is { } interval)
          this._retyped.Add(field, field with { Type = interval.Type });
      if (this._retyped.Count == 0)
        return this._module;

      foreach (var body in writers)
        body.Choose();
      return GoRetypedClasses.Run(this._module with { Functions = [.. this._bodies.Select(body => body.Lowered())] }, this._retyped, new Dictionary<IrMethod, IrMethod>());

      void Settle() {
        while (writers.Count(body => body.Settle()) > 0) { }
      }
    }

  }

  /// <summary>Whether a type is one of the numbers looked at.</summary>
  private static bool IsNumber(IrType type) => type.Kind == IrTypeKind.F64 || type is { IsInteger: true, IsBigInt: false, Bits: <= 32 };

  /// <summary>The statements of a block, those of the closures and the block values in it among them.</summary>
  private static IEnumerable<IrStmt> AllStatements(IrBlock block)
    => IrTree.Nodes(block).Select(node => node switch { IrLambda lambda => lambda.Body, IrBlockValue value => value.Body, _ => null }).OfType<IrBlock>().Prepend(block).SelectMany(IrBodies.Statements).Distinct<IrStmt>(ReferenceEqualityComparer.Instance);

}
