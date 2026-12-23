using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;

namespace Polypiler.Core.Frontends.Python.Resolution;

/// <summary>
/// <c>X.__doc__</c> of a function, a class or a field of a named tuple (#2082), whose values the import
/// knows: CPython's own (the docstring, cleaned as CPython 3.13 compiles it, <c>None</c> without one,
/// <c>'P(x, y)'</c> for a named tuple, <c>'Alias for field number 0'</c> for its field), or the one a
/// module-level <c>X.__doc__ = value</c> assigned. Each assignment becomes a name of the module of its
/// own, which the import evaluates as any; a read at module level takes the value in force at its
/// statement, a read in a function the value after the import, as it runs after it.
/// </summary>
internal static class DocAssignments {

  /// <summary>The prefix of the name of the module that holds a value assigned to a <c>__doc__</c>.</summary>
  public const string Prefix = "_ply_doc_";

  private const string Doc = "__doc__";

  /// <summary>What a <c>__doc__</c> belongs to: the key of its values, and the value CPython gives it, or why the import refuses to read it.</summary>
  private sealed record Owner(string? Key, object? Default, string? Problem);

  public static PyNode Expand(PyNode tree, SourceFile file, int version, Func<string, ModuleSource?> locate, List<Diagnostic> diagnostics) {
    var body = tree.Nodes("body");
    if (!body.SelectMany(NamedTupleMembers.Walk).Any(node => node.Is("Attribute") && node.Text("attr") == Doc))
      return tree;

    var definitions = new Dictionary<string, PyNode>();
    var imported = new Dictionary<string, (string Module, string Name)>();
    var modules = new Dictionary<string, string>();
    foreach (var statement in body) {
      switch (statement.Kind) {
        case "FunctionDef" or "ClassDef":
          definitions[statement.Text("name")!] = statement;
          break;
        case "ImportFrom" when statement.Number("level") == 0 && statement.Text("module") is { } module:
          foreach (var alias in statement.Nodes("names"))
            imported[alias.Text("asname") ?? alias.Text("name")!] = (module, alias.Text("name")!);

          break;
        case "Import":
          // import a.b binds a, the package; import a.b as c binds c, the module a.b.
          foreach (var alias in statement.Nodes("names"))
            modules[alias.Text("asname") ?? alias.Text("name")!.Split('.')[0]] = alias.Text("asname") is null ? alias.Text("name")!.Split('.')[0] : alias.Text("name")!;

          break;
      }
    }

    // A name of the module assigned once, a str literal, and declared global by no function: the value of a __doc__ may use it (_T.format(...)).
    var globals = body.SelectMany(NamedTupleMembers.Walk).Where(node => node.Is("Global")).SelectMany(node => node.Texts("names")).ToHashSet();
    var constants = body.Where(statement => statement.Kind is "Assign" or "AnnAssign" or "AugAssign")
      .SelectMany(statement => (statement.Is("Assign") ? statement.Nodes("targets") : [statement.Node("target")!]).Select(target => (Target: target, Statement: statement)))
      .GroupBy(pair => pair.Target.Text("id") ?? "")
      .Where(group => group.Key.Length > 0 && !globals.Contains(group.Key) && group.Count() == 1 && group.Single().Statement is { Kind: "Assign" } single
        && single.Nodes("targets").Count == 1 && single.Node("value") is { Kind: "Constant", Value: string })
      .ToDictionary(group => group.Key, group => group.Single().Statement.Node("value")!);

    // The assignments, in their order: the name each value is held in.
    var assigned = new Dictionary<int, (string Key, string? Held)>();
    var counts = new Dictionary<string, int>();
    for (var index = 0; index < body.Count; ++index) {
      if (Assignment(body[index]) is not { } target)
        continue;

      var owner = Resolve(target, []);
      if (owner is not { Key: { } key }) {
        diagnostics.Add(file.At(body[index], PythonFrontend.UnsupportedStatementDescriptor,
          $"statement '{file.Quote(body[index])}' is not supported by the Python frontend: {(owner is null ? "a __doc__ of something other than a function, a class or a field of a named tuple of the module" : "a __doc__ of a function or class of another module of the import")}"));
        continue;
      }

      if (body[index].Node("value") is { Kind: "Constant" } constant && constant.ConstantKind is not ("str" or "none")) {
        diagnostics.Add(file.At(body[index], PythonFrontend.UnsupportedStatementDescriptor,
          $"statement '{file.Quote(body[index])}' is not supported by the Python frontend: a __doc__ of the type {constant.ConstantKind}"));
        continue;
      }

      // None is held by no name: a name of the module that only ever holds None is not one the import keeps.
      counts[key] = counts.GetValueOrDefault(key) + 1;
      assigned[index] = (key, body[index].Node("value") is { Kind: "Constant", Value: null } ? null : $"{Prefix}{key.Replace('.', '_')}_{counts[key]}");
    }

    var final = assigned.Values.GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.Last().Held);
    var rewritten = new List<PyNode>();
    for (var index = 0; index < body.Count; ++index) {
      var statement = body[index];
      var current = assigned.Where(pair => pair.Key < index).GroupBy(pair => pair.Value.Key).ToDictionary(group => group.Key, group => group.MaxBy(pair => pair.Key).Value.Held);
      if (assigned.TryGetValue(index, out var held)) {
        if (held.Held is null)
          continue;

        var value = Substitute(Propagated(statement.Node("value")!), current, null);
        rewritten.Add(PyAst.Make("Assign", statement.Range, new List<PyNode?> { PyAst.Make("Name", statement.Range, held.Held, PyAst.Singleton("Store")) }, value, null));
      } else {
        rewritten.Add(Substitute(statement, current, null));
      }
    }

