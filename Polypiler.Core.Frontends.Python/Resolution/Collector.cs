using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Lowering;
using Polypiler.Core.Frontends.Python.Model;

namespace Polypiler.Core.Frontends.Python.Resolution;

/// <summary>A module of the import read from its file: its name, file and tree.</summary>
/// <param name="Name">The name an import gives it, such as <c>pkg.helper</c>.</param>
/// <param name="File">The file.</param>
/// <param name="Tree">The <c>Module</c> node.</param>
/// <param name="IsPackage">Whether the file is the <c>__init__.py</c> of a package, against which a relative import resolves.</param>
internal sealed record ModuleSource(string Name, SourceFile File, PyNode Tree, bool IsPackage = false);

/// <summary>
/// Collects what the statements of a module declare: its imports, functions, classes and module-level
/// names, the modules of the import it imports, in the order they are written. A <c>try</c> that
/// imports is decided here: the statements CPython runs are collected, the others are not, a
/// <c>del</c> of names is recorded (#2076), and an <c>if</c> of a constant condition is decided
/// while one whose condition only the running module knows is made the statements the initializer
/// runs (#2039). Everything
/// at module level other than these, a docstring, <c>pass</c>, <c>from __future__ import</c> and the
/// block under <c>if __name__ == "__main__":</c>, which a translation does not run, is refused.
/// </summary>
internal sealed partial class Collector(Func<string, ModuleSource?> locate, Dictionary<PyNode, Variable> bound, List<Diagnostic> diagnostics, NamedTupleShapes? shapes = null, int version = PythonFrontend.LatestVersion) {

  private readonly Dictionary<string, ModuleModel> _modules = [];
  private readonly HashSet<string> _loading = [];

  /// <summary>The modules collected, each after the modules it imports.</summary>
  public List<ModuleModel> Modules { get; } = [];

  /// <summary>The modules outside the import for which a module-level <c>try</c> ran its handler, in the order they were met.</summary>
  public List<string> Fallbacks { get; } = [];

  /// <summary>Collects a module and every module of the import it imports.</summary>
  public ModuleModel Collect(ModuleSource source, bool main) {
    var tree = CallbackExpansion.Expand(AliasExpansion.Expand(WithExpansion.Expand(source.Tree)));
    tree = FunctionalNamedTuples.Expand(tree, source.Name, source.File, shapes ?? new(), diagnostics);
    tree = NamedTupleMembers.Expand(DocAssignments.Expand(tree, source.File, version, locate, diagnostics));
    var module = new ModuleModel(source.Name, source.File, tree) { IsMain = main, IsPackage = source.IsPackage };
    this._modules[source.Name] = module;
    this._loading.Add(source.Name);
    if (this.Raising(module, tree) is var raising && !ReferenceEquals(raising, tree)) {
      tree = raising;
      module = new ModuleModel(source.Name, source.File, tree) { IsMain = main, IsPackage = source.IsPackage };
      this._modules[source.Name] = module;
    }

    foreach (var statement in tree.Nodes("body"))
      this.Statement(module, statement);

    this._loading.Remove(source.Name);
    foreach (var function in module.Functions.Values)
      ScopeResolver.CollectLocals(function, bound);

    foreach (var method in module.Classes.Values.SelectMany(type => type.Methods.Values))
      ScopeResolver.CollectLocals(method, bound);

    // A name a function declares global and the module assigns is a variable of the module; every other module-level name holds one value.
    var declared = module.AllFunctions.SelectMany(function => function.Globals).ToHashSet();
    foreach (var statement in module.Statements.Where(statement => statement.Kind is "Assign" or "AnnAssign" or "AugAssign"))
      foreach (var target in Assigned(statement).Where(target => declared.Contains(target.Text("id")!)))
        module.GlobalVariables.TryAdd(target.Text("id")!, new GlobalModel(target.Text("id")!, statement));

    this.Modules.Add(module);
    return module;
  }

