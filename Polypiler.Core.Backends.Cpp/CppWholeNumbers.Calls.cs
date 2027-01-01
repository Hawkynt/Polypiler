using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

internal static partial class CppWholeNumbers {

  /// <summary>A call by name, its arguments without the receiver, and what holds where it stands.</summary>
  private sealed record Site(string Function, IReadOnlyList<IrExpr> Arguments, IReadOnlyList<Guard> Guards) {

    /// <summary>The call an expression is; <see langword="null"/> for any other expression.</summary>
    public static Site? Of(IrExpr expression, IReadOnlyList<Guard> guards) => expression switch {
      IrCall call => new(call.Function, call.Arguments, guards),
      IrMethodCall { Kind: IrMethodCallKind.Direct } call => new(call.Method.Function, call.Arguments, guards),
      _ => null
    };

  }

  /// <summary>
  /// What a call goes to: the name of the function, per argument the integer type it takes, <see langword="null"/> for one
  /// passed as it is, and the integer type it returns, <see langword="null"/> where it returns what it did.
  /// </summary>
  private sealed record Callee(string Name, IReadOnlyList<IrType?> Types, IrType? Result);

  /// <summary>
  /// A function whose calls are followed, for its parameters (#3519) and for its result (#3560). A function that is no
  /// method gets a copy, which the calls that pass whole numbers call; a method nothing but direct calls reach is changed itself.
  /// </summary>
  private sealed class Followed(IrFunction function, IReadOnlyList<IrLocal> followed, Counters body, bool isMethod) {

    public IrFunction Function => function;

    /// <summary>The body the integers are for: that of the copy, or of the method itself.</summary>
    public Counters Body => body;

    public bool IsMethod => isMethod;

    /// <summary>The name of what takes the integers.</summary>
    public string Name { get; set; } = function.Name;

    /// <summary>How often the body was settled.</summary>
    public int Settled { get; set; }

    /// <summary>The parameters without the receiver of a method, whose place among the arguments they have.</summary>
    public IReadOnlyList<IrLocal> Parameters { get; } = [.. function.Parameters.Skip(function.Parameters.Count - followed.Count)];

    /// <summary>What a call gives as far as it is known; <see langword="null"/> where it need not be a whole number.</summary>
    public Interval? Returned { get; private set; } = function.ReturnType.Kind == IrTypeKind.F64 ? Interval.None : null;

    /// <summary>The integer types a call passes and gets.</summary>
    public Callee Callee => new(this.Name, [.. this.Parameters.Select(parameter => body.Retyped(parameter)?.Type)], body.Result);

    /// <summary>Whether a parameter or the result became an integer.</summary>
    public bool IsChanged => body.Result is not null || this.Parameters.Any(parameter => body.Retyped(parameter) is not null);

    /// <summary>Takes over what the body returns by the intervals settled last.</summary>
    /// <returns>Whether that is more than was known.</returns>
    public bool Returns() {
      if (this.Returned is not { } before)
        return false;

      Interval? grown = body.Returned is { } returned ? before.With(returned) : null;
      if (grown == before)
        return false;

      if (grown is null || this.Settled > Rounds)
        this.Forget();
      else
        this.Returned = grown;
      return true;
    }

    /// <summary>Gives up the result, and the parameters with it: a function that returns a float is O0030's.</summary>
    public void Forget() {
      this.Returned = null;
      body.Given.Clear();
    }

  }

  /// <summary>The numbers of the globals no function writes and no caller of the package can, by name.</summary>
  /// <param name="module">The module.</param>
  public static Dictionary<string, double> Constants(IrModule module) => Calls.Constants(module, module.Types.OfType<IrClassType>());

  /// <summary>
  /// The calls of a module. The interval of a parameter is the union of those of its arguments, found to a fixed point
  /// over the calls, and that of a result the union of what its function returns; then the parameters and the results
  /// read as integers become integers, and the calls pass and get them.
  /// </summary>
  private sealed class Calls {

    private readonly IrModule _module;

    /// <summary>The numbers of the globals nothing writes, by name.</summary>
    private readonly Dictionary<string, double> _constants;

    /// <summary>The functions as they are, a method that is changed itself among them.</summary>
    private readonly List<(IrFunction Function, Counters Body)> _originals = [];

    private readonly Dictionary<string, Followed> _followed = new(StringComparer.Ordinal);

