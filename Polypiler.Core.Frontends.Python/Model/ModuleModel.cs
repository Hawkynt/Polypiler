using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python.Model;

/// <summary>
/// The value a module-level name holds, or a default, worked out where the module's statements run: a
/// number, a truth value or a string as an IR constant, or a table of numbers as a global array of
/// the module that nothing writes.
/// </summary>
/// <param name="Type">The type of the value.</param>
/// <param name="Value">The constant expression of a scalar or a string; <see langword="null"/> for a table.</param>
/// <param name="Table">The global of a table; <see langword="null"/> for a scalar.</param>
internal sealed record ConstantValue(PyType Type, IrExpr? Value, IrGlobal? Table);

/// <summary>
/// What the module's initializer gives its value where the module is imported, in the order the module
/// runs: a default that calls code of the module (#2018), or a module-level name whose value does (#2028).
/// </summary>
/// <param name="Parameter">The parameter of a default; <see langword="null"/> for a module-level name.</param>
/// <param name="Name">The module-level name; <see langword="null"/> for a default.</param>
/// <param name="Expression">The expression that gives the value.</param>
/// <param name="Statement">The module-level statement of a name, or the default's expression.</param>
/// <param name="Position">The index of the module-level statement that runs it: the assignment, or the def or class of a default.</param>
internal sealed record DeferredValue(Variable? Parameter, string? Name, PyNode Expression, PyNode Statement, int Position) {

  /// <summary>The variable of the module the value goes to.</summary>
  public IrGlobal? Held { get; set; }

  /// <summary>How many statements of the initializer run up to and with the one that gives the value.</summary>
  public int End { get; set; }

  /// <summary>The branch of a module-level <c>if</c> the value is given in (#2039), or <see langword="null"/> where it is given on every path.</summary>
  public ModuleGuard? Guard { get; init; }

  /// <summary>What a refusal calls the value: the default of a parameter, or the module variable.</summary>
  public string Described => this.Parameter is { } parameter ? $"the default of parameter '{parameter.Name}'" : $"the module variable {this.Name}";

}

/// <summary>
/// The branch of a module-level <c>if</c> whose condition only the running module knows (#2039): the
/// initializer runs a statement of the branch only where the variable of the module that holds the
/// number of the branch taken holds this one.
/// </summary>
/// <param name="Index">The name of the variable that holds the number of the branch taken.</param>
/// <param name="Branch">The number of the branch, from 0 for the <c>if</c>; the last is the <c>else</c>.</param>
/// <param name="Outer">The branch a nested <c>if</c> stands in, or <see langword="null"/>.</param>
internal sealed record ModuleGuard(string Index, int Branch, ModuleGuard? Outer);

/// <summary>A module-level name a function declares <c>global</c> and assigns: a variable of the module.</summary>
/// <param name="Name">The name.</param>
/// <param name="Node">The module-level assignment that gives it its first value.</param>
internal sealed record GlobalModel(string Name, PyNode Node) {

  /// <summary>The type of the values it holds.</summary>
  public PyType Type { get; set; } = PyType.Unknown;

  /// <summary>The first value, worked out where the module's statements run.</summary>
  public ConstantValue? Initial { get; set; }

  /// <summary>Whether the initializer gives it its first value, a function value typed with the functions (#2066).</summary>
  public bool Deferred { get; set; }

  /// <summary>The global of the IR.</summary>
  public IrGlobal? Ir { get; set; }

}

/// <summary>A name a module-level <c>del</c> deletes (#2076).</summary>
internal sealed class Deletion(PyNode statement, string name) {

  /// <summary>The <c>del</c> statement.</summary>
  public PyNode Statement { get; } = statement;

  /// <summary>The name it deletes.</summary>
  public string Name { get; } = name;

  /// <summary>The module-level statement that binds the name again after it, or <see langword="null"/> where none does.</summary>
  public PyNode? Rebound { get; set; }

}

/// <summary>What an imported name is bound to.</summary>
/// <param name="Module">The module: one of the standard library's (<c>math</c>, <c>struct</c>, …) or a module of the import.</param>
/// <param name="Name">The name imported from it with <c>from … import</c>; <see langword="null"/> for the module itself.</param>
/// <param name="Node">The import statement.</param>
internal sealed record ImportBinding(string Module, string? Name, PyNode Node) {

  /// <summary>The module of the import a binding names, or <see langword="null"/> for a module of the standard library.</summary>
  public ModuleModel? User { get; init; }

}

/// <summary>A module of the import: its functions, classes, constants, globals and imports.</summary>
internal sealed class ModuleModel {

  /// <summary>
  /// The defaults and the module-level names whose value calls a function or a class of the module, in
  /// the order the module runs them: each is evaluated at import, into a variable of the module of its
  /// own (#2018, #2028).
  /// </summary>
  public List<DeferredValue> Deferred { get; } = [];

