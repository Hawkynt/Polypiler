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

  private void RuntimeIf(ModuleModel module, PyNode statement) {
    var tests = new List<PyNode>();
    var bodies = new List<IReadOnlyList<PyNode>>();
    for (var current = statement; ;) {
      tests.Add(current.Node("test")!);
      bodies.Add(current.Nodes("body"));
      if (current.Nodes("orelse") is [{ Kind: "If" } next]) {
        current = next;
        continue;
      }

      bodies.Add(current.Nodes("orelse"));
      break;
    }

    if (bodies.SelectMany(body => body).FirstOrDefault(inner => Shape(module, inner) is not null) is { } unsupported) {
      this.Refuse(module, unsupported, unsupported.Is("FunctionDef") ? PythonFrontend.UnsupportedFunctionDescriptor : PythonFrontend.UnsupportedStatementDescriptor,
        unsupported.Is("FunctionDef") ? $"'{Shape(module, unsupported)}' is not supported for functions by the Python frontend"
          : $"statement 'module-level if with {Shape(module, unsupported)}' is not supported by the Python frontend");
      return;
    }

    // What each branch binds: the defs by name, and the names it assigns.
    var defined = bodies.Select(body => body.Where(inner => inner.Is("FunctionDef")).ToList()).ToList();
    var assigned = bodies.Select(body => body.Where(inner => inner.Kind is "Assign" or "AnnAssign").SelectMany(Assigned).Select(target => target.Text("id")!).ToHashSet()).ToList();
    var functions = defined.SelectMany(defs => defs).Select(def => def.Text("name")!).Distinct().ToList();
    var values = assigned.SelectMany(names => names).Distinct().ToList();
    if (Conflict(module, defined, assigned, functions, values) is { } conflict) {
      this.Refuse(module, statement, PythonFrontend.UnsupportedStatementDescriptor, $"statement '{conflict}' is not supported by the Python frontend");
      return;
    }

    var index = Unused(module, "_branch", ++this._branches);
    var at = statement.Range;
    PyNode value = Number(at, tests.Count);
    for (var branch = tests.Count - 1; branch >= 0; --branch)
      value = PyAst.Make("IfExp", tests[branch].Range, tests[branch], Number(at, branch), value);

    var chosen = PyAst.Make("Assign", at, new List<PyNode> { PyAst.Make("Name", at, index, PyAst.Singleton("Store")) }, value, null);
    module.Statements.Add(chosen);
    module.Branches.Add(chosen);
    module.Names.Add(index);

    var renamed = new Dictionary<string, List<string>>();
    for (var branch = 0; branch < bodies.Count; ++branch)
      foreach (var inner in bodies[branch].Where(inner => inner.Kind is "FunctionDef" or "Assign" or "AnnAssign")) {
        var guarded = inner;
        if (inner.Is("FunctionDef")) {
          var name = inner.Text("name")!;
          var own = Unused(module, $"_{name.TrimStart('_')}", branch);
          guarded = inner.With("name", own);
          module.Functions[own] = new FunctionModel(guarded);
          (renamed.TryGetValue(name, out var list) ? list : renamed[name] = []).Add(own);
        } else {
          foreach (var target in Assigned(inner))
            module.Names.Add(target.Text("id")!);
        }

        module.Statements.Add(guarded);
        module.Guards[guarded] = new ModuleGuard(index, branch);
      }

    foreach (var (name, own) in renamed) {
      var dispatcher = Dispatcher(module, at, name, index, defined.Select(defs => defs.First(def => def.Text("name") == name)).ToList(), own);
      module.Functions[name] = new FunctionModel(dispatcher);
      module.Statements.Add(dispatcher);
    }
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

  /// <summary>
  /// Why the names the branches bind are outside the slice, or <see langword="null"/>: a name a path
  /// leaves unbound, which CPython reads as a <c>NameError</c>; a def of a name the module binds otherwise
  /// or that a branch defines twice; defs of one name whose parameters differ, which a call binds differently.
  /// </summary>
  private static string? Conflict(ModuleModel module, List<List<PyNode>> defined, List<HashSet<string>> assigned, List<string> functions, List<string> values) {
    foreach (var name in functions) {
      if (values.Contains(name) || module.Names.Contains(name) || Declared(module, name))
        return $"module-level if that binds {name} again";

      if (defined.Any(defs => defs.Count(def => def.Text("name") == name) > 1))
        return $"module-level if whose branch defines {name} twice";

      if (defined.Any(defs => defs.All(def => def.Text("name") != name)))
        return $"the function {name}, which the branch not taken leaves unbound,";

      var parameters = defined.Select(defs => string.Join(",", defs.First(def => def.Text("name") == name).Node("args")!.Nodes("args").Select(argument => argument.Text("arg")))).Distinct().ToList();
      if (parameters.Count > 1)
        return $"module-level if whose branches define {name} with other parameters";
    }

    foreach (var name in values.Where(name => !module.Names.Contains(name))) {
      if (Declared(module, name))
        return $"module-level if that binds {name} again";

      if (assigned.Any(names => !names.Contains(name)))
        return $"the module variable {name}, which the branch not taken leaves unbound,";
    }

    return null;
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
  private static PyNode Dispatcher(ModuleModel module, PyRange? at, string name, string index, List<PyNode> defs, List<string> own) {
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