    return tree.With("body", rewritten);

    // The value of a __doc__ with each name of a str constant of the module replaced by its literal.
    PyNode Propagated(PyNode node)
      => node.Is("Name") && node.Text("id") is { } name && constants.TryGetValue(name, out var literal) ? PyAst.Make("Constant", node.Range, literal.Value, null) : Rebuilt(node, Propagated);

    // A node with each read of a __doc__ the import knows replaced by its value: in force at the statement at module level, final in a function.
    PyNode Substitute(PyNode node, Dictionary<string, string?> current, HashSet<string>? locals) {
      if (node.Kind is "FunctionDef" or "Lambda") {
        var inner = Locals(node, locals);
        return Rebuilt(node, child => Substitute(child, final, inner));
      }

      if (node.Is("Attribute") && node.Text("attr") == Doc && node.Node("ctx")?.Kind == "Load" && Resolve(node.Node("value")!, locals ?? []) is { } owner) {
        if (owner.Key is { } assignedKey && current.TryGetValue(assignedKey, out var holding))
          return holding is null ? PyAst.Make("Constant", node.Range, null, null) : PyAst.Make("Name", node.Range, holding, PyAst.Singleton("Load"));

        if (owner.Problem is { } problem) {
          diagnostics.Add(file.At(node, PythonFrontend.UnresolvedDescriptor, $"'{file.Quote(node)}' is not supported by the Python frontend: {problem}"));
          return node;
        }

        return PyAst.Make("Constant", node.Range, owner.Default, null);
      }

      return Rebuilt(node, child => Substitute(child, current, locals));
    }

    // The function, class or field a node names, where it is one of the module or of another module of the import; null for anything else.
    Owner? Resolve(PyNode node, HashSet<string> locals) {
      if (node.Is("Name") && node.Text("id") is { } name && !locals.Contains(name)) {
        if (definitions.TryGetValue(name, out var definition))
          return new(name, Default(definition), Generated(definition));

        if (imported.TryGetValue(name, out var import))
          return Foreign(import.Module, import.Name);

        return null;
      }

      if (!node.Is("Attribute"))
        return null;

      var holder = node.Node("value")!;
      if (holder.Is("Name") && holder.Text("id") is { } alias && !locals.Contains(alias) && modules.TryGetValue(alias, out var module))
        return Foreign(module, node.Text("attr")!);

      if (holder.Is("Name") && holder.Text("id") is { } type && !locals.Contains(type) && definitions.GetValueOrDefault(type) is { Kind: "ClassDef" } declared
          && Fields(declared) is { } fields && fields.IndexOf(node.Text("attr")!) is var position and >= 0)
        return new($"{type}.{node.Text("attr")}", $"Alias for field number {position}", null);

      return null;
    }

    // The __doc__ of a function or class of another module of the import: its docstring, which that module does not assign.
    Owner? Foreign(string module, string name) {
      if (locate(module)?.Tree is not { } other)
        return null;

      var statements = other.Nodes("body");
      if (statements.FirstOrDefault(statement => statement.Kind is "FunctionDef" or "ClassDef" && statement.Text("name") == name) is not { } definition)
        return null;

      if (statements.Any(statement => Assignment(statement) is { Kind: "Name" } target && target.Text("id") == name))
        return new(null, null, $"the __doc__ of {module}.{name}, which that module assigns");

      return definition.Is("FunctionDef") || Generated(definition) is null && Kind(definition) is null
        ? new(null, Default(definition), null)
        : new(null, null, $"the __doc__ of the class {module}.{name} of another module, which CPython generates");
    }

    object? Default(PyNode definition) {
      if (Docstring(definition) is { } docstring)
        return version >= 13 ? Clean(docstring) : docstring;