  /// <summary>The module-level names the initializer gives their value (#2028), with the type inference gives them.</summary>
  public Dictionary<string, PyType> DeferredNames { get; } = [];

  /// <summary>
  /// The module-level statements that stand in a branch of a module-level <c>if</c> whose condition only
  /// the running module knows (#2039), with their branch: the initializer runs them where that branch is taken.
  /// </summary>
  public Dictionary<PyNode, ModuleGuard> Guards { get; } = new(ReferenceEqualityComparer.Instance);

  /// <summary>The assignments of the number of the branch a module-level <c>if</c> takes (#2039): the initializer runs them, never the compiler.</summary>
  public HashSet<PyNode> Branches { get; } = new(ReferenceEqualityComparer.Instance);

  /// <summary>Describes a module.</summary>
  /// <param name="name">The name of the module, as an import names it.</param>
  /// <param name="file">The file the module is read from.</param>
  /// <param name="node">The <c>Module</c> node.</param>
  public ModuleModel(string name, SourceFile file, PyNode node) {
    this.Name = name;
    this.File = file;
    this.Node = node;
  }

  /// <summary>The name of the module.</summary>
  public string Name { get; }

  /// <summary>The file the module is read from.</summary>
  public SourceFile File { get; }

  /// <summary>The <c>Module</c> node.</summary>
  public PyNode Node { get; }

  /// <summary>Whether the module is the one the import started from: its public functions are the exports.</summary>
  public bool IsMain { get; init; }

  /// <summary>What the names of the module's functions start with in the IR: nothing in the main module, the module's name in another.</summary>
  public string Prefix => this.IsMain ? "" : this.Name.Replace('.', '_') + "_";

  /// <summary>
  /// Whether the module decodes text that may be invalid - <c>decode</c>, <c>str(b, encoding)</c> or
  /// <c>open</c> - and so may raise <c>UnicodeDecodeError</c>, which a handler of <c>ValueError</c> then
  /// also catches (#1854).
  /// </summary>
  public bool Decodes { get; set; }

  /// <summary>Whether the module is the <c>__init__.py</c> of a package.</summary>
  public bool IsPackage { get; init; }

  /// <summary>The module-level functions, by name, in source order.</summary>
  public Dictionary<string, FunctionModel> Functions { get; } = [];

  /// <summary>The classes, by name, in source order.</summary>
  public Dictionary<string, ClassModel> Classes { get; } = [];

  /// <summary>The names the module's statements assign, known before their values are.</summary>
  public HashSet<string> Names { get; } = [];

  /// <summary>The module-level names that hold one value for every function: constants and tables.</summary>
  public Dictionary<string, ConstantValue> Constants { get; } = [];

  /// <summary>The module-level names functions assign through <c>global</c>.</summary>
  public Dictionary<string, GlobalModel> GlobalVariables { get; } = [];

  /// <summary>The names imports bind, by the name they bind.</summary>
  public Dictionary<string, ImportBinding> Imports { get; } = [];

  /// <summary>The <c>del</c> of names at module level (#2076), one per name, in source order.</summary>
  public List<Deletion> Deletions { get; } = [];

  /// <summary>Whether a name is deleted at module level and not bound again after it (#2076): it is no name of the module once it is imported.</summary>
  public bool IsDeleted(string name) => this.Deletions.Any(deletion => deletion.Name == name && deletion.Rebound is null);

  /// <summary>The names <c>__all__</c> lists, or <see langword="null"/> where the module has none.</summary>
  public IReadOnlyList<string>? All { get; set; }

  /// <summary>The source of the module's statements whose names the inference has to type from what they are assigned: the module-level assignments, in order.</summary>
  public List<PyNode> Statements { get; } = [];

  /// <summary>
  /// The blocks under <c>if __name__ == "__main__":</c>, which a translation does not run: their calls
  /// only tell the types the functions of the import are called with (#1738).
  /// </summary>
  public List<PyNode> MainGuard { get; } = [];

  /// <summary>Every function of the module: module-level ones, methods, and those nested in them, each after the one it stands in.</summary>
  public IEnumerable<FunctionModel> AllFunctions {
    get {
      IEnumerable<FunctionModel> With(FunctionModel function) => function.Nested.Values.SelectMany(With).Prepend(function);
      return this.Functions.Values.Concat(this.Classes.Values.SelectMany(type => type.Methods.Values)).SelectMany(With);
    }
  }

  /// <summary>Whether a function of the module is exported: listed in <c>__all__</c>, or public where there is none.</summary>
  public bool Exports(FunctionModel function)
    => this.IsMain && function.Owner is null && function.Parent is null && !this.IsDeleted(function.Name) && (this.All?.Contains(function.Name) ?? function.IsPublic);

  /// <inheritdoc/>
  public override string ToString() => this.Name;

}
