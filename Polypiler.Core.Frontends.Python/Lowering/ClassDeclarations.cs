using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// The IR declarations of the classes of the import: an enum of <c>i64</c> members; a sealed class of
/// the attributes of a plain class, a dataclass or a named tuple, with its methods and its constructor
/// - the class's own <c>__init__</c>, or one made from a dataclass's fields - and the <c>__eq__</c> a
/// dataclass compares its fields with; a class of exceptions derived from the class of its base, whose
/// constructor takes the message.
/// </summary>
internal static class ClassDeclarations {

  /// <summary>Declares the enums of a module: their members are known from the source alone.</summary>
  public static void Enums(ModuleModel module, LoweringContext context) {
    foreach (var type in module.Classes.Values.Where(type => type.IsEnum)) {
      type.EnumType = new IrEnumType(type.Name, IrType.I64, [.. type.Members.Select(member => new IrEnumMember(member.Name, member.Value))]) { IsPublic = true };
      context.Types.Add(type.EnumType);
    }
  }

  /// <summary>Gives the methods and the parameters of the constructor of every record class: what calls bind to, known before the types are.</summary>
  public static void Signatures(ModuleModel module) {
    foreach (var type in module.Classes.Values.Where(type => type.IsRecord)) {
      var prefix = module.IsMain ? "" : module.Name.Replace('.', '_') + "_";
      foreach (var method in type.Methods.Values)
        method.IrName = $"{prefix}{type.Name}.{method.Name}";

      if (type.Method("__init__") is { } init) {
        type.InitParameters.AddRange(init.Arguments);
      } else if (type.Kind is ClassKind.Dataclass or ClassKind.NamedTuple) {
        foreach (var field in type.Fields)
          type.InitParameters.Add(new Variable(field.Name, field.Node) { Default = field.Default });
      }
    }
  }

  /// <summary>
  /// Declares the record classes and the exception classes of a module once their attributes are
  /// typed; a field of a type an IR class cannot hold adds a diagnostic.
  /// </summary>
  public static void Records(ModuleModel module, LoweringContext context, List<Diagnostic> diagnostics) {
    // Every class is made before any field is: a field may hold an object of the class itself or of one declared later.
    foreach (var type in module.Classes.Values.Where(type => type.IsRecord))
      type.Ir = new IrClassType(type.Name) { IsSealed = type.Subclasses.Count == 0 };

    // A plain class derives from its base (#1933), declared before it.
    foreach (var type in module.Classes.Values.Where(type => type.IsRecord))
      type.Ir!.Inherit(type.Base?.Ir, []);

    foreach (var type in module.Classes.Values) {
      if (type.IsException) {
        var base_ = type.Base!.Kind == ClassKind.BuiltinException ? Exception(type.Base, context).Type : type.Base.Ir!;
        var declared = Declare(type.Name, null, base_, context);
        type.Ir = declared.Type;
        type.Constructor = declared.Constructor;
        continue;
      }

      if (!type.IsRecord)
        continue;

      var made = type.Ir!;
      var fields = new List<IrField>();
      foreach (var field in type.Fields) {
        var fieldType = PyTypes.Held(field.Type);
        if (!Holds(field.Type)) {
          diagnostics.Add(module.File.At(field.Node, PythonFrontend.UnsupportedClassDescriptor,
            $"'the attribute {field.Name} of {type.Name} of the type {field.Type}' is outside the first Python subset (dataclasses, simple final classes, enums): an attribute holds a number, a truth value, a str, bytes, a list, a tuple of numbers, an enum member or an object"));
          continue;
        }

        field.Ir = new IrField(field.Name, fieldType, type.IsFrozen);
        fields.Add(field.Ir);
      }

      made.Define(fields);
      context.Types.Add(made);
    }
  }

  /// <summary>Whether an attribute of a class can hold values of a type: what a field of an IR class can be.</summary>
  public static bool Holds(PyType type) => type.IsNumber || type.IsBytes || type.Kind is PyKind.Object or PyKind.Enum or PyKind.Str or PyKind.List or PyKind.Variant || (type.Kind == PyKind.Optional && type.Element!.Kind == PyKind.Object)
    || (type.Kind == PyKind.Tuple && type.Items.All(item => item.IsNumber || item.IsBytes || item.Kind is PyKind.Enum or PyKind.Tuple));

