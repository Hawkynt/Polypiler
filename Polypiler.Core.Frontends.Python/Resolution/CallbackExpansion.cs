using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;

namespace Polypiler.Core.Frontends.Python.Resolution;

/// <summary>
/// A built-in or a bound method passed where a function is taken (#1920), rewritten before the scopes
/// are read into the lambda that calls it: <c>sorted(words, key=len)</c> becomes
/// <c>sorted(words, key=lambda value: len(value))</c>, and <c>each(out.append, xs)</c> becomes
/// <c>each(lambda value: out.append(value), xs)</c>. A function is taken as the <c>key=</c> of
/// <c>sorted</c>, <c>min</c>, <c>max</c> and <c>list.sort</c>, as the function of <c>map</c> and
/// <c>filter</c> - each calls it with one argument - and by a parameter of a function of the module
/// that the function calls, always with as many arguments by position: the lambda takes that many. The
/// lambda is the same function only where the name it reads cannot stand for anything else when it is
/// called. A built-in qualifies where the module binds its name nowhere; a bound method where its
/// receiver is a name of the function that nothing binds again - a parameter never assigned, or a
/// local assigned once - and nothing nested in the function declares <c>nonlocal</c>. Everything else
/// stays as it is, and the subset check refuses it as a function value that escapes.
/// </summary>
internal sealed class CallbackExpansion {

  private readonly HashSet<string> _taken;
  private readonly Dictionary<string, int> _bound;
  private readonly HashSet<string> _defined;
  private readonly PyNode _tree;

  private CallbackExpansion(PyNode tree) {
    this._tree = tree;
    this._taken = [.. Walk(tree).SelectMany(node => node.Fields.Where(field => field.Name != "value").Select(field => field.Value as string)).OfType<string>()];
    this._bound = Walk(tree).SelectMany(Bindings).GroupBy(name => name).ToDictionary(group => group.Key, group => group.Count());
    this._defined = [.. Walk(tree).Where(node => node.Is("FunctionDef")).Select(node => node.Text("name")!)];
  }

  /// <summary>The module with every built-in and bound method passed where a function is taken made a lambda; the module itself where it has none.</summary>
  public static PyNode Expand(PyNode tree) {
    var expansion = new CallbackExpansion(tree);
    return expansion.Rewrite(tree, []);
  }

  // A node, with the functions that hold it from the outermost; the node itself where nothing in it changed.
  private PyNode Rewrite(PyNode node, IReadOnlyList<PyNode> functions) {
    var inner = node.Is("FunctionDef") ? [.. functions, node] : functions;
    var changed = false;
    var fields = new (string Name, object? Value)[node.Fields.Count];
    for (var index = 0; index < fields.Length; ++index) {
      var (name, value) = node.Fields[index];
      object? rewritten = value switch {
        PyNode child => this.Rewrite(child, inner),
        IReadOnlyList<PyNode?> children => children.Select(child => child is null ? null : this.Rewrite(child, inner)).ToList(),
        _ => value
      };
      if (rewritten is List<PyNode?> list && value is IReadOnlyList<PyNode?> original && list.SequenceEqual(original, ReferenceEqualityComparer.Instance))
        rewritten = value;

      changed |= !ReferenceEquals(rewritten, value);
      fields[index] = (name, rewritten);
    }

    var result = changed ? new PyNode(node.Kind, node.Range, fields) : node;
    return result.Is("Call") && inner.Count > 0 ? this.Call(result, inner) : result;
  }

