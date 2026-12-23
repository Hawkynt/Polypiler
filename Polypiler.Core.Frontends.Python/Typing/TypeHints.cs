using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Resolution;

namespace Polypiler.Core.Frontends.Python.Typing;

/// <summary>
/// The type a type hint names: <c>int</c>, <c>float</c>, <c>bool</c>, <c>str</c>, <c>bytes</c>,
/// <c>bytearray</c>, <c>None</c>, <c>list[T]</c>, <c>tuple[A, B]</c>, <c>dict[K, V]</c>, <c>set[T]</c>, <c>Optional[T]</c> and
/// <c>T | None</c>, a union of several of <c>None</c>, <c>bool</c>, <c>int</c>, <c>float</c> and <c>str</c> as a variant (#2128),
/// <c>Iterator[T]</c> and its kin for a generator, and a class or enum of the module.
/// The names of <c>typing</c> count only where an import binds them.
/// </summary>
internal static class TypeHints {

  /// <summary>The names a hint gives the supported types, for the message of an unsupported one.</summary>
  public const string Supported = "int, float, bool, str, bytes, bytearray, list[T], tuple[…], dict[K, V], set[K], frozenset[K] (K an int, a bool, a str or a plain class), T | None, a union of None, bool, int, float and str, and the classes of the module";

  /// <summary>The type a hint names, or <see langword="null"/> for a hint the import does not know.</summary>
  public static PyType? Of(PyNode hint, ModuleModel module) {
    switch (hint.Kind) {
      case "Name":
        return Named(hint.Text("id")!, module);
      case "Constant" when hint.ConstantKind == "none":
        return PyType.None;
      case "Constant" when hint.ConstantKind == "str":
        return new HintText(hint.Text("value")!, module).Read();
      case "Attribute" when hint.Node("value") is { Kind: "Name" } owner && module.Imports.TryGetValue(owner.Text("id")!, out var binding)
          && binding.User is { } user && binding.Name is null:
        return user.Classes.TryGetValue(hint.Text("attr")!, out var imported) ? Class(imported) : null;
      case "BinOp" when hint.Operator() == "BitOr":
        return Union(Of(hint.Node("left")!, module), Of(hint.Node("right")!, module));
      case "Subscript":
        return Generic(hint, module);
      default:
        return null;
    }
  }

  /// <summary>
  /// The type a hint of a field names (#2120): as <see cref="Of"/>, and a union of several of <c>None</c>,
  /// <c>bool</c>, <c>int</c>, <c>float</c> and <c>str</c> (<c>int | str</c>, <c>Union[int, str]</c>,
  /// <c>Optional[int | str]</c>) the variant, which a field holds boxed.
  /// </summary>
  public static PyType? Field(PyNode hint, ModuleModel module)
    => Of(hint, module) ?? (Scalars(hint, module) is { Count: >= 2 } ? PyType.Variant : null);

  /// <summary>The kinds a hint of <c>None</c>, <c>bool</c>, <c>int</c>, <c>float</c> and <c>str</c> and their unions names; <see langword="null"/> for any other hint.</summary>
  private static HashSet<PyKind>? Scalars(PyNode hint, ModuleModel module) {
    if (hint.Is("BinOp") && hint.Operator() == "BitOr")
      return Scalars(hint.Node("left")!, module) is { } left && Scalars(hint.Node("right")!, module) is { } right ? [.. left, .. right] : null;

    var head = hint.Is("Subscript") ? hint.Node("value")! : null;
    var name = head is null ? null : head.Is("Name") && !module.Imports.ContainsKey(head.Text("id")!) ? head.Text("id") : new ClassCollector(module, []).Library(head, "typing");
    if (name is "Union" or "Optional") {
      var index = hint.Node("slice")!;
      var kinds = new HashSet<PyKind>(name == "Optional" ? [PyKind.None] : []);
      foreach (var argument in index.Is("Tuple") ? index.Nodes("elts") : [index]) {
        if (Scalars(argument, module) is not { } inner)
          return null;

        kinds.UnionWith(inner);
      }

      return kinds;
    }

    return Of(hint, module) is { Kind: PyKind.None or PyKind.Bool or PyKind.Int or PyKind.Float or PyKind.Str } scalar ? [scalar.Kind] : null;
  }

  /// <summary>
  /// A hint written as a string, a forward reference such as <c>'Optional[Node]'</c>: names, <c>None</c>,
  /// subscripts and <c>|</c>, read as the same hint written as code.
  /// </summary>
  private sealed class HintText(string text, ModuleModel module) {

    private int _at;

    public PyType? Read() {
      var type = this.Union();
      this.Blank();
      return this._at == text.Length ? type : null;
    }

    private void Blank() {
      while (this._at < text.Length && char.IsWhiteSpace(text[this._at]))
        ++this._at;
    }

    private bool Take(char character) {
      this.Blank();
      if (this._at < text.Length && text[this._at] == character) {
        ++this._at;
        return true;
      }

      return false;
    }

    private PyType? Union() {
      var type = this.Term();
      while (type is not null && this.Take('|'))
        type = TypeHints.Union(type, this.Term());

      return type;
    }