  /// <summary>
  /// Gives every record class its members: the IR methods of its methods, its constructor and the
  /// <c>__eq__</c> a dataclass compares its fields with; the functions made for them are the module's.
  /// </summary>
  public static void Members(ModuleModel module, LoweringContext context, FunctionLowering equality) {
    foreach (var type in module.Classes.Values.Where(type => type.IsRecord && type.Ir is not null)) {
      var methods = new List<IrMethod>();
      var prefix = module.IsMain ? "" : module.Name.Replace('.', '_') + "_";
      foreach (var method in type.Methods.Values.Where(method => method.Name != "__init__")) {
        var made = method.IsStatic ? new IrMethod(method.Name, method.IrName, true) { Dispatch = IrDispatch.Static }
          : Dispatched(type, method.Name, method.IrName, type.Base?.Method(method.Name) is { } overridden ? overridden.Owner!.IrMethods[method.Name] : null);
        type.IrMethods[method.Name] = made;
        methods.Add(made);
      }

      // The methods of the bases are reached through the class as well, by their Python names.
      foreach (var (inherited, method) in type.Base?.IrMethods ?? [])
        type.IrMethods.TryAdd(inherited, method);

      foreach (var attribute in type.ClassAttributes) {
        var name = $"{prefix}{type.Name}.{attribute.Name}";
        var self = new IrLocal("self", type.Reference);
        context.Made.Add(new IrFunction(name, false, PyTypes.Ir(attribute.Type), [self], [], Block(Return(equality.ClassAttributeValue(attribute)))));
        attribute.Ir = Dispatched(type, attribute.Name, name, type.Base?.ClassAttribute(attribute.Name)?.Ir);
        methods.Add(attribute.Ir);
      }

      if (type.InHierarchy) {
        Hierarchy(type, prefix, context);
        type.Ir!.DefineMembers([type.Constructor!], methods, [], []);
        continue;
      }

      var constructorName = $"{prefix}{type.Name}.__init__";
      type.Constructor = new IrConstructor(constructorName);
      if (type.Method("__init__") is { } init) {
        init.IrName = constructorName;
      } else {
        var self = new IrLocal("self", type.Reference);
        var parameters = type.InitParameters.Select(parameter => new IrLocal(parameter.Name, PyTypes.Ir(parameter.Type))).ToList();
        var stores = type.Fields.Zip(parameters).Where(pair => pair.First.Ir is not null)
          .Select(pair => (IrStmt)new IrFieldStore(Ref(self), pair.First.Ir!, Fit(Ref(pair.Second), pair.First.Ir!.Type))).ToList();
        context.Made.Add(new IrFunction(constructorName, false, IrType.Void, [self, .. parameters], [], Block(stores)));
      }

      if (type.ComparesFields && type.Method("__eq__") is null) {
        var name = $"{prefix}{type.Name}.__eq__";
        var (self, other) = (new IrLocal("self", type.Reference), new IrLocal("other", type.Reference));
        var compared = type.Fields.Where(field => field.Ir is not null)
          .Select(field => equality.FieldEquality(new IrFieldLoad(Ref(self), field.Ir!), new IrFieldLoad(Ref(other), field.Ir!), field.Type))
          .Aggregate((IrExpr)Bool(true), (all, next) => Binary(IrBinaryOp.LogicalAnd, all, next));
        // A dataclass compares itself with another object of its class only; the import gives == two objects of one class.
        context.Made.Add(new IrFunction(name, false, IrType.Bool, [self, other], [], Block(Return(Binary(IrBinaryOp.LogicalOr, new IrReferenceEquals(Ref(self), Ref(other)), compared)))));
        var made = new IrMethod("__eq__", name, false) { Dispatch = IrDispatch.Instance };
        type.IrMethods["__eq__"] = made;
        methods.Add(made);
      }

      type.Ir!.DefineMembers([type.Constructor], methods, [], []);
    }
  }

  /// <summary>
  /// A method of a class in a hierarchy, or the reader of a class attribute (#1933): an override of the
  /// one of a base it redefines, virtual where a subclass redefines it, otherwise a method of its class.
  /// </summary>
  private static IrMethod Dispatched(ClassModel type, string name, string function, IrMethod? overridden)
    => overridden is not null ? new IrMethod(name, function, false) { Dispatch = IrDispatch.Override, Overrides = overridden }
      : new IrMethod(name, function, false) { Dispatch = type.RedefinedBelow(name) ? IrDispatch.Virtual : IrDispatch.Instance };

