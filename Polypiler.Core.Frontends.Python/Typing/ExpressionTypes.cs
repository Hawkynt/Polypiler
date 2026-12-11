using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Lowering;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Resolution;

namespace Polypiler.Core.Frontends.Python.Typing;

/// <summary>Where an expression stands: its module, its function (none at module level) and the variables of the comprehensions and lambdas in it.</summary>
/// <param name="Module">The module.</param>
/// <param name="Function">The function, or <see langword="null"/> for a module-level expression.</param>
/// <param name="Bound">The variables of comprehensions and lambdas, by the name nodes that read them.</param>
internal sealed record Scope(ModuleModel Module, FunctionModel? Function, IReadOnlyDictionary<PyNode, Variable> Bound) {

  /// <summary>What a name node stands for.</summary>
  public Binding Resolve(PyNode name) => ScopeResolver.Resolve(this.Function, this.Module, name.Text("id")!, this.Bound, name);

  /// <summary>The variable a name node reads or assigns, or <see langword="null"/> where it is no variable of a function.</summary>
  public Variable? Variable(PyNode name) {
    if (this.Bound.TryGetValue(name, out var bound))
      return bound;

    var id = name.Text("id") ?? name.Text("name") ?? name.Text("arg")!;
    return this.Function is { } function && this.Resolve(name) is Binding.Local or Binding.Captured ? function.Find(id) : null;
  }

  /// <summary>The class a name of a class node binds: of the module, imported from a module of the import, or a built-in exception.</summary>
  public ClassModel? Class(PyNode name) {
    if (Classes.IsStructError(this.Module, name, this.Resolve))
      return Classes.Builtin("error");
    if (name.Is("Attribute"))
      return Classes.Named(this.Module, name);

    var id = name.Text("id")!;
    if (this.Module.Imports.TryGetValue(id, out var binding))
      return binding.User is { } user && binding.Name is { } imported ? user.Classes.GetValueOrDefault(imported) : null;

    return Classes.Of(this.Module, id);
  }

  /// <summary>The class a class reference names (#1955): a name bound to a class, or <c>m.C</c> of a module of the import; <see langword="null"/> for any other.</summary>
  public ClassModel? ClassNamed(PyNode node) => node.Kind switch {
    "Name" when this.Resolve(node) == Binding.Class => this.Class(node),
    "Attribute" when this.UserModule(node.Node("value")!) is { } user => user.Classes.GetValueOrDefault(node.Text("attr")!),
    _ => null
  };

  /// <summary>The function a name of a function node binds: of the module, nested, or imported from a module of the import.</summary>
  public FunctionModel? FunctionNamed(PyNode name) {
    var id = name.Text("id")!;
    return this.Resolve(name) switch {
      Binding.Function => this.Module.Functions[id],
      Binding.Nested => ScopeResolver.NestedFunction(this.Function!, id),
      Binding.Import when this.Module.Imports[id] is { User: { } user, Name: { } imported } => user.Functions.GetValueOrDefault(imported),
      _ => null
    };
  }

  /// <summary>
  /// The base whose methods <c>super()</c> reaches (#1933): of the class of the method the call is in,
  /// for <c>super()</c> without arguments in an instance method of a plain class with a base;
  /// <see langword="null"/> for any other expression.
  /// </summary>
  public ClassModel? SuperClass(PyNode owner)
    => owner is { Kind: "Call" } call && call.Node("func") is { Kind: "Name" } callee && callee.Text("id") == "super" && call.Nodes("args").Count == 0 && call.Nodes("keywords").Count == 0
      && this.Resolve(callee) == Binding.Unknown && this.Function is { Parent: null, IsStatic: false, Owner: { Kind: ClassKind.Plain, Base: { } @base } } ? @base : null;

  /// <summary>The module of the import an attribute's owner names: <c>helper</c> of <c>helper.f</c>.</summary>
  public ModuleModel? UserModule(PyNode owner)
    => owner.Is("Name") && this.Resolve(owner) == Binding.Import && this.Module.Imports[owner.Text("id")!] is { User: { } user, Name: null } ? user : null;

