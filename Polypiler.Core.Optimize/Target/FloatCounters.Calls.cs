using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Target;

/// <summary>
/// Whole numbers across the calls of a module (#3957): <c>sortLeaves(weights, symbols, count)</c> takes an <c>f64</c>, but
/// every call passes a length. The values of the parameters and results of the functions nobody but the module calls are
/// found to a fixed point; those that hold whole numbers, and that a conversion or a comparison reads on either side of
/// a call, become integers like a variable.
/// </summary>
public static partial class FloatCounters {

  /// <summary>What is known of the functions of a module that only its calls reach.</summary>
  private sealed partial class Calls {

    /// <summary>The most expressions the walks over a module visit until its values settle; behind it nothing is known of its calls.</summary>
    private const int ModuleBudget = 2_000_000;

    /// <summary>After the values of a function have grown so often, they grow in large steps.</summary>
    private const int Patience = 4;

    /// <summary>What the calls and the returns say of a function.</summary>
    /// <param name="function">The function.</param>
    private sealed class Known(IrFunction function) {

      /// <summary>The values of each parameter; <see langword="null"/> for one that may get anything.</summary>
      public Interval?[] Arguments { get; } = new Interval?[function.Parameters.Count];

      public bool IsCalled { get; set; }

      /// <summary>The values of the result; <see langword="null"/> where it may be anything.</summary>
      public Interval? Result { get; set; }

      public bool Returns { get; set; }

      /// <summary>Whether the result can be an integer.</summary>
      public bool IsWhole => this is { Returns: true, Result.IsExact: true };

      public int Growths { get; set; }

    }

    private readonly IrModule _module;
    private readonly Dictionary<string, Known> _own;
    private readonly Dictionary<string, IrFunction> _declared;
    private readonly Dictionary<string, Uses> _uses;
    private readonly Dictionary<string, Walk> _walks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Lowering> _lowerings = new(StringComparer.Ordinal);

    /// <summary>The integer types of the results that are integers now.</summary>
    private readonly Dictionary<string, IrType> _results = new(StringComparer.Ordinal);

    /// <summary>Those of them that no conversion reads, only comparisons.</summary>
    private readonly HashSet<string> _compared = new(StringComparer.Ordinal);

    /// <summary>The parameters and results whose integers cost a conversion where the last function was rebuilt.</summary>
    private readonly HashSet<IrLocal> _costs = [];

    private Calls(IrModule module, HashSet<string> own, HashSet<string> fields, OwnObjects objects) {
      (this._module, this.Objects) = (module, objects);
      this._fields = fields.ToDictionary(field => field, _ => new Kept(), StringComparer.Ordinal);
      this._declared = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
      this._own = module.Functions.Where(function => own.Contains(function.Name)).ToDictionary(function => function.Name, function => new Known(function), StringComparer.Ordinal);
      this._uses = module.Functions.ToDictionary(function => function.Name, function => new Uses(function.Body), StringComparer.Ordinal);
    }

    /// <summary>What is known of a module; <see langword="null"/> where it has no such function or field, or is too large to tell.</summary>
    public static Calls? Of(IrModule module, IReadOnlySet<string>? fields, OwnObjects objects)
      => (Own(module), Followed(module, fields)) is var (own, followed) && own.Count + followed.Count > 0 && new Calls(module, own, followed, objects) is var calls && calls.Settle() ? calls : null;

    /// <summary>
    /// The functions nothing but a call in the body of a function names. A call in a lambda runs when nobody knows, and a
    /// function a library gave the module may get further calls.
    /// </summary>
    private static HashSet<string> Own(IrModule module) {
      var initial = module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).ToList();
      var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).ToList();
      var others = nodes.OfType<IrLambda>().SelectMany(lambda => IrTree.Nodes(lambda.Body)).Concat(initial).OfType<IrCall>().Select(call => call.Function)
        .Concat(nodes.Concat(initial).OfType<IrFunctionRef>().Select(reference => reference.Function))
        .Concat(module.Types.OfType<IrClassType>().SelectMany(type => type.Methods.Select(method => method.Function).Concat(type.Constructors.Select(constructor => constructor.Function))))
        .Concat(module.Implementations.Select(implementation => implementation.Function))
        .Concat(module.Functions.Select(function => function.OverloadOf).Append(module.Initializer).OfType<string>()).ToHashSet(StringComparer.Ordinal);
      return module.Functions.Where(function => !function.IsPublic && function.Defaults.Count == 0 && function.OverloadOf is null && !function.IsAsync && !function.ReturnType.IsLazySequence)
        .Select(function => function.Name).Intersect(nodes.OfType<IrCall>().Select(call => call.Function)).Except(others).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>A name for a parameter where it is called. No variable of the source has a space.</summary>
    public static IrLocal Parameter(string function, int index) => new($"{function} {index}", IrType.F64);

