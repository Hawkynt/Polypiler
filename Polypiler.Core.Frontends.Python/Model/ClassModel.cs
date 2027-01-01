using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python.Model;

/// <summary>What kind of class a <c>class</c> statement declares.</summary>
internal enum ClassKind {

  /// <summary>A class without bases whose <c>__init__</c> assigns the attributes of its objects.</summary>
  Plain,

  /// <summary>A <c>@dataclass</c>: its fields are its annotated names, its <c>__init__</c> and <c>__eq__</c> are made.</summary>
  Dataclass,

  /// <summary>A <c>typing.NamedTuple</c>: an immutable record of annotated fields.</summary>
  NamedTuple,

  /// <summary>An <c>enum.Enum</c> of members with integer values; a member equals only itself.</summary>
  Enum,

  /// <summary>An <c>enum.IntEnum</c>: a member is also the integer it stands for.</summary>
  IntEnum,

  /// <summary>An exception class of the module: a body of <c>pass</c> or a docstring, derived from a built-in exception.</summary>
  Exception,

  /// <summary>A built-in exception of Python: an exception class of the IR's library, or one the import declares beside them.</summary>
  BuiltinException

}

/// <summary>An attribute of the objects of a class: a dataclass field, or a name <c>__init__</c> assigns to <c>self</c>.</summary>
/// <param name="Name">The name.</param>
/// <param name="Node">Where it is declared: the annotation of a dataclass field, or the first assignment in <c>__init__</c>.</param>
internal sealed record FieldModel(string Name, PyNode Node) {

  /// <summary>The type: of the annotation of a dataclass field, of the values assigned to it otherwise.</summary>
  public PyType Type { get; set; } = PyType.Unknown;

  /// <summary>The default value of a dataclass field, or <see langword="null"/>.</summary>
  public PyNode? Default { get; init; }

  /// <summary>The field of the IR class, once the types are known.</summary>
  public IrField? Ir { get; set; }

}

/// <summary>
/// A class attribute of a plain class (#1933): a name the class body binds to a constant, read through
/// the class or through an object of it, where the class of the object may shadow it.
/// </summary>
/// <param name="Name">The name.</param>
/// <param name="Value">The constant the body assigns.</param>
/// <param name="Node">The assignment.</param>
internal sealed record ClassAttributeModel(string Name, PyNode Value, PyNode Node) {

  /// <summary>The type of the constant.</summary>
  public PyType Type { get; set; } = PyType.Unknown;

  /// <summary>The method of the IR class that reads it through an object.</summary>
  public IrMethod? Ir { get; set; }

}

/// <summary>A class of the module, or a built-in exception, with what the import knows of it.</summary>
internal sealed class ClassModel {

  /// <summary>Describes a class.</summary>
  /// <param name="name">The name.</param>
  /// <param name="kind">What kind of class it is.</param>
  /// <param name="node">The <c>ClassDef</c>; <see langword="null"/> for a built-in exception.</param>
  public ClassModel(string name, ClassKind kind, PyNode? node) {
    this.Name = name;
    this.Kind = kind;
    this.Node = node;
  }

  /// <summary>The name.</summary>
  public string Name { get; }

  /// <summary>What kind of class it is.</summary>
  public ClassKind Kind { get; }

  /// <summary>The <c>ClassDef</c>; <see langword="null"/> for a built-in exception.</summary>
  public PyNode? Node { get; }

  /// <summary>Whether the attributes of an object cannot be assigned after <c>__init__</c>: a frozen dataclass or a named tuple.</summary>
  public bool IsFrozen { get; init; }

  /// <summary>Whether <c>==</c> compares the fields: a dataclass with <c>eq=True</c> or a named tuple.</summary>
  public bool ComparesFields { get; init; }

  /// <summary>The attributes of the objects the class adds to those of its base, in declaration order.</summary>
  public List<FieldModel> Fields { get; } = [];

  /// <summary>The class attributes the class body binds, in declaration order (#1933).</summary>
  public List<ClassAttributeModel> ClassAttributes { get; } = [];

  /// <summary>The plain classes of the module whose base the class is (#1933).</summary>
  public List<ClassModel> Subclasses { get; } = [];

  /// <summary>The parameters a construction binds its arguments to: of <c>__init__</c> without its receiver, or the fields of a dataclass with their defaults.</summary>
  public List<Variable> InitParameters { get; } = [];

  /// <summary>The methods the class itself defines, by name: <c>__init__</c> and the special methods among them.</summary>
  public Dictionary<string, FunctionModel> Methods { get; } = [];

  /// <summary>The members of an enum, with their values, in definition order.</summary>
  public List<(string Name, long Value, PyNode Node)> Members { get; } = [];

  /// <summary>The class it derives from: of exceptions the exception class of the module or the built-in exception, of a plain class a plain class of the module (#1933).</summary>
  public ClassModel? Base { get; init; }

