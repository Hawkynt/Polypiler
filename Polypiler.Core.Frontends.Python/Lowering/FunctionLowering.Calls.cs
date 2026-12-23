using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Semantics;
using Polypiler.Core.Frontends.Python.Resolution;
using Polypiler.Core.Frontends.Python.Typing;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// Calls: of the functions of the import - module-level, nested, imported from another module of it,
/// methods - with positional and keyword arguments bound as Python binds them; of the constructors of
/// classes; of the built-ins and of the standard library's call map, each by the name its binding
/// resolves to, never by its bare text.
/// </summary>
internal sealed partial class FunctionLowering {

  private (IrExpr, PyType) Call(PyNode call, PyType? expected) {
    var callee = call.Node("func")!;
    if (callee.Is("Attribute"))
      return this.AttributeCall(call, callee, expected);

    if (this.TypeCall(callee))
      return this.NewOfClass(call, callee);

    if (this.TypeCall(call))
      return this.ClassText(call);

    // A call of a value (#2059): the function a call returned or a container holds.
    if (!callee.Is("Name")) {
      var held = this.Value(callee);
      return this.Invoke(call, held.Value, held.Type);
    }

    var name = callee.Text("id")!;
    var binding = this.Scope.Resolve(callee);
    if (this.Scope.FunctionNamed(callee) is { } function)
      return this.CallFunction(call, function, null);

    if (this.Scope.Variable(callee) is { } callback)
      return this.CallThrough(call, callback);

    // A call through a module constant or a global variable that holds a function (#2066), read as it is when the call runs.
    if (binding is Binding.Constant or Binding.Global) {
      var held = this.Value(callee);
      return this.Invoke(call, held.Value, held.Type);
    }

    if (binding is Binding.Class or Binding.Import && this.Scope.Class(callee) is { } type)
      return this.Construct(call, type);

    if (binding == Binding.Import) {
      var library = this._module.Imports[name];
      return this.Library(call, library.Module, library.Name!);
    }

    return this.Builtin(call, name, expected);
  }

  /// <summary>A call of a method: by the class of the object for a method a subclass redefines (#1933), unless the call names the method itself.</summary>
  private static IrMethodCall MethodCall(IrType type, IrMethod method, IrExpr? receiver, IReadOnlyList<IrExpr> arguments, bool direct)
    => new(type, method, receiver, arguments) { Kind = !method.IsVirtual ? IrMethodCallKind.Direct : direct ? IrMethodCallKind.Base : IrMethodCallKind.Virtual };

  /// <summary>A call of a function of the import: by name, through the value of a nested one, or as a method on a receiver.</summary>
  private (IrExpr, PyType) CallFunction(PyNode call, FunctionModel function, IrExpr? receiver, bool direct = false) {
    var arguments = this.Bind(call, [.. function.Arguments], function.Qualified);
    var result = function.Returns;
    var type = PyTypes.Ir(result);
    if (function.Parent is not null)
      return (this.Effect(new IrInvoke(type, Ref(this.NestedLocal(function)), arguments)), result);

    // The __init__ of a class in a hierarchy, called by super().__init__ or B.__init__(self), takes the object first (#1933).
    if (function is { Name: "__init__", Owner.InHierarchy: true })
      return (this.Effect(new IrCall(function.IrName, type, [receiver!, .. arguments])), result);

    if (function.Owner is { } owner)
      return (this.Effect(MethodCall(type, owner.IrMethods[function.Name], function.IsStatic ? null : receiver, arguments, direct)), result);

    return (this.Effect(new IrCall(function.IrName, type, arguments)), result);
  }