    public Calls(IrModule module, CppFillCounts counts, long? most, CppWholeTrees? ranges, CppExactLocals exact) {
      this._module = module;
      var classes = module.Types.OfType<IrClassType>().ToList();
      var methods = classes.SelectMany(type => type.Methods).GroupBy(method => method.Function, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
      // The code of a library stays what its notices name, and a constructor is called by what makes an object.
      var left = module.Implementations.Select(pair => pair.Function).Concat(classes.SelectMany(type => type.Constructors).Select(constructor => constructor.Function)).ToHashSet(StringComparer.Ordinal);
      var constants = this._constants = Constants(module, classes);
      var tests = module.Functions.Where(CppWordFacts.IsIntegerTest).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
      foreach (var function in module.Functions) {
        var method = methods.GetValueOrDefault(function.Name);
        IReadOnlyList<IrLocal> own = [.. function.Parameters.Skip(method is { IsStatic: false } ? 1 : 0)];
        var isFollowed = !left.Contains(function.Name) && !tests.Contains(function.Name) && (method is null || IsOwn(function, method));
        IReadOnlyList<IrLocal> floats = !isFollowed ? [] : [.. own.Where(parameter => parameter is { Type.Kind: IrTypeKind.F64, IsReference: false })];
        var body = new Counters(function, method is null ? [] : floats, method is { IsStatic: false } ? function.Parameters[0] : null, constants, this.Given, counts, most, tests, ranges, exact.In(function.Name));
        this._originals.Add((function, body));
        if (floats.Count > 0 || (isFollowed && function.ReturnType.Kind == IrTypeKind.F64))
          this._followed[function.Name] = new(function, own, method is null ? new Counters(function, floats, null, constants, this.Given, counts, most, tests, ranges, exact.In(function.Name)) : body, method is not null);
      }
    }

    /// <summary>The numbers of the globals no function writes and no caller of the package can, by name.</summary>
    public static Dictionary<string, double> Constants(IrModule module, IEnumerable<IrClassType> classes) {
      var constants = new Dictionary<string, double>(StringComparer.Ordinal);
      if (module.Globals.Count == 0)
        return constants;

      var written = module.Functions.SelectMany(function => WrittenGlobals(function.Body)).Concat(classes.SelectMany(type => type.StaticFields).Where(field => field is { Mutability: IrGlobalMutability.Mutable, Visibility: IrVisibility.Public }).Select(field => field.Name)).ToHashSet(StringComparer.Ordinal);
      foreach (var global in module.Globals)
        if (!written.Contains(global.Name) && global is { Type: { Kind: IrTypeKind.F64 } or { IsInteger: true, Bits: <= 32 }, Initializer: { } first } && Number(first, constants) is { } number)
          constants.Add(global.Name, number);

      return constants;
    }

    /// <summary>The globals a body writes, steps or refers to, in the closures and the block values in it as well.</summary>
    private static IEnumerable<string> WrittenGlobals(IrBlock body) {
      var nodes = IrTree.Nodes(body).ToList();
      var inner = nodes.Select(node => node switch { IrLambda lambda => lambda.Body, IrBlockValue value => value.Body, _ => null }).OfType<IrBlock>();
      return inner.Prepend(body).SelectMany(IrBodies.Statements).OfType<IrGlobalAssign>().Select(assignment => assignment.Global.Name)
        .Concat(nodes.Select(node => node switch { IrStep step => step.Target, IrRef reference => reference.Place, _ => null }).OfType<IrGlobalRef>().Select(global => global.Global.Name));
    }

    /// <summary>Whether nothing but the calls of its name in the module may reach a method.</summary>
    private static bool IsOwn(IrFunction function, IrMethod method)
      => !function.IsPublic && function.Defaults.Count == 0 && method is { IsVirtual: false, Kind: IrMethodKind.Method, Implements.Count: 0 };

    private IEnumerable<Counters> Bodies => this._originals.Select(pair => pair.Body).Concat(this._followed.Values.Where(followed => !followed.IsMethod).Select(followed => followed.Body));

    public IrModule Lowered() {
      foreach (var body in this.Bodies.Where(body => body.HasFloats || this._followed.Count > 0))
        body.Walk();

      this.Reach();
      this.Show();
      this.Settle();
      bool more;
      do {
        more = false;
        foreach (var body in this.Bodies)
          more |= body.Choose(body.Sites.SelectMany(site => this.Called(body, site) is { } callee ? site.Arguments.Where((_, index) => callee.Types[index] is not null) : []));
        foreach (var followed in this._followed.Values.Where(followed => followed is { Body.Result: null, Returned: not null }))
          if (this.Bodies.Any(body => body.Wanted.Contains(followed.Function.Name))) {
            followed.Body.Result = Counters.Held(followed.Returned!.Value);
            more = true;
          }
      } while (more);

      return this.Built();
    }

    /// <summary>The functions something but a call the walk has seen names: a value, a closure, the initializer of a global.</summary>
    private readonly HashSet<string> _named = new(StringComparer.Ordinal);

    /// <summary>Finds what is named otherwise than by a call, and gives up the methods among it.</summary>
    private void Reach() {
      if (this._followed.Count == 0)
        return;

      var named = this._module.Functions.SelectMany(function => Named(function.Body)).Concat(this._module.Globals.SelectMany(Named)).CountBy(name => name, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);
      var seen = this._originals.SelectMany(pair => pair.Body.Sites).CountBy(site => site.Function, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);
      this._named.UnionWith(named.Where(pair => pair.Value != seen.GetValueOrDefault(pair.Key)).Select(pair => pair.Key));
      foreach (var method in this._followed.Values.Where(followed => followed.IsMethod && this._named.Contains(followed.Function.Name)))
        method.Forget();
    }

    /// <summary>
    /// Finds the results nothing sees the sign of a zero of (#4458). What a function hands to a caller of the package, to one
    /// that names it otherwise or that is not followed is seen; of a copy, which the calls of the module alone get, what they do with it decides.
    /// </summary>
    private void Show() {
      if (this._followed.Count == 0)
        return;

      bool IsShown(IrFunction function) => function.IsPublic || this._named.Contains(function.Name) || !this._followed.ContainsKey(function.Name);
      var seen = CppZeroSigns.Results([.. this._originals.Select(pair => (pair.Function.Name, pair.Body.Signs, IsShown(pair.Function)))]);
      foreach (var (function, body) in this._originals)
        body.IsSigned = IsShown(function) || seen.Contains(function.Name);
      foreach (var followed in this._followed.Values.Where(followed => !followed.IsMethod))
        followed.Body.IsSigned = seen.Contains(followed.Function.Name);
    }

    /// <summary>The functions an expression of a body names, as often as it does.</summary>
    private static IEnumerable<string> Named(IrBlock body) => IrTree.Nodes(body).Select(Name).OfType<string>();

    private static IEnumerable<string> Named(IrGlobal global) => global.Initializer is { } first ? IrTree.Nodes(first).Select(Name).OfType<string>() : [];

    private static string? Name(IrExpr node) => node switch {
      IrCall call => call.Function,
      IrMethodCall call => call.Method.Function,
      IrFunctionRef reference => reference.Function,
      IrBoundMethod bound => bound.Method.Function,
      _ => null
    };

    /// <summary>
    /// Finds the intervals of the parameters and the results. A call of a function that passes anything but a whole number
    /// stays a call of the function itself; one of a method has none beside it, and the parameter is given up.
    /// </summary>
    private void Settle() {
      var owners = this._followed.Values.ToDictionary(followed => followed.Body);
      var pending = new Queue<Counters>(this.Bodies);
      var waiting = pending.ToHashSet();
      var callers = this.Bodies.SelectMany(body => body.Sites.Select(site => (site.Function, Body: body))).Distinct().ToLookup(pair => pair.Function, pair => pair.Body, StringComparer.Ordinal);
      while (pending.Count > 0) {
        while (pending.TryDequeue(out var body)) {
          waiting.Remove(body);
          owners.TryGetValue(body, out var owner);
          if (owner is not null)
            ++owner.Settled;

          body.Settle();
          if (owner?.Returns() == true)
            Changed(owner);
          foreach (var site in body.Sites)
            if (this._followed.TryGetValue(site.Function, out var followed) && Passes(body, site, followed))
              Changed(followed);
        }

        // Of what no call passes and what no return gives nothing is known.
        foreach (var followed in this._followed.Values)
          if (followed.Returned is { IsNone: true }) {
            followed.Forget();
            Changed(followed);
          } else if (followed.Body.Given.Where(pair => pair.Value.IsNone).Select(pair => pair.Key).ToList() is { Count: > 0 } unknown) {
            unknown.ForEach(parameter => followed.Body.Given.Remove(parameter));
            Changed(followed);
          }
      }

      void Again(Counters body) {
        if (waiting.Add(body))
          pending.Enqueue(body);
      }

      // What a function takes or gives is known otherwise than before. That settles its calls again as well: without a
      // parameter that is given up, more of them may give a whole number, which what they are passed to has to know.
      void Changed(Followed followed) {
        Again(followed.Body);
        foreach (var caller in callers[followed.Function.Name])
          Again(caller);
      }
    }

    /// <summary>What a call gives; <see langword="null"/> where it need not be a whole number.</summary>
    private Interval? Given(Counters body, Site site)
      => this._followed.TryGetValue(site.Function, out var followed) && followed.Returned is { } returned && Stands(body, site, followed) ? returned : null;

    /// <summary>Whether a call passes whole numbers for all the parameters the intervals of its function stand on.</summary>
    private static bool Stands(Counters body, Site site, Followed followed)
      => followed.Parameters.Zip(site.Arguments).All(pair => !followed.Body.Given.ContainsKey(pair.First) || body.Argument(pair.Second, site.Guards) is not null);

    /// <summary>Whether a call passes what the parameters of its function were not known to hold, which they do from then on.</summary>
    private static bool Passes(Counters body, Site site, Followed followed) {
      var given = followed.Body.Given;
      var changed = false;
      foreach (var (parameter, argument) in followed.Parameters.Zip(site.Arguments))
        if (given.TryGetValue(parameter, out var before)) {
          var passed = body.Argument(argument, site.Guards);
          if (passed is { } interval) {
            var grown = before.With(interval);
            if (grown == before)
              continue;

            if (followed.Settled <= Rounds)
              given[parameter] = grown;
            else
              given.Remove(parameter);
          } else if (followed.IsMethod) {
            given.Remove(parameter);
          } else {
            continue;
          }

          changed = true;
        }

      return changed;
    }

    /// <summary>What a call goes to; <see langword="null"/> where its function takes and returns no integer, or the call passes a fraction.</summary>
    private Callee? Called(Counters body, Site site)
      => this._followed.TryGetValue(site.Function, out var followed) && followed.IsChanged && Stands(body, site, followed) ? followed.Callee : null;

    /// <summary>The module of the functions changed, with the copies something calls. A function only its copy is left of gives it its name.</summary>
    private IrModule Built() {
      var names = this._module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
      var copies = this._followed.Values.Where(followed => followed is { IsMethod: false, IsChanged: true }).ToDictionary(followed => followed.Function.Name, StringComparer.Ordinal);
      foreach (var copy in copies.Values) {
        var name = $"{copy.Function.Name}$whole";
        for (var number = 2; !names.Add(name); ++number)
          name = $"{copy.Function.Name}$whole{number}";
        copy.Name = name;
      }

      if (copies.Count > 0) {
        var called = this.Called(copies);
        foreach (var (name, copy) in copies)
          if (!called.Contains(copy.Name))
            copies.Remove(name);
          else if (!called.Contains(name))
            // Every call goes to the copy: it takes the place of the function.
            copy.Name = name;
      }

      var functions = new List<IrFunction>();
      foreach (var (function, body) in this._originals) {
        var copy = copies.GetValueOrDefault(function.Name);
        if (copy?.Name != function.Name)
          functions.Add(this.Written(body));
        if (copy is not null)
          functions.Add(this.Written(copy.Body) with { Name = copy.Name, IsPublic = false, Defaults = [], OverloadOf = null });
      }

      return functions.Count == this._module.Functions.Count && functions.Zip(this._module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? this._module : this.WithoutFolded(this._module with { Functions = functions });
    }

    /// <summary>
    /// A module without the globals whose number took the place of the last read: g++ reports one that is left. What
    /// nothing read before stays, and so does a static field of a class.
    /// </summary>
    private IrModule WithoutFolded(IrModule lowered) {
      var folded = Read(this._module).Where(this._constants.ContainsKey).Except(lowered.Types.OfType<IrClassType>().SelectMany(type => type.StaticFields).Select(field => field.Name)).ToHashSet(StringComparer.Ordinal);
      while (true) {
        // The first value of one that goes may have been the last read of another.
        var read = Read(lowered);
        IReadOnlyList<IrGlobal> globals = [.. lowered.Globals.Where(global => read.Contains(global.Name) || !folded.Contains(global.Name))];
        if (globals.Count == lowered.Globals.Count)
          return lowered;

        lowered = lowered with { Globals = globals };
      }

      static HashSet<string> Read(IrModule module) => module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes)).OfType<IrGlobalRef>().Select(global => global.Global.Name).ToHashSet(StringComparer.Ordinal);
    }

