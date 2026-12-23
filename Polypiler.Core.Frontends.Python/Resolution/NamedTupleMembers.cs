using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Syntax;
using Polypiler.Core.Frontends.Python.Typing;

namespace Polypiler.Core.Frontends.Python.Resolution;

/// <summary>
/// The members a <c>typing.NamedTuple</c> class has as a tuple (#2099), written as Python methods of the
/// class so that the paths of special methods (#1946) lower them as any class of the module:
/// - <c>__repr__</c>, <c>P(x=1, y='b')</c>, each field by <c>repr</c>;
/// - <c>__len__</c>, the count of its fields;
/// - <c>_fields</c>, the names of its fields as a tuple of strs (#2109);
/// - <c>_as_tuple</c>, where no field is a variant, its fields as a tuple, for <c>==</c> with a tuple;
/// - where every field has one type, or each a scalar type whose join is the variant (#2109): <c>_make</c>,
///   a static method that takes a list of exactly that many values, else raises <c>TypeError('Expected n arguments, got m')</c> as <c>collections.namedtuple</c> does;
///   <c>_asdict</c>, a dict of the fields in their order; <c>__getitem__</c> (<c>IndexError('tuple index out of range')</c>
///   past either end) and <c>__iter__</c>;
/// - where every field is an <c>int</c> or a <c>bool</c>, <c>__hash__</c>, the hash of the tuple of its fields.
/// - <c>_replace</c>, one method for each set of keywords the module calls it with (<see cref="Expand"/>):
///   <c>p._replace(b=v, a=w)</c> calls <c>_replace__b__a</c>, which makes the copy, or raises
///   <c>TypeError('Got unexpected field names: [...]')</c> where a keyword names no field.
/// A member the class defines itself is kept. The methods are parsed from their text and placed at the
/// class statement, so that anything said about them points at the class.
/// </summary>
internal static class NamedTupleMembers {

  /// <summary>The method that gives the fields of a named tuple as a tuple, which it equals.</summary>
  public const string AsTuple = "_as_tuple";

  /// <summary>The prefix of the method a call of <c>_replace</c> with constant keywords calls.</summary>
  public const string Replace = "_replace__";

  /// <summary>The prefix of the method a call of <c>_make</c> with a display of values calls.</summary>
  public const string Make = "_make__";

  /// <summary>
  /// A module that declares a <c>NamedTuple</c> and no method <c>_replace</c> of its own, with every call
  /// <c>e._replace(k=v, ...)</c> of keywords alone calling <c>e._replace__k__...(k=v, ...)</c>, the method of
  /// that set of keywords; and no method <c>_make</c> of its own, with every call <c>P._make([a, b])</c> or
  /// <c>P._make((a, b))</c> of a display calling <c>P._make__2(a, b)</c>, the method of that many values, so
  /// that each value keeps its own type (#2109); any other module as it is. A call of <c>_replace</c> with an
  /// argument by position or by <c>**</c> stays, and is refused.
  /// </summary>
  public static PyNode Expand(PyNode tree) {
    var nodes = Walk(tree).ToList();
    if (!nodes.Any(node => node.Is("ClassDef") && node.Nodes("bases").Any(@base => (@base.Text("id") ?? @base.Text("attr")) == "NamedTuple")))
      return tree;

    var replace = !nodes.Any(node => node.Is("FunctionDef") && node.Text("name") == "_replace") && nodes.Any(Replaced);
    var make = !nodes.Any(node => node.Is("FunctionDef") && node.Text("name") == "_make") && nodes.Any(Made);
    return replace || make ? Rewrite(tree, replace, make) : tree;
  }

  /// <summary>Whether a node is a call of <c>_replace</c> by keywords alone, each a name of its own.</summary>
  private static bool Replaced(PyNode node)
    => node.Is("Call") && node.Node("func") is { Kind: "Attribute" } callee && callee.Text("attr") == "_replace" && node.Nodes("args").Count == 0
      && node.Nodes("keywords") is { Count: > 0 } keywords && keywords.All(keyword => keyword.Text("arg") is { } name && !name.Contains("__", System.StringComparison.Ordinal));

  /// <summary>Whether a node is a call of <c>_make</c> with one list or tuple display without <c>*</c>.</summary>
  private static bool Made(PyNode node)
    => node.Is("Call") && node.Node("func") is { Kind: "Attribute" } callee && callee.Text("attr") == "_make" && node.Nodes("keywords").Count == 0
      && node.Nodes("args") is [{ Kind: "List" or "Tuple" } display] && !display.Nodes("elts").Any(item => item.Is("Starred"));