  /// <summary>
  /// <c>B.m(obj, …)</c> (#1933): the method of the class named, never an override, called on the object
  /// given first, which is of the class or of a class derived from it.
  /// </summary>
  private (IrExpr, PyType) Unbound(PyNode call, ClassModel declared, FunctionModel method) {
    var arguments = call.Nodes("args");
    if (arguments.Count == 0 || arguments[0].Is("Starred"))
      throw this.Unsupported(call, $"{this.Quote(call)} without the object first, which raises TypeError,");

    var receiver = this.Value(arguments[0]);
    if (receiver.Type.Kind != PyKind.Object || !receiver.Type.Class!.DerivesFrom(declared))
      throw this.Unsupported(call, $"{this.Quote(call)} of a value of the type {receiver.Type}");

    // A method a subclass redefines is called past its overrides only as super() would call it: from a method of a class below, on its own object.
    if (method.Name != "__init__" && method.Owner!.IrMethods[method.Name].IsVirtual && !(this.Function is { Owner.Base: { } above, IsStatic: false, Parent: null }
        && above.Method(method.Name) == method && arguments[0] is { Kind: "Name" } self && this.Scope.Variable(self) == this.Function.Parameters[0]))
      throw this.Unsupported(call, $"{this.Quote(call)}, a method its subclasses redefine called other than as super() calls it,");

    var rest = PyAst.Make("Call", call.Range, call.Node("func"), arguments.Skip(1).ToList(), call.Nodes("keywords"));
    return this.CallFunction(rest, method, receiver.Value, direct: true);
  }

  /// <summary>
  /// <c>super().m(…)</c> in a method of a class with a base (#1933): the method of the nearest base that
  /// has it, never an override, called on the method's object; <c>super().__init__()</c> where no base
  /// has one is <c>object.__init__</c>, which does nothing.
  /// </summary>
  private (IrExpr, PyType) Super(PyNode call, ClassModel @base, string name) {
    var self = Ref(this.Local(this.Function.Parameters[0]));
    if (@base.Method(name) is { IsStatic: false, IsProperty: false } method)
      return this.CallFunction(call, method, self, direct: true);

    if (name == "__init__" && call.Nodes("args").Count == 0 && call.Nodes("keywords").Count == 0)
      return (Bool(false), PyType.None);

    throw this.Unsupported(call, $"{this.Quote(call)}, which the bases of {this.Function.Owner!.Name} do not have as a method,");
  }

  /// <summary>
  /// A call through a callback parameter (#1911): the function the parameter holds, called with the
  /// arguments by position, each converted to the type the functions it can hold take.
  /// </summary>
  private (IrExpr, PyType) CallThrough(PyNode call, Variable callback)
    => this.Invoke(call, Ref(this.Local(callback)), callback.Type);

