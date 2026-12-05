using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;

namespace Polypiler.Core.Frontends.Python.Resolution;

/// <summary>
/// CPython's local-alias idiom (#1899), expanded before anything else reads a module: a variable of a
/// function assigned once to a bound method, a built-in or a function of the module, and only ever
/// called, is replaced by what it names at every call.
/// <code>
/// append = out.append          # out a parameter or a local bound once before: the line goes
/// for x in xs:                 # out global, a closure variable or rebound: kept = out, read once here
///     append(x)                #   out.append(x), or kept.append(x)
/// _len = len                   # the line goes
/// n = _len(xs)                 #   len(xs)
/// </code>
/// Python binds the receiver of a bound method where the alias is made, so a receiver that any call
/// could rebind before the alias is called - a global, a closure variable, an attribute path, a local
/// bound again - is kept in a variable new to the module at that point. The alias must be the variable's
/// only binding, made in a block before the statements that call it, never read but as the callee, and
/// unknown to the functions nested in the function; the name it copies must be one that no function
/// binds or declares and the module binds once at most. Any other alias stays as it is, a function value
/// the subset check refuses.
/// </summary>
internal sealed class AliasExpansion {

  /// <summary>The field that marks a call made of an alias: CPython read its callee where the alias was assigned.</summary>
  public const string AliasField = "#alias";

  private readonly HashSet<string> _taken;

  // The names a call can rebind under a function: bound in a function, a class or a lambda, declared global or
  // nonlocal there, or bound more than once by the module.
  private readonly HashSet<string> _unsteady;

  private AliasExpansion(PyNode tree) {
    this._taken = [.. Identifiers(tree)];
    var scopes = Foreign(tree).SelectMany(Children).SelectMany(Walk).ToList();
    this._unsteady = [
      .. scopes.SelectMany(Bindings),
      .. scopes.Where(node => node.Is("arg")).Select(node => node.Text("arg")!),
      .. scopes.Where(node => node.Kind is "Global" or "Nonlocal").SelectMany(node => node.Get("names") as IEnumerable<object?> ?? []).OfType<string>(),
      .. Own(tree).SelectMany(Bindings).GroupBy(name => name).Where(group => group.Count() > 1).Select(group => group.Key)
    ];
  }

  /// <summary>The module with every alias of the idiom expanded; the module itself where it has none.</summary>
  public static PyNode Expand(PyNode tree)
    => Walk(tree).Any(node => node.Is("Assign") && node.Node("value")?.Kind is "Attribute" or "Name") ? new AliasExpansion(tree).Rewrite(tree) : tree;

  // Bottom up: the functions nested in a function first, then the function's own aliases.
  private PyNode Rewrite(PyNode node) {
    var fields = node.Fields.Select(field => (field.Name, field.Value switch {
      PyNode child => this.Rewrite(child),
      IEnumerable<PyNode?> children when field.Value is not string => (object?)children.Select(child => child is null ? null : this.Rewrite(child)).ToList(),
      var value => value
    })).ToArray();
    var rebuilt = fields.Zip(node.Fields).All(pair => ReferenceEquals(pair.First.Item2, pair.Second.Value)) ? node : new PyNode(node.Kind, node.Range, fields);
    return rebuilt.Kind == "FunctionDef" ? this.Function(rebuilt) : rebuilt;
  }