    private PyType? Term() {
      this.Blank();
      var start = this._at;
      while (this._at < text.Length && (char.IsLetterOrDigit(text[this._at]) || text[this._at] is '_' or '.'))
        ++this._at;

      var name = text[start..this._at];
      if (name.Length == 0)
        return null;

      if (!this.Take('['))
        return Named(name, module);

      var arguments = new List<PyType?>();
      do {
        arguments.Add(this.Union());
      } while (this.Take(','));

      return this.Take(']') ? Generic(name.Split('.')[^1], arguments) : null;
    }

  }

  private static PyType? Named(string name, ModuleModel module) {
    if (module.Classes.TryGetValue(name, out var type))
      return Class(type);

    if (module.Imports.TryGetValue(name, out var binding) && binding.User is { } user && binding.Name is { } imported && user.Classes.TryGetValue(imported, out var declared))
      return Class(declared);

    return name switch {
      "int" => PyType.Int,
      "float" => PyType.Float,
      "bool" => PyType.Bool,
      "str" => PyType.Str,
      "bytes" => PyType.Bytes,
      "bytearray" => PyType.ByteArray,
      "range" => PyType.Range,
      "None" => PyType.None,
      _ when Classes.IsBuiltinException(name) => PyType.Object(Classes.Builtin(name)),
      _ => null
    };
  }

  private static PyType Class(ClassModel type) => type.IsEnum ? PyType.Enum(type) : PyType.Object(type);

  private static PyType? Union(PyType? left, PyType? right) {
    if (left is null || right is null)
      return null;

    if (left.Kind == PyKind.None && PyTypes.Optionable(right))
      return PyType.Optional(right);

    if (right.Kind == PyKind.None && PyTypes.Optionable(left))
      return PyType.Optional(left);

    // Scalars of several types, None among them or not (#2128): a variant, as the value keeps its own type.
    var members = Members(left).Concat(Members(right)).Distinct().ToList();
    if (members.Count == 1)
      return members[0];

    return members.All(PyTypes.Dynamic) ? PyType.Variant : null;
  }

  /// <summary>The types a union hint names, an optional as its type and <c>None</c>.</summary>
  private static IEnumerable<PyType> Members(PyType type)
    => type.Kind == PyKind.Optional ? [type.Element!, PyType.None] : [type];

  private static PyType? Generic(PyNode hint, ModuleModel module) {
    var head = hint.Node("value")!;
    var index = hint.Node("slice")!;
    var arguments = index.Is("Tuple") ? index.Nodes("elts") : [index];
    var name = head.Is("Name") && !module.Imports.ContainsKey(head.Text("id")!) ? head.Text("id") : new ClassCollector(module, []).Library(head, "typing") ?? new ClassCollector(module, []).Library(head, "collections.abc");
    // Callable[[A, B], R] (#1911): a function of those parameters and that result; no function of the import is known to it yet.
    if (name == "Callable")
      return arguments is [{ Kind: "List" } accepted, var result] && accepted.Nodes("elts").Select(parameter => Of(parameter, module)).ToList() is var parameters
        && parameters.All(parameter => parameter is { Kind: not (PyKind.None or PyKind.Iterator) }) && Of(result, module) is { Kind: not PyKind.Iterator } returned
        ? PyType.Function([.. parameters!], returned, []) : null;

    // tuple[T, ...] (#780): a tuple of any length whose items have that type.
    if (name is "tuple" or "Tuple" && arguments is [var item, { Kind: "Constant", ConstantKind: "ellipsis" }])
      return Of(item, module) is { Kind: not (PyKind.None or PyKind.Iterator) } element ? PyType.TupleOf(element) : null;

    var types = arguments.Select(argument => argument.Is("Constant") && argument.ConstantKind == "ellipsis" ? null : Of(argument, module)).ToList();
    return Generic(name, types);
  }

  /// <summary>The type a generic hint names, by its name and the types of its arguments.</summary>
  private static PyType? Generic(string? name, IReadOnlyList<PyType?> types) {
    switch (name) {
      case "list" or "List" when types is [{ } element]:
        return PyType.List(element);
      case "dict" or "Dict" when types is [{ } key, { } value] && PyTypes.Keyable(key) && PyTypes.Mappable(value):
        return PyType.Dict(key, value);
      case "set" or "Set" or "frozenset" or "FrozenSet" when types is [{ } member] && PyTypes.Keyable(member):
        return PyType.Set(member, name is "frozenset" or "FrozenSet");
      case "tuple" or "Tuple" when types.Count > 0 && types.All(item => item is not null && item.Kind != PyKind.None):
        return PyType.Tuple([.. types!]);
      case "Optional" when types is [{ Kind: not PyKind.None } underlying]:
        return Union(underlying, PyType.None);
      case "Union" when types.Count >= 2:
        return types.Skip(1).Aggregate(types[0], Union);
      case "Iterator" or "Iterable" or "Generator" when types.Count >= 1 && types[0] is { } element:
        return PyType.Iterator(element);
      default:
        return null;
    }
  }

}