  /// <summary>
  /// A call through a value of a function with defaults, <c>*args</c> or <c>**kwargs</c> (#2065): each argument
  /// by position or by keyword goes to its parameter, the further ones by position into the list of its
  /// <c>*args</c>, the further keywords into the dict of its <c>**kwargs</c>; the bits of the parameters with
  /// defaults it gave tell the function which to take from its defaults. A call CPython answers with
  /// <c>TypeError</c> - too many arguments, a keyword it does not take, one given twice, one missing - is
  /// refused, as every function the value can hold raises it.
  /// </summary>
  private (IrExpr, PyType) InvokeVariadic(PyNode call, IrExpr callee, PyType type) {
    var arguments = call.Nodes("args");
    var keywords = call.Nodes("keywords");
    string Refused(string what) => $"'{what} in {this.Quote(call)}' is not supported for functions by the Python frontend: CPython raises TypeError";
    if (arguments.Any(argument => argument.Is("Starred")) || keywords.Any(keyword => keyword.Text("arg") is null))
      throw this.Refuse(call, PythonFrontend.UnsupportedFunctionDescriptor, $"'* or ** in {this.Quote(call)}' is not supported for functions by the Python frontend");

    if (arguments.Count > type.Items.Count && type.Rest is null)
      throw this.Refuse(call, PythonFrontend.UnsupportedFunctionDescriptor, Refused($"{arguments.Count} arguments for a function of {type.Items.Count}"));

    // The values in the order of the source, each held where several keywords could be evaluated out of it.
    var before = this._effects;
    (IrExpr Value, PyType Type) Given(PyNode node, PyType held) {
      var value = (this.Coerce(this.Value(node, held), held, node), held);
      return keywords.Count > 1 ? this.Kept(node, value, before) : value;
    }

    var slots = new IrExpr?[type.Items.Count];
    var rest = new List<IrExpr>();
    for (var index = 0; index < arguments.Count; ++index) {
      if (index < slots.Length)
        slots[index] = Given(arguments[index], type.Items[index]).Value;
      else
        rest.Add(Given(arguments[index], type.Rest!).Value);
    }

    var pairs = new List<IrExpr>();
    foreach (var keyword in keywords) {
      var name = keyword.Text("arg")!;
      var at = type.Names.ToList().IndexOf(name);
      if (at >= 0 && slots[at] is not null)
        throw this.Refuse(call, PythonFrontend.UnsupportedFunctionDescriptor, Refused($"the argument {name} given twice"));

      if (at >= 0) {
        slots[at] = Given(keyword.Node("value")!, type.Items[at]).Value;
      } else if (type.Keywords is { } kwValue) {
        pairs.Add(new IrStrConst(name));
        pairs.Add(Given(keyword.Node("value")!, kwValue).Value);
      } else {
        throw this.Refuse(call, PythonFrontend.UnsupportedFunctionDescriptor, Refused($"the keyword {name}, which no parameter takes,"));
      }
    }

    if (System.Array.FindIndex(slots, slot => slot is null) is var missing && missing >= 0 && missing < type.Required)
      throw this.Refuse(call, PythonFrontend.UnsupportedFunctionDescriptor, Refused($"the argument {(type.Names.Count > missing ? type.Names[missing] : missing.ToString(System.Globalization.CultureInfo.InvariantCulture))} left out"));

    var values = new List<IrExpr>();
    var bits = 0L;
    for (var index = 0; index < slots.Length; ++index) {
      if (slots[index] is { } slot && index >= type.Required)
        bits |= 1L << index;

      values.Add(slots[index] ?? this.Placeholder(type.Items[index]));
    }

    if (type.Rest is { } element)
      values.Add(this.ListOf(rest, PyType.TupleOf(element)));

    if (type.Keywords is { } held) {
      var dict = PyTypes.Ir(PyType.Dict(PyType.Str, held));
      values.Add(pairs.Count == 0 ? new IrCollection(IrCollectionOp.MapNew, dict, []) : this.Effect(this.Helpers.DictOf(pairs, dict)));
    }

    if (type.Required < type.Items.Count)
      values.Add(new IrConst(IrType.I32, bits));

    var result = type.Element!;
    return (this.Effect(new IrInvoke(PyTypes.Ir(result), callee, values)), result);
  }

  /// <summary>The value given for a parameter a call leaves out, which the function replaces by its default before it reads it.</summary>
  private IrExpr Placeholder(PyType type) => this.Zero(type) ?? (type.Kind == PyKind.Variant ? new IrVariantOf(IrVariantTag.Null, null) : new IrNull(PyTypes.Ir(type)));

  /// <summary>A call of a function value of a type: the arguments by position, each converted to the type the functions it can hold take.</summary>
  private (IrExpr, PyType) Invoke(PyNode call, IrExpr callee, PyType type) {
    if (type.Kind != PyKind.Function)
      throw this.Unsupported(call, $"{this.Quote(call)}, a call of a value of the type {type},");

    if (type.IsVariadic)
      return this.InvokeVariadic(call, callee, type);

    var arguments = call.Nodes("args");
    var parameters = type.Items;
    if (call.Nodes("keywords").Count > 0 || arguments.Count != parameters.Count)
      throw this.Refuse(call, PythonFrontend.UnsupportedFunctionDescriptor,
        $"'{(call.Nodes("keywords").Count > 0 ? "keyword arguments" : $"{arguments.Count} arguments for a function of {parameters.Count}")} in {this.Quote(call)}' is not supported for functions by the Python frontend");

    var values = arguments.Zip(parameters).Select(pair => this.Coerce(this.Value(pair.First, pair.Second), pair.Second, pair.First)).ToList();
    var result = type.Element!;
    return (this.Effect(new IrInvoke(PyTypes.Ir(result), callee, values)), result);
  }