      return Kind(definition) == FunctionalNamedTuples.Derived ? null
        : Fields(definition) is { } fields && definition.Is("ClassDef") && (Kind(definition) is not null || IsNamedTuple(definition)) ? $"{definition.Text("name")}({string.Join(", ", fields)})"
        : null;
    }
  }

  /// <summary>The target of <c>X.__doc__ = value</c> of a statement, or <see langword="null"/>.</summary>
  private static PyNode? Assignment(PyNode statement)
    => statement.Is("Assign") && statement.Nodes("targets") is [{ Kind: "Attribute" } target] && target.Text("attr") == Doc ? target.Node("value") : null;

  /// <summary>Why the import does not read the <c>__doc__</c> CPython generates for a class: a dataclass's or an enum's without a docstring; <see langword="null"/> for any other.</summary>
  private static string? Generated(PyNode definition) {
    if (!definition.Is("ClassDef") || Docstring(definition) is not null)
      return null;

    if (definition.Nodes("decorator_list").Any(decorator => Named(decorator.Is("Call") ? decorator.Node("func")! : decorator) == "dataclass"))
      return $"the __doc__ CPython generates for the dataclass {definition.Text("name")}";

    return definition.Nodes("bases").Any(@base => Named(@base) is "Enum" or "IntEnum") ? $"the __doc__ CPython generates for the enum {definition.Text("name")}" : null;
  }

  private static string? Named(PyNode node) => node.Text("id") ?? node.Text("attr");

  private static string? Kind(PyNode definition) => definition.Text(FunctionalNamedTuples.Kind);

  private static bool IsNamedTuple(PyNode definition) => definition.Nodes("bases").Any(@base => Named(@base) == "NamedTuple");

  /// <summary>The fields of a named tuple class, in their order; <see langword="null"/> for another class.</summary>
  private static List<string>? Fields(PyNode definition)
    => definition.Get(FunctionalNamedTuples.FieldNames) is List<string> marked ? marked
      : IsNamedTuple(definition) ? [.. definition.Nodes("body").Where(member => member.Is("AnnAssign")).Select(member => member.Node("target")!.Text("id")).OfType<string>()]
      : null;

  /// <summary>The docstring of a function or class as written, or <see langword="null"/>.</summary>
  private static string? Docstring(PyNode definition)
    => definition.Get(FunctionalNamedTuples.Docstring) as string
      ?? (definition.Nodes("body") is [{ Kind: "Expr" } head, ..] && head.Node("value") is { Kind: "Constant", Value: string text } ? text : null);

  /// <summary>
  /// A docstring as CPython 3.13 compiles it (<c>_PyCompile_CleanDoc</c>, Python/compile.c, PSF-2.0):
  /// tabs expanded, the first line without its leading spaces, the others without the least
  /// indentation of those that are not blank.
  /// </summary>
  public static string Clean(string docstring) {
    var lines = ExpandTabs(docstring).Split('\n');
    var margin = lines.Skip(1).Where(line => line.TrimStart(' ').Length > 0).Select(line => line.Length - line.TrimStart(' ').Length).DefaultIfEmpty(0).Min();
    var text = new StringBuilder(lines[0].TrimStart(' '));
    foreach (var line in lines.Skip(1)) {
      var spaces = line.Length - line.TrimStart(' ').Length;
      text.Append('\n').Append(line[Math.Min(margin, spaces)..]);
    }

    return text.ToString();
  }

  /// <summary><c>str.expandtabs()</c>: each tab to the next column of eight, the column counted from the last line break.</summary>
  private static string ExpandTabs(string text) {
    var expanded = new StringBuilder();
    var column = 0;
    foreach (var character in text) {
      if (character == '\t') {
        expanded.Append(' ', 8 - column % 8);
        column += 8 - column % 8;
      } else {
        expanded.Append(character);
        column = character is '\n' or '\r' ? 0 : column + 1;
      }
    }

    return expanded.ToString();
  }

  /// <summary>The names a function or lambda binds, those of the functions around it included, without those it declares global.</summary>
  private static HashSet<string> Locals(PyNode function, HashSet<string>? outer) {
    var locals = new HashSet<string>(outer ?? []);
    var arguments = function.Node("args")!;
    foreach (var field in new[] { "posonlyargs", "args", "kwonlyargs" })
      locals.UnionWith(arguments.Nodes(field).Select(argument => argument.Text("arg")!));

    foreach (var field in new[] { "vararg", "kwarg" })
      if (arguments.Node(field) is { } rest)
        locals.Add(rest.Text("arg")!);

    var inside = (function.Is("Lambda") ? [function.Node("body")!] : function.Nodes("body")).SelectMany(NamedTupleMembers.Walk).ToList();
    locals.UnionWith(inside.Where(node => node.Is("Name") && node.Node("ctx")!.Is("Store")).Select(node => node.Text("id")!));
    locals.UnionWith(inside.Where(node => node.Kind is "FunctionDef" or "ClassDef").Select(node => node.Text("name")!));
    locals.UnionWith(inside.Where(node => node.Is("alias")).Select(node => node.Text("asname") ?? node.Text("name")!.Split('.')[0]));
    locals.UnionWith(inside.Where(node => node.Is("ExceptHandler") && node.Text("name") is not null).Select(node => node.Text("name")!));
    locals.ExceptWith(inside.Where(node => node.Is("Global")).SelectMany(node => node.Texts("names")));
    return locals;
  }

  private static PyNode Rebuilt(PyNode node, Func<PyNode, PyNode> rewrite)
    => new(node.Kind, node.Range, [.. node.Fields.Select(field => (field.Name, field.Value switch {
      PyNode child => rewrite(child),
      IReadOnlyList<PyNode?> children => children.Select(child => child is null ? null : rewrite(child)).ToList(),
      var value => value
    }))]);

}