  /// <summary>The module of the standard library an attribute's owner names: <c>math</c> of <c>math.sqrt</c>.</summary>
  public string? LibraryModule(PyNode owner) {
    if (owner.Is("Name"))
      return this.Resolve(owner) == Binding.Import && this.Module.Imports[owner.Text("id")!] is { User: null } binding
        ? binding.Name is null ? binding.Module : LibraryCallMap.IsKnownModule($"{binding.Module}.{binding.Name}") ? $"{binding.Module}.{binding.Name}" : null
        : null;

    // A module of the library reached as an attribute of its package: os.path (#1761).
    return owner.Is("Attribute") && this.LibraryModule(owner.Node("value")!) is { } package && LibraryCallMap.IsKnownModule($"{package}.{owner.Text("attr")}")
      ? $"{package}.{owner.Text("attr")}" : null;
  }

  /// <summary>The scope of the same function in another module: of an imported function.</summary>
  public Scope Of(FunctionModel function, ModuleModel module) => this with { Module = module, Function = function };

}

/// <summary>
/// The type of the value of an expression, from the types of its operands, as the Python Language
/// Reference and the built-in types define them: <c>/</c> always gives a <c>float</c>, <c>//</c>,
/// <c>%</c>, <c>+</c>, <c>-</c>, <c>*</c> an <c>int</c> of two integers (a <c>bool</c> counts as one) and a
/// <c>float</c> otherwise, <c>**</c> a <c>float</c> also for an integer to a negative constant power,
/// the bitwise operators a <c>bool</c> of two <c>bool</c>s, a comparison a <c>bool</c>; <c>+</c> of two
/// sequences a sequence, an index of a list its element, of bytes an <c>int</c>, of a str a str. An
/// operand of an unknown type makes the result unknown.
/// </summary>
internal static class ExpressionTypes {

  /// <summary>The tuple <c>str.partition</c> and <c>str.rpartition</c> give (#1824): before, the separator, after.</summary>
  public static PyType StrParts { get; } = PyType.Tuple([PyType.Str, PyType.Str, PyType.Str]);

  /// <summary>The type of an expression where it stands.</summary>
  public static PyType Of(PyNode expression, Scope scope) {
    PyType Inner(string field) => Of(expression.Node(field)!, scope);
    switch (expression.Kind) {
      case "Constant":
        return expression.ConstantKind switch {
          "int" => PyType.Int,
          "float" => PyType.Float,
          "bool" => PyType.Bool,
          "none" => PyType.None,
          "str" => PyType.Str,
          "bytes" => PyType.Bytes,
          _ => PyType.Unknown
        };
      case "Name":
        return Name(expression, scope);
      case "BinOp":
        return Binary(expression.Operator()!, Inner("left"), Inner("right"), expression.Node("right")!);
      case "UnaryOp":
        var operand = Value(Inner("operand"));
        return expression.Operator() == "Not" ? PyType.Bool
          : operand.Kind == PyKind.Unknown ? PyType.Unknown
          : operand.Kind == PyKind.Variant ? PyType.Variant
          : operand.Kind == PyKind.Float && expression.Operator() != "Invert" ? PyType.Float
          : operand.IsNumber ? PyType.Int : PyType.Unknown;
      case "Compare":
        return PyType.Bool;
      case "BoolOp":
        var values = expression.Nodes("values");
        // Of `or`, an operand before the last is the value only where it is true, so not None.
        return Either(values.Select((value, index) => index < values.Count - 1 && expression.Operator() == "Or" ? Truthy(Of(value, scope)) : Of(value, scope)));
      case "IfExp":
        return Either([Inner("body"), Inner("orelse")]);
      case "NamedExpr":
        return Inner("value");
      case "List":
        var items = expression.Nodes("elts").Select(element => Of(element, scope)).ToList();
        // A display makes a list of its own: elements of several scalar types or str/None are variants (#2057, #2139, ADR 0300).
        var joined = Joined(items, true, true);
        return PyType.List(joined.Kind == PyKind.Unknown && items.Any(item => item.Kind == PyKind.None) && items.All(PyTypes.Dynamic) ? PyType.Variant : joined);
      case "Tuple":
        return PyType.Tuple([.. expression.Nodes("elts").Select(element => Of(element, scope))]);
      case "ListComp":
        return PyType.List(Inner("elt"));
      case "GeneratorExp":
        return PyType.Iterator(Inner("elt"));
      case "Dict":
        // A key of None, the ** of a display, the subset check refused.
        var keys = Enumerable.Range(0, expression.Nodes("values").Count).Select(index => Of(expression.Item("keys", index)!, scope));
        return PyType.Dict(Joined(keys, true), Joined(expression.Nodes("values").Select(value => Of(value, scope)), true, true));
      case "Set":
        return PyType.Set(Joined(expression.Nodes("elts").Select(element => Of(element, scope)), true));
      case "DictComp":
        return PyType.Dict(Inner("key"), Inner("value"));
      case "SetComp":
        return PyType.Set(Inner("elt"));
      case "Subscript":
        return Subscript(expression, scope);
      case "Attribute" when expression.Text("attr") is "__name__" or "__qualname__" && IsTypeCall(expression.Node("value")!, scope):
        return PyType.Str;
      case "Attribute":
        return Attribute(expression, scope);
      case "Call" when IsTypeCall(expression.Node("func")!, scope):
        return Of(expression.Node("func")!.Nodes("args")[0], scope);
      case "Call":
        return Call(expression, scope);
      case "JoinedStr":
        return PyType.Str;
      case "Lambda":
        return LambdaValue(expression, scope);
      default:
        return PyType.Unknown;
    }
  }