  /// <summary>
  /// The arguments of a call in the order of the parameters: positional ones first, then those named,
  /// then the defaults of the parameters left, which were evaluated once, where the <c>def</c> ran. The
  /// arguments are evaluated in the order written; where that is not the order of the parameters, every
  /// argument that could tell is held in a temporary first.
  /// </summary>
  private List<IrExpr> Bind(PyNode call, IReadOnlyList<Variable> parameters, string callee) {
    var positional = call.Nodes("args");
    var keywords = call.Nodes("keywords");
    var slots = new (IrExpr Value, PyType Type)?[parameters.Count];
    var evaluated = new List<int>();
    Refusal Wrong(string what) => this.Refuse(call, PythonFrontend.UnsupportedFunctionDescriptor, $"'{what} in {this.Quote(call)}, which raises TypeError,' is not supported for functions by the Python frontend");
    for (var index = 0; index < positional.Count; ++index) {
      if (index >= parameters.Count || parameters[index].Kind == ParameterKind.KeywordOnly)
        throw Wrong($"more positional arguments than {callee} takes");

      var before = this._effects;
      slots[index] = this.Value(positional[index], parameters[index].Type);
      if (keywords.Count > 0)
        slots[index] = this.Kept(positional[index], slots[index]!.Value, before);

      evaluated.Add(index);
    }

    foreach (var keyword in keywords) {
      var name = keyword.Text("arg")!;
      var index = parameters.ToList().FindIndex(parameter => parameter.Name == name);
      if (index < 0 || parameters[index].Kind == ParameterKind.PositionalOnly)
        throw Wrong($"the keyword argument {name}, which {callee} has no parameter for");

      if (slots[index] is not null)
        throw Wrong($"a second value for {name}");

      var before = this._effects;
      var value = this.Value(keyword.Node("value")!, parameters[index].Type);
      // A keyword argument evaluated before one that comes earlier in the parameters is held, so that the call keeps the order written.
      slots[index] = evaluated.Any(other => other > index) || keywords.Count > 1 ? this.Kept(keyword.Node("value")!, value, before) : value;
      evaluated.Add(index);
    }

    var result = new List<IrExpr>();
    for (var index = 0; index < parameters.Count; ++index) {
      var parameter = parameters[index];
      if (slots[index] is { } given) {
        result.Add(this.Coerce(given, parameter.Type, call));
        continue;
      }

      if (parameter.DefaultValue is not { } fallback)
        throw Wrong($"no argument for the parameter {parameter.Name} of {callee}");

      result.Add(this.Coerce(this.ConstantValue(fallback), parameter.Type, call));
    }

    return result;
  }