  /// <summary>The IR class of objects and exceptions; <see langword="null"/> for an enum.</summary>
  public IrClassType? Ir { get; set; }

  /// <summary>The IR enum of an enum; otherwise <see langword="null"/>.</summary>
  public IrEnumType? EnumType { get; set; }

  /// <summary>The constructor of the IR class, which <c>__init__</c> is; of a class in a hierarchy one that sets nothing (#1933).</summary>
  public IrConstructor? Constructor { get; set; }

  /// <summary>
  /// Of a class in a hierarchy (#1933), the function that makes an object: the object constructed, then
  /// the <c>__init__</c> of its class called on it as a method, so that a call in it reaches the overrides.
  /// </summary>
  public string? Factory { get; set; }

  /// <summary>The methods of the IR class, by their Python names.</summary>
  public Dictionary<string, IrMethod> IrMethods { get; } = [];

  /// <summary>The type of a reference to an object of the class.</summary>
  public IrType Reference => IrType.Object(this.Ir!);

  /// <summary>Whether the class is an enum.</summary>
  public bool IsEnum => this.Kind is ClassKind.Enum or ClassKind.IntEnum;

  /// <summary>Whether objects of the class are exceptions.</summary>
  public bool IsException => this.Kind is ClassKind.Exception or ClassKind.BuiltinException;

  /// <summary>Whether objects of the class are records: a plain class, a dataclass or a named tuple.</summary>
  public bool IsRecord => this.Kind is ClassKind.Plain or ClassKind.Dataclass or ClassKind.NamedTuple;

  /// <summary>The field a constant index of a named tuple reads, counted from the end where it is negative (#2099); <see langword="null"/> outside the fields or for any other class.</summary>
  public FieldModel? Item(System.Numerics.BigInteger? index)
    => this.Kind == ClassKind.NamedTuple && index is { } at && at >= -this.Fields.Count && at < this.Fields.Count ? this.Fields[(int)(at < 0 ? at + this.Fields.Count : at)] : null;

  /// <summary>The types of the fields of a named tuple, in words, for a refusal of what needs them to be one: <c>of the fields of P, of the types int and str</c>.</summary>
  public string FieldTypes {
    get {
      var types = this.Fields.Select(member => member.Type.ToString()).Distinct().ToList();
      return $"of the fields of {this.Name}, of the types {(types.Count > 1 ? string.Join(", ", types.SkipLast(1)) + " and " + types[^1] : string.Join("", types))}";
    }
  }

  /// <summary>Whether the class is a plain class with a base or with subclasses: its methods are dispatched by the class of the object (#1933).</summary>
  public bool InHierarchy => this.Kind == ClassKind.Plain && (this.Base is not null || this.Subclasses.Count > 0);

  /// <summary>The class and its bases, the class first.</summary>
  public IEnumerable<ClassModel> Lineage {
    get {
      for (var current = this; current is not null; current = current.Base)
        yield return current;
    }
  }

  /// <summary>An attribute of the objects by its name, of the class or of a base, or <see langword="null"/>.</summary>
  public FieldModel? Field(string name) => this.Lineage.SelectMany(type => type.Fields).FirstOrDefault(field => field.Name == name);

  /// <summary>A method by its name, the class's own or the nearest base's, or <see langword="null"/>.</summary>
  public FunctionModel? Method(string name) => this.Lineage.Select(type => type.Methods.GetValueOrDefault(name)).FirstOrDefault(method => method is not null);

  /// <summary>A class attribute by its name, the class's own or the nearest base's, or <see langword="null"/>.</summary>
  public ClassAttributeModel? ClassAttribute(string name) => this.Lineage.SelectMany(type => type.ClassAttributes).FirstOrDefault(attribute => attribute.Name == name);

  /// <summary>Whether a subclass, at any depth, defines a method or binds a class attribute of the name: then reading it through an object dispatches.</summary>
  public bool RedefinedBelow(string name)
    => this.Subclasses.Any(below => below.Methods.ContainsKey(name) || below.ClassAttributes.Any(attribute => attribute.Name == name) || below.RedefinedBelow(name));

  /// <summary>Whether the class is the class or derives from it.</summary>
  public bool DerivesFrom(ClassModel other) {
    for (var current = this; current is not null; current = current.Base)
      if (ReferenceEquals(current, other))
        return true;

    return false;
  }

  /// <inheritdoc/>
  public override string ToString() => this.Name;

}

/// <summary>
/// The types of the tuples of an import: one per sequence of item types, made the first time a tuple
/// of those types is lowered and declared by the module. A tuple of numbers, bytes, enum members and
/// tuples of them is a struct of the IR; a tuple that holds anything else (#2107) - a str, an object, a
/// list, a dict, a set, an optional value or a variant - is a class of read-only fields with a
/// constructor that sets them, as a struct of the IR holds no reference. A tuple never changes, so a
/// reference to it is a value as good as a copy; equality and order compare its items. An import runs
/// on one thread; the registry of the import running is <see cref="Current"/>.
/// </summary>
internal sealed class Tuples {

