using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>What a constraint of a type parameter demands of its type argument.</summary>
public enum IrGenericConstraintKind {

  /// <summary>A value type, C# <c>struct</c>.</summary>
  Struct,

  /// <summary>A reference type, C# <c>class</c>.</summary>
  Class,

  /// <summary>A value type without references, C# <c>unmanaged</c> (C# 7.3).</summary>
  Unmanaged,

  /// <summary>A type that is not nullable, C# <c>notnull</c> (C# 8).</summary>
  NotNull,

  /// <summary>An implementation of <c>IEquatable&lt;T&gt;</c> of the parameter itself.</summary>
  Equatable,

  /// <summary>An implementation of <c>IComparable&lt;T&gt;</c> of the parameter itself.</summary>
  Comparable,

  /// <summary>An implementation of an interface of the module, which <see cref="IrGenericConstraint.Interface"/> names.</summary>
  Interface,

  /// <summary>A public constructor without parameters, C# <c>new()</c>.</summary>
  New

}

/// <summary>A constraint of a type parameter, as the source states it; the backends write it back where they write the definition generic.</summary>
/// <param name="Parameter">The name of the type parameter.</param>
/// <param name="Kind">What it demands.</param>
public sealed record IrGenericConstraint(string Parameter, IrGenericConstraintKind Kind) {

  /// <summary>The interface of the module of an <see cref="IrGenericConstraintKind.Interface"/> constraint; otherwise <see langword="null"/>.</summary>
  public IrType? Interface { get; init; }

}

/// <summary>
/// Where a function or a class of the module comes from when it is one instantiation of a generic
/// definition of the source. The IR holds no type parameter: a generic method or class becomes one
/// function or class per list of type arguments the module uses (monomorphization), each typed with
/// those arguments and named <c>Name&lt;arguments&gt;</c> (<see cref="IrGenerics.Mangle"/>). The
/// origin is metadata for the backends, which may write a set of instantiations back as one generic
/// definition (C#) or as one function when their text is the same (JavaScript).
/// </summary>
/// <param name="Name">The name of the generic definition, without its type parameters.</param>
/// <param name="TypeParameters">The names of its type parameters, in order.</param>
/// <param name="TypeArguments">The type arguments of this instantiation, one per type parameter.</param>
/// <param name="Constraints">The constraints of the type parameters, in the order the source states them.</param>
public sealed record IrGenericOrigin(string Name, IReadOnlyList<string> TypeParameters, IReadOnlyList<IrType> TypeArguments, IReadOnlyList<IrGenericConstraint> Constraints) {

  /// <summary>
  /// The definition with its type parameters, when the frontend could state it: every instantiation
  /// whose body is <see cref="IrGenerics.Instantiate"/> of it with its own type arguments is that
  /// definition, so that a backend may write the definition instead of the instantiations.
  /// </summary>
  public IrGenericTemplate? Template { get; init; }

  /// <summary>
  /// The generic class an instantiation of a class is one of, with its type parameters, when the
  /// frontend could state it: the class instantiated with the instantiation's own type arguments
  /// (<see cref="IrGenerics.Instantiate(IrGenericClassTemplate, IReadOnlyList{IrType}, IrClassType, IrModule)"/>)
  /// is the instantiation, so that a backend may write the generic class instead of the
  /// instantiations. Every instantiation of one class shares it; the origin of a function has none.
  /// </summary>
  public IrGenericClassTemplate? ClassTemplate { get; init; }

  /// <summary>The definition as the source names it, with its type parameters: <c>IndexOf&lt;T&gt;</c>.</summary>
  public string Display => $"{this.Name}<{string.Join(", ", this.TypeParameters)}>";

}

/// <summary>
/// The body of a generic method with its type parameters standing as types of their own: each is an
/// interface without members (<see cref="Parameters"/>), which no module declares. It is never
/// verified, interpreted or emitted as it stands; <see cref="IrGenerics.Instantiate"/> turns it into
/// an instantiation, and a backend that writes a generic definition writes it.
/// <para>
/// In a template <c>default(T)</c> is <see cref="IrNull"/> of the parameter, <c>new T()</c> is
/// <see cref="IrNew"/> of it with <see cref="IrGenerics.Parameterless"/>, and a call of another
/// generic method with arguments that name the parameters is an <see cref="IrCall"/> of the name
/// <see cref="Calls"/> explains.
/// </para>
/// </summary>
/// <param name="Function">The body, named with the parameters: <c>IndexOf&lt;T&gt;</c>.</param>
/// <param name="Parameters">The types that stand for the type parameters, in order.</param>
public sealed record IrGenericTemplate(IrFunction Function, IReadOnlyList<IrType> Parameters) {

  /// <summary>Every name of a call of the template that names an instantiation in terms of the parameters, with what it instantiates.</summary>
  public IReadOnlyDictionary<string, IrGenericCall> Calls { get; init; } = new Dictionary<string, IrGenericCall>();

}