  /// <summary>The names a module-level assignment binds.</summary>
  public static IEnumerable<PyNode> Assigned(PyNode statement) => statement.Kind switch {
    "Assign" => statement.Nodes("targets").SelectMany(ScopeResolver.Targets),
    _ => ScopeResolver.Targets(statement.Node("target")!)
  };

  private void Refuse(ModuleModel module, PyNode node, DiagnosticDescriptor descriptor, string message) => diagnostics.Add(module.File.At(node, descriptor, message));

  private void Statement(ModuleModel module, PyNode statement) {
    switch (statement.Kind) {
      case "FunctionDef":
        if (Feature(statement) is { } feature) {
          this.Refuse(module, statement, PythonFrontend.UnsupportedFunctionDescriptor, $"'{feature}' is not supported for functions by the Python frontend");
          break;
        }

        var function = new FunctionModel(statement);
        if (module.Functions.ContainsKey(function.Name) || module.Classes.ContainsKey(function.Name)) {
          this.Refuse(module, statement, PythonFrontend.UnsupportedFunctionDescriptor, $"'redefinition of {function.Name}' is not supported for functions by the Python frontend");
          break;
        }

        module.Functions[function.Name] = function;
        module.Statements.Add(statement);
        break;
      case "AsyncFunctionDef":
        this.Refuse(module, statement, PythonFrontend.EscapingFunctionDescriptor, SubsetCheck.Escaping(statement.Text("name")!) + " (coroutines: #752)");
        break;
      case "ClassDef":
        new ClassCollector(module, diagnostics).Collect(statement);
        if (module.Classes.ContainsKey(statement.Text("name")!))
          module.Statements.Add(statement);

        break;
      case "Expr" when statement.Node("value") is { Kind: "Constant" } docstring && docstring.ConstantKind == "str":
      case "ImportFrom" when statement.Text("module") == "__future__":
      case "Pass":
        break;
      case "Try":
        this.Try(module, statement);
        break;
      case "If" when IsMainGuard(statement):
        module.MainGuard.Add(statement);
        break;
      // A condition CPython knows before the module runs (#2039): the branch it takes stands at module level, the other is never run.
      case "If" when Condition(module, statement.Node("test")!) is { } taken:
        foreach (var inner in statement.Nodes(taken ? "body" : "orelse"))
          this.Statement(module, inner);

        break;
      case "If":
        this.RuntimeIf(module, statement);
        break;
      case "Import":
        this.Import(module, statement);
        break;
      case "ImportFrom":
        this.ImportFrom(module, statement);
        break;
      case "Assign" when statement.Nodes("targets") is [{ Kind: "Name" } all] && all.Text("id") == "__all__":
        module.All = statement.Node("value")!.Nodes("elts").Select(element => element.Text("value") ?? "").ToList();
        break;
      case "Assign" when statement.Nodes("targets").All(target => ScopeResolver.Targets(target).Count() == (target.Is("Name") ? 1 : target.Nodes("elts").Count) && target.Kind is "Name" or "Tuple"):
      case "AnnAssign" when statement.Node("target")!.Is("Name") && statement.Node("value") is not null:
      case "AugAssign" when statement.Node("target")!.Is("Name"):
        module.Statements.Add(statement);
        foreach (var target in Assigned(statement)) {
          module.Names.Add(target.Text("id")!);
          // A name bound again after its del (#2076) is a new binding from here on.
          foreach (var deletion in module.Deletions.Where(deletion => deletion.Name == target.Text("id") && deletion.Rebound is null))
            deletion.Rebound = statement;
        }

        break;
      case "Delete" when statement.Nodes("targets").All(target => target.Is("Name")):
        this.Delete(module, statement);
        break;
      default:
        this.Refuse(module, statement, PythonFrontend.UnsupportedStatementDescriptor, $"statement 'module-level {module.File.Quote(statement)}' is not supported by the Python frontend");
        break;
    }
  }