  /// <summary>The type an optional value has where it is used as a value: what it holds; any other type itself.</summary>
  public static PyType Value(PyType type) => type.Kind == PyKind.Optional ? type.Element! : type.Kind == PyKind.Enum && type.Class!.Kind == ClassKind.IntEnum ? PyType.Int : type;

  /// <summary>The type of a value where it is true: an optional holds a value there.</summary>
  private static PyType Truthy(PyType type) => type.Kind == PyKind.Optional ? type.Element! : type;

  private static PyType Name(PyNode name, Scope scope) {
    if (scope.Variable(name) is { } variable)
      return variable.Type;

    // A function of the import read as a value, which the subset check let through only as a callback (#1911).
    if (scope.FunctionNamed(name) is { } function)
      return FunctionValue(function);

    var id = name.Text("id")!;
    return scope.Resolve(name) switch {
      Binding.Constant => scope.Module.Constants.TryGetValue(id, out var constant) ? constant.Type : PyType.Unknown,
      Binding.Global => scope.Module.GlobalVariables[id].Type,
      Binding.Import when LibraryCallMap.ValueType(scope.Module.Imports[id], null) is { } library => library,
      Binding.Import when scope.Module.Imports[id] is { User: { } user, Name: { } imported } && user.Constants.TryGetValue(imported, out var value) => value.Type,
      // A rich comparison that declines (#1946) gives no truth value: it is typed as None, which makes the result optional.
      Binding.BuiltIn when id == "NotImplemented" => PyType.None,
      _ => PyType.Unknown
    };
  }

  /// <summary>
  /// The type of a lambda as a value (#1920), which the subset check let through only as a callback: its
  /// parameters' types, those of the calls through the parameter it is passed to, and its body's.
  /// </summary>
  private static PyType LambdaValue(PyNode lambda, Scope scope) {
    var parameters = lambda.Node("args")!;
    var items = parameters.Nodes("args").Select(parameter => scope.Bound[parameter].Type).ToList();
    var result = Of(lambda.Node("body")!, scope);
    if (Plain(parameters))
      return PyType.Function(items, result, [], [lambda]);

    // Defaults, *args and **kwargs (#2065): what a call may leave out, and the values the rest take.
    var rest = parameters.Node("vararg") is { } vararg ? Element(scope.Bound[vararg].Type) ?? PyType.Unknown : null;
    var keywords = parameters.Node("kwarg") is { } kwarg ? scope.Bound[kwarg].Type is { Kind: PyKind.Dict } dict ? dict.Element! : PyType.Unknown : null;
    return PyType.Function(items, result, [], [lambda], items.Count - parameters.Nodes("defaults").Count, rest, keywords,
      [.. parameters.Nodes("args").Select(parameter => parameter.Text("arg")!)]);
  }

  /// <summary>Whether a lambda's parameters are positional ones alone, without defaults, <c>*args</c> or <c>**kwargs</c>.</summary>
  public static bool Plain(PyNode parameters)
    => parameters.Nodes("defaults").Count == 0 && parameters.Node("vararg") is null && parameters.Node("kwarg") is null
      && parameters.Nodes("posonlyargs").Count == 0 && parameters.Nodes("kwonlyargs").Count == 0;

