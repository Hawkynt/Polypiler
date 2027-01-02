using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  /// <summary>A variable in scope: its local, and whether it is a <c>var</c>.</summary>
  private sealed record Variable(IrLocal Local, bool Mutable) {

    /// <summary>Whether the name is not this variable's where the code being lowered stands, or <see langword="null"/> for a variable that is always seen.</summary>
    public Func<bool>? Hidden { get; init; }

  }

  /// <summary>
  /// The variable of a parameter of a constructor. One that is a property as well, <c>class C(val x: Int)</c>, is the property to a
  /// lambda with a receiver in an initializer: the receiver's member of the name comes before it (#4410); a plain one comes before the receiver.
  /// </summary>
  private Variable ConstructorVariable(IrLocal local, KClassParameter? parameter)
    => new(local, false) { Hidden = parameter?.Binding is null ? null : () => this._extending || this._builders.Count > 0 };

  /// <summary>A scope of names: a block, a function's parameters.</summary>
  private sealed class Names(Names? outer) {

    private readonly Dictionary<string, Variable> _variables = new(StringComparer.Ordinal);

    public Names? Outer { get; } = outer;

    public void Add(string name, Variable variable) => this._variables[name] = variable;

    public Variable? Find(string name) => this._variables.TryGetValue(name, out var variable) && variable.Hidden?.Invoke() != true ? variable : this.Outer?.Find(name);

    private readonly Dictionary<string, LocalFunction> _functions = new(StringComparer.Ordinal);

    public void AddFunction(string name, LocalFunction function) => this._functions[name] = function;

    public LocalFunction? FindFunction(string name) => this._functions.TryGetValue(name, out var function) ? function : this.Outer?.FindFunction(name);

  }

  /// <summary>
  /// A local function in scope: the function of the module it is, and for each value of the enclosing
  /// function it reads the name of its parameter and the name the caller passes it by.
  /// </summary>
  private sealed record LocalFunction(Signature Signature, IReadOnlyList<(string Parameter, string Argument)> Captures) {

    /// <summary>The local functions declared before it that it calls, which it passes the values they read.</summary>
    public IReadOnlyList<LocalFunction> Calls { get; init; } = [];

    /// <summary>The values of its function it assigns, itself or through a local function it calls, which it takes by reference (#2695).</summary>
    public IReadOnlySet<string> ByReference { get; init; } = new HashSet<string>(StringComparer.Ordinal);

  }

  /// <summary>A loop the statements are inside of: its Kotlin label, and the flags a labelled jump from an inner loop sets.</summary>
  private sealed class Loop(string? label) {

    public string? Label { get; } = label;

    /// <summary>Whether the loop is one of the library's, which a <c>break</c> or <c>continue</c> of the lambda inside it passes by.</summary>
    public bool Hidden { get; set; }

    /// <summary>The flag a <c>break@label</c> of an inner loop sets, once one does.</summary>
    public IrLocal? BreakFlag { get; set; }

    /// <summary>The flag a <c>continue@label</c> of an inner loop sets, once one does.</summary>
    public IrLocal? ContinueFlag { get; set; }

  }

  private Names _scope = new(null);
  private readonly List<IrLocal> _locals = [];
  private readonly HashSet<string> _localNames = new(StringComparer.Ordinal);
  private readonly List<IrLocal> _flags = [];
  private readonly List<Loop> _loops = [];

  /// <summary>Statements an expression needs before the statement it stands in: the temporaries of a value evaluated once.</summary>
  private readonly List<IrStmt> _pending = [];

  private Signature? _function;

  private Names Scope => this._scope;

  private void BeginFunction(Signature? function) {
    this._function = function;
    this._this = null;
    this._dispatch = null;
    this._receiverTakes.Clear();
    this._extending = false;
    this._extended = null;
    this._scope = new Names(null);
    this._locals.Clear();
    this._localNames.Clear();
    this._flags.Clear();
    this._loops.Clear();
    this._pending.Clear();
  }

  /// <summary>A local with a name no other local of the function has, so that a Kotlin variable that shadows another is a variable of its own.</summary>
  private IrLocal NewLocal(string wanted, IrType type, bool declare = true) {
    wanted = wanted.TrimStart(HiddenMark);
    var name = wanted;
    for (var suffix = 2; !this._localNames.Add(name); ++suffix)
      name = $"{wanted}_{suffix}";

    var local = new IrLocal(name, type);
    if (declare)
      this._locals.Add(local);

    return local;
  }

  /// <summary>Runs a step for what it finds out alone: every local, statement and helper it made is forgotten.</summary>
  private T Probe<T>(Func<T> step) {
    // The statements pending are kept as they were, not by their count: a step that sets them aside and is refused before it puts them back leaves fewer.
    var (locals, names, pending, helpers, flags, lowered) = (this._locals.Count, this._localNames.ToList(), this._pending.ToList(), this._helpers.Keys.ToList(), this._flags.Count, this._lowered.Count);
    // A jump to a loop further out makes the loop's flag, which goes with the locals of the probe (#4547).
    var jumps = this._loops.Select(loop => (Loop: loop, loop.BreakFlag, loop.ContinueFlag)).ToList();
    ++this._probing;
    try {
      return step();
    } finally {
      --this._probing;
      foreach (var (loop, broke, next) in jumps)
        (loop.BreakFlag, loop.ContinueFlag) = (broke, next);

      this._locals.RemoveRange(locals, this._locals.Count - locals);
      this._flags.RemoveRange(flags, this._flags.Count - flags);
      this._localNames.Clear();
      this._localNames.UnionWith(names);
      this._pending.Clear();
      this._pending.AddRange(pending);
      // A function the probe lowered - a local function of the lambda, cached and not lowered again - stays in the
      // module, and so do the helpers it may call (#3800).
      if (this._lowered.Count == lowered)
        foreach (var helper in this._helpers.Keys.Except(helpers).ToList())
          this._helpers.Remove(helper);
    }
  }

  /// <summary>How many probes are running: what one makes is forgotten when it ends.</summary>
  private int _probing;

  /// <summary>Runs a step inside a scope of its own.</summary>
  private T Scoped<T>(Func<T> step) {
    var outer = this._scope;
    var narrowings = this._narrowings.Count;
    this._scope = new Names(outer);
    try {
      return step();
    } finally {
      this._scope = outer;
      this._narrowings.RemoveRange(narrowings, this._narrowings.Count - narrowings);
    }
  }

  /// <summary>
  /// A value evaluated once: the expression itself where it is a variable or a constant, otherwise a
  /// temporary declared before the statement, which the value initialises.
  /// </summary>
  private IrExpr Once(IrExpr value, string name) {
    if (value is IrConst or IrLocalRef or IrConstRef or IrStrConst)
      return value;

    var temporary = this.NewLocal(name, value.Type);
    this._pending.Add(new IrDeclare(temporary, value));
    return new IrLocalRef(temporary);
  }

  /// <summary>The statements an expression of a statement needed, then the statement's own.</summary>
  private void Flush(List<IrStmt> into) {
    into.AddRange(this._pending);
    this._pending.Clear();
  }

  #region Types

  /// <summary>The IR type of a Kotlin type the subset has.</summary>
  private IrType TypeOf(KTypeRef type) {
    var outer = this.EnterSource(type);
    try {
      return this.TypeWritten(type);
    } finally {
      this._source = outer;
    }
  }

  /// <summary>The IR type of a type whose names are read in the current source.</summary>
  private IrType TypeWritten(KTypeRef type) {
    if (this._preset.TryGetValue(type, out var preset))
      return preset;

    if (type.Nullable)
      return Nullable(this.TypeOf(type with { Nullable = false }), type);

    if (type is { Arguments.Count: 0, IsFunction: false } && this._typeArguments.TryGetValue(type.Name, out var standing))
      return standing;

    if (type is { Arguments.Count: 0, IsFunction: false } && this.TypeArgumentOf(type.Name) is { } stated)
      return this.TypeOf(stated);

    if (this._classTemplates.TryGetValue(type.Name, out var template) && this.Imported?.Nested.ContainsKey(type.Name) != true)
      return type.Arguments.Count > 0 ? ReferenceOf(this.Instance(template, type))
        // The members a data class is given name it bare: inside an instantiation that is the instantiation.
        : this.OwnInstance(template) is { } own ? ReferenceOf(own)
        : throw Refuse(KotlinFrontend.Type, type, $"the generic class '{type.Name}' is named without its type arguments");

    if (type.IsFunction)
      return this.FunctionType(type);

    var name = type.Name.StartsWith("kotlin.", StringComparison.Ordinal) ? type.Name[7..] : type.Name;
    if (Scalar(name) is { } scalar)
      return scalar;

    if (name == "CharArray")
      return IrType.Array(IrType.U16);

    if (name == "BooleanArray")
      return IrType.Array(IrType.Bool);

    if (name.EndsWith("Array", StringComparison.Ordinal) && name != "Array" && Scalar(name[..^5]) is { } element)
      return element.IsInteger && !element.IsSigned
        ? throw Refuse(KotlinFrontend.Memory, type, $"the array '{name}' of unsigned elements needs an opt-in of Kotlin and is outside the imported subset")
        : IrType.Array(element);

    if (name == "Array" && type.Arguments is [{ } argument])
      return this.Arrayed(this.TypeOf(argument), type);

    if (this.TypeNamed(type.Name) is { } container) {
      if (type.Name == "Random" && ReferenceEquals(container.Outer, this._file))
        this.CheckRandomOfTheFile(type);

      if (container.Class is null)
        throw Refuse(KotlinFrontend.Type, type, $"the object '{type.Name}' is no type");

      if (type.Arguments.Count > 0)
        throw Refuse(KotlinFrontend.Type, type, $"the type arguments of '{type.Name}' are outside the imported subset");

      return container.Enum is { } enumeration ? IrType.Enum(enumeration) : ReferenceOf(container);
    }

    if (ProgressionElementNamed(type.Name) is { } progression && type.Arguments.Count == 0)
      return this.ProgressionType(type, progression);

    if (this.ComparatorTypeNamed(type) is { } comparator)
      return comparator;

    if (this.RegexTypeNamed(type, type) is { } regex)
      return regex;

    if (this.JavaIoTypeNamed(type) is { } io)
      return io;

    if (this.JavaXmlTypeNamed(type) is { } xml)
      return xml;

    if (this.JavaNioTypeNamed(type) is { } nio)
      return nio;

    if (this.JavaSecurityTypeNamed(type) is { } security)
      return security;

    if (this.JavaPropertiesTypeNamed(type) is { } properties)
      return properties;

    if (this.JavaRandomTypeNamed(type) is { } random)
      return random;

    if (this.CharsetTypeNamed(type) is { } charset)
      return charset;

    if (this.StringBuilderTypeNamed(type) is { } builder)
      return builder;

    if (this.LibraryType(type) is { } library)
      return library;

    throw Refuse(KotlinFrontend.Type, type, $"the type '{type.Name}' is outside the imported subset");
  }

  /// <summary>The class or object a name of a type stands for: the first part found from the container being lowered outwards, the rest nested in it.</summary>
  private Container? TypeNamed(string name) {
    var parts = name.Split('.');
    Container? found = null;
    foreach (var container in this.Containers) {
      if (NestedOf(container, parts[0]) is { } nested) {
        found = nested;
        break;
      }

      if (container.SimpleName == parts[0] && container.Outer is not null && !this.HiddenByImport(container)) {
        found = container;
        break;
      }
    }

    for (var index = 1; found is not null && index < parts.Length; ++index)
      found = found.Nested.GetValueOrDefault(parts[index]);

    return found;
  }

  /// <summary>
  /// The scope of the imports of a file: each type nested in a class or object of the files that an import names by its
  /// full name, <c>import pkg.Outer.Inner</c>, by its simple name (#4320). It lies between the classes around a body and
  /// the top level of the files, as Kotlin's explicit imports win over the declarations of the package. Any other import,
  /// one with an alias or a star among them, gives no type here.
  /// </summary>
  private Container ImportScope(KFile file) {
    var scope = new Container("", this._file);
    foreach (var import in file.Imports)
      if (import.Split('.') is { Length: > 1 } path && this.NestedAt(path) is { } type)
        scope.Nested[path[^1]] = type;

    return scope;
  }

  /// <summary>The names a source imports from its objects and companions, <c>import O.first</c>, with the object of each (#4519).</summary>
  private HashSet<(Container, string)> ImportedMembers(KFile file) {
    var members = new HashSet<(Container, string)>();
    foreach (var import in file.Imports)
      if (import.Split('.') is { Length: > 1 } path) {
        // The functions of a companion object are declared into its class.
        var owner = path.Length > 2 && path[^2] == "Companion" ? path[..^2] : path[..^1];
        if ((this.NestedAt(owner) ?? this.TopAt(owner)) is { } container)
          members.Add((container, path[^1]));
      }

    return members;
  }

  /// <summary>The class or object at the top of the files a full name stands for; <see langword="null"/> for any other.</summary>
  private Container? TopAt(string[] path)
    => this._file.Nested.TryGetValue(path[^1], out var found) && (this._packages.GetValueOrDefault(path[^1]) ?? "") == string.Join('.', path[..^1]) ? found : null;

  /// <summary>The nested type a full name stands for: a package, a class or object the files declare in it and the way down its nested types; <see langword="null"/> for any other.</summary>
  private Container? NestedAt(string[] path) {
    for (var start = 0; start < path.Length - 1; ++start) {
      if (!this._file.Nested.TryGetValue(path[start], out var found) || (this._packages.GetValueOrDefault(path[start]) ?? "") != string.Join('.', path[..start]))
        continue;

      // The types nested in a companion object are declared into its class.
      for (var index = start + 1; found is not null && index < path.Length; ++index)
        if (path[index] != "Companion" || found.Class is null || index == path.Length - 1)
          found = found.Nested.GetValueOrDefault(path[index]);

      return found;
    }

    return null;
  }

  /// <summary>The type of a name nested in a container or in a class it derives from, which its body sees before the imports; an interface hands none on.</summary>
  private static Container? NestedOf(Container container, string name) {
    for (var type = container; type is not null; type = type.Base)
      if (type.Nested.TryGetValue(name, out var nested))
        return nested;

    return null;
  }

  /// <summary>Whether a container is a declaration at the top of the files whose name an import of the source gives another type, inside its own body too (#4320).</summary>
  private bool HiddenByImport(Container container) => ReferenceEquals(container.Outer, this._file) && this.Imported?.Nested.ContainsKey(container.SimpleName) == true;

  /// <summary>The scope of the imports of the source being lowered, or <see langword="null"/> where its names are read without any.</summary>
  private Container? Imported => this._source >= 0 && this._source < this._importScopes.Count ? this._importScopes[this._source] : null;

  /// <summary>The IR type of a Kotlin scalar type, <c>Char</c> as the <c>u16</c> of its code unit and <c>String</c> as <c>str</c>.</summary>
  private static IrType? Scalar(string name) => name switch {
    "Byte" => IrType.I8,
    "Short" => IrType.I16,
    "Int" => IrType.I32,
    "Long" => IrType.I64,
    "UByte" => IrType.U8,
    "UShort" => IrType.U16,
    "UInt" => IrType.U32,
    "ULong" => IrType.U64,
    "Float" => IrType.F32,
    "Double" => IrType.F64,
    "Boolean" => IrType.Bool,
    "Char" => IrType.U16,
    "String" => IrType.String,
    "Unit" => IrType.Void,
    _ => null
  };

  /// <summary>
  /// The type Kotlin's arithmetic gives two operands: <c>Double</c> with a <c>Double</c>, else
  /// <c>Float</c> with a <c>Float</c>, else <c>Long</c> with a <c>Long</c>, else <c>Int</c> for the
  /// signed types; <c>ULong</c> with a <c>ULong</c>, else <c>UInt</c> for the unsigned types. A signed
  /// and an unsigned operand have no operator.
  /// </summary>
  private static IrType? Arithmetic(IrType left, IrType right) {
    if (!left.IsNumeric || !right.IsNumeric)
      return null;

    if (left.IsFloat || right.IsFloat)
      return left == IrType.F64 || right == IrType.F64 ? IrType.F64 : IrType.F32;

    if (left.IsSigned != right.IsSigned)
      return null;

    if (left.IsSigned)
      return left == IrType.I64 || right == IrType.I64 ? IrType.I64 : IrType.I32;

    return left == IrType.U64 || right == IrType.U64 ? IrType.U64 : IrType.U32;
  }

  #endregion

}
