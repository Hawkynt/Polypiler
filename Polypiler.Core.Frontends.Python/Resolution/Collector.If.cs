using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;

namespace Polypiler.Core.Frontends.Python.Resolution;

/// <summary>
/// A module-level <c>if</c> whose condition only the running module knows (#2039), such as a test of
/// <c>sys.platform</c> or of a value the module computes. The initializer evaluates the conditions of the
/// <c>if</c> and its <c>elif</c>s once, where the module is imported, into a variable of the module that
/// holds the number of the branch taken, and runs the assignments of that branch only. Every <c>def</c> of
/// a branch is a function of its own; the name it defines is a function of the module that calls the one
/// of the branch taken, with the arguments it is given. Its parameters and its result have the annotations
/// every branch gives them alike; the others are typed from what the calls pass and the branches return,
/// a variant where they differ.
/// </summary>
internal sealed partial class Collector {

  private int _branches;

  /// <summary>The conditions of an <c>if</c> and its <c>elif</c>s, and the bodies of their branches; the last is the <c>else</c>, empty where there is none.</summary>
  private sealed record Chain(List<PyNode> Tests, List<IReadOnlyList<PyNode>> Bodies) {

    public static Chain Of(PyNode statement) {
      var chain = new Chain([], []);
      for (var current = statement; ;) {
        chain.Tests.Add(current.Node("test")!);
        chain.Bodies.Add(current.Nodes("body"));
        if (current.Nodes("orelse") is not [{ Kind: "If" } next]) {
          chain.Bodies.Add(current.Nodes("orelse"));
          return chain;
        }

        current = next;
      }
    }

  }

  /// <summary>What the statements of a branch bind on every path through them: the defs by name and the names assigned.</summary>
  private sealed record Bindings(Dictionary<string, List<PyNode>> Defs, HashSet<string> Values);

  private void RuntimeIf(ModuleModel module, PyNode statement) {
    var chain = Chain.Of(statement);
    if (Problem(module, chain, [.. module.Names]) is { } problem) {
      this.Refuse(module, problem.At, problem.At.Is("FunctionDef") ? PythonFrontend.UnsupportedFunctionDescriptor : PythonFrontend.UnsupportedStatementDescriptor,
        problem.At.Is("FunctionDef") ? $"'{problem.Text}' is not supported for functions by the Python frontend" : $"statement '{problem.Text}' is not supported by the Python frontend");
      return;
    }

    foreach (var (name, dispatcher) in this.Emit(module, chain, statement.Range, null)) {
      module.Functions[name] = new FunctionModel(dispatcher);
      module.Statements.Add(dispatcher);
    }
  }

  /// <summary>The statements of a branch as they run: a nested <c>if</c> of a constant condition is the branch it takes.</summary>
  private static IEnumerable<PyNode> Flat(ModuleModel module, IReadOnlyList<PyNode> body)
    => body.SelectMany(inner => inner.Is("If") && Condition(module, inner.Node("test")!) is { } taken ? Flat(module, inner.Nodes(taken ? "body" : "orelse")) : [inner]);

  /// <summary>What a branch binds on every path: its defs and assignments, and what a nested <c>if</c> binds on every one of its paths.</summary>
  private static Bindings Binds(ModuleModel module, IReadOnlyList<PyNode> body) {
    var binding = new Bindings([], []);
    foreach (var inner in Flat(module, body)) {
      if (inner.Is("FunctionDef"))
        (binding.Defs.TryGetValue(inner.Text("name")!, out var defs) ? defs : binding.Defs[inner.Text("name")!] = []).Add(inner);
      else if (inner.Kind is "Assign" or "AnnAssign")
        binding.Values.UnionWith(Assigned(inner).Select(target => target.Text("id")!));
      else if (inner.Is("If")) {
        var branches = Chain.Of(inner).Bodies.Select(branch => Binds(module, branch)).ToList();
        foreach (var name in branches[0].Defs.Keys.Where(name => branches.All(branch => branch.Defs.ContainsKey(name))))
          (binding.Defs.TryGetValue(name, out var defs) ? defs : binding.Defs[name] = []).Add(branches[0].Defs[name][0]);

        binding.Values.UnionWith(branches[0].Values.Where(name => branches.All(branch => branch.Values.Contains(name))));
      }
    }

    return binding;
  }