  /// <summary>Whether a node is a call of the built-in <c>type</c> with one argument (#1927).</summary>
  public static bool IsTypeCall(PyNode node, Scope scope)
    => node.Is("Call") && node.Node("func") is { Kind: "Name" } callee && callee.Text("id") == "type" && scope.Resolve(callee) == Binding.Unknown
      && node.Nodes("args").Count == 1;

  /// <summary>The type of a function of the import as a value: its parameters' types, its result, and itself as the one function it can be.</summary>
  public static PyType FunctionValue(FunctionModel function) => PyType.Function([.. function.Arguments.Select(parameter => parameter.Type)], function.Returns, [function]);

  /// <summary>The element a value of a type gives when it is indexed or iterated - of a dict its keys; <see langword="null"/> for a type that is no sequence.</summary>
  public static PyType? Element(PyType type) => type.Kind switch {
    PyKind.List or PyKind.Table or PyKind.Iterator or PyKind.Set or PyKind.File or PyKind.Cursor or PyKind.Range or PyKind.SequenceOf or PyKind.TupleOf => type.Element,
    PyKind.Dict => type.Key,
    PyKind.Str => PyType.Str,
    PyKind.Bytes or PyKind.ByteArray => PyType.Int,
    // An object iterates what its __iter__ gives (#1946).
    PyKind.Object when type.Class!.Kind is ClassKind.Plain or ClassKind.NamedTuple && type.Class.Method("__iter__") is { } iterate => iterate.Returns.Kind == PyKind.Iterator ? iterate.Returns.Element : PyType.Unknown,
    PyKind.Tuple when type.Items.Count > 0 && type.Items.All(item => item == type.Items[0]) => type.Items[0],
    PyKind.Unknown => PyType.Unknown,
    _ => null
  };

  private static PyType Subscript(PyNode subscript, Scope scope) {
    // A variable of the host's environment (#1931).
    if (scope.LibraryModule(subscript.Node("value")!) == "os.environ")
      return PyType.Str;

    var target = Of(subscript.Node("value")!, scope);
    var index = subscript.Node("slice")!;
    if (index.Is("Slice"))
      return target.Kind switch {
        PyKind.List or PyKind.Str or PyKind.Bytes or PyKind.ByteArray or PyKind.Range => target,
        PyKind.Table => PyType.List(target.Element!),
        PyKind.Tuple when index.Node("step") is { } step && Constants.Integer(step) is { IsZero: true } => PyType.Tuple([]),
        PyKind.Tuple when Constants.SlicePositions(index, target.Items.Count) is { } positions => PyType.Tuple([.. positions.Select(position => target.Items[position])]),
        // Bounds known only when the slice runs: a tuple of any length, where every item has one type (#780).
        PyKind.Tuple when target.Items.Count > 0 && target.Items.All(item => item == target.Items[0]) => PyType.TupleOf(target.Items[0]),
        PyKind.TupleOf => target,
        _ => PyType.Unknown
      };

    if (target.Kind == PyKind.Tuple)
      return Constants.Integer(index) is { } position && position >= -target.Items.Count && position < target.Items.Count
        ? target.Items[(int)(position < 0 ? position + target.Items.Count : position)] : PyType.Unknown;

    if (target.Kind == PyKind.Dict)
      return target.Element!;

    // A constant index of a named tuple reads its field (#2099).
    if (target.Kind == PyKind.Object && target.Class!.Item(Constants.Integer(index)) is { } field)
      return field.Type;

    if (target.Kind == PyKind.StructTime)
      return PyType.Int;

    if (target.Kind == PyKind.Object && target.Class!.Method("__getitem__") is { } getter)
      return getter.Returns;

    return Element(target) ?? PyType.Unknown;
  }