/// <summary>
/// A generic class with its type parameters standing as types of their own, as
/// <see cref="IrGenericTemplate"/> is for a method: a class of no module, named with the parameters
/// (<c>Ring&lt;T&gt;</c>), whose fields have the types of the parameters, and one template per
/// function of its constructors and methods, in the order <see cref="IrClassType.Functions"/> names
/// them, each with the same parameters. It is never verified, interpreted or emitted as it stands.
/// <para>
/// The template is made when the first instantiation names it and defined once its bodies are
/// known; one never defined (<see cref="IsDefined"/>) is none, as where a construct of the class has
/// no form in terms of its parameters.
/// </para>
/// </summary>
public sealed class IrGenericClassTemplate {

  /// <summary>The class with the parameters, or <see langword="null"/> before <see cref="Define"/>.</summary>
  public IrClassType? Class { get; private set; }

  /// <summary>The types that stand for the type parameters, in order; empty before <see cref="Define"/>.</summary>
  public IReadOnlyList<IrType> Parameters { get; private set; } = [];

  /// <summary>The template of every function of the class, in the order of its <see cref="IrClassType.Functions"/>; empty before <see cref="Define"/>.</summary>
  public IReadOnlyList<IrGenericTemplate> Members { get; private set; } = [];

  /// <summary>Whether <see cref="Define"/> has been called.</summary>
  public bool IsDefined => this.Class is not null;

  /// <summary>Gives the template its class, parameters and member templates, once.</summary>
  /// <param name="class">The class with the parameters, its members defined.</param>
  /// <param name="parameters">The types that stand for the type parameters.</param>
  /// <param name="members">One template per function of the class, in order.</param>
  /// <exception cref="InvalidOperationException">The template has been defined before.</exception>
  public void Define(IrClassType @class, IReadOnlyList<IrType> parameters, IReadOnlyList<IrGenericTemplate> members) {
    if (this.IsDefined)
      throw new InvalidOperationException($"The template '{this.Class!.Name}' is defined already.");

    this.Class = @class;
    this.Parameters = [.. parameters];
    this.Members = [.. members];
  }

}

/// <summary>A call of a template that instantiates a generic method with type arguments that name the parameters of the template.</summary>
/// <param name="Origin">The name of the generic method called.</param>
/// <param name="Arguments">Its type arguments, in terms of the template's parameters.</param>
public sealed record IrGenericCall(string Origin, IReadOnlyList<IrType> Arguments);

/// <summary>
/// The equality a generic definition uses - <c>IEquatable&lt;T&gt;.Equals</c>,
/// <c>EqualityComparer&lt;T&gt;.Default.Equals</c> - which is not the operator: integers and truth
/// values compare by value, a floating-point number as <c>Double.Equals</c> does, so that a NaN
/// equals a NaN and <c>-0.0</c> equals <c>0.0</c> (ECMA-262's SameValueZero), and references by
/// identity, a record by its fields as <see cref="IrStructEquals"/> says. Both operands are evaluated,
/// the left first; neither may trap on <c>null</c>.
/// </summary>
/// <param name="Left">The value evaluated first.</param>
/// <param name="Right">The value evaluated second, of the same type.</param>
public sealed record IrGenericEquals(IrExpr Left, IrExpr Right) : IrExpr(IrType.Bool);

/// <summary>
/// The order a generic definition uses - <c>IComparable&lt;T&gt;.CompareTo</c>,
/// <c>Comparer&lt;T&gt;.Default.Compare</c> - as .NET computes it for the instantiated type: for
/// <c>sbyte</c>, <c>byte</c>, <c>short</c>, <c>ushort</c> and <c>char</c> the difference of the two
/// values, for every other integer, <c>bool</c> (false first) and floating-point number -1, 0 or 1,
/// a NaN below every number and equal to a NaN, <c>-0.0</c> equal to <c>0.0</c>. Both operands are
/// evaluated, the left first.
/// </summary>
/// <param name="Left">The value evaluated first.</param>
/// <param name="Right">The value evaluated second, of the same type.</param>
public sealed record IrGenericCompare(IrExpr Left, IrExpr Right) : IrExpr(IrType.I32);

/// <summary>The names, the defaults and the substitution of the instantiations of generic definitions.</summary>
public static class IrGenerics {

  /// <summary>The constructor <c>new T()</c> names in a template, where the class is not known yet.</summary>
  public static IrConstructor Parameterless { get; } = new("new()");

  /// <summary>The name of an instantiation: the definition's name and the type arguments as the IR writes them, <c>IndexOf&lt;f64&gt;</c>.</summary>
  /// <param name="name">The name of the definition.</param>
  /// <param name="arguments">The type arguments.</param>
  /// <returns>The name.</returns>
  public static string Mangle(string name, IEnumerable<IrType> arguments) => $"{name}<{string.Join(",", arguments)}>";