  /// <summary>A call of a method or of a function reached through an attribute: of a module, of a class, of a value.</summary>
  private (IrExpr, PyType) AttributeCall(PyNode call, PyNode callee, PyType? expected) {
    var owner = callee.Node("value")!;
    var name = callee.Text("attr")!;
    if (this.Scope.LibraryModule(owner) is { } library)
      return this.Library(call, library, name);

    if (this.Scope.UserModule(owner) is { } user) {
      if (user.Functions.TryGetValue(name, out var imported))
        return this.CallFunction(call, imported, null);

      return user.Classes.TryGetValue(name, out var type) ? this.Construct(call, type)
        : throw this.Refuse(callee, PythonFrontend.UnresolvedDescriptor, $"'{this.Quote(callee)}' is neither part of this import nor in the Python call map");
    }

    // The inference refused every attribute of a class but its static methods and, called, its instance methods.
    if (owner.Is("Name") && this.Scope.Resolve(owner) == Binding.Class && this.Scope.Class(owner) is { } declared)
      return declared.Method(name) is { IsStatic: false } unbound ? this.Unbound(call, declared, unbound) : this.CallFunction(call, declared.Method(name)!, null);

    if (this.Scope.SuperClass(owner) is { } @base)
      return this.Super(call, @base, name);

    if (owner.Is("Name") && owner.Text("id") == "int" && this.Scope.Resolve(owner) == Binding.BuiltIn)
      return name == "from_bytes" ? this.FromBytes(call) : throw this.Unsupported(callee, $"int.{name}");

    if (name == "format" && owner.Is("Constant") && owner.ConstantKind == "str")
      return this.TemplateFormat(call, Constants.Text(owner));

    var receiver = this.Value(owner);
    // An alias of a method of None (#1899) raises AttributeError where CPython reads the method, at the alias's assignment, not at its call.
    if (receiver.Type.Kind == PyKind.Optional && call.Get(AliasExpansion.AliasField) is true)
      throw this.Unsupported(call, $"the alias of the method {name} of {this.Quote(owner)}, a value that may be None, which CPython reads where the alias is assigned,");

    if (receiver.Type.Kind == PyKind.Optional)
      receiver = (this.Effect(this.Helpers.Unwrap(receiver.Value, PyTypes.Held(receiver.Type.Element!), this.DeclaredException("AttributeError"), $"'NoneType' object has no attribute '{name}'")), receiver.Type.Element!);

    // A method of one kind of a variant (#2133): the value as that kind, or CPython's AttributeError for another.
    if (receiver.Type.Kind == PyKind.Variant && VariantMethods.Owner(name) is { } kind)
      receiver = (this.Effect(this.Helpers.VariantAs(receiver.Value, kind, this.DeclaredException("AttributeError"), name)), kind);

    if (this.ListMethod(call, name, receiver) is { } listed)
      return listed;

    if (this.CollectionMethod(call, name, receiver) is { } collected)
      return collected;

    if (receiver.Type.Kind == PyKind.Str && this.StrMethod(call, name, receiver) is { } text)
      return text;

    if (receiver.Type.Kind == PyKind.File)
      return this.FileMethod(call, callee, name, receiver);

    switch (receiver.Type.Kind) {
      case PyKind.Str when name == "encode":
        return this.Encode(call, receiver);
      case PyKind.Bytes or PyKind.ByteArray when name == "decode":
        return this.Decode(call, receiver);
      case PyKind.Int or PyKind.Bool when name == "to_bytes":
        return this.ToBytes(call, receiver);
      case PyKind.Object when receiver.Type.Class!.Method(name) is { IsProperty: false } method:
        if (method.IsStatic && receiver.Value is not (IrLocalRef or IrConst))
          throw this.Unsupported(callee, $"the static method {name} called through a value that has to be evaluated");

        return this.CallFunction(call, method, receiver.Value);
      case PyKind.Object:
        throw this.Refuse(callee, PythonFrontend.DynamicAttributeDescriptor,
          $"attribute '{name}' of class '{receiver.Type.Class!.Name}' is created dynamically; only attributes assigned in __init__ or declared as dataclass fields are imported");
      case PyKind.Str or PyKind.Bytes or PyKind.ByteArray:
        throw this.Refuse(callee, PythonFrontend.UnsupportedStringDescriptor, $"string operation '{name}' is not supported by the Python frontend");
      default:
        throw this.Refuse(callee, PythonFrontend.UnsupportedSequenceDescriptor, $"sequence operation '{name}' of a value of the type {receiver.Type} is not supported by the Python frontend");
    }
  }