  /// <summary>
  /// A module-level <c>del</c> of names (#2076): each must be bound where it runs, as CPython raises
  /// <c>NameError</c> otherwise. What reads a name after its <c>del</c> is checked once the whole import is
  /// collected (<see cref="ModuleDeletions"/>); the statement itself emits nothing.
  /// </summary>
  private void Delete(ModuleModel module, PyNode statement) {
    foreach (var name in statement.Nodes("targets").Select(target => target.Text("id")!)) {
      if (!Bound(module, name)) {
        this.Refuse(module, statement, PythonFrontend.UnsupportedStatementDescriptor,
          $"statement 'module-level {module.File.Quote(statement)}', where {name} is not bound, raises NameError when the module is imported, and is not supported by the Python frontend");
        continue;
      }

      module.Deletions.Add(new Deletion(statement, name));
    }
  }

  /// <summary>Whether a name is bound at module level at this point of the collection: a function, a class, an assigned name or an import, not deleted since.</summary>
  private static bool Bound(ModuleModel module, string name)
    => !module.IsDeleted(name) && (module.Functions.ContainsKey(name) || module.Classes.ContainsKey(name) || module.Names.Contains(name) || module.Imports.ContainsKey(name));

  /// <summary>
  /// A module-level <c>try</c> that imports (#1753), as CPython runs it: the statements of its body up
  /// to the first import that fails, then the first handler that catches the failure; the whole body
  /// and the <c>else</c> where none fails. A failure no handler catches is refused as the import is.
  /// </summary>
  private void Try(ModuleModel module, PyNode statement) {
    if (Unsupported(module, statement) is { } shape) {
      this.Refuse(module, statement, PythonFrontend.UnsupportedStatementDescriptor, $"statement 'module-level try with {shape}' is not supported by the Python frontend");
      return;
    }

    foreach (var inner in statement.Nodes("body")) {
      if (this.Failure(module, inner) is not { } failure) {
        this.Statement(module, inner);
        continue;
      }

      if (statement.Nodes("handlers").FirstOrDefault(handler => Catches(handler, failure.Missing is not null)) is not { } caught) {
        this.Statement(module, inner);
        return;
      }

      if (failure.Missing is { } missing && !this.Fallbacks.Contains(missing))
        this.Fallbacks.Add(missing);

      foreach (var handled in caught.Nodes("body"))
        this.Statement(module, handled);

      return;
    }

    foreach (var otherwise in statement.Nodes("orelse"))
      this.Statement(module, otherwise);
  }

  /// <summary>What a module-level <c>try</c> holds outside the import's shape: a <c>finally</c>, a bare <c>except</c>, a name for the exception, or a handler of another exception.</summary>
  private static string? Unsupported(ModuleModel module, PyNode statement) {
    if (statement.Nodes("finalbody").Count > 0)
      return "finally";

    foreach (var handler in statement.Nodes("handlers")) {
      if (handler.Node("type") is not { } type)
        return "a bare except";
      if (handler.Text("name") is { } name)
        return $"except {module.File.Quote(type)} as {name}";
      if (!Names(type).Any(caught => caught is "ImportError" or "ModuleNotFoundError"))
        return $"except {module.File.Quote(type)}";
    }

    return null;
  }

  /// <summary>The names of the exceptions a handler names: one, or those of a tuple.</summary>
  private static IEnumerable<string> Names(PyNode type) => (type.Is("Tuple") ? type.Nodes("elts") : [type]).Select(caught => caught.Is("Name") ? caught.Text("id")! : "");

  /// <summary>Whether a handler catches a failed import: <c>ImportError</c> any, <c>ModuleNotFoundError</c> a missing module only.</summary>
  private static bool Catches(PyNode handler, bool missingModule)
    => Names(handler.Node("type")!).Any(caught => caught == "ImportError" || (missingModule && caught == "ModuleNotFoundError"));