    private IrFunction Written(Counters body) => body.Lowered(site => this.Called(body, site));

    /// <summary>The functions reached from what the package shows, from the globals and from what nothing called before.</summary>
    /// <param name="copies">The functions with a copy, by name.</param>
    private HashSet<string> Called(Dictionary<string, Followed> copies) {
      var bodies = this._originals.ToDictionary(pair => pair.Function.Name, pair => pair.Body, StringComparer.Ordinal);
      foreach (var copy in copies.Values)
        bodies[copy.Name] = copy.Body;

      var called = this._originals.Select(pair => pair.Function).Where(function => function.IsPublic || !copies.ContainsKey(function.Name)).Select(function => function.Name).Concat(this._module.Globals.SelectMany(Named)).ToHashSet(StringComparer.Ordinal);
      var pending = new Queue<string>(called);
      do {
        while (pending.TryDequeue(out var name))
          if (bodies.TryGetValue(name, out var body))
            foreach (var next in Named(this.Written(body).Body).Where(called.Add))
              pending.Enqueue(next);

        // A function nothing reaches stays as it is, with what it calls.
        if (copies.FirstOrDefault(pair => !called.Contains(pair.Key) && !called.Contains(pair.Value.Name)).Key is { } idle && called.Add(idle))
          pending.Enqueue(idle);
      } while (pending.Count > 0);

      return called;
    }

  }

}