  private static PyNode Rewrite(PyNode node, bool replace, bool make) {
    var rewritten = new PyNode(node.Kind, node.Range, [.. node.Fields.Select(field => (field.Name, field.Value switch {
      PyNode child => Rewrite(child, replace, make),
      IReadOnlyList<PyNode?> children => children.Select(child => child is null ? null : Rewrite(child, replace, make)).ToList(),
      var value => value
    }))]);
    if (replace && Replaced(rewritten))
      return rewritten.With("func", rewritten.Node("func")!.With("attr", Replace + string.Join("__", rewritten.Nodes("keywords").Select(keyword => keyword.Text("arg")))));

    if (make && Made(rewritten)) {
      var values = rewritten.Nodes("args")[0].Nodes("elts");
      return rewritten.With("func", rewritten.Node("func")!.With("attr", Make + values.Count.ToString(CultureInfo.InvariantCulture))).With("args", values.ToList());
    }

    return rewritten;
  }

  /// <summary>Every node of a tree, the node first.</summary>
  internal static IEnumerable<PyNode> Walk(PyNode node) {
    yield return node;
    foreach (var (_, value) in node.Fields) {
      if (value is PyNode child) {
        foreach (var inner in Walk(child))
          yield return inner;
      } else if (value is IReadOnlyList<PyNode?> children) {
        foreach (var inner in children.OfType<PyNode>().SelectMany(Walk))
          yield return inner;
      }
    }
  }

  /// <summary>The members to add to a <c>NamedTuple</c> class - the methods and the assignment of <c>_fields</c> - those it defines itself left out.</summary>
  public static IEnumerable<PyNode> Of(ClassModel type, PyNode statement, ModuleModel declaring, PyNode module) {
    var file = declaring.File;
    var replaced = Walk(module).Where(node => node.Is("Attribute") && node.Text("attr") is { } name && (name.StartsWith(Replace, System.StringComparison.Ordinal) || name.StartsWith(Make, System.StringComparison.Ordinal)))
      .Select(node => node.Text("attr")!).Distinct().ToList();
    var source = Source(type, field => field.Node.Node("annotation")! is var hint && hint.Text(FunctionalNamedTuples.HintText) is { } text ? text : file.Quote(hint),
      field => TypeHints.Field(field.Node.Node("annotation")!, declaring)?.Kind == PyKind.Variant,
      field => TypeHints.Field(field.Node.Node("annotation")!, declaring) is { } known && PyTypes.Dynamic(known), replaced);
    var parsed = PythonSyntax.Parse(source, 14).Module!;
    return parsed.Nodes("body")[0].Nodes("body").Select(member => Placed(member, statement.Range)).Where(member => Name(member) is var name && type.Method(name) is null && type.ClassAttribute(name) is null);
  }

  /// <summary>The name a member of the class binds.</summary>
  private static string Name(PyNode member) => member.Text("name") ?? member.Nodes("targets")[0].Text("id")!;