  /// <summary>
  /// How an import statement fails as CPython runs it, without a diagnostic: the module outside the
  /// import it names (<c>ModuleNotFoundError</c>), or a name a module of the import lacks
  /// (<c>ImportError</c>, <see cref="ImportFailure.Missing"/> <see langword="null"/>); <see langword="null"/>
  /// where it succeeds, or where only the import refuses it.
  /// </summary>
  private ImportFailure? Failure(ModuleModel module, PyNode statement) {
    switch (statement.Kind) {
      case "Import":
        return statement.Nodes("names").Select(alias => alias.Text("name")!)
          .FirstOrDefault(name => !LibraryCallMap.IsKnownModule(name) && locate(name) is null) is { } absent ? new ImportFailure(absent) : null;
      case "ImportFrom" when statement.Text("module") != "__future__":
        var level = statement.Number("level");
        var named = statement.Text("module");
        if (level == 0 && named is not null && LibraryCallMap.IsKnownModule(named))
          return null;

        var target = Absolute(module.Name, named, module.IsPackage && level > 0 ? level - 1 : level, level > 0);
        foreach (var alias in statement.Nodes("names")) {
          var name = alias.Text("name")!;
          // from pkg import sub imports a module where the package has one of that name; a star import needs the module alone.
          if (named is null || (name != "*" && locate(target + "." + name) is not null))
            continue;
          if (locate(target) is null)
            return new ImportFailure(target);
          if (name != "*" && this.Load(module, statement, target) is { } user && !user.Functions.ContainsKey(name) && !user.Classes.ContainsKey(name) && !user.Names.Contains(name))
            return new ImportFailure(null);
        }

        return null;
      default:
        return null;
    }
  }

  /// <summary>
  /// The module with each import inside a function whose module is outside the import (#1859) made the
  /// raise CPython makes when it runs, <c>raise ModuleNotFoundError("No module named 'm'")</c>, and the
  /// statements after it in its block, which cannot run, left out; the tree itself where it has none.
  /// </summary>
  private PyNode Raising(ModuleModel module, PyNode tree) {
    var changed = false;
    List<PyNode?> Block(IReadOnlyList<PyNode> statements) {
      var result = new List<PyNode?>();
      foreach (var statement in statements) {
        if (statement.Kind is "Import" or "ImportFrom" && this.Failure(module, statement) is { Missing: { } missing }) {
          var absent = Absent(missing);
          if (!this.Fallbacks.Contains(absent))
            this.Fallbacks.Add(absent);

          var at = statement.Range;
          var error = PyAst.Make("Call", at, PyAst.Make("Name", at, "ModuleNotFoundError", PyAst.Singleton("Load")), new List<PyNode?> { PyAst.Make("Constant", at, $"No module named '{absent}'", null) }, new List<PyNode?>());
          result.Add(PyAst.Make("Raise", at, error, null));
          changed = true;
          return result;
        }

        result.Add(Statement(statement));
      }

      return result;
    }

    PyNode Statement(PyNode statement) {
      if (statement.Kind is "ClassDef")
        return statement.With("body", statement.Nodes("body").Select(member => (PyNode?)(member.Is("FunctionDef") ? Statement(member) : member)).ToList());

      var result = statement;
      foreach (var field in new[] { "body", "orelse", "finalbody" }.Where(field => statement.Get(field) is IReadOnlyList<PyNode?>))
        result = result.With(field, Block(statement.Nodes(field)));

      if (statement.Get("handlers") is IReadOnlyList<PyNode?>)
        result = result.With("handlers", statement.Nodes("handlers").Select(handler => (PyNode?)handler.With("body", Block(handler.Nodes("body")))).ToList());

      if (statement.Get("cases") is IReadOnlyList<PyNode?>)
        result = result.With("cases", statement.Nodes("cases").Select(matchCase => (PyNode?)matchCase.With("body", Block(matchCase.Nodes("body")))).ToList());

      return result;
    }

    // Only the bodies of functions: an import at module level is decided where it is collected.
    var body = tree.Nodes("body").Select(statement => (PyNode?)(statement.Kind is "FunctionDef" or "ClassDef" ? Statement(statement) : statement)).ToList();
    return changed ? tree.With("body", body) : tree;
  }

