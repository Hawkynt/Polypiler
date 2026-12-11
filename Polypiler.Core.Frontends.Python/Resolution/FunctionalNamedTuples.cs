using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Syntax;

namespace Polypiler.Core.Frontends.Python.Resolution;

/// <summary>
/// The types of the fields of the <c>collections.namedtuple</c> classes of an import (#2081), which
/// the module's own calls give them. A first pass declares each as a plain class whose <c>__init__</c>
/// takes its fields without hints, so that the fixpoint of the import types them from every call, as
/// it types any parameter without a hint (ADR 0300); the second declares each as the
/// <c>typing.NamedTuple</c> class of those types.
/// </summary>
internal sealed class NamedTupleShapes {

  /// <summary>Whether this is the first pass, which declares the classes as plain ones.</summary>
  public bool Probing { get; set; }

  /// <summary>Whether the first pass has run, and <see cref="Hints"/> holds its types.</summary>
  public bool Probed { get; set; }

  /// <summary>Whether a module of the import declares a namedtuple.</summary>
  public bool Found { get; set; }

  /// <summary>The namedtuple classes of the import, by their module and their name.</summary>
  public HashSet<(string Module, string Class)> Declared { get; } = [];

  /// <summary>The hint of each field of each namedtuple, by its module and its name; <see langword="null"/> for a field of no one type, which no call gives a value or the calls give values of several types.</summary>
  public Dictionary<(string Module, string Class), IReadOnlyList<string?>> Hints { get; } = [];

  /// <summary>Reads the types the first pass gave the parameters of the <c>__init__</c> of every namedtuple class.</summary>
  public void Harvest(IEnumerable<ModuleModel> modules) {
    foreach (var module in modules)
      foreach (var type in module.Classes.Values.Where(type => this.Declared.Contains((module.Name, type.Name)) && type.Method("__init__") is not null))
        this.Hints[(module.Name, type.Name)] = [.. type.Method("__init__")!.Parameters.Skip(1).Select(parameter => parameter.Type.Kind is PyKind.Unknown or PyKind.Variant ? null : parameter.Type.ToString())];
  }

}

/// <summary>
/// <c>P = namedtuple('P', 'x y', defaults=(…))</c> of <c>collections</c>, and <c>class R(namedtuple('R', …))</c>,
/// written as the class they declare (#2081): a <c>typing.NamedTuple</c> class with those fields, of
/// the types of <see cref="NamedTupleShapes"/>, so that the record protocol of #2099 serves both. The
/// typename and the field names are checked as <c>collections.namedtuple</c> checks them, in its order
/// and with its messages (CPython's <c>Lib/collections/__init__.py</c>).
/// </summary>
internal static class FunctionalNamedTuples {

  /// <summary>The name the class a namedtuple declares derives from, bound to <c>typing.NamedTuple</c> by the import placed before it.</summary>
  private const string Base = "NamedTuple";