  /// <summary>The name of the definition an instantiation's name starts with: the name itself for any other.</summary>
  /// <param name="name">The name of a function or a class.</param>
  /// <returns>The part before the first <c>&lt;</c>.</returns>
  public static string SourceName(string name) => name.IndexOf('<', StringComparison.Ordinal) is var at and >= 0 ? name[..at] : name;

  /// <summary>Whether a name is the name of an instantiation or of a clone: one with type arguments.</summary>
  /// <param name="name">The name.</param>
  /// <returns><see langword="true"/> when it carries type arguments.</returns>
  public static bool IsInstance(string name) => name.Contains('<', StringComparison.Ordinal) && name.EndsWith('>');

  /// <summary>Whether <see cref="IrGenericEquals"/> is defined on a type: a number, a truth value or a reference.</summary>
  /// <param name="type">The type of both operands.</param>
  /// <returns><see langword="true"/> when the equality has a meaning on it.</returns>
  public static bool Equates(IrType type) => type.IsNumeric || type.Representation == IrType.Bool || type.IsObject;

  /// <summary>Whether <see cref="IrGenericCompare"/> is defined on a type: a number or a truth value.</summary>
  /// <param name="type">The type of both operands.</param>
  /// <returns><see langword="true"/> when the order has a meaning on it.</returns>
  public static bool Orders(IrType type) => type.IsNumeric || type.Representation == IrType.Bool;

  /// <summary>
  /// The default value of a type, which <c>default(T)</c> is and <c>new T()</c> of a value type: zero,
  /// false, the default struct, <c>null</c>.
  /// </summary>
  /// <param name="type">A number, a truth value, a struct or a reference type.</param>
  /// <returns>The value.</returns>
  /// <exception cref="ArgumentException">The type has no default value in the IR.</exception>
  public static IrExpr DefaultOf(IrType type) => type switch { { IsNumeric: true } or { Kind: IrTypeKind.Bool } => new IrConst(type, 0),
    { IsStruct: true } => new IrStructDefault(type),
    { IsObject: true } => new IrNull(type),
    _ => throw new ArgumentException($"The type {type} has no default value.", nameof(type))
  };

  /// <summary>
  /// A template with its parameters replaced by type arguments: every type, every name of a call
  /// <see cref="IrGenericTemplate.Calls"/> explains, <c>default(T)</c> as the default of the argument
  /// and <c>new T()</c> as a new object of a class made by its constructor without parameters, or the
  /// default of a value type.
  /// </summary>
  /// <param name="template">The template.</param>
  /// <param name="arguments">One type per parameter.</param>
  /// <param name="name">The name of the instantiation.</param>
  /// <param name="module">The module whose functions the constructors of its classes are, for <c>new T()</c>.</param>
  /// <returns>The instantiation.</returns>
  /// <exception cref="ArgumentException">The number of arguments differs from the number of parameters, or <c>new T()</c> names a class without a constructor without parameters.</exception>
  public static IrFunction Instantiate(IrGenericTemplate template, IReadOnlyList<IrType> arguments, string name, IrModule module) {
    if (arguments.Count != template.Parameters.Count)
      throw new ArgumentException($"The template '{template.Function.Name}' takes {template.Parameters.Count} type arguments, not {arguments.Count}.", nameof(arguments));

    return Substitute(template, Map(template.Parameters, arguments), name, module, null);
  }