  /// <summary>The built-ins: conversions, numbers, sequences, characters; <c>isinstance</c> against the classes of the module.</summary>
  private (IrExpr, PyType) Builtin(PyNode call, string name, PyType? expected) {
    if (name == "open")
      return this.Open(call);

    if (name == "print")
      return (this.Printed(call), PyType.None);

    if (name is "hasattr" or "getattr")
      return this.ModuleAttribute(call, name);

    if (this.SequenceBuiltin(call, name, expected) is { } sequence)
      return sequence;

    if (name == "str" && (call.Nodes("args").Count > 1 || call.Nodes("keywords").Count > 0))
      return this.StrOfBytes(call);

    var arguments = call.Nodes("args");
    var arity = name switch {
      "pow" or "divmod" or "isinstance" => (2, 2),
      "next" => (1, 2),
      "int" or "float" or "bool" or "str" => (0, 1),
      "bytes" or "bytearray" => (0, 2),
      "range" => (1, 3),
      "format" => (1, 2),
      "enumerate" or "zip" or "map" or "filter" => (1, 2),
      _ => (1, 1)
    };
    if (call.Nodes("keywords").Count > 0 || arguments.Count < arity.Item1 || arguments.Count > arity.Item2)
      throw this.Unsupported(call, this.Quote(call));

    switch (name) {
      case "format":
        return this.FormatCall(call);
      case "bytes" or "bytearray":
        return this.MakeBytes(call, name == "bytes");
      case "isinstance":
        return this.IsInstance(call);
      case "iter":
        return this.Iter(call);
      case "next":
        return this.Next(call);
      case "divmod" when arguments.Count == 2:
        return this.DivModValue(call);
      case "range":
        return this.RangeValue(call);
      case "enumerate" or "zip" or "map" or "filter":
        return this.Iterable(call);
      case "hash":
        return (this.Hash(call, this.Value(arguments[0])), PyType.Int);
      case "int" or "float" or "bool" or "str" when arguments.Count == 0:
        return name switch {
          "int" => (Big(0), PyType.Int),
          "float" => (Float(0), PyType.Float),
          "bool" => (Bool(false), PyType.Bool),
          _ => (new IrStrConst(""), PyType.Str)
        };
    }

    if (name is "repr" || (name is "str" && IsNone(arguments[0])))
      return this.Text(call, arguments[0], name == "repr");

    var argument = this.Value(arguments[0]);
    if (IsVariant(argument) && arguments.Count == 1 && this.VariantConversion(name, argument) is { } converted)
      return converted;

    switch (name) {
      case "len" when arguments.Count == 1:
        return this.Len(call, argument);
      case "ord" when arguments.Count == 1 && argument.Type.Kind == PyKind.Str:
        return (this.Effect(this.Helpers.Ord(argument.Value)), PyType.Int);
      case "chr" when arguments.Count == 1 && ExpressionTypes.Value(argument.Type) is { Kind: PyKind.Int or PyKind.Bool }:
        this.Notes.Characters = true;
        return (this.Effect(this.Helpers.Chr(this.Integer(this.Plain(argument, call)).Item1)), PyType.Str);
      case "str" when argument.Type.Kind == PyKind.Str:
        return argument;
      case "str" when Files.IsOsError(argument.Type):
        return (this.Effect(this.Helpers.OsErrorText(argument.Value, false)), PyType.Str);
      case "str" when argument.Type is { Kind: PyKind.Object, Class.IsException: true }:
        // The str of an exception made with one argument is its message.
        return (new IrFieldLoad(argument.Value, IrExceptionClass.Message), PyType.Str);
      case "str" when argument.Type is { Kind: PyKind.Optional, Element: { Kind: PyKind.Object, Class.IsException: true } }:
        return (this.Effect(this.Helpers.OptionalExceptionText(argument.Value)), PyType.Str);
      case "str" when argument.Type is { Kind: PyKind.Optional, Element.Kind: PyKind.Int or PyKind.Float or PyKind.Bool or PyKind.Str }:
        return (this.OptionalText(arguments[0], argument), PyType.Str);
      case "str":
        return (this.Text(call, argument, false), PyType.Str);
      case "bool":
        return (this.Truth(argument), PyType.Bool);
      case "pow" when arguments.Count == 2:
        return this.Operate(call, "Pow", argument, this.Value(arguments[1]));
    }

    if (!ExpressionTypes.Value(argument.Type).IsNumber || arguments.Count != 1 || name is not ("int" or "float" or "abs" or "round"))
      throw this.Unsupported(call, $"{name}() of a value of the type {argument.Type}");

    argument = this.Plain(argument, call);
    switch (name) {
      case "float":
        return (Floating(argument), PyType.Float);
    }

    if (argument.Type.Kind != PyKind.Float) {
      var integer = this.Integer(argument).Item1;
      return (name == "abs" ? this.Effect(this.Helpers.AbsInt(integer)) : integer, PyType.Int);
    }

    return name switch {
      "abs" => (Intrinsic(IrIntrinsicOp.Abs, IrType.F64, argument.Value), PyType.Float),
      // round() rounds half to even, int() toward zero; both raise as int() does.
      "round" => (this.Effect(this.Helpers.IntOfFloat(Intrinsic(IrIntrinsicOp.RoundEven, IrType.F64, argument.Value))), PyType.Int),
      _ => (this.Effect(this.Helpers.IntOfFloat(argument.Value)), PyType.Int)
    };
  }