    /// <summary>A name for what a function gives where it is called.</summary>
    public static IrLocal Result(string function) => new($"{function} result", IrType.F64);

    /// <summary>The results made integers that are made a double again where they are read.</summary>
    public static IEnumerable<IrLocal> Floats(IrBlock body)
      => IrTree.Nodes(body).OfType<IrConvert>().Where(convert => convert.Type == IrType.F64).Select(convert => convert.Operand is IrConvert { Operand: var wide } ? wide : convert.Operand).OfType<IrCall>().Select(call => Result(call.Function));

    public bool IsOwn(string function) => this._own.ContainsKey(function);

    /// <summary>Whether a function runs at all.</summary>
    public bool IsReached(string function) => !this._own.TryGetValue(function, out var known) || known.IsCalled;

    /// <summary>The values of a parameter of an own function.</summary>
    public Interval? ArgumentOf(string function, int index) => this._own[function].Arguments[index];

    /// <summary>Whether an own function ever returns, and the values it gives.</summary>
    public (bool Returns, Interval? Values) GivenBy(string function) => (this._own[function].Returns, this._own[function].Result);

    /// <summary>The integer type a function gives instead of a double.</summary>
    public IrType? ResultOf(string function) => this._results.GetValueOrDefault(function);

    /// <summary>The integer type a function takes instead of a double.</summary>
    public IrType? TypeOf(string function, int index) => this._lowerings.TryGetValue(function, out var lowering) ? lowering.TypeOf(this.Declared(function).Parameters[index]) : null;

    /// <summary>Whether a function gives an integer, or calls one that takes or gives one.</summary>
    public bool HasIntegers(IrFunction function)
      => this._results.ContainsKey(function.Name) || this._walks[function.Name].Fields.Any(field => this.ValuesOf(field) is { IsExact: true }) || this._walks[function.Name].Called.Any(called => this._results.ContainsKey(called) || Enumerable.Range(0, this.Declared(called).Parameters.Count).Any(index => this.TypeOf(called, index) is not null));

    public void Cost(IEnumerable<IrLocal> costs) => this._costs.UnionWith(costs);

    private IrFunction Declared(string function) => this._declared[function];

    // The values.