  private static PyType Attribute(PyNode attribute, Scope scope) {
    var owner = attribute.Node("value")!;
    var name = attribute.Text("attr")!;
    if (scope.LibraryModule(owner) is not null)
      return owner.Is("Name") ? LibraryCallMap.ValueType(scope.Module.Imports[owner.Text("id")!], name) ?? PyType.Unknown : PyType.Unknown;

    if (owner.Is("Name") && scope.Resolve(owner) == Binding.Class && scope.Class(owner) is { IsEnum: true } enumeration)
      return enumeration.Members.Any(member => member.Name == name) ? PyType.Enum(enumeration) : PyType.Unknown;

    // A class attribute read through the class (#1933).
    if (owner.Is("Name") && scope.Resolve(owner) == Binding.Class && scope.Class(owner) is { } declared)
      return declared.ClassAttribute(name)?.Type ?? PyType.Unknown;

    if (scope.UserModule(owner) is { } user && user.Constants.TryGetValue(name, out var constant))
      return constant.Type;

    var type = Of(owner, scope);
    if (type.Kind == PyKind.Optional)
      type = type.Element!;

    if (type.Kind == PyKind.Enum)
      return name switch { "value" => PyType.Int, "name" => PyType.Str, _ => PyType.Unknown };

    if (type.Kind == PyKind.File)
      return name == "closed" ? PyType.Bool : PyType.Unknown;

    if (type.Kind == PyKind.StructTime)
      return PyStructTime.Attribute(type, name) ?? PyType.Unknown;

    if (Files.OsErrorAttribute(type, name) is { } error)
      return error;

    if (PySys.ExitAttribute(type, name) is { } code)
      return code;

    if (type.Kind != PyKind.Object)
      return PyType.Unknown;

    if (type.Class!.Field(name) is { } field)
      return field.Type;

    if (type.Class.ClassAttribute(name) is { } shared)
      return shared.Type;

    return type.Class.Method(name) is { IsProperty: true } property ? property.Returns : PyType.Unknown;
  }