  [System.ThreadStatic]
  private static Tuples? _current;

  private readonly List<(PyType Type, IrTypeDeclaration Declared, IrConstructor? Constructor)> _made = [];

  /// <summary>The registry of the import running on this thread.</summary>
  public static Tuples Current {
    get => _current ??= new();
    set => _current = value;
  }

  /// <summary>The types made so far, in the order they were made.</summary>
  public IReadOnlyList<IrTypeDeclaration> Structs => [.. this._made.Select(made => made.Declared)];

  /// <summary>The constructors of the tuples that are classes, which the module declares with them.</summary>
  public IReadOnlyList<IrFunction> Constructors
    => [.. this._made.Where(made => made.Constructor is not null).Select(made => Constructor((IrClassType)made.Declared, made.Constructor!))];

  private readonly List<(PyType Element, IrClassType Class)> _sequences = [];

  /// <summary>The classes of the sequence unions made so far (#2170), in the order they were made.</summary>
  public IReadOnlyList<IrClassType> Classes => [.. this._sequences.Select(made => made.Class)];

  /// <summary>
  /// The class of a sequence union of the import running (#2170): its kind and the list it holds,
  /// a class rather than a struct since a struct holds no list, set once by its one constructor.
  /// </summary>
  public static IrClassType Sequence(PyType element) => Current.SequenceClass(element);

  /// <summary>Whether a tuple of these items is a struct of the IR: every item a number, bytes, an enum member, a table or a tuple that is one too, or an optional number.</summary>
  public static bool IsStruct(PyType tuple) => tuple.Items.All(item => item.IsNumber || item.IsBytes || item.Kind is PyKind.Enum or PyKind.Table
    || item.Kind == PyKind.Tuple && IsStruct(item) || item.Kind == PyKind.Optional && item.Element!.IsNumber);

  /// <summary>The IR type of a tuple type of the import running: the struct, or a reference to the class.</summary>
  public static IrType Of(PyType tuple) => Current.Declared(tuple) switch {
    IrStructType made => IrType.Struct(made),
    var made => IrType.Object((IrClassType)made)
  };

  /// <summary>The constructor of a tuple that is a class.</summary>
  public static IrConstructor ConstructorOf(IrType type) => Current._made.First(made => ReferenceEquals(made.Declared, type.Declaration)).Constructor!;

  /// <summary>Whether an IR type is a tuple that is a class.</summary>
  public static bool IsClass(IrType type) => type.ClassType is { } declared && Current._made.Any(made => ReferenceEquals(made.Declared, declared));

  private IrClassType SequenceClass(PyType element) {
    foreach (var (type, made) in this._sequences)
      if (type == element)
        return made;

    var name = "Sequence" + (this._sequences.Count + 1);
    var declared = new IrClassType(name) { IsSealed = true };
    declared.Inherit(null, []);
    declared.Define([new IrField("Kind", IrType.I64, true), new IrField("Items", IrType.List(PyTypes.Ir(element)), true)]);
    declared.DefineMembers([new IrConstructor(name + "..ctor")], [], [], []);
    this._sequences.Add((element, declared));
    return declared;
  }

  private IrTypeDeclaration Declared(PyType tuple) {
    foreach (var (type, made, _) in this._made)
      if (type == tuple)
        return made;

    var name = "Tuple" + (this._made.Count + 1);
    var fields = tuple.Items.Select((item, index) => new IrField("Item" + index, PyTypes.Held(item), true)).ToList();
    if (IsStruct(tuple)) {
      var declared = new IrStructType(name, fields) { IsEquatable = true };
      this._made.Add((tuple, declared, null));
      return declared;
    }

    var holder = new IrClassType(name);
    holder.Inherit(null, []);
    holder.Define(fields);
    var constructor = new IrConstructor(name + ".__init__");
    holder.DefineMembers([constructor], [], [], []);
    this._made.Add((tuple, holder, constructor));
    return holder;
  }

  /// <summary>The constructor of a tuple that is a class: each field set from its parameter.</summary>
  private static IrFunction Constructor(IrClassType type, IrConstructor constructor) {
    var self = new IrLocal("self", IrType.Object(type));
    var items = type.Fields.Select(field => new IrLocal(field.Name.ToLowerInvariant(), field.Type)).ToList();
    return new IrFunction(constructor.Function, false, IrType.Void, [self, .. items], [],
      new IrBlock([.. type.Fields.Zip(items).Select(pair => (IrStmt)new IrFieldStore(new IrLocalRef(self), pair.First, new IrLocalRef(pair.Second)))]));
  }

}