  private PyNode Function(PyNode function) {
    var body = function.Nodes("body");
    var own = body.SelectMany(Own).ToList();
    var foreign = body.SelectMany(Foreign).ToList();
    var arguments = function.Node("args")!;
    var parameters = new[] { "posonlyargs", "args", "kwonlyargs" }.SelectMany(field => arguments.Nodes(field))
      .Concat(new[] { arguments.Node("vararg"), arguments.Node("kwarg") }.OfType<PyNode>()).Select(parameter => parameter.Text("arg")!).ToHashSet();
    var declared = own.Where(node => node.Kind is "Global" or "Nonlocal").SelectMany(node => node.Get("names") as IEnumerable<object?> ?? []).OfType<string>().ToHashSet();
    var bound = own.SelectMany(Bindings).GroupBy(name => name).ToDictionary(group => group.Key, group => group.Count());
    var known = foreign.SelectMany(Names).ToHashSet();
    var reads = own.Where(node => node.Is("Name") && node.Node("ctx")?.Kind == "Load").GroupBy(node => node.Text("id")!).ToDictionary(group => group.Key, group => group.Count());
    var called = own.Where(node => node.Is("Call") && node.Node("func") is { Kind: "Name" }).GroupBy(node => node.Node("func")!.Text("id")!).ToDictionary(group => group.Key, group => group.ToList());

    var replaced = new Dictionary<PyNode, PyNode?>(ReferenceEqualityComparer.Instance);
    var callees = new Dictionary<PyNode, PyNode>(ReferenceEqualityComparer.Instance);
    foreach (var statement in own.Where(node => node.Is("Assign") && node.Nodes("targets") is [{ Kind: "Name" }] && node.Node("value")?.Kind is "Attribute" or "Name")) {
      var alias = statement.Nodes("targets")[0].Text("id")!;
      var value = statement.Node("value")!;
      if (parameters.Contains(alias) || declared.Contains(alias) || bound.GetValueOrDefault(alias) != 1 || known.Contains(alias))
        continue;

      var calls = called.GetValueOrDefault(alias) ?? [];
      if (calls.Count == 0 || reads.GetValueOrDefault(alias) != calls.Count || !calls.All(call => After(body, statement, call)))
        continue;

      // A copied name is read again at each call, so nothing may rebind it: a name of the module or a built-in that
      // neither this function nor any other binds, and the module binds once at most.
      var source = value.Is("Name") ? value : value.Node("value")!;
      if (value.Is("Name")) {
        var name = value.Text("id")!;
        if (parameters.Contains(name) || bound.ContainsKey(name) || declared.Contains(name) || this._unsteady.Contains(name))
          continue;
      }

      // A receiver is read again at each call only where no call can rebind it: a parameter the function never
      // assigns or a local it binds once before the alias, both unseen by nested scopes, or a name of the module or
      // a built-in - a module, a class, a type such as int - that no function binds. A closure variable, a name the
      // module binds again or an attribute path is kept where the alias was, as CPython binds it there.
      var steady = value.Is("Name") || (source.Is("Name") && Steady(source.Text("id")!));
      bool Steady(string name)
        => !declared.Contains(name) && !known.Contains(name)
          && (parameters.Contains(name) ? !bound.ContainsKey(name)
            : bound.TryGetValue(name, out var count) ? count == 1 && own.FindIndex(node => Bindings(node).Contains(name)) < own.IndexOf(statement)
            : !this._unsteady.Contains(name));

      PyNode Receiver(PyRange? at) => Copy(source, at);
      string? kept = null;
      if (!steady) {
        kept = this.Fresh(alias + "_self");
        replaced[statement] = PyAst.Make("Assign", statement.Range, new List<PyNode?> { PyAst.Make("Name", statement.Range, kept, PyAst.Singleton("Store")) }, source, null);
      } else {
        replaced[statement] = null;
      }

      foreach (var call in calls) {
        var at = call.Node("func")!.Range;
        callees[call] = value.Is("Name") ? Receiver(at)
          : PyAst.Make("Attribute", at, kept is null ? Receiver(at) : PyAst.Make("Name", at, kept, PyAst.Singleton("Load")), value.Text("attr"), PyAst.Singleton("Load"));
      }
    }

    return replaced.Count == 0 ? function : function.With("body", Block(body, replaced, callees));
  }

  // The statements of a block with the aliases gone or kept and the calls through them rewritten.
  private static List<PyNode?> Block(IReadOnlyList<PyNode> statements, Dictionary<PyNode, PyNode?> replaced, Dictionary<PyNode, PyNode> callees) {
    var result = new List<PyNode?>();
    foreach (var statement in statements) {
      if (replaced.TryGetValue(statement, out var replacement)) {
        if (replacement is not null)
          result.Add(replacement);

        continue;
      }

      result.Add(Calls(statement, replaced, callees));
    }

    return result;
  }

  // A node with the calls through an alias calling what it names, its blocks rewritten; nested scopes are left alone.
  private static PyNode Calls(PyNode node, Dictionary<PyNode, PyNode?> replaced, Dictionary<PyNode, PyNode> callees) {
    if (node.Kind is "FunctionDef" or "AsyncFunctionDef" or "ClassDef" or "Lambda")
      return node;

    var fields = node.Fields.Select(field => (field.Name, field.Value switch {
      PyNode child when field.Name == "func" && callees.TryGetValue(node, out var callee) => callee,
      PyNode child => Calls(child, replaced, callees),
      IEnumerable<PyNode?> children when field.Name is "body" or "orelse" or "finalbody" && children.All(child => child is not null && IsStatement(child))
        => Block([.. children.OfType<PyNode>()], replaced, callees),
      IEnumerable<PyNode?> children when field.Value is not string => (object?)children.Select(child => child is null ? null : Calls(child, replaced, callees)).ToList(),
      var value => value
    })).ToArray();
    if (callees.ContainsKey(node))
      return new PyNode(node.Kind, node.Range, [.. fields, (AliasField, true)]);

    return fields.Zip(node.Fields).All(pair => ReferenceEquals(pair.First.Item2, pair.Second.Value)) ? node : new PyNode(node.Kind, node.Range, fields);
  }

  private static bool IsStatement(PyNode node) => node.Kind is not ("ExceptHandler" or "match_case" or "comprehension" or "keyword" or "alias" or "withitem" or "arg");