  private static PyType Call(PyNode call, Scope scope) {
    var callee = call.Node("func")!;
    var arguments = call.Nodes("args");
    if (callee.Is("Attribute"))
      return Method(call, callee, scope);

    // A call of a value (#2059): what the functions it can hold return.
    if (!callee.Is("Name"))
      return Of(callee, scope) is { Kind: PyKind.Function } held ? held.Element! : PyType.Unknown;

    var name = callee.Text("id")!;
    var binding = scope.Resolve(callee);
    if (scope.FunctionNamed(callee) is { } function)
      return function.Returns;

    // A call through a callback parameter returns what the functions it holds return.
    if (scope.Variable(callee) is { Type.Kind: PyKind.Function } callback)
      return callback.Type.Element!;

    if (binding is Binding.Class or Binding.Import && scope.Class(callee) is { } type)
      return type.IsEnum ? PyType.Enum(type) : PyType.Object(type);

    // A call through a module constant or a global variable that holds a function (#2066).
    if (binding is Binding.Constant or Binding.Global)
      return Of(callee, scope) is { Kind: PyKind.Function } held ? held.Element! : PyType.Unknown;

    if (binding == Binding.Import && scope.Module.Imports[name] is { User: null } library)
      return library.Module == "math" && library.Name is { } mathName ? LibraryCallMap.MathResult(mathName) ?? PyType.Unknown
        : library.Module == "struct" ? StructResult(library.Name!, arguments) : HostCall(library.Module, library.Name!, arguments, scope);

    if (binding != Binding.BuiltIn)
      return PyType.Unknown;

    var types = arguments.Select(argument => Of(argument, scope)).ToList();
    PyType First() => types.Count > 0 ? types[0] : PyType.Unknown;
    PyType ElementOfFirst() => Element(First()) ?? PyType.Unknown;
    switch (name) {
      case "int" or "round" or "len" or "ord" or "hash":
        return PyType.Int;
      case "float":
        return PyType.Float;
      case "bool" or "any" or "all" or "isinstance" or "hasattr":
        return PyType.Bool;
      case "getattr":
        // Of a module by a constant name (#2052): the attribute where every platform has it, the default where none has.
        return AttributeTest.Of(call, scope.Module, scope.Resolve) switch {
          { Where: PyPlatforms.All } test => Of(test.Read(call), scope),
          { Where: PyPlatforms.None, Default: { } fallback } => Of(fallback, scope),
          _ => PyType.Unknown
        };
      case "str" or "chr" or "repr" or "format":
        return PyType.Str;
      case "bytes":
        return PyType.Bytes;
      case "bytearray":
        return PyType.ByteArray;
      case "print":
        return PyType.None;
      case "open":
        return Files.IsBinary(call) ? PyType.BinaryFile : PyType.TextFile;
      case "abs":
        var absolute = Value(First());
        return absolute.Kind is PyKind.Unknown or PyKind.Float ? absolute : PyType.Int;
      case "pow" when types.Count == 2:
        return Binary("Pow", types[0], types[1], arguments[1]);
      case "divmod" when types.Count == 2:
        var quotient = Binary("FloorDiv", types[0], types[1], arguments[1]);
        return PyType.Tuple([quotient, quotient]);
      case "dict" when call.Nodes("keywords") is { Count: > 0 } named:
        // dict(k=v, …) and dict(m, k=v, …) (#2058): keys of str; the values of a mapping of str keys joined with the keywords'.
        var keyed = PyType.Dict(PyType.Str, Joined(named.Select(keyword => Of(keyword.Node("value")!, scope)), true, true));
        return types.Count == 0 ? keyed : First() is { Kind: PyKind.Dict, Key.Kind: PyKind.Str } mapping ? PyTypes.Unite(mapping, keyed) ?? PyType.Unknown : keyed;
      case "dict":
        return types.Count == 0 ? PyType.Dict(PyType.Unknown, PyType.Unknown) : First().Kind == PyKind.Dict ? First() : PyType.Unknown;
      case "set" or "frozenset":
        var frozen = name == "frozenset";
        return types.Count == 0 ? PyType.Set(PyType.Unknown, frozen) : Element(First()) is { } member ? PyType.Set(member, frozen) : PyType.Unknown;
      case "list" or "sorted":
        return types.Count == 0 ? PyType.List(PyType.Unknown) : Element(First()) is { } element ? PyType.List(element.Kind == PyKind.Bool && First().IsBytes ? PyType.Int : element) : PyType.Unknown;
      case "reversed":
        return Element(First()) is { } reversed ? PyType.Iterator(reversed) : PyType.Unknown;
      case "iter":
        return First().Kind == PyKind.Cursor ? First() : Element(First()) is { } stepped ? PyType.Cursor(stepped) : PyType.Unknown;
      case "next":
        return First().Kind is PyKind.Cursor or PyKind.Iterator or PyKind.Range ? First().Element! : PyType.Unknown;
      case "tuple":
        // tuple() of a tuple is the tuple; of any other iterable a tuple of any length of its elements (#780).
        return First().Kind is PyKind.Tuple or PyKind.TupleOf ? First() : ElementOfFirst() is { Kind: not PyKind.Unknown } item ? PyType.TupleOf(item) : PyType.Unknown;
      case "sum":
        var summed = Value(ElementOfFirst());
        var start = types.Count > 1 ? Value(types[1]) : PyType.Int;
        return Binary("Add", summed.Kind == PyKind.Bool ? PyType.Int : summed, start, call);
      case "min" or "max":
        if (types.Count == 1)
          return ElementOfFirst();

        return Joined(types);
      case "range":
        return PyType.Range;
      case "enumerate":
        return PyType.Iterator(PyType.Tuple([PyType.Int, ElementOfFirst()]));
      case "zip" when types.Count == 2:
        return PyType.Iterator(PyType.Tuple([ElementOfFirst(), Element(types[1]) ?? PyType.Unknown]));
      case "map" when arguments.Count == 2:
        return PyType.Iterator(FunctionResult(arguments[0], scope));
      case "filter" when arguments.Count == 2:
        return PyType.Iterator(Element(types[1]) ?? PyType.Unknown);
      default:
        return Classes.IsBuiltinException(name) ? PyType.Object(Classes.Builtin(name)) : PyType.Unknown;
    }
  }

  /// <summary>The type of the result of a function value passed to <c>map</c>: a lambda's body, or a function of the module.</summary>
  public static PyType FunctionResult(PyNode function, Scope scope)
    => function.Is("Lambda") ? Of(function.Node("body")!, scope) : scope.FunctionNamed(function)?.Returns ?? PyType.Unknown;

  private static PyType StructResult(string name, IReadOnlyList<PyNode> arguments) => name switch {
    "pack" => PyType.Bytes,
    "calcsize" => PyType.Int,
    "unpack" or "unpack_from" when arguments.Count > 0 && StructFormat.Parse(arguments[0]) is { Format: { } format } => format.Type,
    _ => PyType.Unknown
  };

