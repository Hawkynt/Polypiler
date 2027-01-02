using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

/// <summary>
/// Which changes of lists, maps and sets are none of the collection a loop goes over (#4465, #4482): the variables of
/// its function that never hold that very one, the parameters every call gives two collections for, and what a function
/// called in the loop changes through a parameter that never gets it.
/// </summary>
internal sealed class GoApartLists {

  private readonly IReadOnlyDictionary<string, IrFunction> _functions;
  private readonly Dictionary<string, GoPrivateLists.Variables> _variables = new(StringComparer.Ordinal);
  private readonly Dictionary<IrStmt, IrFunction> _loops = new(ReferenceEqualityComparer.Instance);

  /// <summary>The calls of the functions nothing else can reach: the caller and what it gives.</summary>
  private readonly ILookup<string, (IrFunction Caller, IrExpr Node, IReadOnlyList<IrExpr> Arguments)> _calls;

  /// <summary>The functions whose calls are all in <see cref="_calls"/>.</summary>
  private readonly HashSet<string> _known;

  /// <summary>The changes of collections their own function made: of one a loop calls, it did so after the loop began.</summary>
  public HashSet<IrExpr> Made { get; } = new(ReferenceEqualityComparer.Instance);

  private readonly IReadOnlySet<string> _makers;