  /// <summary>A module whose namedtuples are written as the classes they declare, every other module as it is.</summary>
  public static PyNode Expand(PyNode tree, string module, SourceFile file, NamedTupleShapes shapes, List<Diagnostic> diagnostics) {
    var body = tree.Nodes("body");
    var named = new HashSet<string>();
    var modules = new HashSet<string>();
    foreach (var statement in body) {
      if (statement.Is("ImportFrom") && statement.Text("module") == "collections" && statement.Number("level") == 0)
        named.UnionWith(statement.Nodes("names").Where(alias => alias.Text("name") == "namedtuple").Select(alias => alias.Text("asname") ?? "namedtuple"));
      else if (statement.Is("Import"))
        modules.UnionWith(statement.Nodes("names").Where(alias => alias.Text("name") == "collections").Select(alias => alias.Text("asname") ?? "collections"));
    }

    if (named.Count == 0 && modules.Count == 0)
      return tree;

    bool IsNamedTuple(PyNode node)
      => node.Is("Call") && node.Node("func") is { } callee
        && ((callee.Is("Name") && named.Contains(callee.Text("id")!))
          || (callee.Is("Attribute") && callee.Text("attr") == "namedtuple" && callee.Node("value") is { Kind: "Name" } owner && modules.Contains(owner.Text("id")!)));

    var declared = new HashSet<PyNode>(ReferenceEqualityComparer.Instance);
    var rewritten = new List<PyNode>();
    foreach (var statement in body) {
      PyNode? call = null;
      string? name = null;
      IReadOnlyList<PyNode> members = [];
      if (statement.Is("Assign") && statement.Nodes("targets") is [{ Kind: "Name" } target] && statement.Node("value") is { } value && IsNamedTuple(value)) {
        (call, name) = (value, target.Text("id"));
      } else if (statement.Is("ClassDef") && statement.Nodes("bases") is [{ } @base] && IsNamedTuple(@base) && statement.Nodes("keywords").Count == 0 && statement.Nodes("decorator_list").Count == 0) {
        (call, name) = (@base, statement.Text("name"));
        members = [.. statement.Nodes("body").Where(member => !IsDocstring(member) && !IsEmptySlots(member))];
      }

      if (call is null) {
        rewritten.Add(statement);
        continue;
      }

      declared.Add(call);
      shapes.Found = true;
      shapes.Declared.Add((module, name!));
      var shape = Shape(call, name!, statement.Is("Assign"));
      if (shape.Problem is { } problem) {
        diagnostics.Add(file.At(call, PythonFrontend.UnsupportedClassDescriptor, $"'{file.Quote(call)}' is not supported by the Python frontend: {problem}"));
        continue;
      }

      var hints = shapes.Hints.GetValueOrDefault((module, name!));
      if (!shapes.Probing && shapes.Probed && hints is not null && shape.Fields.Select((field, index) => (field, hint: hints.ElementAtOrDefault(index))).FirstOrDefault(pair => pair.hint is null) is { field: { } untyped }) {
        diagnostics.Add(file.At(call, PythonFrontend.UnsupportedClassDescriptor,
          $"'{file.Quote(call)}' is not supported by the Python frontend: the field '{untyped}' of {name} has no one type - no call of the import gives it a value, or the calls give it values of several types"));
        continue;
      }

      var docstring = statement.Is("ClassDef") && statement.Nodes("body") is [{ } head, ..] && IsDocstring(head) ? head.Node("value")!.Value as string : null;
      var made = Declare(name!, shape, members, shapes.Probing ? null : hints, statement);
      rewritten.Add(new PyNode(made.Kind, made.Range, [.. made.Fields,
        (Kind, statement.Is("Assign") ? Assigned : Derived), (FieldNames, shape.Fields.ToList()), (Docstring, docstring)]));
    }

    // A namedtuple bound to no name of the module, or called inside a function, declares no class of the import.
    foreach (var call in rewritten.SelectMany(NamedTupleMembers.Walk).Where(node => IsNamedTuple(node) && !declared.Contains(node)))
      diagnostics.Add(file.At(call, PythonFrontend.UnsupportedClassDescriptor,
        $"'{file.Quote(call)}' is not supported by the Python frontend: a namedtuple is declared by an assignment to a name of the module or as the base of a class"));

    if (declared.Count == 0)
      return tree;

    if (!shapes.Probing)
      rewritten.Insert(0, Parsed("from typing import NamedTuple as " + Base + "\n", tree.Range));

    return tree.With("body", rewritten);
  }

  /// <summary>The typename, the fields and the defaults of a call of <c>namedtuple</c>, or the reason it is refused.</summary>
  private sealed record Declared(IReadOnlyList<string> Fields, IReadOnlyList<PyNode> Defaults, string? Problem);