  /// <summary>
  /// The result of a function of the host: <c>os.getenv</c> and <c>os.environ.get</c> an optional
  /// <c>str</c>, a <c>str</c> with a <c>str</c> default (#1931); <c>os.fspath</c> its argument's type.
  /// </summary>
  private static PyType HostCall(string module, string name, IReadOnlyList<PyNode> arguments, Scope scope) => (module, name) switch {
    ("os", "getenv") or ("os.environ", "get") when arguments.Count == 2 => Of(arguments[1], scope).Kind switch {
      PyKind.Str => PyType.Str,
      PyKind.None => PyType.Optional(PyType.Str),
      _ => PyType.Unknown
    },
    ("os", "fspath") when arguments.Count == 1 => Of(arguments[0], scope) is { Kind: PyKind.Str or PyKind.Bytes } path ? path : PyType.Unknown,
    _ => LibraryCallMap.HostResult(module, name) ?? PyType.Unknown
  };

  private static PyType Method(PyNode call, PyNode callee, Scope scope) {
    var owner = callee.Node("value")!;
    var name = callee.Text("attr")!;
    var arguments = call.Nodes("args");
    if (scope.LibraryModule(owner) is { } library)
      return library == "math" ? LibraryCallMap.MathResult(name) ?? PyType.Unknown : library == "struct" ? StructResult(name, arguments)
        : HostCall(library, name, arguments, scope);

    if (scope.UserModule(owner) is { } user)
      return user.Functions.TryGetValue(name, out var function) ? function.Returns
        : user.Classes.TryGetValue(name, out var type) ? (type.IsEnum ? PyType.Enum(type) : PyType.Object(type)) : PyType.Unknown;

    // A static method, or an instance method of a base called with its object, B.m(self) (#1933).
    if (owner.Is("Name") && scope.Resolve(owner) == Binding.Class)
      return scope.Class(owner)!.Method(name) is { IsProperty: false } method ? method.Returns : PyType.Unknown;

    if (scope.SuperClass(owner) is { } @base)
      return @base.Method(name) is { IsProperty: false, IsStatic: false } inherited ? inherited.Returns : PyType.Unknown;

    if (owner.Is("Name") && owner.Text("id") == "int" && scope.Resolve(owner) == Binding.BuiltIn)
      return name == "from_bytes" ? PyType.Int : PyType.Unknown;

    var receiver = Of(owner, scope);
    if (receiver.Kind == PyKind.Optional)
      receiver = receiver.Element!;

    // A method of one kind of a variant (#2133) is called on the value as that kind.
    if (receiver.Kind == PyKind.Variant && VariantMethods.Owner(name) is { } kind)
      receiver = kind;

    return (receiver.Kind, name) switch {
      (PyKind.List, "append" or "extend" or "insert" or "remove" or "clear" or "reverse" or "sort") => PyType.None,
      (PyKind.List, "index" or "count") => PyType.Int,
      (PyKind.List, "pop") => receiver.Element!,
      (PyKind.List or PyKind.Dict or PyKind.Set, "copy") => receiver,
      (PyKind.Dict, "get") => arguments.Count > 1 ? Joined([receiver.Element!, Of(arguments[1], scope)]) : PyType.Optional(receiver.Element!),
      (PyKind.Dict, "pop") => arguments.Count > 1 ? Joined([receiver.Element!, Of(arguments[1], scope)]) : receiver.Element!,
      (PyKind.Dict, "keys") => PyType.Iterator(receiver.Key!),
      (PyKind.Dict, "values") => PyType.Iterator(receiver.Element!),
      (PyKind.Dict, "items") => PyType.Iterator(PyType.Tuple([receiver.Key!, receiver.Element!])),
      (PyKind.Dict, "setdefault") => receiver.Element!,
      (PyKind.Dict or PyKind.Set, "clear" or "update") or (PyKind.Set, "add" or "remove" or "discard") => PyType.None,
      (PyKind.Str, "encode") => PyType.Bytes,
      (PyKind.Bytes or PyKind.ByteArray, "decode") => PyType.Str,
      (PyKind.Str, "join" or "replace" or "strip" or "lstrip" or "rstrip" or "format") => PyType.Str,
      (PyKind.Str, "split" or "rsplit" or "splitlines") => PyType.List(PyType.Str),
      (PyKind.Str, "startswith" or "endswith") => PyType.Bool,
      (PyKind.Str, "find" or "rfind") => PyType.Int,
      (PyKind.Str, "partition" or "rpartition") => StrParts,
      (PyKind.Str, "removeprefix" or "removesuffix" or "ljust" or "rjust" or "center" or "zfill" or "lower" or "upper" or "casefold") => PyType.Str,
      (PyKind.Int or PyKind.Bool, "to_bytes") => PyType.Bytes,
      (PyKind.File, _) => Files.MethodResult(receiver, name),
      (PyKind.Object, _) when receiver.Class!.Method(name) is { IsProperty: false } method => method.Returns,
      _ => PyType.Unknown
    };
  }