  /// <summary>The first package of a dotted module name that is outside the import, as CPython names it in <c>ModuleNotFoundError</c>.</summary>
  private string Absent(string name) {
    var parts = name.Split('.');
    return Enumerable.Range(1, parts.Length).Select(count => string.Join('.', parts.Take(count)))
      .First(prefix => !LibraryCallMap.IsKnownModule(prefix) && locate(prefix) is null);
  }

  /// <summary>An import that fails: <see cref="Missing"/> names the module outside the import, or is <see langword="null"/> for a name a module lacks.</summary>
  private sealed record ImportFailure(string? Missing);

  private void Import(ModuleModel module, PyNode statement) {
    foreach (var alias in statement.Nodes("names")) {
      var name = alias.Text("name")!;
      var bound = alias.Text("asname") ?? name.Split('.')[0];
      if (LibraryCallMap.IsKnownModule(name)) {
        if (name.Contains('.') && alias.Text("asname") is null)
          this.Refuse(module, statement, PythonFrontend.UnresolvedDescriptor, $"'{name}' is neither part of this import nor in the Python call map: import it with 'from {name} import …'");
        else
          module.Imports[bound] = new ImportBinding(name, null, statement);

        continue;
      }

      if (this.Load(module, statement, name) is { } user) {
        if (name.Contains('.') && alias.Text("asname") is null)
          this.Refuse(module, statement, PythonFrontend.UnresolvedDescriptor, $"'{name}' is neither part of this import nor in the Python call map: import it with 'import {name} as …'");
        else
          module.Imports[bound] = new ImportBinding(name, null, statement) { User = user };
      }
    }
  }

  private void ImportFrom(ModuleModel module, PyNode statement) {
    var level = statement.Number("level");
    var named = statement.Text("module");
    var aliases = statement.Nodes("names");
    if (aliases.Any(alias => alias.Text("name") == "*")) {
      this.Refuse(module, statement, PythonFrontend.UnresolvedDescriptor, $"'{module.File.Quote(statement)}' is neither part of this import nor in the Python call map: a star import");
      return;
    }

    var target = Absolute(module.Name, named, module.IsPackage && level > 0 ? level - 1 : level, level > 0);
    if (level == 0 && named is not null && LibraryCallMap.IsKnownModule(named)) {
      foreach (var alias in aliases) {
        var name = alias.Text("name")!;
        if (!LibraryCallMap.Has(named, name))
          this.Refuse(module, alias.Line > 1 ? alias : statement, PythonFrontend.UnresolvedDescriptor, $"'{named}.{name}' is neither part of this import nor in the Python call map");
        else
          module.Imports[alias.Text("asname") ?? name] = new ImportBinding(named, name, statement);
      }

      return;
    }

    foreach (var alias in aliases) {
      var name = alias.Text("name")!;
      // from pkg import sub imports a module where the package has one of that name.
      var submodule = target.Length == 0 ? name : target + "." + name;
      if (named is null || locate(submodule) is not null) {
        if (this.Load(module, statement, submodule) is { } loaded)
          module.Imports[alias.Text("asname") ?? name] = new ImportBinding(submodule, null, statement) { User = loaded };

        continue;
      }

      if (this.Load(module, statement, target) is { } user) {
        if (!user.Functions.ContainsKey(name) && !user.Classes.ContainsKey(name) && !user.Names.Contains(name))
          this.Refuse(module, statement, PythonFrontend.UnresolvedDescriptor, $"'{target}.{name}' is neither part of this import nor in the Python call map: '{target}' has no function or class '{name}'");
        else
          module.Imports[alias.Text("asname") ?? name] = new ImportBinding(target, name, statement) { User = user };
      }
    }
  }