  private static Declared Shape(PyNode call, string name, bool assigned) {
    static Declared Refused(string problem) => new([], [], problem);

    var arguments = call.Nodes("args");
    var keywords = call.Nodes("keywords");
    if (arguments.Count > 2 || keywords.Any(keyword => keyword.Text("arg") is null))
      return Refused("namedtuple takes its typename and its field names by position or keyword, and defaults=, as constants");

    PyNode? Argument(int index, string keyword) => arguments.ElementAtOrDefault(index) ?? keywords.FirstOrDefault(item => item.Text("arg") == keyword)?.Node("value");

    foreach (var keyword in keywords.Select(item => item.Text("arg")!))
      switch (keyword) {
        case "typename" or "field_names" or "defaults":
          break;
        case "rename" when keywords.First(item => item.Text("arg") == "rename").Node("value") is { Kind: "Constant", Value: false }:
          break;
        default:
          return Refused($"the keyword {keyword}= of namedtuple");
      }

    if (Argument(0, "typename") is not { Kind: "Constant", Value: string typename })
      return Refused("a typename that is not a constant str");

    var given = Argument(1, "field_names");
    List<string> fields;
    if (given is { Kind: "Constant", Value: string spaced })
      fields = [.. spaced.Replace(',', ' ').Split((char[]?)null, System.StringSplitOptions.RemoveEmptyEntries)];
    else if (given is { Kind: "List" or "Tuple" } display && display.Nodes("elts").All(element => element is { Kind: "Constant", Value: string }))
      fields = [.. display.Nodes("elts").Select(element => (string)element.Value!)];
    else
      return Refused("field names that are not a constant str or a list or tuple of constant strs");

    foreach (var each in fields.Prepend(typename)) {
      if (!IsIdentifier(each))
        return Refused($"CPython raises ValueError(\"Type names and field names must be valid identifiers: {Repr(each)}\")");

      if (PyLexer.IsKeyword(each))
        return Refused($"CPython raises ValueError(\"Type names and field names cannot be a keyword: {Repr(each)}\")");
    }

    var seen = new HashSet<string>();
    foreach (var field in fields) {
      if (field.StartsWith('_'))
        return Refused($"CPython raises ValueError(\"Field names cannot start with an underscore: {Repr(field)}\")");

      if (!seen.Add(field))
        return Refused($"CPython raises ValueError(\"Encountered duplicate field name: {Repr(field)}\")");
    }

    IReadOnlyList<PyNode> defaults = [];
    switch (keywords.FirstOrDefault(item => item.Text("arg") == "defaults")?.Node("value")) {
      case null or { Kind: "Constant", Value: null }:
        break;
      case { Kind: "List" or "Tuple" } values when values.Nodes("elts").All(element => !element.Is("Starred")):
        defaults = values.Nodes("elts");
        break;
      default:
        return Refused("defaults= that is not a list or tuple display");
    }

    if (defaults.Count > fields.Count)
      return Refused("CPython raises TypeError('Got more default values than field names')");

    // The repr of an instance names the class it is made of: the typename where the assignment declares it, the derived class where a class derives from it.
    if (assigned && typename != name)
      return Refused($"a namedtuple named '{typename}' bound to the name '{name}', whose repr would not name the class the import declares");

    return new(fields, defaults, null);
  }

