using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;

namespace Polypiler.Core.Frontends.Python.Resolution;

/// <summary>
/// The <c>with</c> statement (#1758), expanded before anything else reads a module into the
/// statements PEP 343 specifies, so that scopes, types and the lowering see only an assignment and a
/// <c>try</c>. <c>with E as x: BLOCK</c> inside a function becomes
/// <code>
/// manager = E
/// x = manager.__enter__()
/// exited = False
/// try:
///     try:
///         BLOCK
///     except BaseException as error:
///         exited = True
///         if not manager.__exit__(error, error, error):
///             raise
/// finally:
///     if not exited:
///         manager.__exit__(None, None, None)
/// </code>
/// and several items nest in their order, as the Language Reference says. <c>__exit__</c> is passed
/// the exception for its type and its traceback too: they are <c>None</c> exactly when the exception
/// is, and a test against <c>None</c> is all the import lets them see. An <c>__exit__(self, *args)</c>
/// that never reads <c>args</c> takes the three parameters instead. The names the expansion
/// introduces are new to the module. A <c>with</c> outside this subset - a manager that is not a
/// class of the module, a target other than a name, <c>async with</c>, a <c>with</c> at module level -
/// stays as it is, and the subset check refuses it, naming it.
/// </summary>
internal sealed class WithExpansion {

  private readonly HashSet<string> _taken;
  private readonly IReadOnlySet<string> _managers;

  private WithExpansion(PyNode tree) {
    this._taken = [.. Identifiers(tree)];
    this._managers = Managers(tree);
  }

  /// <summary>The module with every <c>with</c> of the subset inside its functions expanded; the module itself where it has none.</summary>
  public static PyNode Expand(PyNode tree)
    => Walk(tree).Any(node => node.Kind is "With" || IsVariadicExit(node)) ? new WithExpansion(tree).Module(tree) : tree;

  /// <summary>The classes of a module that are context managers: those that define <c>__enter__</c> and <c>__exit__</c>.</summary>
  public static IReadOnlySet<string> Managers(PyNode tree)
    => tree.Nodes("body").Where(statement => statement.Is("ClassDef")
        && new[] { "__enter__", "__exit__" }.All(name => statement.Nodes("body").Any(member => member.Is("FunctionDef") && member.Text("name") == name)))
      .Select(statement => statement.Text("name")!).ToHashSet();

  /// <summary>Why an item of a <c>with</c> is outside the subset, as the construct a refusal names; <see langword="null"/> for one inside it.</summary>
  public static string? Refusal(PyNode item, IReadOnlySet<string> managers, SourceQuote quote) {
    var manager = item.Node("context_expr")!;
    // A file of open() is a manager of the library (#1761); the lowering refuses an open that is not the built-in.
    if (!(manager.Is("Name") || manager.Is("Call") && manager.Node("func") is { Kind: "Name" } callee && (managers.Contains(callee.Text("id")!) || callee.Text("id") == "open")))
      return "with " + quote(manager);

    return item.Node("optional_vars") is { } target && !target.Is("Name") ? $"with {quote(manager)} as {quote(target)}" : null;
  }

  /// <summary>Quotes a node of the source.</summary>
  public delegate string SourceQuote(PyNode node);

  private PyNode Module(PyNode tree)
    => tree.With("body", tree.Nodes("body").Select(statement => (PyNode?)this.Declaration(statement)).ToList());

  // A def or a class at any depth; the statements of the module itself are left as they are.
  private PyNode Declaration(PyNode statement) => statement.Kind switch {
    "FunctionDef" => statement.With("body", this.Block(statement.Nodes("body"))),
    "ClassDef" => statement.With("body", statement.Nodes("body").Select(member => (PyNode?)(IsVariadicExit(member) ? this.Exit(member) : this.Declaration(member))).ToList()),
    _ => statement
  };

  private List<PyNode?> Block(IReadOnlyList<PyNode> statements) => [.. statements.SelectMany(this.Statement)];

  private IEnumerable<PyNode> Statement(PyNode statement) {
    switch (statement.Kind) {
      case "FunctionDef" or "ClassDef":
        return [this.Declaration(statement)];
      case "With" when statement.Nodes("items").All(item => Refusal(item, this._managers, _ => "") is null):
        return this.With(statement, statement.Nodes("items"), 0);
    }

    var result = statement;
    foreach (var field in new[] { "body", "orelse", "finalbody" }.Where(field => statement.Get(field) is IReadOnlyList<PyNode?>))
      result = result.With(field, this.Block(statement.Nodes(field)));

    if (statement.Get("handlers") is IReadOnlyList<PyNode?>)
      result = result.With("handlers", statement.Nodes("handlers").Select(handler => (PyNode?)handler.With("body", this.Block(handler.Nodes("body")))).ToList());

    if (statement.Get("cases") is IReadOnlyList<PyNode?>)
      result = result.With("cases", statement.Nodes("cases").Select(matchCase => (PyNode?)matchCase.With("body", this.Block(matchCase.Nodes("body")))).ToList());

    return [result];
  }

