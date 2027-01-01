using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The parameters passed by reference on the JVM (#3104, ADR 0013 decision 4), which has no reference to storage. One of
/// a primitive type, an array or an object (#4277) is an array and an index,
/// <c>static void Mix(long[] a, int aAt, long[] b, int bAt)</c>, where
/// every call passes it something an array can hold: an element as its array and its index, a variable as the one
/// element of an array it lives in, a value passed <c>in</c> as an array of its own. Nothing is boxed and no closure is
/// made, and two references to one place see each other's writes. A span is in an object (<see cref="JvmSpanReferences"/>).
/// Every other one is the accessor box of <see cref="ReferenceLegalization.Accessors"/>.
/// </summary>
internal static class JvmReferences {

  /// <summary>The module without references.</summary>
  /// <param name="module">The module.</param>
  /// <returns>
  /// The lowered module; the module itself when it has no reference, and where the verifier rejects it or a span has no
  /// lowering, which the check then refuses.
  /// </returns>
  public static IrModule Lower(IrModule module) {
    if (IrReferences.Of(module).Count == 0 || IrVerifier.Verify(module).Count > 0)
      return module;

    if (JvmSpanReferences.Lower(ReferenceLegalization.PlaceForm(module)) is not { } placed)
      return module;

    module = placed;
    var elements = Elements(module);
    if (elements.Count > 0) {
      var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
      var helpers = new Helpers(functions.Keys);
      var lowered = module.Functions.Select(function => new Lowering(function, functions, elements, helpers).Function()).ToList();
      module = module with { Functions = [.. lowered, .. helpers.Made] };
    }

    return ReferenceLegalization.Accessors(module);
  }

  /// <summary>
  /// The reference parameters that are an array and an index: those <see cref="IsElement"/> takes that no call passes
  /// anything else. A parameter that is a box passes one on, so the rest is taken away until nothing changes.
  /// </summary>
  private static HashSet<(string Function, int Index)> Elements(IrModule module) {
    var elements = module.Functions
      .SelectMany(function => function.Parameters.Select((parameter, index) => (Parameter: parameter, Key: (function.Name, index))))
      .Where(entry => entry.Parameter.IsReference && IsElement(entry.Parameter.Type))
      .Select(entry => entry.Key).ToHashSet();

    var passed = new List<((string, int) Key, IrFunction Caller, HashSet<IrLocal> Renewed, IrExpr Place)>();
    foreach (var caller in module.Functions) {
      // Of these every pass of a loop has a variable of its own, which its closures keep: no declaration makes them anew.
      var renewed = Statements(caller.Body).OfType<IrFor>().SelectMany(loop => loop.PerIteration).ToHashSet();
      foreach (var call in IrTree.Nodes(caller.Body).OfType<IrCall>())
        for (var index = 0; index < call.Arguments.Count; ++index)
          if (call.Arguments[index] is IrRef { Place: var place })
            passed.Add(((call.Function, index), caller, renewed, place));
    }

    while (passed.Any(argument => elements.Contains(argument.Key) && !Holds(argument.Caller, argument.Renewed, argument.Place) && elements.Remove(argument.Key))) { }
    return elements;

    bool Holds(IrFunction caller, HashSet<IrLocal> renewed, IrExpr place) => place switch {
      IrLocalRef variable => !renewed.Contains(variable.Local),
      IrArrayLoad load => load.Array.Type == IrType.Array(place.Type),
      IrRefLoad reference => elements.Contains((caller.Name, caller.Parameters.ToList().IndexOf(reference.Reference))),
      _ => false
    };
  }

  /// <summary>Whether an array of one element can hold a variable of a type: a number, a truth value, an array or an object. The IR makes no array of strings without its elements.</summary>
  private static bool IsElement(IrType type)
    => !type.IsVolatile && (type.IsNumeric || type.Representation == IrType.Bool || type.IsObject || type.IsArray);

  /// <summary>Every statement of a function, those of its lambdas and of the blocks in its expressions included.</summary>
  internal static IEnumerable<IrStmt> Statements(IrStmt statement)
    => IrTree.Expressions(statement).SelectMany(IrTree.Nodes).SelectMany(node => node switch {
      IrLambda lambda => Statements(lambda.Body),
      IrBlockValue block => Statements(block.Body),
      _ => []
    }).Concat(statement is IrBlock own ? own.Statements.SelectMany(Statements) : IrTree.Blocks(statement).SelectMany(Statements)).Prepend(statement);

  private static string Free(HashSet<string> taken, string name) {
    var free = name;
    for (var index = 1; !taken.Add(free); ++index)
      free = $"{name}{index}";
    return free;
  }

  /// <summary>The functions the calls of a module need, one per type of the place.</summary>
  private sealed class Helpers(IEnumerable<string> names) {

    private readonly HashSet<string> _taken = new(names, StringComparer.Ordinal);
    private readonly Dictionary<(string Name, IrType Type), IrFunction> _made = [];

    public IEnumerable<IrFunction> Made => this._made.Values;

    /// <summary>An index, checked as the bound reference to the element demands it: <c>null</c> and an index outside the array throw.</summary>
    public IrCall Index(IrExpr array, IrExpr index) => this.Call("ReferenceIndex", IrType.I32, [array, index], parameters => [
      new IrExprStmt(new IrArrayLoad(new IrLocalRef(parameters[0]), new IrLocalRef(parameters[1]))),
      new IrReturn(new IrLocalRef(parameters[1]))
    ]);

    /// <summary>An array of one element that holds a value.</summary>
    public IrCall Holding(IrExpr value) {
      var type = IrType.Array(value.Type);
      var array = new IrLocal("array", type);
      return this.Call("ReferenceTo", type, [value], parameters => [
        new IrDeclare(array, new IrNewArray(type, _one)),
        new IrStore(new IrLocalRef(array), _zero, new IrLocalRef(parameters[0])),
        new IrReturn(new IrLocalRef(array))
      ], array);
    }

    /// <summary>A write of the first element of an array that yields the value written.</summary>
    public IrCall Written(IrExpr array, IrExpr value) => this.Call("ReferenceSet", value.Type, [array, value], parameters => [
      new IrStore(new IrLocalRef(parameters[0]), _zero, new IrLocalRef(parameters[1])),
      new IrReturn(new IrLocalRef(parameters[1]))
    ]);

    private IrCall Call(string name, IrType result, IrExpr[] arguments, Func<IrLocal[], IrStmt[]> body, params IrLocal[] locals) {
      if (!this._made.TryGetValue((name, arguments[0].Type), out var function)) {
        IrLocal[] parameters = [.. arguments.Select((argument, index) => new IrLocal(index == 0 ? "place" : "operand", argument.Type))];
        this._made[(name, arguments[0].Type)] = function = new(Free(this._taken, name), false, result, parameters, locals, new IrBlock(body(parameters)));
      }

      return new(function.Name, result, arguments);
    }

  }

  private static readonly IrConst _zero = new(IrType.I32, 0);

  private static readonly IrConst _one = new(IrType.I32, 1);

  /// <summary>One function with its reference parameters as arrays and indices, and the variables it passes by reference in arrays.</summary>
  private sealed class Lowering {

    private readonly IrFunction _function;
    private readonly IReadOnlyDictionary<string, IrFunction> _functions;
    private readonly HashSet<(string, int)> _elements;
    private readonly Helpers _helpers;
    private readonly HashSet<string> _taken;

    /// <summary>What reads a reference parameter or a variable passed by reference: an element of an array.</summary>
    private readonly Dictionary<IrLocal, IrArrayLoad> _places = [];

    /// <summary>The variables a declaration makes; any other - a parameter, the variable of a <c>foreach</c> - gets its value first and is then moved into its array.</summary>
    private readonly HashSet<IrLocal> _declared;

    /// <summary>The variables the function makes for the arrays its expressions evaluate once, by the body that holds them.</summary>
    private List<IrLocal> _temporaries = [];

    public Lowering(IrFunction function, IReadOnlyDictionary<string, IrFunction> functions, HashSet<(string, int)> elements, Helpers helpers) {
      (this._function, this._functions, this._elements, this._helpers) = (function, functions, elements, helpers);
      var nodes = IrTree.Nodes(function.Body).ToList();
      this._taken = new(function.Parameters.Concat(function.Locals).Concat(nodes.OfType<IrLambda>().SelectMany(lambda => lambda.Parameters.Concat(lambda.Locals))).Select(local => local.Name), StringComparer.Ordinal);
      this._declared = Statements(function.Body).OfType<IrDeclare>().Select(declare => declare.Local).ToHashSet();
      foreach (var variable in nodes.OfType<IrCall>().SelectMany(call => call.Arguments.Where((_, index) => elements.Contains((call.Function, index)))).OfType<IrRef>().Select(reference => reference.Place).OfType<IrLocalRef>().Select(reference => reference.Local).Distinct())
        this._places[variable] = new(new IrLocalRef(new(this._declared.Contains(variable) ? variable.Name : Free(this._taken, variable.Name + "Place"), IrType.Array(variable.Type))), _zero);
    }

    public IrFunction Function() {
      var parameters = new List<IrLocal>();
      var optional = this._function.Parameters.Count - this._function.Defaults.Count;
      var split = false;
      foreach (var (parameter, index) in this._function.Parameters.Select((parameter, index) => (parameter, index))) {
        if (!this._elements.Contains((this._function.Name, index))) {
          parameters.Add(parameter);
          continue;
        }

        var array = new IrLocal(parameter.Name, IrType.Array(parameter.Type));
        var at = new IrLocal(Free(this._taken, parameter.Name + "At"), IrType.I32);
        this._places[parameter] = new(new IrLocalRef(array), new IrLocalRef(at));
        parameters.AddRange([array, at]);
        split |= index >= optional;
      }

      var (locals, body) = this.Body(this._function.Body, [.. this._function.Parameters.Where(parameter => !parameter.IsReference)], this._function.Locals);
      return this._function with {
        Parameters = parameters,
        Locals = locals,
        Body = body,
        Defaults = split ? [] : this._function.Defaults
      };
    }

    /// <summary>The body of the function or of a lambda and its variables: its parameters are moved in front, the variables made for it declared there.</summary>
    private (IReadOnlyList<IrLocal> Locals, IrBlock Body) Body(IrBlock body, IReadOnlyList<IrLocal> parameters, IReadOnlyList<IrLocal> locals) {
      var outer = this._temporaries;
      this._temporaries = [];
      var statements = this.Block(body).Statements;
      var temporaries = this._temporaries;
      this._temporaries = outer;
      return (
        [.. this.Moved(parameters).Select(this.Array), .. locals.Where(local => !this._declared.Contains(local)), .. locals.Where(local => this._declared.Contains(local) || this._places.ContainsKey(local)).Select(this.Array), .. temporaries],
        new([.. temporaries.Select(temporary => new IrDeclare(temporary, null)), .. this.Move(parameters), .. statements]));
    }

    private IEnumerable<IrLocal> Moved(IEnumerable<IrLocal> variables) => variables.Where(this._places.ContainsKey);

    /// <summary>Moves variables that have their value into their arrays.</summary>
    private IEnumerable<IrStmt> Move(IEnumerable<IrLocal> variables) => this.Moved(variables).SelectMany(variable => this.Declare(variable, new IrLocalRef(variable)));

    /// <summary>The body of a loop whose variables the loop writes.</summary>
    private IrBlock Pass(IrBlock body, params IEnumerable<IrLocal?> variables) => new([.. this.Move(variables.OfType<IrLocal>()), .. body.Statements]);

    /// <summary>The variable a local is now: the array it lives in, or itself.</summary>
    private IrLocal Array(IrLocal local) => this._places.TryGetValue(local, out var place) ? ((IrLocalRef)place.Array).Local : local;

    private IEnumerable<IrStmt> Declare(IrLocal variable, IrExpr? value) {
      var place = this._places[variable];
      yield return new IrDeclare(this.Array(variable), new IrNewArray(place.Array.Type, _one));
      if (value is not null)
        yield return new IrStore(place.Array, place.Index, value);
    }

    private IrBlock Block(IrBlock block) => new([.. block.Statements.SelectMany(this.Statement)]);

    private IEnumerable<IrStmt> Statement(IrStmt statement) => statement switch {
      IrBlock block => [this.Block(block)],
      IrDeclare declare when this._places.ContainsKey(declare.Local) => this.Declare(declare.Local, declare.Initializer is { } initializer ? this.Expression(initializer) : null),
      IrAssign assign when this._places.TryGetValue(assign.Local, out var place) => [new IrStore(place.Array, place.Index, this.Expression(assign.Value))],
      IrRefStore store when this._places.TryGetValue(store.Reference, out var place) => [new IrStore(place.Array, place.Index, this.Expression(store.Value))],
      _ => [IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Expression)], [.. IrTree.Blocks(statement).Select(this.Block)]) switch {
        IrForEachCollection loop => loop with { Body = this.Pass(loop.Body, loop.Element, loop.Value) },
        IrForEachSequence loop => loop with { Body = this.Pass(loop.Body, loop.Element) },
        var rebuilt => rebuilt
      }]
    };

    private IrExpr Expression(IrExpr expression) {
      switch (expression) {
        case IrLocalRef reference when this._places.TryGetValue(reference.Local, out var place):
          return place;
        case IrRefLoad load when this._places.TryGetValue(load.Reference, out var place):
          return place;
        case IrBlockValue block:
          return new IrBlockValue(this.Block(block.Body), this.Expression(block.Value));
        case IrLambda lambda:
          var (locals, body) = this.Body(lambda.Body, lambda.Parameters, lambda.Locals);
          return lambda with { Captures = [.. lambda.Captures.Select(this.Array)], Locals = locals, Body = body };
        case IrBind bind when this._places.TryGetValue(bind.Local, out var place):
          return this._helpers.Written(place.Array, this.Expression(bind.Value));
        case IrCall call when this._functions.TryGetValue(call.Function, out var callee) && callee.Parameters.Any(parameter => parameter.IsReference):
          return new IrCall(call.Function, call.Type, [.. call.Arguments.SelectMany((argument, index) => this._elements.Contains((call.Function, index)) ? this.Passed(argument) : [this.Expression(argument)])]);
        default:
          var operands = IrTree.Operands(expression);
          return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(this.Expression)]);
      }
    }

    /// <summary>The array and the index of an argument.</summary>
    private IrExpr[] Passed(IrExpr argument) {
      if (argument is not IrRef { Place: var place })
        return [this._helpers.Holding(this.Expression(argument)), _zero];
      if (place is not IrArrayLoad load) {
        var known = (IrArrayLoad)this.Expression(place);
        return [known.Array, known.Index];
      }

      var array = this.Expression(load.Array);
      var index = this.Expression(load.Index);
      if (index.Type != IrType.I32)
        index = new IrConvert(IrType.I32, index);
      // The check reads the array again: a variable no operand of the index can change, or one made for it.
      if (array is IrLocalRef && IrTree.Nodes(index).All(node => node is IrConst or IrLocalRef or IrGlobalRef or IrUnary or IrBinary or IrConvert or IrArrayLoad))
        return [array, this._helpers.Index(array, index)];

      var once = new IrLocal(Free(this._taken, "place"), array.Type);
      this._temporaries.Add(once);
      return [new IrBind(once, array), this._helpers.Index(new IrLocalRef(once), index)];
    }

  }

}