  /// <summary>The class a namedtuple declares: a plain one whose <c>__init__</c> takes its fields where <paramref name="hints"/> is <see langword="null"/>, else a <c>NamedTuple</c> of those types.</summary>
  private static PyNode Declare(string name, Declared shape, IReadOnlyList<PyNode> members, IReadOnlyList<string?>? hints, PyNode statement) {
    var first = shape.Fields.Count - shape.Defaults.Count;
    var text = new StringBuilder();
    if (hints is null) {
      text.Append($"class {name}:\n    def __init__(self{string.Concat(shape.Fields.Select((field, index) => index < first ? $", {field}" : $", {field}=None"))}):\n");
      text.Append(shape.Fields.Count == 0 ? "        pass\n" : string.Concat(shape.Fields.Select(field => $"        self.{field} = {field}\n")));
    } else {
      text.Append($"class {name}({Base}):\n");
      text.Append(shape.Fields.Count == 0 ? "    pass\n" : string.Concat(shape.Fields.Select((field, index) => $"    {field}: {hints[index]}{(index < first ? "" : " = None")}\n")));
    }

    var declared = Parsed(text.ToString(), statement.Range);
    var body = declared.Nodes("body").ToList();
    if (hints is null) {
      var init = body[0];
      var arguments = init.Node("args")!;
      init = init.With("args", arguments.With("defaults", shape.Defaults.ToList()));
      body[0] = init;
    } else {
      for (var index = first; index < shape.Fields.Count; ++index)
        body[index] = body[index].With("value", shape.Defaults[index - first]);

      // A hint placed at the call has no text of its own in the source; the members made from it read it here.
      for (var index = 0; index < shape.Fields.Count; ++index)
        body[index] = body[index].With("annotation", Hinted(body[index].Node("annotation")!, hints[index]!));
    }

    if (shape.Fields.Count == 0 && members.Count > 0 && hints is not null)
      body.Clear();

    body.AddRange(members);
    return declared.With("body", body);
  }

  /// <summary>The mark of a class a namedtuple declares: <see cref="Assigned"/> or <see cref="Derived"/>.</summary>
  public const string Kind = "#namedtuple";

  /// <summary>A class declared by an assignment, <c>P = namedtuple('P', ...)</c>.</summary>
  public const string Assigned = "assigned";

  /// <summary>A class derived from a namedtuple, <c>class R(namedtuple('R', ...))</c>.</summary>
  public const string Derived = "derived";

  /// <summary>The names of the fields of a class a namedtuple declares, in their order.</summary>
  public const string FieldNames = "#fields";

  /// <summary>The docstring of a class derived from a namedtuple, or <see langword="null"/>.</summary>
  public const string Docstring = "#docstring";

  /// <summary>The text of the hint a namedtuple's field is declared with, which <see cref="NamedTupleMembers"/> writes its members with.</summary>
  public const string HintText = "#hint";

  private static PyNode Hinted(PyNode annotation, string text) => new(annotation.Kind, annotation.Range, [.. annotation.Fields, (HintText, text)]);

  /// <summary>A docstring, or <c>...</c>: a constant as a statement, which does nothing.</summary>
  private static bool IsDocstring(PyNode member) => member.Is("Expr") && member.Node("value")!.Is("Constant");

  /// <summary><c>__slots__ = ()</c>, which a class derived from a namedtuple sets so that its instances keep no attributes besides the fields.</summary>
  private static bool IsEmptySlots(PyNode member)
    => member.Is("Assign") && member.Nodes("targets") is [{ Kind: "Name" } target] && target.Text("id") == "__slots__"
      && member.Node("value") is { Kind: "Tuple" } value && value.Nodes("elts").Count == 0;

  /// <summary><c>str.isidentifier</c>: a start character of an identifier, then characters that continue one.</summary>
  private static bool IsIdentifier(string text) {
    var points = new List<int>();
    for (var index = 0; index < text.Length; index += char.IsSurrogatePair(text, index) ? 2 : 1)
      points.Add(char.ConvertToUtf32(text, index));

    return points.Count > 0 && PyUnicode.IsXidStart(points[0]) && points.Skip(1).All(PyUnicode.IsXidContinue);
  }

  /// <summary>The <c>repr</c> of a name: quoted as CPython quotes a <c>str</c> without a quote or a backslash in it.</summary>
  private static string Repr(string text) => text.Contains('\'') ? $"\"{text}\"" : $"'{text}'";

  /// <summary>The single statement of a text, every node of it at one range.</summary>
  private static PyNode Parsed(string text, PyRange? range) => NamedTupleMembers.Placed(PythonSyntax.Parse(text, 14).Module!.Nodes("body")[0], range);

}
