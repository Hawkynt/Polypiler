using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The function values a module calls that are never <c>null</c> (#4993): each value a parameter, a field or a variable is given
/// is a function made there, or comes from another such place. They are the largest set with this property. A call of
/// one needs no test of its own, <c>finalize(block)</c>. What only the module gives counts, so a function the module exports keeps the test
/// of its parameters; a <c>std::function</c> that is empty all the same, as a caller of a class may pass one, throws on its own.
/// </summary>
internal sealed class CppSetFunctions {

  private readonly record struct Variable(string Function, IrLocal Local);

  private readonly HashSet<Variable> _variables = [];

  private readonly HashSet<IrField> _fields = new(ReferenceEqualityComparer.Instance);

  /// <summary>The local functions of each function: those of a variable that has its value before every use.</summary>
  private readonly Dictionary<string, CppRecursiveFunctions> _functions = [];

  /// <summary>Finds the places of a module.</summary>
  /// <param name="module">The module as it is written.</param>
  public CppSetFunctions(IrModule module) {
    var nodes = module.Functions.ToDictionary(function => function.Name, function => IrTree.Nodes(function.Body).ToList());
    if (!nodes.Values.SelectMany(all => all).Any(node => node is IrInvoke { Callee: IrLocalRef or IrFieldLoad }))
      return;

    var variables = new List<(Variable Place, string Function, IrExpr? Value)>();
    var fields = new List<(IrField Place, string Function, IrExpr? Value)>();
    var called = Called(module, nodes.Values.SelectMany(all => all));
    foreach (var function in module.Functions) {
      this._functions[function.Name] = CppRecursiveFunctions.Of(function);
      foreach (var statement in nodes[function.Name].OfType<IrBlockValue>().Select(value => value.Body).Prepend(function.Body).SelectMany(IrClosures.Within))
        switch (statement) {
          case IrDeclare declare:
            variables.Add((new(function.Name, declare.Local), function.Name, declare.Initializer));
            break;
          case IrAssign assign:
            variables.Add((new(function.Name, assign.Local), function.Name, assign.Value));
            break;
          case IrFieldStore store:
            fields.Add((store.Field, function.Name, store.Value));
            break;
          case IrForEachCollection loop:
            variables.AddRange(new[] { loop.Element, loop.Value }.OfType<IrLocal>().Select(local => (new Variable(function.Name, local), function.Name, (IrExpr?)null)));
            break;
          case IrForEachSequence loop:
            variables.Add((new(function.Name, loop.Element), function.Name, null));
            break;
        }

      foreach (var node in nodes[function.Name])
        switch (node) {
          case IrBind bind:
            variables.Add((new(function.Name, bind.Local), function.Name, bind.Value));
            break;
          case IrLambda lambda:
            variables.AddRange(lambda.Parameters.Select(parameter => (new Variable(function.Name, parameter), function.Name, (IrExpr?)null)));
            break;
          case IrRef { Place: IrFieldLoad load }:
            fields.Add((load.Field, function.Name, null));
            break;
          default:
            foreach (var (callee, index, argument) in Passed(node))
              if (called.TryGetValue(callee, out var given))
                variables.Add((new(callee, given.Parameters[index]), function.Name, argument));
            break;
        }

      variables.AddRange(IrReferences.Bound(function).Select(local => (new Variable(function.Name, local), function.Name, (IrExpr?)null)));
      if (!called.ContainsKey(function.Name))
        variables.AddRange(function.Parameters.Select(parameter => (new Variable(function.Name, parameter), function.Name, (IrExpr?)null)));
    }

    this._variables.UnionWith(variables.Select(given => given.Place).Where(place => place.Local.Type.IsFunction));
    this._fields.UnionWith(module.Types.OfType<IrClassType>().SelectMany(type => type.Fields.Where(field => field.Type.IsFunction && type.Constructors.Count > 0
      && type.Constructors.All(constructor => called.TryGetValue(constructor.Function, out var function) && Sets(function, field)))));
    while (variables.Count(given => !this.IsSet(given.Function, given.Value) && this._variables.Remove(given.Place))
      + fields.Count(given => !this.IsSet(given.Function, given.Value) && this._fields.Remove(given.Place)) > 0) { }
  }

  /// <summary>Whether a function value is read from a place that always holds one, or is made where it stands.</summary>
  /// <param name="function">The function it is read in.</param>
  /// <param name="value">The value; <see langword="null"/> for one nothing is known of.</param>
  public bool IsSet(string function, IrExpr? value) => value switch {
    IrLocalRef { Local: var local } => this._variables.Contains(new(function, local))
      || (this._functions.GetValueOrDefault(function) is { } functions && (functions.Of(local) is not null || functions.IsAlwaysSet(local))),
    IrFieldLoad load => this._fields.Contains(load.Field),
    IrConditional choice => this.IsSet(function, choice.WhenTrue) && this.IsSet(function, choice.WhenFalse),
    _ => value is not null && CppOperandOrder.IsMade(value)
  };

  /// <summary>The functions, methods and constructors only calls of the module reach, or a caller outside that has an object of it.</summary>
  private static Dictionary<string, IrFunction> Called(IrModule module, IEnumerable<IrExpr> nodes) {
    var classes = module.Types.OfType<IrClassType>().ToList();
    var own = classes.SelectMany(type => type.Methods).Where(method => method is { IsVirtual: false, Implements.Count: 0 }).Select(method => method.Function)
      .Concat(classes.SelectMany(type => type.Constructors).Select(constructor => constructor.Function)).ToHashSet();
    var others = classes.SelectMany(type => type.Functions).Except(own)
      .Concat(nodes.Select(node => node switch { IrFunctionRef reference => reference.Function, IrBoundMethod bound => bound.Method.Function, _ => null }).OfType<string>()).ToHashSet();
    return module.Functions.Where(function => (!function.IsPublic || own.Contains(function.Name)) && function.Defaults.Count == 0 && !others.Contains(function.Name)).ToDictionary(function => function.Name);
  }

  /// <summary>What a call gives the parameters of a function of the module, by their numbers.</summary>
  private static IEnumerable<(string Callee, int Index, IrExpr Argument)> Passed(IrExpr node) => node switch {
    IrNew made => made.Arguments.Select((argument, index) => (made.Constructor.Function, index + 1, argument)),
    IrCall or IrMethodCall when CppWordFacts.Callee(node) is { } name => CppTableViews.Arguments(node).Select((argument, index) => (name, index + CppTableViews.First(node), argument)),
    _ => []
  };

  /// <summary>Whether a constructor stores a field in every run, before anything else can see the object.</summary>
  private static bool Sets(IrFunction constructor, IrField field) {
    var self = constructor.Parameters[0];
    var ahead = constructor.Body.Statements.TakeWhile(statement => !(statement is IrFieldStore { Target: IrLocalRef { Local: var target } } store && target == self && ReferenceEquals(store.Field, field))).ToList();
    return ahead.Count < constructor.Body.Statements.Count && !ahead.Any(Shows);

    // A field read of or stored into the object does not show it.
    bool Shows(IrStmt statement) {
      var (named, members) = (IrClosures.Named(statement).Count(local => local == self), IrTree.Nodes(statement).Count(node => node is IrFieldLoad { Target: IrLocalRef { Local: var target } } && target == self));
      return named > members + IrClosures.Within(statement).Count(inner => inner is IrFieldStore { Target: IrLocalRef { Local: var target } } && target == self) 
        || IrClosures.Within(statement).Any(inner => inner is IrReturn) || IrTree.Nodes(statement).Any(node => node is IrLambda lambda && lambda.Captures.Contains(self));
    }
  }

}