  // A call whose arguments, where a function is taken, are wrapped; the original node decides the function it is in.
  private PyNode Call(PyNode call, IReadOnlyList<PyNode> functions) {
    var function = functions[^1];
    var callee = call.Node("func")!;
    var arguments = call.Nodes("args").ToList<PyNode?>();
    var keywords = call.Nodes("keywords").ToList<PyNode?>();
    var changed = false;
    void Key() {
      for (var index = 0; index < keywords.Count; ++index)
        if (keywords[index]!.Text("arg") == "key" && this.Wrapped(keywords[index]!.Node("value")!, 1, function) is { } wrapped) {
          keywords[index] = keywords[index]!.With("value", wrapped);
          changed = true;
        }
    }

    if (callee.Is("Name") && !this._bound.ContainsKey(callee.Text("id")!) && callee.Text("id") is "sorted" or "min" or "max")
      Key();
    else if (callee.Is("Attribute") && callee.Text("attr") == "sort")
      Key();
    else if (callee.Is("Name") && !this._bound.ContainsKey(callee.Text("id")!) && callee.Text("id") is "map" or "filter" && arguments.Count > 0 && this.Wrapped(arguments[0]!, 1, function) is { } applied) {
      arguments[0] = applied;
      changed = true;
    } else if (callee.Is("Name") && this._defined.Contains(callee.Text("id")!)
        && arguments.Concat(keywords.Select(keyword => keyword!.Node("value"))).Any(value => this.Wrapped(value!, 0, function) is not null)
        && this.Definition(callee.Text("id")!, functions) is { } definition) {
      var parameters = definition.Node("args")!;
      var positional = parameters.Nodes("posonlyargs").Concat(parameters.Nodes("args")).ToList();
      for (var index = 0; index < arguments.Count && index < positional.Count; ++index)
        if (Arity(definition, positional[index].Text("arg")!) is { } arity && this.Wrapped(arguments[index]!, arity, function) is { } wrapped) {
          arguments[index] = wrapped;
          changed = true;
        }

      for (var index = 0; index < keywords.Count; ++index)
        if (parameters.Nodes("args").Concat(parameters.Nodes("kwonlyargs")).Any(parameter => parameter.Text("arg") == keywords[index]!.Text("arg"))
            && Arity(definition, keywords[index]!.Text("arg")!) is { } arity && this.Wrapped(keywords[index]!.Node("value")!, arity, function) is { } wrapped) {
          keywords[index] = keywords[index]!.With("value", wrapped);
          changed = true;
        }
    }

    return changed ? call.With("args", arguments).With("keywords", keywords) : call;
  }

  // The def a name calls: one nested in a function that holds the call, the innermost first, else one of the module.
  private PyNode? Definition(string name, IReadOnlyList<PyNode> functions) {
    foreach (var function in functions.Reverse())
      if (Own(function).Skip(1).Any(node => !node.Is("FunctionDef") && Bindings(node).Contains(name)))
        return null;
      else if (Own(function).Skip(1).FirstOrDefault(node => node.Is("FunctionDef") && node.Text("name") == name) is { } nested)
        return nested;

    return this._bound[name] == 1 ? this._tree.Nodes("body").FirstOrDefault(statement => statement.Is("FunctionDef") && statement.Text("name") == name) : null;
  }

  // The number of arguments a function passes a parameter it only calls: every call through it passes as many, by position.
  private static int? Arity(PyNode function, string parameter) {
    var calls = Own(function).Skip(1).Where(node => node.Is("Call") && node.Node("func") is { Kind: "Name" } callee && callee.Text("id") == parameter).ToList();
    if (calls.Count == 0 || calls.Any(call => call.Nodes("keywords").Count > 0 || call.Nodes("args").Any(argument => argument.Is("Starred"))))
      return null;

    var counts = calls.Select(call => call.Nodes("args").Count).Distinct().ToList();
    return counts.Count == 1 ? counts[0] : null;
  }