  /// <summary>
  /// The construction of an object of a class in a hierarchy (#1933): a constructor that sets nothing
  /// and runs none of its bases', and a factory that constructs the object and calls the <c>__init__</c>
  /// its class has, its own or the nearest base's, on it. Python makes the object first and then calls
  /// <c>__init__</c> on it, so a method it calls is the override of the object's class.
  /// </summary>
  private static void Hierarchy(ClassModel type, string prefix, LoweringContext context) {
    // The __init__ of a class in a hierarchy is a function of the module that takes the object first:
    // each class has its own, of its own signature, which no dispatch selects and no subclass hides.
    if (type.Methods.GetValueOrDefault("__init__") is { } own)
      own.IrName = $"PyInit_{prefix}{type.Name}";

    type.Constructor = new IrConstructor($"{prefix}{type.Name}.__new__") { SkipsBase = type.Base is not null };
    context.Made.Add(new IrFunction(type.Constructor.Function, false, IrType.Void, [new IrLocal("self", type.Reference)], [], Block()));
    type.Factory = $"PyNew_{prefix}{type.Name}";
    var made = new IrLocal("made", type.Reference);
    var parameters = type.InitParameters.Select(parameter => new IrLocal(parameter.Name, PyTypes.Ir(parameter.Type))).ToList();
    var body = new List<IrStmt> { new IrDeclare(made, new IrNew(type.Reference, type.Constructor, [])) };
    if (type.Method("__init__") is { } init)
      body.Add(new IrExprStmt(new IrCall(init.IrName, IrType.Void, [Ref(made), .. parameters.Select(Ref)])));

    body.Add(Return(Ref(made)));
    context.Made.Add(new IrFunction(type.Factory, false, type.Reference, parameters, [made], Block(body)));
  }

  /// <summary>
  /// The class the module declares for a built-in exception the library has not - <c>LookupError</c>,
  /// <c>NotImplementedError</c>, <c>UnicodeEncodeError</c>, <c>struct.error</c> - derived from the class
  /// of the built-in Python derives it from; declared on first use.
  /// </summary>
  public static DeclaredException Exception(ClassModel builtin, LoweringContext context) {
    if (builtin.Ir is { IsLibrary: true } library)
      return new DeclaredException(library, IrExceptionClass.Constructor(library, 1));

    if (context.Exceptions.TryGetValue(builtin.Name, out var known))
      return known;

    if (builtin.Name == PySystemExit.Name) {
      // SystemExit keeps the code it was raised with (#1740).
      var exit = PySystemExit.Class;
      context.Types.Add(exit.Type);
      context.Made.Add(exit.ConstructorFunction());
      builtin.Ir = exit.Type;
      builtin.Constructor = exit.Constructor;
      return context.Exceptions[builtin.Name] = new DeclaredException(exit.Type, exit.Constructor);
    }

    var base_ = Exception(builtin.Base!, context).Type;
    // struct.error is no name a class of every target can have: C# warns of a name of lower-case letters only.
    // The class records the built-in it stands for, which the Python backend writes in its place (#2016).
    // UnicodeEncodeError is no such built-in: Python's takes five arguments, not a message.
    var declared = builtin.Name switch {
      "error" => Declare("StructError", "struct.error", base_, context),
      "UnicodeEncodeError" => Declare(builtin.Name, null, base_, context),
      _ => Declare(builtin.Name, builtin.Name, base_, context)
    };
    builtin.Ir = declared.Type;
    builtin.Constructor = declared.Constructor;
    context.Exceptions[builtin.Name] = declared;
    return declared;
  }

  /// <summary>Declares an exception class derived from another, with the constructor that passes its message on; <paramref name="python"/> names the built-in it stands for.</summary>
  private static DeclaredException Declare(string name, string? python, IrClassType base_, LoweringContext context) {
    var type = new IrClassType(name) { Builtin = python };
    type.Inherit(base_, []);
    type.Define([]);
    var constructor = new IrConstructor($"{name}.__init__");
    var (self, message) = (new IrLocal("self", IrType.Object(type)), new IrLocal("message", IrType.String));
    var chained = base_.IsLibrary ? IrExceptionClass.Constructor(base_, 1).Function : base_.Constructors[0].Function;
    context.Made.Add(new IrFunction(constructor.Function, false, IrType.Void, [self, message], [], Block(new IrExprStmt(new IrCall(chained, IrType.Void, [Ref(self), Ref(message)])))));
    type.DefineMembers([constructor], [], [], []);
    context.Types.Add(type);
    return new DeclaredException(type, constructor);
  }

}