  // Whether a call stands in a statement after the alias, in the block that holds the alias.
  private static bool After(IReadOnlyList<PyNode> block, PyNode alias, PyNode call) {
    var index = Index(block, alias);
    if (index >= 0)
      return block.Skip(index + 1).Any(statement => Walk(statement).Any(node => ReferenceEquals(node, call)));

    foreach (var statement in block)
      foreach (var inner in Blocks(statement))
        if (inner.Any(candidate => Walk(candidate).Any(node => ReferenceEquals(node, alias))))
          return After(inner, alias, call);

    return false;
  }

  private static int Index(IReadOnlyList<PyNode> block, PyNode statement) {
    for (var index = 0; index < block.Count; ++index)
      if (ReferenceEquals(block[index], statement))
        return index;

    return -1;
  }

  // The statement lists a statement holds, outside nested scopes.
  private static IEnumerable<IReadOnlyList<PyNode>> Blocks(PyNode statement) {
    if (statement.Kind is "FunctionDef" or "AsyncFunctionDef" or "ClassDef")
      yield break;

    foreach (var field in new[] { "body", "orelse", "finalbody" })
      if (statement.Get(field) is IReadOnlyList<PyNode?>)
        yield return statement.Nodes(field);

    foreach (var handler in statement.Get("handlers") is IReadOnlyList<PyNode?> ? statement.Nodes("handlers") : [])
      yield return handler.Nodes("body");

    foreach (var matchCase in statement.Get("cases") is IReadOnlyList<PyNode?> ? statement.Nodes("cases") : [])
      yield return matchCase.Nodes("body");
  }

  // The nodes of a statement in the function's own scope: nested functions, classes and lambdas excluded.
  private static IEnumerable<PyNode> Own(PyNode node) {
    if (node.Kind is "Lambda")
      yield break;

    yield return node;
    if (node.Kind is "FunctionDef" or "AsyncFunctionDef" or "ClassDef")
      yield break;

    foreach (var child in Children(node))
      foreach (var inner in Own(child))
        yield return inner;
  }

  // The nested functions, classes and lambdas of a statement, whole.
  private static IEnumerable<PyNode> Foreign(PyNode node) {
    if (node.Kind is "FunctionDef" or "AsyncFunctionDef" or "ClassDef" or "Lambda") {
      yield return node;
      yield break;
    }

    foreach (var child in Children(node))
      foreach (var inner in Foreign(child))
        yield return inner;
  }

  // Every name a node binds in the function's scope: assignment targets, deletions, imports, handlers, defs.
  private static IEnumerable<string> Bindings(PyNode node) {
    if (node.Is("Name") && node.Node("ctx")?.Kind is "Store" or "Del")
      yield return node.Text("id")!;

    if (node.Kind is "FunctionDef" or "AsyncFunctionDef" or "ClassDef" && node.Text("name") is { } defined)
      yield return defined;

    if (node.Is("ExceptHandler") && node.Text("name") is { } caught)
      yield return caught;

    if (node.Is("alias"))
      yield return node.Text("asname") ?? node.Text("name")!.Split('.')[0];

    if (node.Kind is "MatchAs" or "MatchStar" && node.Text("name") is { } matched)
      yield return matched;
  }

  // A fresh copy of a name or a dotted path, read at a call: the import binds names by node.
  private static PyNode Copy(PyNode path, PyRange? at)
    => path.Is("Name") ? PyAst.Make("Name", at, path.Text("id"), PyAst.Singleton("Load"))
      : PyAst.Make("Attribute", at, Copy(path.Node("value")!, at), path.Text("attr"), PyAst.Singleton("Load"));

  // Every identifier a node and its children use or bind.
  private static HashSet<string> Names(PyNode node)
    => [.. Walk(node).SelectMany(inner => inner.Fields.Where(field => field.Name is "id" or "arg" or "name" or "asname").Select(field => field.Value as string)).OfType<string>()];

  private string Fresh(string name) {
    var fresh = name;
    for (var suffix = 2; !this._taken.Add(fresh); ++suffix)
      fresh = name + suffix;

    return fresh;
  }

  // Every identifier the module writes, so that a kept receiver's name is new to it.
  private static IEnumerable<string> Identifiers(PyNode tree)
    => Walk(tree).SelectMany(node => node.Fields.Where(field => field.Name != "value").Select(field => field.Value as string)).OfType<string>();

  private static IEnumerable<PyNode> Children(PyNode node) {
    foreach (var (_, value) in node.Fields) {
      if (value is PyNode child)
        yield return child;
      else if (value is IEnumerable<PyNode?> children)
        foreach (var inner in children.OfType<PyNode>())
          yield return inner;
    }
  }

  private static IEnumerable<PyNode> Walk(PyNode node) {
    yield return node;
    foreach (var child in Children(node))
      foreach (var inner in Walk(child))
        yield return inner;
  }

}