  /// <summary><c>divmod(a, b)</c> as a value: the tuple of the quotient and the remainder, both of the same operands.</summary>
  private (IrExpr, PyType) DivModValue(PyNode call) {
    var arguments = call.Nodes("args");
    var before = this._effects;
    var a = this.Kept(arguments[0], this.Value(arguments[0]), before);
    var b = this.Kept(arguments[1], this.Value(arguments[1]), before);
    var quotient = this.Operate(call, "FloorDiv", a, b);
    var remainder = this.Operate(call, "Mod", a, b);
    var type = PyType.Tuple([quotient.Type, remainder.Type]);
    return (MakeStruct(PyTypes.Ir(type), [quotient.Value, remainder.Value]), type);
  }

  /// <summary>
  /// <c>isinstance(x, C)</c>: for an object a test of its class, an exception's included; for any other
  /// value the answer its static type gives - a <c>bool</c> is an <c>int</c> too.
  /// </summary>
  private (IrExpr, PyType) IsInstance(PyNode call) {
    var arguments = call.Nodes("args");
    var value = this.Value(arguments[0]);
    var classes = arguments[1].Is("Tuple") ? arguments[1].Nodes("elts") : [arguments[1]];
    IrExpr? result = null;
    foreach (var named in classes) {
      IrExpr test;
      if (this.Scope.ClassNamed(named) is { } declared && value.Type.Kind == PyKind.Object) {
        if (declared.Ir is null)
          ClassDeclarations.Exception(declared, this._context);

        // LookupError is also IndexError and KeyError, which do not derive from the class declared for it;
        // in an import that decodes, ValueError is also the IR's error of invalid data, UnicodeDecodeError (#1854).
        test = value.Type.Class!.DerivesFrom(declared) ? Not(new IrIsNull(value.Value))
          : this.Handled(declared).Select(handled => Selecting(value.Value, handled.Class, handled.Selects)).Aggregate((any, next) => Binary(IrBinaryOp.LogicalOr, any, next));
      } else if (value.Type.Kind == PyKind.Variant && named.Is("Name") && VariantKinds(named.Text("id")!) is { } kinds) {
        // A variant holds a value of its own type (ADR 0300): the kind of that value answers (#2128).
        if (value.Value is not IrLocalRef)
          throw this.Unsupported(call, $"isinstance of {this.Quote(arguments[0])}, which has to be evaluated");

        test = kinds.Select(kind => Binary(IrBinaryOp.Equal, this.Helper(PyHelpers.Kind, IrType.I32, value.Value), Int32(kind))).Aggregate((any, next) => Binary(IrBinaryOp.LogicalOr, any, next));
      } else if (!named.Is("Name")) {
        throw this.Unsupported(call, $"isinstance against {this.Quote(named)}");
      } else {
        var holds = named.Text("id") switch {
          "int" => value.Type.Kind is PyKind.Int or PyKind.Bool || (value.Type.Kind == PyKind.Enum && value.Type.Class!.Kind == ClassKind.IntEnum),
          "float" => value.Type.Kind == PyKind.Float,
          "bool" => value.Type.Kind == PyKind.Bool,
          "str" => value.Type.Kind == PyKind.Str,
          "bytes" => value.Type.Kind == PyKind.Bytes,
          "bytearray" => value.Type.Kind == PyKind.ByteArray,
          "list" => value.Type.Kind == PyKind.List,
          "tuple" => value.Type.Kind == PyKind.Tuple,
          "set" => value.Type is { Kind: PyKind.Set, IsFrozen: false },
          "frozenset" => value.Type is { Kind: PyKind.Set, IsFrozen: true },
          _ => throw this.Unsupported(call, $"isinstance of a value of the type {value.Type} against {this.Quote(named)}")
        };
        if (value.Value is not (IrLocalRef or IrConst or IrStrConst))
          throw this.Unsupported(call, $"isinstance of {this.Quote(arguments[0])}, which has to be evaluated");

        test = Bool(holds);
      }

      result = result is null ? test : Binary(IrBinaryOp.LogicalOr, result, test);
    }

    return (result!, PyType.Bool);
  }

