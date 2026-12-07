using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;

namespace Polypiler.Core.Frontends.Python.Resolution;

/// <summary>
/// The <c>del</c> of names at module level (#2076), checked once the whole import is collected. A name
/// deleted and not bound again is no name of the module after the import, so CPython raises
/// <c>NameError</c>, <c>AttributeError</c> or <c>ImportError</c> where anything reads it then:
/// - a later statement of the module, up to the statement that binds it again;
/// - a function or method of the module, whose body runs after the import, unless it binds the name
///   itself or belongs to a function or class that is deleted too;
/// - another module of the import, by <c>from m import name</c> or <c>m.name</c>;
/// - <c>__all__</c>, and a <c>global</c> declaration of a function, which writes the name back.
/// Each is refused by name; a <c>del</c> that nothing reads afterwards emits nothing.
/// </summary>
internal static class ModuleDeletions {

  /// <summary>Checks every <c>del</c> of every module of the import.</summary>
  public static void Check(IReadOnlyList<ModuleModel> modules, List<Diagnostic> diagnostics) {
    foreach (var module in modules)
      foreach (var deletion in module.Deletions)
        if (Reader(modules, module, deletion) is { } reader)
          diagnostics.Add(module.File.At(deletion.Statement, PythonFrontend.UnsupportedStatementDescriptor,
            $"statement 'module-level {module.File.Quote(deletion.Statement)}', which {reader}, is not supported by the Python frontend: CPython raises NameError there, as the name is gone"));
  }

  /// <summary>What reads a deleted name after its <c>del</c>, in words; <see langword="null"/> where nothing does.</summary>
  private static string? Reader(IReadOnlyList<ModuleModel> modules, ModuleModel module, Deletion deletion) {
    var name = deletion.Name;
    if (module.AllFunctions.FirstOrDefault(function => function.Globals.Contains(name)) is { } writer)
      return $"{writer.Name} declares global";

    if (module.All?.Contains(name) == true)
      return "__all__ names";

    var after = module.Statements.Where(statement => statement.Kind is not ("FunctionDef" or "ClassDef") && Follows(statement, deletion.Statement)
      && (deletion.Rebound is null || !Follows(statement, deletion.Rebound)));
    if (after.Any(statement => Reads(statement, name)))
      return "the module reads after it";

    if (deletion.Rebound is not null)
      return null;

    if (module.AllFunctions.FirstOrDefault(function => !Gone(module, function) && !function.BindsOwn(name) && function.Body.Any(statement => Reads(statement, name))) is { } reading)
      return $"{reading.Name} reads after it";

    return modules.Where(other => !ReferenceEquals(other, module)).Any(other => Imports(other, module, name)) ? "another module of the import reads" : null;
  }

  /// <summary>Whether a function runs only within a function or class that is deleted itself, which nothing calls once the import is done.</summary>
  private static bool Gone(ModuleModel module, FunctionModel function) {
    var outer = function;
    while (outer.Parent is not null)
      outer = outer.Parent;

    return outer.Owner is { } owner ? module.IsDeleted(owner.Name) : module.IsDeleted(outer.Name);
  }

  /// <summary>Whether a statement stands after another in the source.</summary>
  private static bool Follows(PyNode statement, PyNode other)
    => statement.Line > other.Line || statement.Line == other.Line && statement.Column > other.Column;

  /// <summary>Whether a node reads a name anywhere inside it.</summary>
  private static bool Reads(PyNode node, string name)
    => Walk(node).Any(inner => inner.Is("Name") && inner.Text("id") == name && inner.Node("ctx")?.Kind is not ("Store" or "Del"));

  /// <summary>Whether a module takes a name of another by <c>from m import name</c> or reads it as <c>m.name</c>.</summary>
  private static bool Imports(ModuleModel reader, ModuleModel module, string name) {
    var aliases = reader.Imports.Where(binding => binding.Value.Module == module.Name && binding.Value.Name is null).Select(binding => binding.Key).ToHashSet();
    return reader.Imports.Values.Any(binding => binding.Module == module.Name && binding.Name == name)
      || Walk(reader.Node).Any(node => node.Is("Attribute") && node.Text("attr") == name && node.Node("value") is { Kind: "Name" } owner && aliases.Contains(owner.Text("id")!));
  }

  /// <summary>Every node of a tree, the node first.</summary>
  private static IEnumerable<PyNode> Walk(PyNode node) {
    yield return node;
    foreach (var (_, value) in node.Fields) {
      if (value is PyNode child) {
        foreach (var inner in Walk(child))
          yield return inner;
      } else if (value is IEnumerable<PyNode> children) {
        foreach (var inner in children.SelectMany(Walk))
          yield return inner;
      }
    }
  }

}