  /// <summary>The absolute name of a module a <c>from … import</c> names, relative to the importing module's package.</summary>
  private static string Absolute(string importer, string? named, int level, bool relative) {
    if (!relative)
      return named ?? "";

    var package = importer.Split('.').ToList();
    // The package of a module is its name without the last part; each further dot goes one package up.
    package.RemoveRange(Math.Max(0, package.Count - level), Math.Min(level, package.Count));
    if (named is not null)
      package.Add(named);

    return string.Join('.', package);
  }

  /// <summary>A module of the import by its name, collected on first use; refused where it is missing or imports itself back.</summary>
  private ModuleModel? Load(ModuleModel importer, PyNode statement, string name) {
    if (this._loading.Contains(name)) {
      this.Refuse(importer, statement, PythonFrontend.UnresolvedDescriptor, $"'{name}' is neither part of this import nor in the Python call map: the modules import each other in a cycle");
      return null;
    }

    if (this._modules.TryGetValue(name, out var known))
      return known;

    if (locate(name) is not { } source) {
      this.Refuse(importer, statement, PythonFrontend.UnresolvedDescriptor, $"'{name}' is neither part of this import nor in the Python call map");
      return null;
    }

    return this.Collect(source, false);
  }

  /// <summary>The first feature of a <c>def</c> outside the subset, or <see langword="null"/>.</summary>
  public static string? Feature(PyNode function) {
    var arguments = function.Node("args")!;
    var name = function.Text("name");
    return function.Nodes("decorator_list").Count > 0 ? $"a decorator of {name}"
      : arguments.Node("vararg") is not null ? $"*{arguments.Node("vararg")!.Text("arg")} of {name}"
      : arguments.Node("kwarg") is not null ? $"**{arguments.Node("kwarg")!.Text("arg")} of {name}"
      : function.Nodes("type_params").Count > 0 ? $"a type parameter of {name}"
      : null;
  }

  /// <summary>
  /// The truth of a module-level condition that is the same wherever the module runs (#2039):
  /// <c>True</c>, <c>False</c>, an int literal, <c>typing.TYPE_CHECKING</c> (false when the module
  /// runs), <c>__debug__</c> (true, as the subset runs <c>assert</c>) and <c>not</c> of one; <see langword="null"/>
  /// for any other, such as a test of the platform, which only the running module knows.
  /// </summary>
  private static bool? Condition(ModuleModel module, PyNode test) => test.Kind switch {
    "Constant" => test.Value switch {
      bool truth => truth,
      System.Numerics.BigInteger number => !number.IsZero,
      _ => null
    },
    "Name" when test.Text("id") == "__debug__" => true,
    "Name" => module.Imports.GetValueOrDefault(test.Text("id")!) is { Module: "typing", Name: "TYPE_CHECKING", User: null } ? false : null,
    "Attribute" => test.Text("attr") == "TYPE_CHECKING" && test.Node("value") is { Kind: "Name" } owner
      && module.Imports.GetValueOrDefault(owner.Text("id")!) is { Module: "typing", Name: null, User: null } ? false : null,
    "UnaryOp" when test.Operator() == "Not" => !Condition(module, test.Node("operand")!),
    _ => null
  };

  /// <summary>Whether a statement is <c>if __name__ == "__main__":</c>.</summary>
  public static bool IsMainGuard(PyNode statement)
    => statement.Node("test") is { Kind: "Compare" } test && test.Nodes("ops") is [{ Kind: "Eq" }]
      && test.Node("left") is { Kind: "Name" } left && left.Text("id") == "__name__"
      && test.Nodes("comparators") is [{ Kind: "Constant" } main] && main.Text("value") == "__main__";

}