  /// <summary>The text of a class holding the members.</summary>
  private static string Source(ClassModel type, System.Func<FieldModel, string> hint, System.Func<FieldModel, bool> variant, System.Func<FieldModel, bool> scalar, IReadOnlyList<string> replaced) {
    var fields = type.Fields;
    var count = fields.Count.ToString(CultureInfo.InvariantCulture);
    var text = new StringBuilder("class _NamedTuple:\n");

    var shown = fields.Count == 0 ? "''" : string.Join(" + ', ' + ", fields.Select(field => $"'{field.Name}=' + repr(self.{field.Name})"));
    text.Append($"    def __repr__(self) -> str:\n        return '{type.Name}(' + {shown} + ')'\n\n");
    text.Append($"    def __len__(self) -> int:\n        return {count}\n\n");
    text.Append($"    _fields = ({string.Join("", fields.Select(field => $"'{field.Name}', "))})\n\n");
    if (fields.Count > 0 && !fields.Any(variant))
      text.Append($"    def {AsTuple}(self) -> tuple[{string.Join(", ", fields.Select(hint))}]:\n        return ({string.Join("", fields.Select(field => $"self.{field.Name}, "))})\n\n");

    // The item of fields of several types is their join (#2109): a union hint, the variant where they differ.
    var hints = fields.Select(hint).Distinct().ToList();
    if (hints.Count == 1 && !fields.Any(variant)) {
      var values = string.Join(", ", fields.Select((_, index) => $"values[{index.ToString(CultureInfo.InvariantCulture)}]"));
      text.Append($"    @staticmethod\n    def _make(values: list[{hints[0]}]):\n        if len(values) != {count}:\n            raise TypeError('Expected {count} arguments, got ' + str(len(values)))\n        return {type.Name}({values})\n\n");
    }

    if (Join(hints, fields.All(scalar)) is { } item) {
      text.Append($"    def _asdict(self) -> dict[str, {item}]:\n        return {{{string.Join(", ", fields.Select(field => $"'{field.Name}': self.{field.Name}"))}}}\n\n");
      text.Append($"    def __getitem__(self, i: int) -> {item}:\n");
      for (var index = 0; index < fields.Count; ++index)
        text.Append($"        if i == {index.ToString(CultureInfo.InvariantCulture)} or i == {(index - fields.Count).ToString(CultureInfo.InvariantCulture)}:\n            return self.{fields[index].Name}\n");

      text.Append("        raise IndexError('tuple index out of range')\n\n");
      text.Append("    def __iter__(self):\n");
      foreach (var field in fields)
        text.Append($"        yield self.{field.Name}\n");

      text.Append('\n');
    }

    if (fields.Count > 0 && hints.All(text => text is "int" or "bool"))
      text.Append($"    def __hash__(self) -> int:\n        return hash(({string.Join(", ", fields.Select(field => $"self.{field.Name}"))},))\n");

    // P._make([a, b]): the values given one by one, each of the type of its field, or TypeError where there are not as many as fields.
    foreach (var method in replaced.Where(name => name.StartsWith(Make, System.StringComparison.Ordinal))) {
      var given = int.Parse(method[Make.Length..], CultureInfo.InvariantCulture);
      var names = Enumerable.Range(0, given).Select(index => $"v{index.ToString(CultureInfo.InvariantCulture)}").ToList();
      var parameters = string.Join(", ", names.Select((name, index) => given == fields.Count && !variant(fields[index]) ? $"{name}: {hint(fields[index])}" : name));
      text.Append($"\n    @staticmethod\n    def {method}({parameters}) -> {type.Name}:\n");
      text.Append(given == fields.Count
        ? $"        return {type.Name}({string.Join(", ", names)})\n"
        : $"        raise TypeError('Expected {count} arguments, got {given.ToString(CultureInfo.InvariantCulture)}')\n");
    }

    foreach (var method in replaced.Where(name => name.StartsWith(Replace, System.StringComparison.Ordinal))) {
      var keys = method[Replace.Length..].Split("__");
      var unknown = keys.Where(key => fields.All(field => field.Name != key)).ToList();
      var parameters = string.Join("", keys.Select(key => fields.FirstOrDefault(field => field.Name == key) is { } field && !variant(field) ? $", {key}: {hint(field)}" : $", {key}"));
      text.Append($"\n    def {method}(self{parameters}) -> {type.Name}:\n");
      text.Append(unknown.Count > 0
        ? $"        raise TypeError(\"Got unexpected field names: [{string.Join(", ", unknown.Select(key => $"'{key}'"))}]\")\n"
        : $"        return {type.Name}({string.Join(", ", fields.Select(field => keys.Contains(field.Name) ? field.Name : "self." + field.Name))})\n");
    }

    return text.ToString();
  }

  /// <summary>
  /// The hint of an item of fields of these hints: the one hint they share, the union of several where each is
  /// <c>None</c>, a <c>bool</c>, an <c>int</c>, a <c>float</c>, a <c>str</c> or a union of them (a variant,
  /// ADR 0300); <see langword="null"/> for no fields or fields of other types, whose items no type holds.
  /// </summary>
  private static string? Join(IReadOnlyList<string> hints, bool scalar) => hints.Count switch {
    0 => null,
    1 => hints[0],
    _ => scalar ? string.Join(" | ", hints) : null
  };

  /// <summary>A node and every node inside it at one range.</summary>
  internal static PyNode Placed(PyNode node, PyRange? range)
    => new(node.Kind, range, [.. node.Fields.Select(field => (field.Name, Placed(field.Value, range)))]);

  private static object? Placed(object? value, PyRange? range) => value switch {
    PyNode node => Placed(node, range),
    IReadOnlyList<PyNode?> nodes => nodes.Select(node => node is null ? null : Placed(node, range)).ToList(),
    _ => value
  };

}