  /// <summary>The kinds of the semantics table a variant holds where <c>isinstance</c> against a built-in type is true: a <c>bool</c> is an <c>int</c> too.</summary>
  private static int[]? VariantKinds(string type) => type switch {
    "int" => [PyHelpers.KindBool, PyHelpers.KindInt],
    "bool" => [PyHelpers.KindBool],
    "float" => [PyHelpers.KindFloat],
    "str" => [PyHelpers.KindStr],
    "list" => [PyHelpers.KindList],
    "tuple" => [PyHelpers.KindTuple],
    _ => null
  };

  /// <summary>
  /// The functions of the standard library's call map: <c>math.sqrt</c> and its kin, with the results
  /// and the exceptions CPython gives them; <c>struct.pack</c> and its kin.
  /// </summary>
  private (IrExpr, PyType) Library(PyNode call, string module, string name) {
    if (module == "struct")
      return this.Struct(call, name);

    if (module is "os" or "os.path" or "os.environ")
      return this.Os(call, module, name);

    if (module is "sys" or "sys.stdout" or "sys.stderr")
      return this.Sys(call, module, name);

    if (module == "time")
      return this.Time(call, name);

    if (module != "math" || call.Nodes("keywords").Count > 0)
      throw this.Refuse(call, PythonFrontend.UnresolvedDescriptor, $"'{module}.{name}' is neither part of this import nor in the Python call map");

    var arguments = call.Nodes("args").Select(argument => this.Plain(this.Value(argument), argument)).ToList();
    if (arguments.Any(argument => !argument.Type.IsNumber) || arguments.Count != (name is "copysign" or "gcd" ? 2 : 1))
      throw this.Unsupported(call, $"math.{name} of these arguments, which raises TypeError,");

    switch (name) {
      case "sqrt":
        return (this.Effect(this.Helpers.Sqrt(Floating(arguments[0]))), PyType.Float);
      case "fabs":
        return (Intrinsic(IrIntrinsicOp.Abs, IrType.F64, Floating(arguments[0])), PyType.Float);
      case "copysign":
        return (Intrinsic(IrIntrinsicOp.CopySign, IrType.F64, Floating(arguments[0]), Floating(arguments[1])), PyType.Float);
      case "isnan":
        return (Intrinsic(IrIntrinsicOp.IsNaN, IrType.Bool, Floating(arguments[0])), PyType.Bool);
      case "isinf":
        return (Intrinsic(IrIntrinsicOp.IsInfinity, IrType.Bool, Floating(arguments[0])), PyType.Bool);
      case "isfinite":
        return (Intrinsic(IrIntrinsicOp.IsFinite, IrType.Bool, Floating(arguments[0])), PyType.Bool);
    }

    if (name is "isqrt" or "gcd") {
      if (arguments.Any(argument => argument.Type.Kind == PyKind.Float))
        throw this.Unsupported(call, $"math.{name} of a float, which raises TypeError,");

      return name == "isqrt"
        ? (this.Effect(this.Helpers.ISqrt(this.Integer(arguments[0]).Item1)), PyType.Int)
        : (this.Effect(this.Helpers.Gcd(this.Integer(arguments[0]).Item1, this.Integer(arguments[1]).Item1)), PyType.Int);
    }

    // floor, ceil, trunc: an int as it is; a float rounded, then converted as int() converts it.
    if (arguments[0].Type.Kind != PyKind.Float)
      return (this.Integer(arguments[0]).Item1, PyType.Int);

    var rounding = name switch { "floor" => IrIntrinsicOp.Floor, "ceil" => IrIntrinsicOp.Ceiling, _ => IrIntrinsicOp.Truncate };
    return (this.Effect(this.Helpers.IntOfFloat(Intrinsic(rounding, IrType.F64, arguments[0].Value))), PyType.Int);
  }

}