  /// <summary>The type of a binary operation.</summary>
  /// <param name="op">The class of the operator, for example <c>Add</c>.</param>
  /// <param name="left">The type of the left operand.</param>
  /// <param name="right">The type of the right operand.</param>
  /// <param name="rightNode">The right operand, whose sign decides the type of an integer power when it is a constant.</param>
  public static PyType Binary(string op, PyType left, PyType right, PyNode rightNode) {
    left = Value(left);
    right = Value(right);
    if (left.Kind == PyKind.Unknown || right.Kind == PyKind.Unknown)
      return PyType.Unknown;

    // An operand of several types: what the operator gives is the semantics table's to know (#1594).
    if ((left.Kind == PyKind.Variant || right.Kind == PyKind.Variant) && PyTypes.Dynamic(left) && PyTypes.Dynamic(right) && op is not ("LShift" or "RShift" or "MatMult"))
      return PyType.Variant;

    if (!left.IsNumber || !right.IsNumber)
      return Sequence(op, left, right);

    var floating = left.Kind == PyKind.Float || right.Kind == PyKind.Float;
    return op switch {
      "Div" => PyType.Float,
      "Pow" => floating || Constants.Integer(rightNode) < 0 ? PyType.Float : PyType.Int,
      "LShift" or "RShift" => PyType.Int,
      "BitAnd" or "BitOr" or "BitXor" => left.Kind == PyKind.Bool && right.Kind == PyKind.Bool ? PyType.Bool : PyType.Int,
      _ => floating ? PyType.Float : PyType.Int
    };
  }

  /// <summary>The type of <c>+</c> and <c>*</c> of sequences: concatenation of two of one type, repetition by an integer.</summary>
  private static PyType Sequence(string op, PyType left, PyType right) {
    switch (op) {
      case "Add" when left.Kind == PyKind.Tuple && right.Kind == PyKind.Tuple:
        return PyType.Tuple([.. left.Items, .. right.Items]);
      case "Add" when left.Kind is PyKind.List or PyKind.Str or PyKind.Bytes or PyKind.ByteArray && (left == right || (left.IsBytes && right.IsBytes) || PyTypes.Join(left, right) is { Kind: PyKind.List }):
        return left.Kind == PyKind.List ? PyTypes.Join(left, right)! : left;
      case "Mult" when left.Kind is PyKind.List or PyKind.Str or PyKind.Bytes or PyKind.ByteArray && right.Kind is PyKind.Int or PyKind.Bool:
        return left;
      case "Mult" when right.Kind is PyKind.List or PyKind.Str or PyKind.Bytes or PyKind.ByteArray && left.Kind is PyKind.Int or PyKind.Bool:
        return right;
      default:
        return PyType.Unknown;
    }
  }

  /// <summary>The join of the types of alternative values, unknown where one is unknown or where no type holds them all.</summary>
  /// <param name="types">The types.</param>
  /// <param name="partial">Whether an unknown type is left out instead, as the elements of a list display whose other elements tell.</param>
  /// <param name="united">Whether values of several scalar types are a variant (<see cref="PyTypes.Unite"/>), as the result of a conditional expression is.</param>
  /// <summary>
  /// The type of a value that is one of several operands as it stands, as a conditional expression and
  /// <c>and</c>/<c>or</c> give one (#1985): an int and a float are no float but a variant; unknown where
  /// an operand is unknown or no type holds them all.
  /// </summary>
  private static PyType Either(IEnumerable<PyType> types)
    => types.Aggregate((PyType?)PyType.Unknown, (joined, type) => joined is null || type.Kind == PyKind.Unknown ? null : PyTypes.Either(joined, type)) ?? PyType.Unknown;

  public static PyType Joined(IEnumerable<PyType> types, bool partial = false, bool united = false) {
    PyType? result = PyType.Unknown;
    foreach (var type in types) {
      if (type.Kind == PyKind.Unknown && !partial)
        return PyType.Unknown;

      result = united ? PyTypes.Unite(result!, type) : PyTypes.Join(result!, type);
      if (result is null)
        return PyType.Unknown;
    }

    return result!;
  }

}