  /// <param name="module">The module, as it is written.</param>
  /// <param name="makers">The functions every call of which returns a collection of its own.</param>
  public GoApartLists(IrModule module, IReadOnlySet<string> makers) {
    this._makers = makers;
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    foreach (var function in module.Functions) {
      var variables = this._variables[function.Name] = GoPrivateLists.Of(function, makers);
      this.Made.UnionWith(Operations(function.Body, variables.Made.Contains));
      foreach (var body in Bodies(function))
        foreach (var loop in GoProvenNull.Statements(body).OfType<IrForEachCollection>())
          this._loops[loop] = function;
    }

    var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body).Select(node => (Caller: function, Node: node))).ToList();
    this._calls = nodes.Select(pair => (pair.Caller, pair.Node, Call: Direct(pair.Node))).Where(pair => pair.Call is not null).ToLookup(pair => pair.Call!.Value.Function, pair => (pair.Caller, pair.Node, pair.Call!.Value.Arguments), StringComparer.Ordinal);
    var elsewhere = nodes.Select(pair => pair.Node).Where(node => Direct(node) is null).Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes)).Select(Named).OfType<string>();
    var classes = module.Types.OfType<IrClassType>().ToList();
    var methods = classes.SelectMany(type => type.Methods).Where(method => !IsOwn(method)).Select(method => method.Function).Concat(classes.SelectMany(type => type.Constructors).Select(constructor => constructor.Function));
    this._known = [.. module.Functions.Where(function => function is { IsPublic: false, Defaults.Count: 0 }).Select(function => function.Name)];
    this._known.ExceptWith(elsewhere.Concat(methods));
  }

  /// <summary>The calls of a function, where the module knows all of them; <see langword="null"/> otherwise.</summary>
  /// <param name="function">The name of the function.</param>
  public IReadOnlyList<IrExpr>? Calls(string function) => this._known.Contains(function) ? [.. this._calls[function].Select(call => call.Node)] : null;

  /// <summary>Whether a loop goes over a collection its own expression makes (#4899): nothing but the loop holds it, so nothing in the body changes it.</summary>
  /// <param name="loop">The loop.</param>
  public bool GoesOverItsOwn(IrForEachCollection loop) => GoPrivateLists.IsMade(loop.Collection, this._makers);

  /// <summary>The changes in the body of a loop, by its own statements, of collections it does not go over.</summary>
  /// <param name="loop">A loop of the module.</param>
  public HashSet<IrExpr> Beside(IrForEachCollection loop) {
    var function = this._loops[loop];
    return Operations(loop.Body, local => this.IsApart(function, loop, local));
  }

  /// <summary>
  /// The changes of collections a loop does not go over that functions called in it make. Where the variable it goes over
  /// only ever gets new ones, those of any other such variable, whoever runs them; and those a function makes through a
  /// parameter none of the calls the loop reaches gives that collection, where all of these name what they call.
  /// </summary>
  /// <param name="loop">A loop of the module.</param>
  /// <param name="reached">The functions an expression may run.</param>
  public HashSet<IrExpr> Called(IrForEachCollection loop, Func<IrExpr, IEnumerable<string>> reached) {
    var within = this._loops[loop];
    var all = this._variables[within.Name].AllMade;
    var found = Operations(within.Body, local => loop.Collection is IrLocalRef { Local: var walked } && local != walked && all.Contains(walked) && all.Contains(local));
    var apart = new Dictionary<string, HashSet<IrLocal>>(StringComparer.Ordinal);
    var open = new Queue<(IrBlock Body, Func<IrLocal, bool> IsApart)>([(loop.Body, local => this.IsApart(within, loop, local))]);
    while (open.TryDequeue(out var next)) {
      if (IrSequences.Suspends(next.Body))
        return found;

      foreach (var node in IrTree.Nodes(next.Body)) {
        // A comparison a sort is given runs without a call of its own, so a function value alone is enough.
        if (node is IrCursor || node.Type.Signature is not null || node.Type.IsLazySequence)
          return found;

        foreach (var name in reached(node)) {
          var function = this._functions[name];
          var arguments = Direct(node) is var (_, given) && given.Count == function.Parameters.Count ? given : null;
          bool IsOther(IrLocal parameter, int index) => this._variables[name].Given.Contains(parameter) && arguments?[index] is { } argument && (GoPrivateLists.IsMade(argument, this._makers) || (argument is IrLocalRef { Local: var local } && next.IsApart(local)));
          var others = function.Parameters.Where(IsOther).ToHashSet();
          var isNew = apart.TryAdd(name, others);
          var kept = apart[name];
          var before = kept.Count;
          kept.IntersectWith(others);
          // A parameter that may hold it after all: what the function hands on is asked again.
          if (isNew || kept.Count < before)
            open.Enqueue((function.Body, local => kept.Contains(local) || this._variables[name].Made.Contains(local)));
        }
      }
    }

    foreach (var (name, parameters) in apart)
      found.UnionWith(Operations(this._functions[name].Body, parameters.Contains));

    return found;
  }

  /// <summary>Whether a variable never holds the collection a loop goes over while the loop runs.</summary>
  private bool IsApart(IrFunction function, IrForEachCollection loop, IrLocal local) {
    var variables = this._variables[function.Name];
    return loop.Collection is IrLocalRef { Local: var walked } && (variables.Given.Contains(walked) || variables.AllMade.Contains(walked))
      ? this.AreApart(function, walked, local)
      : variables.Made.Contains(local) && GoProvenNull.Statements(loop.Body).Any(statement => statement is IrDeclare declaration && declaration.Local == local);
  }

  /// <summary>
  /// Whether two variables of a function never hold the same collection: two that only ever get new ones; such a one and
  /// a parameter nothing writes; two parameters nothing writes, where the same holds for what every call gives them.
  /// </summary>
  private bool AreApart(IrFunction function, IrLocal left, IrLocal right) {
    var asked = new HashSet<(string Function, IrLocal Left, IrLocal Right)>();
    var open = new Queue<(IrFunction Function, IrLocal Left, IrLocal Right)>([(function, left, right)]);
    while (open.TryDequeue(out var pair)) {
      var (given, made, all) = this._variables[pair.Function.Name];
      if (pair.Left == pair.Right)
        return false;

      if ((all.Contains(pair.Left) && all.Contains(pair.Right)) || (made.Contains(pair.Left) && given.Contains(pair.Right)) || (given.Contains(pair.Left) && made.Contains(pair.Right)) || !asked.Add((pair.Function.Name, pair.Left, pair.Right)))
        continue;

      // The parameter of a closure stands in no list of the function.
      var parameters = pair.Function.Parameters.ToList();
      var (first, second) = (parameters.IndexOf(pair.Left), parameters.IndexOf(pair.Right));
      if (first < 0 || second < 0 || !given.Contains(pair.Left) || !given.Contains(pair.Right) || !this._known.Contains(pair.Function.Name))
        return false;

      foreach (var (caller, _, arguments) in this._calls[pair.Function.Name]) {
        if (GoPrivateLists.IsMade(arguments[first], this._makers) || GoPrivateLists.IsMade(arguments[second], this._makers))
          continue;

        if (arguments[first] is not IrLocalRef { Local: var one } || arguments[second] is not IrLocalRef { Local: var other })
          return false;

        open.Enqueue((caller, one, other));
      }
    }

    return true;
  }

  private static HashSet<IrExpr> Operations(IrBlock block, Func<IrLocal, bool> isOther) => new(GoPrivateLists.Operations(block, isOther), ReferenceEqualityComparer.Instance);

  private static IEnumerable<IrBlock> Bodies(IrFunction function) => IrTree.Nodes(function.Body).OfType<IrLambda>().Select(lambda => lambda.Body).Prepend(function.Body);

  /// <summary>The function a call names and what it gives its parameters, the object of a method first; <see langword="null"/> for anything else.</summary>
  public static (string Function, IReadOnlyList<IrExpr> Arguments)? Direct(IrExpr node) => node switch {
    IrCall call => (call.Function, call.Arguments),
    IrMethodCall { Kind: IrMethodCallKind.Direct } call => (call.Method.Function, call.Target is { } target ? [target, .. call.Arguments] : call.Arguments),
    _ => null
  };

  private static string? Named(IrExpr node) => node switch {
    IrCall call => call.Function,
    IrMethodCall call => call.Method.Function,
    IrFunctionRef reference => reference.Function,
    IrBoundMethod bound => bound.Method.Function,
    _ => null
  };

  /// <summary>Whether a method is called by its name alone, and by nobody who holds the object: Go exports a public one.</summary>
  private static bool IsOwn(IrMethod method) => method is { IsVirtual: false, Kind: IrMethodKind.Method, Implements.Count: 0 } && !GoEmitter.IsExported(method.Name, method.Visibility);

  /// <summary>
  /// Whether a loop goes over a collection nothing but a variable of its own function reaches, and no step of it changes
  /// that one (#4924): the variable only ever gets collections made on the spot, no closure captures it, and every use of it
  /// is an operation on the collection or a loop over it. So no function value, no override and no other function has it.
  /// </summary>
  /// <param name="loop">A loop of the module.</param>
  public bool IsOutOfReach(IrForEachCollection loop)
    => loop.Collection is IrLocalRef { Local: var walked } && this._loops[loop] is var function && this._variables[function.Name].Made.Contains(walked)
      && GoPrivateLists.Uses(function.Body, walked) == GoProvenNull.Statements(function.Body).OfType<IrForEachCollection>().Count(other => other.Collection is IrLocalRef { Local: var held } && held == walked)
      && !Operations(loop.Body, local => local == walked).Any(operation => IrCollections.Mutates(((IrCollection)operation).Op));

}