  // A built-in or a bound method as the lambda that calls it with as many arguments; null for any other value.
  private PyNode? Wrapped(PyNode value, int arity, PyNode function) {
    PyNode Callee() => value.Is("Name") ? Load(value.Text("id")!, value.Range) : PyAst.Make("Attribute", value.Range, Load(value.Node("value")!.Text("id")!, value.Range), value.Text("attr"), PyAst.Singleton("Load"));
    var wrapped = value.Is("Name") && ScopeResolver.BuiltIns.Contains(value.Text("id")!) && !this._bound.ContainsKey(value.Text("id")!)
      || value.Is("Attribute") && value.Node("value") is { Kind: "Name" } receiver && Steady(function, receiver.Text("id")!);
    if (!wrapped)
      return null;

    var at = value.Range;
    var parameters = Enumerable.Range(0, arity).Select(_ => this.Fresh("value")).ToList();
    var arguments = PyAst.Make("arguments", at, new List<PyNode?>(), parameters.Select(name => (PyNode?)PyAst.Make("arg", at, name, null, null)).ToList(), null, new List<PyNode?>(), new List<PyNode?>(), null, new List<PyNode?>());
    var body = PyAst.Make("Call", at, Callee(), parameters.Select(name => (PyNode?)Load(name, at)).ToList(), new List<PyNode?>());
    return PyAst.Make("Lambda", at, arguments, body);
  }

  // Whether a name of a function holds one value from where it is bound on: a parameter never bound again or a local bound once, which nothing nested declares nonlocal.
  private static bool Steady(PyNode function, string name) {
    var parameters = function.Node("args")!;
    var parameter = parameters.Nodes("posonlyargs").Concat(parameters.Nodes("args")).Concat(parameters.Nodes("kwonlyargs")).Any(argument => argument.Text("arg") == name);
    var own = Own(function).Skip(1).ToList();
    var bindings = own.Count(node => Bindings(node).Contains(name));
    var declared = own.Any(node => node.Kind is "Global" or "Nonlocal" && node.Texts("names").Contains(name))
      || Walk(function).Skip(1).Any(node => node.Kind is "Nonlocal" && node.Texts("names").Contains(name));
    return !declared && bindings == (parameter ? 0 : 1);
  }

  // The names a node binds in the scope it stands in.
  private static IEnumerable<string> Bindings(PyNode node) {
    switch (node.Kind) {
      case "Name" when node.Node("ctx")!.Kind != "Load":
        yield return node.Text("id")!;
        break;
      case "FunctionDef" or "AsyncFunctionDef" or "ClassDef":
      case "ExceptHandler" or "MatchAs" or "MatchStar" when node.Text("name") is not null:
        yield return node.Text("name")!;
        break;
      case "arg":
        yield return node.Text("arg")!;
        break;
      case "alias":
        yield return node.Text("asname") ?? node.Text("name")!.Split('.')[0];
        break;
    }
  }

  private string Fresh(string name) {
    var fresh = name;
    for (var suffix = 2; !this._taken.Add(fresh); ++suffix)
      fresh = name + suffix;

    return fresh;
  }

  private static PyNode Load(string name, PyRange? at) => PyAst.Make("Name", at, name, PyAst.Singleton("Load"));

  // The nodes of a function in its own scope: the nested functions, classes and lambdas themselves but not their insides.
  private static IEnumerable<PyNode> Own(PyNode function) {
    yield return function;
    foreach (var statement in function.Nodes("body"))
      foreach (var node in Scoped(statement))
        yield return node;
  }

  private static IEnumerable<PyNode> Scoped(PyNode node) {
    yield return node;
    if (node.Kind is "FunctionDef" or "AsyncFunctionDef" or "ClassDef" or "Lambda")
      yield break;

    foreach (var inner in Children(node).SelectMany(Scoped))
      yield return inner;
  }

  private static IEnumerable<PyNode> Walk(PyNode node) => [node, .. Children(node).SelectMany(Walk)];

  private static IEnumerable<PyNode> Children(PyNode node) {
    foreach (var (_, value) in node.Fields) {
      if (value is PyNode child)
        yield return child;
      else if (value is IEnumerable<PyNode?> children)
        foreach (var inner in children.OfType<PyNode>())
          yield return inner;
    }
  }

}