  // The items from one on: the first item's protocol around the rest and the block.
  private IEnumerable<PyNode> With(PyNode statement, IReadOnlyList<PyNode> items, int index) {
    if (index == items.Count)
      return this.Block(statement.Nodes("body"))!;

    var item = items[index];
    var at = item.Node("context_expr")!.Range;
    var manager = this.Fresh("manager");
    var exited = this.Fresh("exited");
    var error = this.Fresh("error");
    var entered = Call(Attribute(Load(manager, at), "__enter__", at), [], at);
    var start = item.Node("optional_vars") is { } target
      ? PyAst.Make("Assign", at, List(PyAst.Make("Name", target.Range, target.Text("id"), PyAst.Singleton("Store"))), entered, null)
      : PyAst.Make("Expr", at, entered);
    // The __exit__ of a file of open() never suppresses an exception (#1761): the handler always raises it again,
    // so that what the block assigns is bound after the with.
    var raise = PyAst.Make("Raise", at, null, null);
    var reraised = item.Node("context_expr") is { Kind: "Call" } opening && opening.Node("func") is { Kind: "Name" } function && function.Text("id") == "open"
      ? List(PyAst.Make("Expr", at, this.Exit(manager, Load(error, at), at)), raise)
      : List(PyAst.Make("If", at, PyAst.Make("UnaryOp", at, PyAst.Singleton("Not"), this.Exit(manager, Load(error, at), at)), List(raise), List()));
    var handler = PyAst.Make("ExceptHandler", at, Load("BaseException", at), error, List([Store(exited, Constant(true, at), at), .. reraised]));
    var inner = PyAst.Make("Try", at, List([.. this.With(statement, items, index + 1)]), List(handler), List(), List());
    var final = PyAst.Make("If", at, PyAst.Make("UnaryOp", at, PyAst.Singleton("Not"), Load(exited, at)), List(PyAst.Make("Expr", at, this.Exit(manager, Constant(null, at), at))), List());
    return [
      Marked(Store(manager, item.Node("context_expr")!, at)),
      start,
      Store(exited, Constant(false, at), at),
      PyAst.Make("Try", at, List(inner), List(), List(), List(final))
    ];
  }

  private PyNode Exit(string manager, PyNode argument, PyRange? at)
    => Call(Attribute(Load(manager, at), "__exit__", at), [argument, Copy(argument, at), Copy(argument, at)], at);

  // Each use is a node of its own: the import binds names by node.
  private static PyNode Copy(PyNode argument, PyRange? at) => argument.Is("Name") ? Load(argument.Text("id")!, at) : Constant(null, at);

  /// <summary>Whether a member is an <c>__exit__(self, *args)</c> whose <c>args</c> nothing reads.</summary>
  private static bool IsVariadicExit(PyNode member) {
    if (!member.Is("FunctionDef") || member.Text("name") != "__exit__" || member.Node("args") is not { } arguments)
      return false;

    if (arguments.Node("vararg") is not { } vararg || arguments.Nodes("args").Count != 1 || arguments.Nodes("posonlyargs").Count > 0
      || arguments.Nodes("kwonlyargs").Count > 0 || arguments.Node("kwarg") is not null || arguments.Nodes("defaults").Count > 0)
      return false;

    var name = vararg.Text("arg");
    return !member.Nodes("body").Any(statement => Walk(statement).Any(node => node.Is("Name") && node.Text("id") == name));
  }

  // The *args of an __exit__ that never reads it, as the three parameters the expansion passes.
  private PyNode Exit(PyNode member) {
    var arguments = member.Node("args")!;
    var at = arguments.Node("vararg")!.Range;
    var parameters = new List<PyNode?>(arguments.Nodes("args"));
    parameters.AddRange(new[] { "exc_type", "exc", "tb" }.Select(name => PyAst.Make("arg", at, this.Fresh(name), null, null)));
    return member.With("args", arguments.With("args", parameters).With("vararg", null)).With("body", this.Block(member.Nodes("body")));
  }

  private string Fresh(string name) {
    var fresh = name;
    for (var suffix = 2; !this._taken.Add(fresh); ++suffix)
      fresh = name + suffix;

    return fresh;
  }

  /// <summary>The field that marks the assignment of a manager: its range is the manager's, so a refusal of it names the <c>with</c>.</summary>
  public const string ManagerField = "#withManager";

  /// <summary>Whether a statement is the assignment of a manager the expansion made.</summary>
  public static bool IsManager(PyNode statement) => statement.Get(ManagerField) is true;

  private static PyNode Marked(PyNode statement) => new(statement.Kind, statement.Range, [.. statement.Fields, (ManagerField, true)]);

  private static PyNode Store(string name, PyNode value, PyRange? at)
    => PyAst.Make("Assign", at, List(PyAst.Make("Name", at, name, PyAst.Singleton("Store"))), value, null);

  private static PyNode Load(string name, PyRange? at) => PyAst.Make("Name", at, name, PyAst.Singleton("Load"));

  private static PyNode Attribute(PyNode value, string attribute, PyRange? at) => PyAst.Make("Attribute", at, value, attribute, PyAst.Singleton("Load"));

  private static PyNode Call(PyNode callee, IReadOnlyList<PyNode> arguments, PyRange? at) => PyAst.Make("Call", at, callee, List([.. arguments]), List());

  private static PyNode Constant(object? value, PyRange? at) => PyAst.Make("Constant", at, value, null);

  private static List<PyNode?> List(params PyNode[] nodes) => [.. nodes];

  // Every identifier the module writes, so that the expansion's names are new to it.
  private static IEnumerable<string> Identifiers(PyNode tree)
    => Walk(tree).SelectMany(node => node.Fields.Where(field => field.Name != "value").Select(field => field.Value as string)).OfType<string>();

  private static IEnumerable<PyNode> Walk(PyNode node) {
    yield return node;
    foreach (var (_, value) in node.Fields) {
      if (value is PyNode child) {
        foreach (var inner in Walk(child))
          yield return inner;
      } else if (value is IEnumerable<PyNode?> children) {
        foreach (var inner in children.OfType<PyNode>().SelectMany(Walk))
          yield return inner;
      }
    }
  }

}