  /// <summary>
  /// The functions of a class that is an instantiation of a generic class: every member template
  /// with the parameters replaced by type arguments as <see cref="Instantiate(IrGenericTemplate, IReadOnlyList{IrType}, string, IrModule)"/>
  /// does, the template's class by the class, its fields, constructors and methods by those of the
  /// class at the same position, and each function named as the class names it.
  /// </summary>
  /// <param name="template">The template of the generic class, defined.</param>
  /// <param name="arguments">One type per parameter.</param>
  /// <param name="target">The class the functions belong to: its fields, constructors and methods one to one with the template's class.</param>
  /// <param name="module">The module whose functions the constructors of its classes are, for <c>new T()</c>.</param>
  /// <returns>The functions, in the order of <see cref="IrClassType.Functions"/> of the class.</returns>
  /// <exception cref="ArgumentException">The template is not defined, the number of arguments differs from the number of parameters, or the class does not match the template's.</exception>
  public static IReadOnlyList<IrFunction> Instantiate(IrGenericClassTemplate template, IReadOnlyList<IrType> arguments, IrClassType target, IrModule module) {
    var source = Defined(template, arguments);
    var functions = source.Functions.ToList();
    var targets = target.Functions.ToList();
    if (!target.IsDefined || target.Fields.Count != source.Fields.Count || target.Constructors.Count != source.Constructors.Count
        || target.Methods.Count != source.Methods.Count || template.Members.Count != functions.Count)
      throw new ArgumentException($"The class '{target.Name}' is no instantiation of the template '{source.Name}'.", nameof(target));

    var map = Map(template.Parameters, arguments);
    map[source] = IrType.Object(target);
    var members = new ClassMap(
      Paired(source.Fields, target.Fields),
      Paired(source.Constructors, target.Constructors),
      Paired(source.Methods, target.Methods),
      functions.Zip(targets).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal));
    return [.. template.Members.Select((member, index) => Substitute(member, map, targets[index], module, members))];
  }

  /// <summary>
  /// A new class that is an instantiation of a generic class: the template's class with the
  /// parameters replaced by type arguments in the types of its fields and properties, and every
  /// function of its members named after the new class, <c>Ring&lt;T&gt;.Push</c> as <c>Name.Push</c>.
  /// Its functions are <see cref="Instantiate(IrGenericClassTemplate, IReadOnlyList{IrType}, IrClassType, IrModule)"/> of it.
  /// </summary>
  /// <param name="template">The template of the generic class, defined.</param>
  /// <param name="arguments">One type per parameter.</param>
  /// <param name="name">The name of the new class.</param>
  /// <returns>The class, its fields and members defined.</returns>
  /// <exception cref="ArgumentException">The template is not defined, the number of arguments differs from the number of parameters, or a function of the template's class is not named after it.</exception>
  public static IrClassType Declare(IrGenericClassTemplate template, IReadOnlyList<IrType> arguments, string name) {
    var source = Defined(template, arguments);
    var declared = new IrClassType(name) { Visibility = source.Visibility, IsSealed = source.IsSealed, IsRecord = source.IsRecord };
    declared.Inherit(null, []);
    var map = Map(template.Parameters, arguments);
    map[source] = IrType.Object(declared);
    var type = Substitution(map);
    var fields = Paired(source.Fields, source.Fields.Select(field => field with { Type = type(field.Type) }));
    declared.Define([.. source.Fields.Select(field => fields[field])]);
    string Renamed(string function) => function.StartsWith(source.Name + ".", StringComparison.Ordinal) ? name + function[source.Name.Length..]
      : throw new ArgumentException($"The function '{function}' of the template '{source.Name}' is not named after it.", nameof(template));
    var methods = Paired(source.Methods, source.Methods.Select(method => method with { Function = Renamed(method.Function) }));
    IrMethod? Accessor(IrMethod? method) => method is null ? null : methods[method];
    declared.DefineMembers(
      [.. source.Constructors.Select(constructor => constructor with { Function = Renamed(constructor.Function) })],
      [.. source.Methods.Select(method => methods[method])],
      [.. source.Properties.Select(property => property with {
        Type = type(property.Type), BackingField = property.BackingField is null ? null : fields[property.BackingField], Getter = Accessor(property.Getter), Setter = Accessor(property.Setter)
      })],
      []);
    return declared;
  }

  /// <summary>Each object of a list by the object at the same position of another, by identity: two fields of one name and type are two fields.</summary>
  private static Dictionary<T, T> Paired<T>(IEnumerable<T> keys, IEnumerable<T> values) where T : class {
    var paired = new Dictionary<T, T>(ReferenceEqualityComparer.Instance);
    foreach (var (key, value) in keys.Zip(values))
      paired[key] = value;

    return paired;
  }

  /// <summary>The class of a defined template whose parameters the arguments match in number.</summary>
  private static IrClassType Defined(IrGenericClassTemplate template, IReadOnlyList<IrType> arguments) {
    var source = template.Class ?? throw new ArgumentException("The template of the generic class is not defined.", nameof(template));
    return arguments.Count == template.Parameters.Count ? source
      : throw new ArgumentException($"The template '{source.Name}' takes {template.Parameters.Count} type arguments, not {arguments.Count}.", nameof(arguments));
  }

  /// <summary>The type argument of every declaration that stands for a type parameter.</summary>
  private static Dictionary<IrTypeDeclaration, IrType> Map(IReadOnlyList<IrType> parameters, IReadOnlyList<IrType> arguments) {
    var map = new Dictionary<IrTypeDeclaration, IrType>(ReferenceEqualityComparer.Instance);
    foreach (var (parameter, argument) in parameters.Zip(arguments))
      map[parameter.Declaration!] = argument;

    return map;
  }

  /// <summary>A type with every declaration the map names replaced, within arrays, collections and signatures too.</summary>
  private static Func<IrType, IrType> Substitution(Dictionary<IrTypeDeclaration, IrType> map) {
    IrType Type(IrType type) => type.Declaration is { } declared && map.TryGetValue(declared, out var argument) ? argument
      : type.Signature is { } signature ? IrType.Function(new IrFunctionType([.. signature.Parameters.Select(Type)], Type(signature.Result)))
      : type.UnionType is { } union ? IrType.Union([.. union.Members.Select(Type)])
      : type.Element is { } element ? type.Kind switch {
        IrTypeKind.Span => IrType.Span(Type(element)),
        IrTypeKind.ReadOnlySpan => IrType.ReadOnlySpan(Type(element)),
        IrTypeKind.List => IrType.List(Type(element)),
        IrTypeKind.Map => IrType.Map(Type(type.Key!), Type(element), type.Order),
        IrTypeKind.Set => IrType.Set(Type(element), type.Order),
        IrTypeKind.Sequence => IrType.Sequence(Type(element), type.Restartable),
        IrTypeKind.Cursor => IrType.Cursor(Type(element)),
        IrTypeKind.Stream => IrType.Stream(Type(element), type.Capabilities),
        _ => IrType.Array(Type(element))
      } : type;

    return Type;
  }

  /// <summary>A template with the declarations of a map replaced, the members of a class too where <paramref name="members"/> says so.</summary>
  private static IrFunction Substitute(IrGenericTemplate template, Dictionary<IrTypeDeclaration, IrType> map, string name, IrModule module, ClassMap? members) {
    var functions = module.Functions.ToDictionary(function => function.Name);
    var type = Substitution(map);
    string Call(string callee) => template.Calls.TryGetValue(callee, out var call) ? Mangle(call.Origin, call.Arguments.Select(type))
      : members?.Functions.GetValueOrDefault(callee) ?? callee;

    IrExpr? Special(IrExpr node) {
      if (node is IrNull { Type.Declaration: { } nulled } && map.TryGetValue(nulled, out var defaulted))
        return DefaultOf(defaulted);

      // new T() names the constructor without parameters of a class not known yet; a class of the template's own names its constructor.
      if (node is not IrNew { Type.Declaration: { } made } creation || creation.Constructor != Parameterless || !map.TryGetValue(made, out var created))
        return null;

      if (created.ClassType is not { } owner)
        return DefaultOf(created);

      var constructor = owner.Constructors.FirstOrDefault(candidate => functions.TryGetValue(candidate.Function, out var body) && body.Parameters.Count == 1)
        ?? throw new ArgumentException($"The class {owner.Name} has no constructor without parameters.", "arguments");
      return new IrNew(created, constructor, []);
    }

    return new Rewriter(type, Call, Special) { Members = members }.Function(template.Function) with { Name = name };
  }

  /// <summary>The fields, constructors, methods and function names of a template's class by those of the class it is instantiated as.</summary>
  internal sealed record ClassMap(
    IReadOnlyDictionary<IrField, IrField> Fields, IReadOnlyDictionary<IrConstructor, IrConstructor> Constructors,
    IReadOnlyDictionary<IrMethod, IrMethod> Methods, IReadOnlyDictionary<string, string> Functions);

  /// <summary>A module with functions renamed, every call of them included; a function the map does not name keeps its name.</summary>
  /// <param name="module">The module.</param>
  /// <param name="names">The new name of every renamed function by its old one.</param>
  /// <returns>The module with the renamed functions.</returns>
  public static IrModule Rename(IrModule module, IReadOnlyDictionary<string, string> names) {
    var rewriter = new Rewriter(type => type, name => names.GetValueOrDefault(name, name), _ => null);
    var globals = module.Globals.ToDictionary(global => global, global => global.Initializer is null ? global : global with { Initializer = rewriter.Expression(global.Initializer) });
    rewriter.Globals = globals;
    var functions = module.Functions.Select(function => rewriter.Function(function) with { Name = names.GetValueOrDefault(function.Name, function.Name) }).ToList();
    return module with { Functions = functions, Globals = [.. module.Globals.Select(global => globals[global])] };
  }

  /// <summary>A function whose calls, and references, of some functions name others instead: its own name stays, and a node it names twice stays one node (#3410).</summary>
  /// <param name="function">The function.</param>
  /// <param name="names">The names called instead, by the names called.</param>
  /// <returns>The function with those calls redirected.</returns>
  public static IrFunction Redirect(IrFunction function, IReadOnlyDictionary<string, string> names)
    => new Rewriter(type => type, name => names.GetValueOrDefault(name, name), _ => null) { KeepsShared = true }.Function(function);

  /// <summary>
  /// Whether two functions are the same tree: the same statements and nodes with the same types,
  /// constants, names and operands, and locals of the same names and types. Declarations - classes,
  /// fields, methods, constants and globals - are compared by identity.
  /// </summary>
  /// <param name="left">One function.</param>
  /// <param name="right">The other.</param>
  /// <returns><see langword="true"/> when they are equal node by node.</returns>
  public static bool Equivalent(IrFunction left, IrFunction right)
    => left.Name == right.Name && left.IsPublic == right.IsPublic && left.ReturnType == right.ReturnType
      && Same(left.Parameters, right.Parameters) && Same(left.Locals, right.Locals) && Same(left.Body, right.Body);

  private static bool Same(object? left, object? right) {
    if (ReferenceEquals(left, right))
      return true;

    if (left is null || right is null)
      return false;

    // Two lists of nodes are the same whatever collection holds them.
    if (left is System.Collections.IEnumerable sequence and not string && right is System.Collections.IEnumerable others and not string) {
      var items = sequence.Cast<object?>().ToList();
      var compared = others.Cast<object?>().ToList();
      return items.Count == compared.Count && items.Zip(compared).All(pair => Same(pair.First, pair.Second));
    }

    if (left.GetType() != right.GetType())
      return false;

    switch (left) {
      case string or IrType or IrLocal or Enum or ValueType:
        return left.Equals(right);
      case IrExpr or IrStmt or IrSwitchSection:
        return left.GetType().GetProperties().Where(property => property.Name != "EqualityContract" && property.GetIndexParameters().Length == 0)
          .All(property => Same(property.GetValue(left), property.GetValue(right)));
      default:
        return left.Equals(right);
    }
  }

  /// <summary>
  /// Rebuilds a function with its types, the names it calls and some nodes replaced: <c>special</c>
  /// replaces a node as it was, <see cref="After"/> a node as it was rebuilt, its operands already rewritten.
  /// </summary>
  internal sealed class Rewriter(Func<IrType, IrType> type, Func<string, string> call, Func<IrExpr, IrExpr?> special) {

    private readonly Dictionary<IrLocal, IrLocal> _locals = new(ReferenceEqualityComparer.Instance);

    /// <summary>The globals as the rewritten module has them, by the old ones.</summary>
    public IReadOnlyDictionary<IrGlobal, IrGlobal> Globals { get; set; } = new Dictionary<IrGlobal, IrGlobal>();

    /// <summary>The members of the class the function is instantiated into, by those of the template's class; <see langword="null"/> for none.</summary>
    public ClassMap? Members { get; init; }

    /// <summary>
    /// Whether a node the function names in two places is one node in the rebuilt one too: a backend tells by it that both branches
    /// of a store take the same row (#3410).
    /// </summary>
    public bool KeepsShared { get; init; }

    private readonly Dictionary<IrExpr, IrExpr> _shared = new(ReferenceEqualityComparer.Instance);

    /// <summary>Replaces a node after it was rebuilt; <see langword="null"/> for none.</summary>
    public Func<IrExpr, IrExpr>? After { get; init; }

    /// <summary>Replaces a statement after it was rebuilt; <see langword="null"/> for none.</summary>
    public Func<IrStmt, IrStmt>? AfterStatement { get; init; }

    private IrField Field(IrField field) => this.Members?.Fields.GetValueOrDefault(field) ?? field;

    private IrConstructor Constructor(IrConstructor constructor) => this.Members?.Constructors.GetValueOrDefault(constructor) ?? constructor;

    private IrMethod Method(IrMethod method) => this.Members?.Methods.GetValueOrDefault(method) ?? method;

    public IrFunction Function(IrFunction function) {
      this._locals.Clear();
      this._shared.Clear();
      var parameters = function.Parameters.Select(this.Local).ToList();
      var locals = function.Locals.Select(this.Local).ToList();
      return function with { ReturnType = type(function.ReturnType), Parameters = parameters, Locals = locals, Body = this.Block(function.Body) };
    }

    private IrLocal Local(IrLocal local) {
      if (!this._locals.TryGetValue(local, out var made))
        this._locals[local] = made = local with { Type = type(local.Type) };

      return made;
    }

    private IrGlobal Global(IrGlobal global) => this.Globals.GetValueOrDefault(global, global);

    private IrBlock Block(IrBlock block) => new([.. block.Statements.Select(this.Statement)]);

    private IrStmt Statement(IrStmt statement) => this.AfterStatement is { } after ? after(this.Rebuilt(statement)) : this.Rebuilt(statement);

    private IrStmt Rebuilt(IrStmt statement) => statement switch {
      IrBlock block => this.Block(block),
      IrDeclare declare => new IrDeclare(this.Local(declare.Local), declare.Initializer is null ? null : this.Expression(declare.Initializer)),
      IrAssign assign => new IrAssign(this.Local(assign.Local), this.Expression(assign.Value)),
      IrGlobalAssign assign => new IrGlobalAssign(this.Global(assign.Global), this.Expression(assign.Value)),
      IrStore store => new IrStore(this.Expression(store.Array), this.Expression(store.Index), this.Expression(store.Value)),
      IrFieldStore store => new IrFieldStore(this.Expression(store.Target), this.Field(store.Field), this.Expression(store.Value)),
      IrExprStmt expression => new IrExprStmt(this.Expression(expression.Expression)),
      IrWriteLine write => write with { Value = this.Expression(write.Value) },
      IrIf conditional => new IrIf(this.Expression(conditional.Condition), this.Block(conditional.Then), conditional.Else is null ? null : this.Block(conditional.Else)),
      IrWhile loop => new IrWhile(this.Expression(loop.Condition), this.Block(loop.Body)),
      IrDoWhile loop => new IrDoWhile(this.Block(loop.Body), this.Expression(loop.Condition)),
      IrFor loop => new IrFor(this.Expression(loop.Condition), this.Block(loop.Body), this.Block(loop.Step)) { PerIteration = [.. loop.PerIteration.Select(this.Local)] },
      IrSwitch choice => new IrSwitch(this.Expression(choice.Value), [.. choice.Sections.Select(section => section with { Body = this.Block(section.Body) })]),
      IrReturn result => new IrReturn(result.Value is null ? null : this.Expression(result.Value)),
      IrForEachCollection loop => new IrForEachCollection(this.Expression(loop.Collection), loop.Mode,
        loop.Element is null ? null : this.Local(loop.Element), loop.Value is null ? null : this.Local(loop.Value), this.Block(loop.Body)),
      IrThrow thrown => new IrThrow(this.Expression(thrown.Exception)),
      IrTry attempt => new IrTry(this.Block(attempt.Body),
        [.. attempt.Catches.Select(clause => clause with { Local = clause.Local is null ? null : this.Local(clause.Local), Filter = clause.Filter is null ? null : this.Expression(clause.Filter), Body = this.Block(clause.Body) })],
        attempt.Finally is null ? null : this.Block(attempt.Finally)),
      IrUsing scope => scope with { Resource = this.Local(scope.Resource), Initializer = this.Expression(scope.Initializer), Body = this.Block(scope.Body) },
      IrMonitor monitor => monitor with { Target = this.Expression(monitor.Target), Body = this.Block(monitor.Body) },
      IrYield produced => new IrYield(this.Expression(produced.Value)),
      IrYieldFrom delegated => new IrYieldFrom(this.Expression(delegated.Sequence)),
      IrForEachSequence loop => new IrForEachSequence(this.Local(loop.Element), this.Expression(loop.Sequence), this.Block(loop.Body)),
      IrRefStore store => new IrRefStore(this.Local(store.Reference), this.Expression(store.Value)),
      IrAlternativeStmt alternative => new IrAlternativeStmt(this.Block(alternative.Chosen), this.Block(alternative.Original)),
      _ => statement
    };

    private List<IrExpr> Expressions(IEnumerable<IrExpr> expressions) => [.. expressions.Select(this.Expression)];

    public IrExpr Expression(IrExpr expression) {
      if (!this.KeepsShared)
        return this.Rebuilt(expression);

      if (!this._shared.TryGetValue(expression, out var made))
        this._shared[expression] = made = this.Rebuilt(expression);

      return made;
    }

    private IrExpr Rebuilt(IrExpr expression) {
      var rebuilt = expression switch {
        IrConst constant => new IrConst(type(constant.Type), constant.Value),
        IrLocalRef reference => new IrLocalRef(this.Local(reference.Local)),
        IrGlobalRef reference => new IrGlobalRef(this.Global(reference.Global)),
        IrUnary unary => new IrUnary(unary.Op, this.Expression(unary.Operand)),
        IrBinary binary => new IrBinary(binary.Op, this.Expression(binary.Left), this.Expression(binary.Right)),
        IrConvert conversion => new IrConvert(type(conversion.Type), this.Expression(conversion.Operand), conversion.Contract),
        IrConditional choice => new IrConditional(this.Expression(choice.Condition), this.Expression(choice.WhenTrue), this.Expression(choice.WhenFalse)),
        IrArrayLoad load => new IrArrayLoad(this.Expression(load.Array), this.Expression(load.Index)),
        IrArrayLength length => new IrArrayLength(this.Expression(length.Array)),
        IrNewArray creation => new IrNewArray(type(creation.Type), this.Expression(creation.Length)),
        IrCall invoked => new IrCall(call(invoked.Function), type(invoked.Type), this.Expressions(invoked.Arguments)),
        IrIntrinsic intrinsic => new IrIntrinsic(intrinsic.Op, type(intrinsic.Type), this.Expressions(intrinsic.Arguments)),
        IrStep step => step with { Target = this.Expression(step.Target) },
        IrStructNew creation => new IrStructNew(type(creation.Type), this.Expressions(creation.Arguments)),
        IrStructDefault value => new IrStructDefault(type(value.Type)),
        IrFieldLoad load => new IrFieldLoad(this.Expression(load.Target), this.Field(load.Field)),
        IrStructEquals equality => new IrStructEquals(this.Expression(equality.Left), this.Expression(equality.Right)),
        IrNew creation => new IrNew(type(creation.Type), this.Constructor(creation.Constructor), this.Expressions(creation.Arguments)),
        IrNull value => new IrNull(type(value.Type)),
        IrMethodCall invoked => invoked with { Method = this.Method(invoked.Method), Type = type(invoked.Type), Target = invoked.Target is null ? null : this.Expression(invoked.Target), Arguments = this.Expressions(invoked.Arguments) },
        IrReferenceEquals equality => new IrReferenceEquals(this.Expression(equality.Left), this.Expression(equality.Right)),
        IrTypeTest test => new IrTypeTest(this.Expression(test.Value), type(test.Target)),
        IrCast cast => new IrCast(type(cast.Type), this.Expression(cast.Value)),
        IrAsCast cast => new IrAsCast(type(cast.Type), this.Expression(cast.Value)),
        IrGenericEquals equality => new IrGenericEquals(this.Expression(equality.Left), this.Expression(equality.Right)),
        IrGenericCompare order => new IrGenericCompare(this.Expression(order.Left), this.Expression(order.Right)),
        IrCollection operation => new IrCollection(operation.Op, type(operation.Type), this.Expressions(operation.Arguments)),
        IrLambda lambda => new IrLambda(type(lambda.Type), [.. lambda.Captures.Select(this.Local)], [.. lambda.Parameters.Select(this.Local)], [.. lambda.Locals.Select(this.Local)], this.Block(lambda.Body)),
        IrFunctionRef reference => new IrFunctionRef(type(reference.Type), call(reference.Function)),
        IrBoundMethod bound => bound with { Method = this.Method(bound.Method), Type = type(bound.Type), Receiver = bound.Receiver is null ? null : this.Expression(bound.Receiver) },
        IrInvoke invocation => new IrInvoke(type(invocation.Type), this.Expression(invocation.Callee), this.Expressions(invocation.Arguments)),
        IrNone none => new IrNone(type(none.Type)) { Missing = none.Missing },
        IrSome some => new IrSome(this.Expression(some.Value), some.Missing),
        IrIsNone test => new IrIsNone(this.Expression(test.Value)) { Missing = test.Missing },
        // Its own type, mapped: the value may have become a type that holds no underlying one, a variant (#2029).
        IrUnwrap unwrap => new IrUnwrap(this.Expression(unwrap.Value)) { IsTested = unwrap.IsTested, Type = type(unwrap.Type) },
        IrCoalesce coalesce => new IrCoalesce(this.Expression(coalesce.Value), this.Expression(coalesce.Fallback)),
        IrIsNull test => new IrIsNull(this.Expression(test.Value)),
        IrVariantOf made => made with { Value = made.Value is null ? null : this.Expression(made.Value) },
        IrVariantTagOf tag => new IrVariantTagOf(this.Expression(tag.Value)),
        IrVariantValue value => value with { Value = this.Expression(value.Value) },
        IrUnionOf made => new IrUnionOf(type(made.Union), made.Member, this.Expression(made.Value)),
        IrUnionTagOf tag => new IrUnionTagOf(this.Expression(tag.Value)),
        IrUnionValue value => new IrUnionValue(this.Expression(value.Value), value.Member) { IsTested = value.IsTested },
        IrBind bind => new IrBind(this.Local(bind.Local), this.Expression(bind.Value)),
        IrThrowExpression thrown => new IrThrowExpression(type(thrown.Type), this.Expression(thrown.Exception)),
        IrArraySequence sequence => new IrArraySequence(this.Expression(sequence.Array)),
        IrSequence operation => new IrSequence(operation.Op, type(operation.Type), this.Expressions(operation.Arguments)),
        IrCursor operation => new IrCursor(operation.Op, type(operation.Type), this.Expressions(operation.Arguments)),
        IrAwait awaited => new IrAwait(this.Expression(awaited.Operand)),
        IrAsync operation => new IrAsync(operation.Op, type(operation.Type), this.Expressions(operation.Arguments)),
        IrHost operation => operation with { Arguments = this.Expressions(operation.Arguments) },
        IrRef reference => new IrRef(this.Expression(reference.Place)),
        IrRefLoad through => new IrRefLoad(this.Local(through.Reference)),
        IrAlternative alternative => new IrAlternative(this.Expression(alternative.Chosen), this.Expression(alternative.Original)),
        // The statements of a value computed by a block are the function's too: their calls renamed and their locals mapped (#2477).
        IrBlockValue block => new IrBlockValue(this.Block(block.Body), this.Expression(block.Value)),
        _ => expression
      };
      var result = special(expression) is { } replaced ? replaced : rebuilt;
      return this.After is { } after ? after(result) : result;
    }

  }

}