    /// <summary>Walks over the functions until no call and no return adds a value; <see langword="false"/> where that takes too long.</summary>
    private bool Settle() {
      var callers = this._module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrCall>().Select(call => (Called: call.Function, Caller: function.Name)).Distinct()).ToLookup(pair => pair.Called, pair => pair.Caller, StringComparer.Ordinal);
      var readers = this._module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrFieldLoad>().Where(load => this.IsFollowed(load.Field)).Select(load => (Field: load.Field.Name, Reader: function.Name)).Distinct()).ToLookup(pair => pair.Field, pair => pair.Reader, StringComparer.Ordinal);
      var waiting = new Queue<string>(this._module.Functions.Select(function => function.Name).Where(name => !this.IsOwn(name)));
      var queued = waiting.ToHashSet(StringComparer.Ordinal);
      void Again(string function) {
        if (this.IsReached(function) && queued.Add(function))
          waiting.Enqueue(function);
      }

      var visits = 0;
      while (waiting.TryDequeue(out var name)) {
        queued.Remove(name);
        var walk = this._walks[name] = this.Walked(name);
        if ((visits += walk.Visits) > ModuleBudget)
          return false;

        foreach (var (called, arguments) in walk.Handed)
          if (this.Takes(called, arguments))
            Again(called);
        foreach (var (field, values) in walk.Kept)
          if (this._fields[field].Takes(values))
            foreach (var reader in readers[field])
              Again(reader);
        if (this._own.TryGetValue(name, out var known) && walk.Returns && Gives(known, walk.Given))
          foreach (var caller in callers[name])
            Again(caller);
      }

      // One that never runs is walked all the same: what it calls may take integers.
      foreach (var function in this._module.Functions.Where(function => !this._walks.ContainsKey(function.Name)))
        this._walks.Add(function.Name, this.Walked(function.Name));
      return true;
    }

    private Walk Walked(string name) {
      var walk = new Walk(this._uses[name], _none, this, this.Declared(name));
      walk.Body(this.Declared(name).Body);
      return walk;
    }

    /// <summary>Adds the values a function passes to another one. Whether they are new.</summary>
    private bool Takes(string called, Interval?[] arguments) {
      var known = this._own[called];
      var grows = !known.IsCalled;
      for (var index = 0; index < arguments.Length; ++index) {
        var joined = known.IsCalled ? Joined(known.Growths, known.Arguments[index], arguments[index]) : arguments[index];
        grows |= joined != known.Arguments[index];
        known.Arguments[index] = joined;
      }

      known.IsCalled = true;
      if (grows)
        ++known.Growths;
      return grows;
    }

    /// <summary>Adds the values a function returns. Whether they are new.</summary>
    private static bool Gives(Known known, Interval? values) {
      var joined = known.Returns ? Joined(known.Growths, known.Result, values) : values;
      if (known.Returns && joined == known.Result)
        return false;

      (known.Returns, known.Result) = (true, joined);
      ++known.Growths;
      return true;
    }

    private static Interval? Joined(int growths, Interval? before, Interval? more)
      => before is not { } old || more is not { } further ? null
        : further.IsIn(old) ? old
        : growths < Patience ? old.With(further)
        : old.Widened(further);

    // The integers.

    /// <summary>The functions with their integers.</summary>
    public List<IrFunction> Lowered() {
      var converted = this.Demanded(walk => walk.ConvertedLocals, (walk, more) => walk.ConvertedFrom(more));
      var compared = this.Demanded(walk => walk.ComparedLocals, (walk, more) => walk.ComparedFrom(more));
      foreach (var function in this._module.Functions)
        this._lowerings.Add(function.Name, new(function, this._uses[function.Name], this._walks[function.Name], converted[function.Name], compared[function.Name], this));
      foreach (var function in this._module.Functions.Where(function => function.ReturnType == IrType.F64 && this._own.TryGetValue(function.Name, out var known) && known is { IsWhole: true })) {
        var result = Result(function.Name);
        var isConverted = converted.Values.Any(found => found.Contains(result));
        if (!isConverted && !compared.Values.Any(found => found.Contains(result)))
          continue;

        this._results.Add(function.Name, this._own[function.Name].Result!.Value.Storage);
        if (!isConverted)
          this._compared.Add(function.Name);
      }

      // Each round takes at least one integer back, and a function gives all of the kind back after a few.
      while (!this.Attempt()) { }
      return [.. this._module.Functions.Select(function => this._lowerings[function.Name].Result)];
    }

    /// <summary>Rebuilds every function with the integers there are; whether none of them has to go.</summary>
    private bool Attempt() {
      this._costs.Clear();
      var isEnd = true;
      foreach (var function in this._module.Functions)
        isEnd &= this._lowerings[function.Name].Attempt();
      foreach (var function in this._own.Keys) {
        var parameters = this.Declared(function).Parameters;
        isEnd &= !this._lowerings[function].Drop(parameters.Where((_, index) => this._costs.Contains(Parameter(function, index))));
        if (this._costs.Contains(Result(function)) && this._compared.Remove(function)) {
          this._results.Remove(function);
          isEnd = false;
        }
      }

      return isEnd;
    }

    /// <summary>
    /// The variables of each function that something reads, on this side of a call or on the other. A result that stays a
    /// double asks nothing of what it is computed from: <c>IrIntegralFloats</c> may still compute all of it with integers.
    /// </summary>
    /// <param name="here">Those a function itself reads.</param>
    /// <param name="from">Those that further parameters and results take their values from.</param>
    private Dictionary<string, IReadOnlySet<IrLocal>> Demanded(Func<Walk, IReadOnlySet<IrLocal>> here, Func<Walk, IEnumerable<IrLocal>, IReadOnlySet<IrLocal>> from) {
      var found = this._walks.ToDictionary(pair => pair.Key, pair => here(pair.Value), StringComparer.Ordinal);
      var results = this._own.Where(pair => pair.Value.IsWhole).Select(pair => Result(pair.Key)).ToHashSet();
      var crossed = new HashSet<IrLocal>();
      while (true) {
        var more = new HashSet<IrLocal>();
        foreach (var (name, locals) in found) {
          more.UnionWith(locals.Where(results.Contains));
          if (this.IsOwn(name))
            more.UnionWith(this.Declared(name).Parameters.Select((parameter, index) => (parameter, index)).Where(pair => locals.Contains(pair.parameter)).Select(pair => Parameter(name, pair.index)));
        }

        var before = crossed.Count;
        crossed.UnionWith(more);
        if (crossed.Count == before)
          return found;
        foreach (var name in found.Keys.ToList())
          found[name] = from(this._walks[name], crossed);
      }
    }

  }

  private sealed partial class Walk {

    /// <summary>The values passed to the own functions, by their names.</summary>
    public Dictionary<string, Interval?[]> Handed { get; } = new(StringComparer.Ordinal);

    /// <summary>The own functions that are called, wherever.</summary>
    public HashSet<string> Called { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether the function ever ends without an exception.</summary>
    public bool Returns { get; private set; }

    /// <summary>The values returned; <see langword="null"/> where they may be anything.</summary>
    public Interval? Given { get; private set; }

    private bool _gives;

    public int Visits => this._visits;

    public IReadOnlySet<IrLocal> ConvertedFrom(IEnumerable<IrLocal> more) => this.Reached(this._converted.Concat(more));

    public IReadOnlySet<IrLocal> ComparedFrom(IEnumerable<IrLocal> more) => this.Reached(this._compared.Concat(more));

    /// <summary>Begins an own function with the values its calls pass.</summary>
    private void Enter() {
      if (function is null || calls?.IsOwn(function.Name) != true)
        return;

      if (!calls.IsReached(function.Name)) {
        this._state = null;
        return;
      }

      for (var index = 0; index < function.Parameters.Count; ++index)
        if (function.Parameters[index] is { IsReference: false } parameter)
          this.Write(parameter, calls.ArgumentOf(function.Name, index));
    }

    /// <summary>A call of an own function: its arguments are values of the parameters, and what it gives is known.</summary>
    private Visited Call(IrCall call) {
      var arguments = call.Arguments.Select(this.Visit).ToList();
      if (!this._searching) {
        this.Called.Add(call.Function);
        for (var index = 0; index < arguments.Count; ++index) {
          var parameter = Calls.Parameter(call.Function, index);
          if (call.Arguments[index].Type == IrType.F64)
            this.Read(call.Arguments[index], read => this._links.Add((parameter, read)));
        }

        if (this._state is not null)
          this.Handed[call.Function] = this.Handed.TryGetValue(call.Function, out var before)
            ? [.. before.Zip(arguments, (old, argument) => old is { } some && argument.Range is { } more ? some.With(more) : (Interval?)null)]
            : [.. arguments.Select(argument => argument.Range)];
      }

      var (returns, given) = calls!.GivenBy(call.Function);
      if (!returns)
        this._state = null;
      var rebuilt = arguments.Select((argument, index) => calls.TypeOf(call.Function, index) is { } type ? this.Taken(Calls.Parameter(call.Function, index), argument, type) : argument.Expression).ToList();
      if (calls.ResultOf(call.Function) is not { } result)
        return new(call with { Arguments = rebuilt }, given ?? Opaque(call).Range);

      var whole = new IrCall(call.Function, result, rebuilt) { Origins = call.Origins };
      return new(new IrConvert(IrType.F64, whole), given, whole, true);
    }

    private IrReturn Return(IrReturn given) {
      var value = this.Visit(given.Value!);
      var result = Calls.Result(function!.Name);
      if (given.Value!.Type == IrType.F64 && calls!.IsOwn(function.Name))
        this.Read(given.Value, read => this._links.Add((result, read)));
      if (this._state is not null) {
        this.Given = !this._gives ? value.Range : this.Given is { } some && value.Range is { } more ? some.With(more) : null;
        this._gives = this.Returns = true;
      }

      this._state = null;
      return given with { Value = calls!.ResultOf(function.Name) is { } type ? this.Taken(result, value, type) : value.Expression };
    }

    /// <summary>The integer a parameter or a result takes; one computed as a double is converted there.</summary>
    private IrExpr Taken(IrLocal place, Visited value, IrType type) {
      if (value.Whole is null)
        this.Forced.Add(place);
      return Whole(value, type);
    }

  }

}