  /// <summary>
  /// Why a module-level <c>if</c> is outside the slice, with the node to name, or <see langword="null"/>:
  /// a statement of a branch other than a def of plain parameters, an assignment of one name, a docstring,
  /// <c>pass</c> or a nested <c>if</c>; a name a path leaves unbound, which CPython reads as a
  /// <c>NameError</c>; a def of a name the module binds otherwise or that a branch defines twice; defs of
  /// one name whose parameters differ, which a call binds differently.
  /// </summary>
  private static (PyNode At, string Text)? Problem(ModuleModel module, Chain chain, HashSet<string> before) {
    var branches = new List<Bindings>();
    foreach (var body in chain.Bodies) {
      var bound = new HashSet<string>(before);
      foreach (var inner in Flat(module, body)) {
        if (inner.Is("If")) {
          if (Problem(module, Chain.Of(inner), bound) is { } nested)
            return nested;
        } else if (Shape(module, inner) is { } shape) {
          return (inner, inner.Is("FunctionDef") ? shape : $"module-level if with {shape}");
        }

        if (inner.Kind is "Assign" or "AnnAssign")
          bound.UnionWith(Assigned(inner).Select(target => target.Text("id")!));
      }

      branches.Add(Binds(module, body));
    }

    var at = chain.Tests[0];
    var values = branches.SelectMany(branch => branch.Values).ToHashSet();
    var partial = chain.Bodies.SelectMany(body => Assigns(module, body)).ToHashSet();
    foreach (var name in branches.SelectMany(branch => branch.Defs.Keys).Distinct()) {
      if (values.Contains(name) || partial.Contains(name) || before.Contains(name) || Declared(module, name))
        return (at, $"module-level if that binds {name} again");

      if (branches.Any(branch => branch.Defs.GetValueOrDefault(name) is { Count: > 1 }))
        return (at, $"module-level if whose branch defines {name} twice");

      if (branches.Any(branch => !branch.Defs.ContainsKey(name)))
        return (at, $"the function {name}, which the branch not taken leaves unbound,");

      if (branches.Select(branch => string.Join(",", branch.Defs[name][0].Node("args")!.Nodes("args").Select(argument => argument.Text("arg")))).Distinct().Count() > 1)
        return (at, $"module-level if whose branches define {name} with other parameters");
    }

    foreach (var name in partial.Where(name => !before.Contains(name))) {
      if (Declared(module, name))
        return (at, $"module-level if that binds {name} again");

      if (branches.Any(branch => !branch.Values.Contains(name)))
        return (at, $"the module variable {name}, which the branch not taken leaves unbound,");
    }

    return null;
  }

  /// <summary>Every name the statements of a branch assign on some path, those of nested <c>if</c>s included.</summary>
  private static IEnumerable<string> Assigns(ModuleModel module, IReadOnlyList<PyNode> body)
    => Flat(module, body).SelectMany(inner => inner.Is("If") ? Chain.Of(inner).Bodies.SelectMany(branch => Assigns(module, branch))
      : inner.Kind is "Assign" or "AnnAssign" ? Assigned(inner).Select(target => target.Text("id")!) : []);

  /// <summary>
  /// Makes the statements of a module-level <c>if</c> statements of the module, each under the branch it
  /// stands in, and gives the function of each name every branch defines, not yet registered.
  /// </summary>
  private Dictionary<string, PyNode> Emit(ModuleModel module, Chain chain, PyRange? at, ModuleGuard? outer) {
    var index = Unused(module, "_branch", ++this._branches);
    PyNode value = Number(at, chain.Tests.Count);
    for (var branch = chain.Tests.Count - 1; branch >= 0; --branch)
      value = PyAst.Make("IfExp", chain.Tests[branch].Range, chain.Tests[branch], Number(at, branch), value);

    var chosen = PyAst.Make("Assign", at, new List<PyNode> { PyAst.Make("Name", at, index, PyAst.Singleton("Store")) }, value, null);
    module.Statements.Add(chosen);
    module.Branches.Add(chosen);
    module.Names.Add(index);
    if (outer is not null)
      module.Guards[chosen] = outer;

    var defined = new Dictionary<string, List<(string Own, PyNode Def)>>();
    for (var branch = 0; branch < chain.Bodies.Count; ++branch) {
      var guard = new ModuleGuard(index, branch, outer);
      void Define(string name, PyNode def) {
        var own = Unused(module, $"_{name.TrimStart('_')}", branch);
        var renamed = def.With("name", own);
        module.Functions[own] = new FunctionModel(renamed);
        module.Statements.Add(renamed);
        (defined.TryGetValue(name, out var list) ? list : defined[name] = []).Add((own, def));
      }

      foreach (var inner in Flat(module, chain.Bodies[branch])) {
        if (inner.Is("If")) {
          foreach (var (name, dispatcher) in this.Emit(module, Chain.Of(inner), inner.Range, guard))
            Define(name, dispatcher);
        } else if (inner.Is("FunctionDef")) {
          Define(inner.Text("name")!, inner);
        } else if (inner.Kind is "Assign" or "AnnAssign") {
          foreach (var target in Assigned(inner))
            module.Names.Add(target.Text("id")!);

          module.Statements.Add(inner);
          module.Guards[inner] = guard;
        }
      }
    }

    return defined.ToDictionary(entry => entry.Key, entry => Dispatcher(module, at, entry.Key, index, entry.Value));
  }

