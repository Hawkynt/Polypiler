using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

public static partial class GoFloatCounters {

  /// <summary>A call by name, its arguments without the receiver, and what holds where it stands.</summary>
  private sealed record Site(string Function, IReadOnlyList<IrExpr> Arguments, IReadOnlyList<Guard> Guards) {

    /// <summary>The call an expression is; <see langword="null"/> for any other expression.</summary>
    public static Site? Of(IrExpr expression, IReadOnlyList<Guard> guards) => expression switch {
      IrCall call => new(call.Function, call.Arguments, guards),
      IrMethodCall { Kind: IrMethodCallKind.Direct } call => new(call.Method.Function, call.Arguments, guards),
      _ => null
    };

  }

  /// <summary>What a call goes to: the name of the function, and per argument the integer type it takes, <see langword="null"/> for one passed as it is.</summary>
  private sealed record Callee(string Name, IReadOnlyList<IrType?> Types);

  /// <summary>
  /// A function whose calls are followed (#3519). A function that is no method gets a copy, which the calls that pass
  /// whole numbers call; a method nothing but direct calls reach is changed itself.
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

    /// <summary>The types a call has to pass; <see langword="null"/> where no parameter became an integer.</summary>
    public IReadOnlyList<IrType?>? Types {
      get {
        IReadOnlyList<IrType?> types = [.. this.Parameters.Select(parameter => body.Retyped(parameter)?.Type)];
        return types.Any(type => type is not null) ? types : null;
      }
    }

  }

  /// <summary>
  /// The calls of a module. The interval of a parameter is the union of those of its arguments, found to a fixed point
  /// over the calls; then the parameters read as integers become integers, and the calls pass them.
  /// </summary>
  private sealed class Calls {

    private readonly IrModule _module;

    /// <summary>The functions as they are, a method that is changed itself among them.</summary>
    private readonly List<(IrFunction Function, Counters Body)> _originals = [];

    private readonly Dictionary<string, Followed> _followed = new(StringComparer.Ordinal);

    public Calls(IrModule module) {
      this._module = module;
      var classes = module.Types.OfType<IrClassType>().ToList();
      var methods = classes.SelectMany(type => type.Methods).GroupBy(method => method.Function, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
      // The code of a library stays what its notices name, and a constructor is called by what makes an object.
      var left = module.Implementations.Select(pair => pair.Function).Concat(classes.SelectMany(type => type.Constructors).Select(constructor => constructor.Function)).ToHashSet(StringComparer.Ordinal);
      var constants = Constants(module, classes);
      foreach (var function in module.Functions) {
        var method = methods.GetValueOrDefault(function.Name);
        IReadOnlyList<IrLocal> own = [.. function.Parameters.Skip(method is { IsStatic: false } ? 1 : 0)];
        IReadOnlyList<IrLocal> floats = left.Contains(function.Name) || function.ReturnType.Kind == IrTypeKind.F64 || (method is not null && !IsOwn(function, method)) ? []
          : [.. own.Where(parameter => parameter is { Type.Kind: IrTypeKind.F64, IsReference: false })];
        var body = new Counters(function, method is null ? [] : floats, constants);
        this._originals.Add((function, body));
        if (floats.Count > 0)
          this._followed[function.Name] = new(function, own, method is null ? new Counters(function, floats, constants) : body, method is not null);
      }
    }

    /// <summary>The numbers of the globals no function writes and no caller of the package can, by name.</summary>
    private static Dictionary<string, double> Constants(IrModule module, IEnumerable<IrClassType> classes) {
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
      this.Settle();
      bool more;
      do {
        more = false;
        foreach (var body in this.Bodies)
          more |= body.Choose(body.Sites.SelectMany(site => this.Called(body, site) is { } callee ? site.Arguments.Where((_, index) => callee.Types[index] is not null) : []));
      } while (more);

      return this.Built();
    }

    /// <summary>Gives up the methods something but a call the walk has seen names: a value, a closure, the initializer of a global.</summary>
    private void Reach() {
      var methods = this._followed.Values.Where(followed => followed.IsMethod).ToList();
      if (methods.Count == 0)
        return;

      var named = this._module.Functions.SelectMany(function => Named(function.Body)).Concat(this._module.Globals.SelectMany(Named)).CountBy(name => name, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);
      var seen = this._originals.SelectMany(pair => pair.Body.Sites).CountBy(site => site.Function, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);
      foreach (var method in methods.Where(method => named.GetValueOrDefault(method.Function.Name) != seen.GetValueOrDefault(method.Function.Name)))
        method.Body.Given.Clear();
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
    /// Finds the intervals of the parameters. A call of a function that passes anything but a whole number stays a call of
    /// the function itself; one of a method has none beside it, and the parameter is given up.
    /// </summary>
    private void Settle() {
      var owners = this._followed.Values.ToDictionary(followed => followed.Body);
      var pending = new Queue<Counters>(this.Bodies);
      var waiting = pending.ToHashSet();
      while (pending.Count > 0) {
        while (pending.TryDequeue(out var body)) {
          waiting.Remove(body);
          if (owners.TryGetValue(body, out var owner))
            ++owner.Settled;

          body.Settle();
          foreach (var site in body.Sites)
            if (this._followed.TryGetValue(site.Function, out var followed) && Passes(body, site, followed) && waiting.Add(followed.Body))
              pending.Enqueue(followed.Body);
        }

        // A method nothing calls is one nothing is known of.
        foreach (var method in this._followed.Values.Where(followed => followed.IsMethod))
          foreach (var parameter in method.Body.Given.Where(pair => pair.Value.IsNone).Select(pair => pair.Key).ToList()) {
            method.Body.Given.Remove(parameter);
            if (waiting.Add(method.Body))
              pending.Enqueue(method.Body);
          }
      }
    }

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

    /// <summary>What a call goes to; <see langword="null"/> where its function takes no integer, or one the call does not pass.</summary>
    private Callee? Called(Counters body, Site site)
      => this._followed.TryGetValue(site.Function, out var followed) && followed.Types is { } types && site.Arguments.Zip(types).All(pair => pair.Second is null || body.Argument(pair.First, site.Guards) is not null)
        ? new(followed.Name, types)
        : null;

    /// <summary>The module of the functions changed, with the copies something calls. A function only its copy is left of gives it its name.</summary>
    private IrModule Built() {
      var names = this._module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
      var copies = this._followed.Values.Where(followed => !followed.IsMethod && followed.Types is not null).ToDictionary(followed => followed.Function.Name, StringComparer.Ordinal);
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

      return functions.Count == this._module.Functions.Count && functions.Zip(this._module.Functions).All(pair => ReferenceEquals(pair.First, pair.Second)) ? this._module : this._module with { Functions = functions };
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