  /// <summary>
  /// What a statement of a branch holds outside the slice, quoted, or <see langword="null"/>: a branch defines
  /// functions of plain parameters and assigns one name at a time; a docstring and <c>pass</c> do nothing.
  /// </summary>
  private static string? Shape(ModuleModel module, PyNode statement) {
    switch (statement.Kind) {
      case "FunctionDef":
        var name = statement.Text("name")!;
        var arguments = statement.Node("args")!;
        return Feature(statement) is { } feature ? feature
          : arguments.Nodes("posonlyargs").Count + arguments.Nodes("kwonlyargs").Count > 0 ? $"a positional-only or keyword-only parameter of {name}, which a module-level if defines"
          : arguments.Nodes("defaults").Count > 0 ? $"a default of {name}, which a module-level if defines"
          : statement.Nodes("body").SelectMany(inner => Every(inner, false)).Any(node => node.Kind is "Yield" or "YieldFrom") ? $"the generator {name}, which a module-level if defines"
          : null;
      case "Assign" when statement.Nodes("targets") is [{ Kind: "Name" }]:
      case "AnnAssign" when statement.Node("target")!.Is("Name") && statement.Node("value") is not null:
      case "Expr" when statement.Node("value") is { Kind: "Constant" } docstring && docstring.ConstantKind == "str":
      case "Pass":
        return null;
      default:
        return module.File.Quote(statement);
    }
  }

  /// <summary>Whether the module binds a name by a <c>def</c>, a class or an import.</summary>
  private static bool Declared(ModuleModel module, string name) => module.Functions.ContainsKey(name) || module.Classes.ContainsKey(name) || module.Imports.ContainsKey(name);

  /// <summary>A name the module binds nowhere and no node of it reads: the stem, then with a number until free.</summary>
  private static string Unused(ModuleModel module, string stem, int number) {
    var taken = Every(module.Node, true).SelectMany(node => new[] { node.Text("id"), node.Text("name"), node.Text("arg") }).OfType<string>().ToHashSet();
    var candidate = $"{stem}_{number}";
    while (taken.Contains(candidate) || module.Names.Contains(candidate) || Declared(module, candidate))
      candidate += "_";

    return candidate;
  }

  /// <summary>A node and every node in it; with <paramref name="scopes"/> <see langword="false"/>, not those of the functions, lambdas and classes in it.</summary>
  private static IEnumerable<PyNode> Every(PyNode node, bool scopes)
    => (scopes || node.Kind is not ("FunctionDef" or "AsyncFunctionDef" or "Lambda" or "ClassDef") ? node.Fields.SelectMany(field => field.Value switch {
      PyNode child => Every(child, scopes),
      IReadOnlyList<PyNode?> children => children.OfType<PyNode>().SelectMany(child => Every(child, scopes)),
      _ => []
    }) : []).Prepend(node);

  private static PyNode Number(PyRange? at, int value) => PyAst.Make("Constant", at, new BigInteger(value), null);

  private static PyNode Load(PyRange? at, string name) => PyAst.Make("Name", at, name, PyAst.Singleton("Load"));

  /// <summary>
  /// The function of the name the branches define: it calls the def of the branch taken with its
  /// arguments, by position. A parameter or a result every def annotates alike keeps the annotation.
  /// </summary>
  private static PyNode Dispatcher(ModuleModel module, PyRange? at, string name, string index, List<(string Own, PyNode Def)> branches) {
    var defs = branches.Select(branch => branch.Def).ToList();
    var own = branches.Select(branch => branch.Own).ToList();
    PyNode? Alike(IEnumerable<PyNode?> annotations) {
      var all = annotations.ToList();
      return all.All(annotation => annotation is not null) && all.Select(annotation => module.File.Quote(annotation!)).Distinct().Count() == 1 ? all[0] : null;
    }

    var names = defs[0].Node("args")!.Nodes("args").Select(argument => argument.Text("arg")!).ToList();
    var parameters = names.Select((parameter, position) => PyAst.Make("arg", at, parameter, Alike(defs.Select(def => def.Node("args")!.Nodes("args")[position].Node("annotation"))), null)).ToList();
    PyNode Call(string function) => PyAst.Make("Return", at, PyAst.Make("Call", at, Load(at, function), names.Select(parameter => Load(at, parameter)).ToList(), new List<PyNode>()));
    var body = own.Take(own.Count - 1).Select((function, branch) => PyAst.Make("If", at,
      PyAst.Make("Compare", at, Load(at, index), new List<PyNode> { PyAst.Singleton("Eq") }, new List<PyNode> { Number(at, branch) }), new List<PyNode> { Call(function) }, new List<PyNode>()))
      .Append(Call(own[^1])).ToList();
    var arguments = PyAst.Make("arguments", at, new List<PyNode>(), parameters, null, new List<PyNode>(), new List<PyNode>(), null, new List<PyNode>());
    return PyAst.Make("FunctionDef", at, name, arguments, body, new List<PyNode>(), Alike(defs.Select(def => def.Node("returns"))), null, new List<PyNode>());
  }

}
