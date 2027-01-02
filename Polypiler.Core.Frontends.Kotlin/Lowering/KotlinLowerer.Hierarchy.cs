using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Interfaces and inheritance (#2367): an interface is an interface of the IR, an <c>open</c>,
/// <c>abstract</c> or <c>sealed</c> class a class others derive from. A method is virtual where a class
/// derived from its own may override it, an <c>override</c> replaces the method of the base class or
/// implements those of the interfaces with its name and parameters. The default member of an
/// interface is a function of the module taking the receiver first, which a class that does not
/// override it calls from the method that implements it, and <c>super&lt;I&gt;.f()</c> calls directly.
/// A property of an interface is an abstract getter; the property that overrides it has one that
/// implements it. <c>is</c>, <c>as</c> and <c>as?</c> are type tests and casts; the smart cast kotlinc
/// proved is a cast where a member of the narrower type is reached.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The methods of the interfaces of the module, whose calls are interface calls.</summary>
  private readonly HashSet<IrMethod> _interfaceMethods = new(ReferenceEqualityComparer.Instance);

  /// <summary>The function of the default body of a member of an interface, by the member's method.</summary>
  private readonly Dictionary<IrMethod, Signature> _defaults = new(ReferenceEqualityComparer.Instance);

  /// <summary>The types the conditions around the code being lowered proved a variable to have, the innermost last.</summary>
  private readonly List<(string Name, IrType Type)> _narrowings = [];

  /// <summary>The name of the variable a <c>when</c> being lowered has as its subject, or <see langword="null"/>.</summary>
  private string? _whenSubject;

  private readonly HashSet<Container> _inherited = new(ReferenceEqualityComparer.Instance);

  /// <summary>The type test of the last branch of an exhaustive <c>when</c> over a sealed hierarchy, which the branch keeps for its smart cast once it is the else.</summary>
  private readonly Dictionary<KWhenEntry, KWhenIs> _leftOver = new(ReferenceEqualityComparer.Instance);

  #region Supertypes

  /// <summary>The reference type of a class or an interface.</summary>
  private static IrType ReferenceOf(Container container) => container.Interface is { } contract ? IrType.Object(contract) : IrType.Object(container.Type!);

  /// <summary>
  /// Gives every class and interface the supertypes it names: at most one class, which is open, whose
  /// constructor it calls, and interfaces. Delegation with <c>by</c> is refused.
  /// </summary>
  private void Inherit(Container container) {
    foreach (var nested in container.Nested.Values)
      this.Inherit(nested);

    if (container.Supertypes.Count == 0 || !this._inherited.Add(container))
      return;

    this._container = container.Outer!;
    try {
      foreach (var supertype in container.Supertypes)
        this.Guard(supertype, () => this.Supertype(container, supertype));
    } finally {
      this._container = this._file;
    }

    container.Type?.Inherit(container.Base?.Type ?? container.LibraryBase, [.. container.Interfaces.Select(contract => contract.Interface!)]);
  }

  private void Supertype(Container container, KSupertype supertype) {
    var name = supertype.Type.Name;
    if (supertype.Delegated)
      throw Refuse(KotlinFrontend.Type, supertype, $"the delegation of '{name}' with by is outside the imported subset");

    if (this.ComparatorSupertype(container, supertype))
      return;

    if (this.TypeNamed(name) is null && supertype.Type.Arguments.Count == 0 && _exceptions.TryGetValue(ExceptionName(name), out var library)) {
      this.LibrarySupertype(container, supertype, library);
      return;
    }

    if (this.TypeNamed(name) is not { Class: not null, Enum: null } super || supertype.Type.Arguments.Count > 0)
      throw Refuse(KotlinFrontend.Type, supertype, $"the supertype '{name}' is outside the imported subset");

    if (super.Interface is not null) {
      if (supertype.Arguments is not null)
        throw Refuse(KotlinFrontend.Type, supertype, $"the interface '{name}' has no constructor to call");

      container.Interfaces.Add(super);
      return;
    }

    if (container.Interface is not null)
      throw Refuse(KotlinFrontend.Type, supertype, $"the interface '{container.Name}' extends the class '{name}', where an interface extends interfaces only");

    if (container.Base is not null)
      throw Refuse(KotlinFrontend.Type, supertype, $"the class '{container.Name}' derives from a second class, '{name}'");

    if (!super.IsOpen)
      throw Refuse(KotlinFrontend.Type, supertype, $"the class '{name}' is final, so no class derives from it");

    if (supertype.Arguments is null)
      throw Refuse(KotlinFrontend.Type, supertype, $"the class '{container.Name}' does not call the constructor of '{name}'");

    if (super.Supers.Contains(container))
      throw Refuse(KotlinFrontend.Type, supertype, $"the class '{container.Name}' derives from itself");

    container.Base = super;
  }

  /// <summary>The name of an exception class of Kotlin, <c>java.lang</c> or <c>java.io</c> without its package: <c>kotlin.IllegalStateException</c>, <c>java.lang.RuntimeException</c>, <c>java.io.IOException</c>.</summary>
  private static string ExceptionName(string name)
    => name.StartsWith("kotlin.", StringComparison.Ordinal) || name.StartsWith("java.lang.", StringComparison.Ordinal) || name.StartsWith("java.io.", StringComparison.Ordinal) ? name[(name.LastIndexOf('.') + 1)..] : name;

  /// <summary>
  /// An exception class of Kotlin or <c>java.lang</c> as the supertype of a class (#2699): the class
  /// derives from the IR's library class that stands for it, whose constructor its own calls first.
  /// </summary>
  private void LibrarySupertype(Container container, KSupertype supertype, IrClassType library) {
    var name = supertype.Type.Name;
    if (container.Interface is not null)
      throw Refuse(KotlinFrontend.Type, supertype, $"the interface '{container.Name}' extends the class '{name}', where an interface extends interfaces only");

    if (container.Base is not null || container.LibraryBase is not null)
      throw Refuse(KotlinFrontend.Type, supertype, $"the class '{container.Name}' derives from a second class, '{name}'");

    if (supertype.Arguments is null)
      throw Refuse(KotlinFrontend.Type, supertype, $"the class '{container.Name}' does not call the constructor of '{name}'");

    container.LibraryBase = library;
  }

  #endregion

  #region Members of a hierarchy

  /// <summary>The overloads of a method a class or an interface has, its own and those it inherits and does not override; <see langword="null"/> where it has none.</summary>
  private List<Signature>? MethodsOf(Container container, string name) {
    List<Signature>? found = null;
    foreach (var super in container.Supers) {
      if (this._typingFields)
        this.MethodsEarly(super, name);

      if (super.Methods.TryGetValue(name, out var overloads))
        foreach (var overload in overloads)
          if (found is null || !found.Any(other => other.Parameters.SequenceEqual(overload.Parameters)))
            (found ??= []).Add(overload);
    }

    return found;
  }

  /// <summary>The property of an instance a class or an interface has, its own or one it inherits; <see langword="null"/> where it has none.</summary>
  private static InstanceProperty? MemberOf(Container container, string name)
    => container.Supers.Select(super => super.Members.GetValueOrDefault(name)).FirstOrDefault(found => found is not null);

  /// <summary>How a call of a method selects the one that runs.</summary>
  private IrMethodCallKind CallKind(IrMethod method)
    => this._interfaceMethods.Contains(method) ? IrMethodCallKind.Interface : method.IsVirtual ? IrMethodCallKind.Virtual : IrMethodCallKind.Direct;

  /// <summary>
  /// What an accessor of a property declared <c>override</c> overrides (#5006): that of the nearest base class,
  /// virtual as the class is open, and those of the interfaces. A setter has none of them where each declares a <c>val</c>.
  /// </summary>
  private static Overriding OverriddenAccessors(Container container, string name, Func<InstanceProperty, IrMethod?> accessor) {
    var found = container.Supers.Skip(1).Select(super => (super.Interface is null, Member: super.Members.GetValueOrDefault(name)))
      .Where(super => super.Member is not null).Select(super => (IsBase: super.Item1, Method: accessor(super.Member!))).Where(super => super.Method is not null).ToList();
    return new(found.FirstOrDefault(super => super.IsBase && super.Method!.IsVirtual).Method, [.. found.Where(super => !super.IsBase).Select(super => super.Method!)]);
  }

  /// <summary>The accessors a property overrides: of the base class, or <see langword="null"/>, and of the interfaces.</summary>
  private sealed record Overriding(IrMethod? Base, List<IrMethod> Interfaces) {
    /// <summary>Of a property that overrides nothing.</summary>
    public static Overriding None { get; } = new(null, []);

    /// <summary>How the accessor of a class is called: virtual where a derived class may override it.</summary>
    public IrDispatch Dispatch(Container container)
      => this.Base is not null ? IrDispatch.Override : this.Interfaces.Count > 0 && container.IsOpen ? IrDispatch.Virtual : IrDispatch.Instance;
  }

  /// <summary>
  /// What a method declared <c>override</c> overrides: the virtual method of a base class with its name
  /// and parameters, and the methods of the interfaces it implements.
  /// </summary>
  private (IrMethod? Base, List<IrMethod> Interfaces) Overridden(Container container, string name, IReadOnlyList<IrType> parameters) {
    IrMethod? overridden = null;
    var implemented = new List<IrMethod>();
    foreach (var super in container.Supers.Skip(1))
      foreach (var signature in super.Methods.GetValueOrDefault(name) ?? [])
        if (signature.Parameters.SequenceEqual(parameters) && signature.Method is { } method)
          if (super.Interface is not null)
            implemented.Add(method);
          else if (overridden is null && method.IsVirtual)
            overridden = method;

    return (overridden, implemented);
  }

  /// <summary>
  /// The properties of an interface: each an abstract getter, which a default body - <c>get() = …</c> -
  /// gives a function of the module as well, and of a <c>var</c> an abstract setter, with a default body where both accessors have one (#5006).
  /// </summary>
  private void InterfaceProperties(Container container, KClass type) {
    this._container = container;
    foreach (var property in type.Members.OfType<KProperty>()) {
      if (property.Receiver is not null)
        throw Refuse(KotlinFrontend.Type, property, $"the extension property '{property.Receiver.Name}.{property.Name}' of an interface is outside the imported subset");

      CheckModifiers(property, _memberModifiers, $"the property '{property.Name}'");
      if (property.Mutable && !IsComputedVar(property) && (property.Getter ?? property.Setter) is not null)
        throw Refuse(KotlinFrontend.Type, property, $"the var '{property.Name}' of an interface with a body for one accessor is outside the imported subset");

      if (property.Initializer is not null || property.Type is null)
        throw Refuse(KotlinFrontend.Type, property, $"the property '{property.Name}' of an interface declares its type and has no initializer");

      var valueType = this.TypeOf(property.Type);
      var irName = this.TakeName($"{container.Interface!.Name}.get_{property.Name}");
      var getter = new IrMethod(property.Name, irName, false) { Kind = IrMethodKind.Getter, Dispatch = IrDispatch.Abstract };
      this._interfaceMethods.Add(getter);
      container.IrMethods.Add(getter);
      var setter = property.Mutable ? this.AbstractSetter(container, property, valueType) : null;
      container.IrProperties.Add(new IrProperty(property.Name, valueType) { Getter = getter, Setter = setter, HasSetter = setter is not null });
      container.Members[property.Name] = new InstanceProperty(property.Name, valueType, null, getter, setter is not null, false, false, container) { Setter = setter };
      this.MarkCharGetter(getter, property.Type);
      var declaration = new KFunction(property.Name, [], property.Type, property.Getter?.Body, property.Getter?.Expression) { At = property.At };
      this._bodies.Add(new Signature(property.Name, irName, [], [], valueType, true, declaration with { Body = null, Expression = null }) {
        Owner = container, Kind = Callable.Getter, Method = getter
      });
      if (property.Getter is not null)
        this.DefaultBody(container, getter, declaration, [], valueType);
    }
  }

  /// <summary>The setter of a <c>var</c> as a function of its value, which <c>set(_) { … }</c> does not name.</summary>
  private static KFunction SetterDeclaration(KProperty property) {
    var at = (property.Setter ?? (KNode)property).At;
    var parameter = new KParameter(property.Setter?.Parameter is { } name and not "_" ? name : "value", property.Type!, null) { At = at };
    return new(property.Name, [parameter], new KTypeRef("Unit", [], false) { At = at }, property.Setter?.Body, property.Setter?.Expression) { At = at };
  }

  /// <summary>The abstract setter of a <c>var</c> of an interface (#5006), which takes the value.</summary>
  private IrMethod AbstractSetter(Container container, KProperty property, IrType type) {
    var setter = new IrMethod(property.Name, this.TakeName($"{container.Interface!.Name}.set_{property.Name}"), false) { Kind = IrMethodKind.Setter, Dispatch = IrDispatch.Abstract };
    this._interfaceMethods.Add(setter);
    container.IrMethods.Add(setter);
    var declaration = SetterDeclaration(property);
    this._bodies.Add(new Signature(property.Name, setter.Function, [type], [null], IrType.Void, true, declaration with { Body = null, Expression = null }) { Owner = container, Kind = Callable.Method, Method = setter });
    if (property.Setter is not null)
      this.DefaultBody(container, setter, declaration, [type], IrType.Void);

    return setter;
  }

  /// <summary>The default body of a member of an interface: a function of the module whose first parameter is the receiver.</summary>
  private void DefaultBody(Container container, IrMethod method, KFunction declaration, IReadOnlyList<IrType> parameters, IrType? result) {
    var irName = this.TakeName(method.Function + "_default");
    var signature = new Signature(declaration.Name, irName, parameters, [.. declaration.Parameters.Select(parameter => parameter.Default)], result ?? IrType.Void, true, declaration) {
      Owner = container, Kind = Callable.DefaultMethod, Infer = result is null ? this.Inferred : null
    };
    this._defaults[method] = signature;
    this._bodies.Add(signature);
  }

  /// <summary>
  /// Every class with instances implements the abstract members of its base classes and interfaces: a
  /// member of an interface with a default body by a method that calls it, any other by itself.
  /// </summary>
  private void Implement(Container container) {
    foreach (var nested in container.Nested.Values)
      this.Implement(nested);

    if (container.Type is null || container.Failed || container.Class is null)
      return;

    var own = container.Supers.TakeWhile(super => super.Interface is null).ToList();
    bool Implemented(IrMethod member) => own.Any(type => type.IrMethods.Any(method => method.Implements.Contains(member) || ReferenceEquals(method.Overrides?.Root, member.Root) && method.Dispatch != IrDispatch.Abstract));
    foreach (var contract in container.Supers.Where(super => super.Interface is not null))
      foreach (var member in contract.IrMethods.Where(member => !Implemented(member)))
        this.Guard(container.Class, () => {
          if (this._defaults.TryGetValue(member, out var body))
            this.Delegate(container, contract, member, body);
          else if (!container.IsAbstract)
            throw Refuse(KotlinFrontend.Type, container.Class, $"the class '{container.Name}' does not implement '{member.Name}' of '{contract.Name}'");
        });

    if (container.IsAbstract)
      return;

    foreach (var abstraction in own.Skip(1).SelectMany(type => type.IrMethods).Where(method => method.Dispatch == IrDispatch.Abstract && !Implemented(method)))
      this.Guard(container.Class, () => throw Refuse(KotlinFrontend.Type, container.Class, $"the class '{container.Name}' does not implement the abstract '{abstraction.Name}'"));
  }

  /// <summary>The method of a class that implements a member of an interface by calling the member's default body.</summary>
  private void Delegate(Container container, Container contract, IrMethod member, Signature body) {
    var at = container.Class!.At;
    var irName = this.TakeName($"{container.Type!.Name}.{member.Kind switch { IrMethodKind.Getter => "get_", IrMethodKind.Setter => "set_", _ => "" }}{member.Name}");
    var method = new IrMethod(member.Name, irName, false) {
      Kind = member.Kind, Implements = [member], Dispatch = container.IsOpen ? IrDispatch.Virtual : IrDispatch.Instance
    };
    container.IrMethods.Add(method);
    var parameters = body.Declaration.Parameters.Select(parameter => parameter with { Default = null }).ToList();
    var target = new KMember(new KSuper(new KTypeRef(contract.Name, [], false) { At = at }) { At = at }, member.Name, false) { At = at };
    KExpression called = member.Kind == IrMethodKind.Getter ? target
      : new KCall(target, [.. parameters.Select(parameter => (KExpression)new KName(parameter.Name) { At = at })], null) { At = at };
    var declaration = new KFunction(member.Name, parameters, body.Declaration.Result, null, called) { At = at };
    if (member.Kind == IrMethodKind.Setter) {
      var assigned = new KAssignment(target, "=", new KName(parameters[0].Name) { At = at }) { At = at };
      declaration = declaration with { Body = new KBlock([assigned]) { At = at }, Expression = null };
    }

    var signature = new Signature(member.Name, irName, body.Parameters, body.Defaults, body.Result, true, declaration) {
      Owner = container, Kind = member.Kind == IrMethodKind.Getter ? Callable.Getter : Callable.Method, Method = method
    };
    if (member.Kind == IrMethodKind.Getter) {
      container.IrProperties.Add(new IrProperty(member.Name, body.Result) { Getter = method });
      container.Members[member.Name] = new InstanceProperty(member.Name, body.Result, null, method, false, false, false, container);
      this._bodies.Add(signature);
      return;
    }

    // The getter of the property came first, as the interface declares it.
    if (member.Kind == IrMethodKind.Setter) {
      var index = container.IrProperties.FindIndex(property => property.Name == member.Name);
      container.IrProperties[index] = container.IrProperties[index] with { Setter = method, HasSetter = true };
      container.Members[member.Name] = container.Members[member.Name] with { Mutable = true, Setter = method };
      this._bodies.Add(signature);
      return;
    }

    if (!container.Methods.TryGetValue(member.Name, out var overloads))
      container.Methods[member.Name] = overloads = [];

    overloads.Add(signature);
  }

  #endregion

  #region super

  /// <summary>The class or interface <c>super</c> or <c>super&lt;T&gt;</c> names in the member being lowered.</summary>
  private Container SuperOf(KSuper super) {
    var own = this._this is { } self ? this.ContainerOf(self.Type) : null;
    if (own is null || own.Interface is not null)
      throw Refuse(KotlinFrontend.Function, super, "super outside a member of a class");

    if (super.Qualifier is { } qualifier)
      return this.TypeNamed(qualifier.Name) is { } named && own.Supers.Skip(1).Contains(named)
        ? named : throw Refuse(KotlinFrontend.Function, super, $"'{qualifier.Name}' is no supertype '{own.Name}' names");

    return own.Base ?? (own.Interfaces is [var only] ? only : throw Refuse(KotlinFrontend.Function, super, $"super of '{own.Name}' names no single supertype: write super<T>"));
  }

  /// <summary><c>super.f(…)</c>: the method of the supertype, whatever overrides it, or the default body of an interface's member.</summary>
  private IrExpr SuperCall(KSuper super, KMember member, KCall call) {
    var target = this.SuperOf(super);
    var overloads = this.MethodsOf(target, member.Name) ?? throw Refuse(KotlinFrontend.Function, call, $"'{target.Name}' has no function '{member.Name}'");
    var self = new IrLocalRef(this._this!);
    var lowered = this.UserCall(member.Name, overloads, call, self);
    return this.Super(lowered, call);
  }

  /// <summary><c>super.p</c>: the property of the supertype, whatever overrides it.</summary>
  private IrExpr SuperRead(KSuper super, KMember member) => this.Super(this.Read(this.SuperProperty(super, member), new IrLocalRef(this._this!), member), member);

  /// <summary>The property <c>super.p</c> names: one with a field is that field, which is all its accessors reach (#5006).</summary>
  private InstanceProperty SuperProperty(KSuper super, KMember member) {
    var target = this.SuperOf(super);
    var property = MemberOf(target, member.Name) ?? throw Refuse(KotlinFrontend.Function, member, $"'{target.Name}' has no property '{member.Name}'");
    return property.Field is null ? property : property with { Getter = null, Setter = null };
  }

  /// <summary><c>super.p = v</c> (#5006): the setter of the supertype's property, whatever overrides it.</summary>
  private (IrType Type, Func<IrExpr, IrStmt> Store, Func<IrExpr> Load) SuperPlace(KSuper super, KMember member) {
    var (type, store) = this.MemberPlace(this.SuperProperty(super, member), new IrLocalRef(this._this!), member);
    IrStmt Stored(IrExpr value) => store(value) switch {
      IrExprStmt { Expression: var written } => new IrExprStmt(this.Super(written, member)),
      var direct => direct
    };
    return (type, Stored, () => this.SuperRead(super, member));
  }

  /// <summary>A call of a method of a supertype as <c>super</c> calls it: the method itself, or the default body of an abstract member.</summary>
  private IrExpr Super(IrExpr lowered, KNode at) {
    if (lowered is not IrMethodCall { Method: var method } call)
      return lowered;

    if (method.Dispatch == IrDispatch.Abstract)
      return this._defaults.TryGetValue(method, out var body)
        ? new IrCall(body.IrName, call.Type, [call.Target!, .. call.Arguments])
        : throw Refuse(KotlinFrontend.Function, at, $"the abstract '{method.Name}' has no body for super to call");

    return call with { Kind = IrMethodCallKind.Base };
  }

  #endregion

  /// <summary>The type values have in common: their own where they have one, else the first supertype of the first object's class that every object is of.</summary>
  private IrType CommonType(IReadOnlyList<IrType> types) {
    if (types.All(type => type == types[0]) || !types.All(type => type.IsObject) || this.ContainerOf(types[0]) is not { } first)
      return types[0];

    return first.Supers.Select(ReferenceOf).FirstOrDefault(candidate => types.All(type => type.IsAssignableTo(candidate))) ?? types[0];
  }

  #region Type tests and casts

  /// <summary>The class or interface a type test or a cast names.</summary>
  private IrType TestedType(KTypeRef type) {
    var tested = this.TypeOf(type with { Nullable = false });
    return tested.IsObject ? tested : throw Refuse(KotlinFrontend.Type, type, $"a type test or a cast to {this.An(tested)} is outside the imported subset: it tests classes and interfaces");
  }

  /// <summary><c>x is T</c> and <c>x !is T</c>: false for <c>null</c>, unless the type is nullable.</summary>
  private IrExpr TypeTest(IrExpr value, KTypeRef type, bool negated, KNode at) {
    var target = this.TestedType(type);
    IrExpr test;
    if (value.Type.IsOptional) {
      var held = this.Once(value, "tested");
      test = new IrConditional(new IrIsNone(held), new IrConst(IrType.Bool, type.Nullable ? 1 : 0), new IrTypeTest(new IrUnwrap(held), target));
    } else {
      test = value.Type.IsObject ? new IrTypeTest(value, target) : throw Refuse(KotlinFrontend.Type, at, $"a type test of {this.An(value)} is outside the imported subset");
    }

    return negated ? new IrUnary(IrUnaryOp.LogicalNot, test) : test;
  }

  /// <summary>
  /// <c>x as T</c>, which throws <c>ClassCastException</c> where <c>x</c> is no <c>T</c>; <c>x as? T</c>,
  /// which is <c>null</c> there; <c>x as T?</c>, which keeps <c>null</c>. <c>null as T?</c> and
  /// <c>null as? T</c> are a null of <c>T?</c> wherever the cast stands; <c>null as T</c> of a
  /// non-nullable <c>T</c> throws a <c>NullPointerException</c> on the JVM and is refused.
  /// </summary>
  private IrExpr Cast(KAs cast) {
    // The cast of null names no class to test, so it needs no object type and stands where any expression does.
    if (cast.Value is KNull) {
      if (!cast.Type.Nullable && !cast.Safe)
        throw Refuse(KotlinFrontend.Type, cast, $"null as {cast.Type.Name}, which throws a NullPointerException on the JVM, is outside the imported subset");

      return new IrNone(Nullable(this.TypeOf(cast.Type), cast));
    }

    var target = this.TestedType(cast.Type);
    var value = this.Expression(cast.Value, null);
    if (!value.Type.IsObject && !(value.Type.IsOptional && value.Type.Underlying!.IsObject))
      throw Refuse(KotlinFrontend.Type, cast, $"a cast of {this.An(value)} is outside the imported subset");

    if (!cast.Safe && !cast.Type.Nullable)
      return new IrCast(target, this.Value(value));

    var held = this.Once(value, "cast");
    var reference = held.Type.IsOptional ? new IrUnwrap(held) : held;
    var some = new IrSome(new IrCast(target, reference));
    var none = new IrNone(IrType.Optional(target));
    if (cast.Safe) {
      IrExpr test = new IrTypeTest(reference, target);
      if (held.Type.IsOptional)
        test = new IrConditional(new IrIsNone(held), new IrConst(IrType.Bool, 0), test);

      return new IrConditional(test, some, none);
    }

    return held.Type.IsOptional ? new IrConditional(new IrIsNone(held), none, some) : some;
  }

  #endregion

  #region Smart casts

  /// <summary>The types a condition proves its variables to have where it holds (<paramref name="holds"/>) or where it does not.</summary>
  private List<(string Name, IrType Type)> Proven(KExpression condition, bool holds) {
    switch (condition) {
      case KIs { Value: KName { Name: var name } } test when test.Negated != holds && this.ProvenType(test.Type) is { } type:
        return [(name, type)];
      case KBinary { Operator: "&&" } both when holds:
        return [.. this.Proven(both.Left, true), .. this.Proven(both.Right, true)];
      case KBinary { Operator: "||" } either when !holds:
        return [.. this.Proven(either.Left, false), .. this.Proven(either.Right, false)];
      case KPrefix { Operator: "!" } not:
        return this.Proven(not.Operand, !holds);
      default:
        return [];
    }
  }

  /// <summary>The class or interface a type names, or <see langword="null"/> for any other type, which no smart cast here concerns.</summary>
  private IrType? ProvenType(KTypeRef type) => this.TypeNamed(type.Name) is { Class: not null, Enum: null } container && !type.Nullable ? ReferenceOf(container) : null;

  /// <summary>Runs a step with what a condition proves in force.</summary>
  private T Narrowed<T>(IReadOnlyList<(string Name, IrType Type)> proven, Func<T> step) {
    var count = this._narrowings.Count;
    this._narrowings.AddRange(proven);
    try {
      return step();
    } finally {
      this._narrowings.RemoveRange(count, this._narrowings.Count - count);
    }
  }

  private void Narrowed(IReadOnlyList<(string Name, IrType Type)> proven, Action step) => this.Narrowed(proven, () => {
    step();
    return 0;
  });

  /// <summary>What the conditions of a branch of a <c>when</c> prove: <c>is T -&gt;</c> of a subject that is a variable, or a condition without a subject.</summary>
  private List<(string Name, IrType Type)> Proven(KWhenEntry entry, bool hasSubject) => (this._leftOver.TryGetValue(entry, out var left) ? [left] : entry.Conditions) switch {
    [KWhenIs { Negated: false } test] when this._whenSubject is { } name && this.ProvenType(test.Type) is { } type => [(name, type)],
    [var condition] when !hasSubject => this.Proven(condition, true),
    _ => []
  };

  /// <summary>
  /// A receiver as the type a smart cast proved it to have, where the member is one of that type and
  /// not of the receiver's own: a variable tested with <c>is</c>, which kotlinc then lets reach it.
  /// </summary>
  private IrExpr Narrow(KExpression source, IrExpr receiver, string member) {
    if (source is not KName { Name: var name } || this.ContainerOf(receiver.Type) is not { } own || MemberOf(own, member) is not null || this.MethodsOf(own, member) is not null)
      return receiver;

    for (var index = this._narrowings.Count - 1; index >= 0; --index)
      if (this._narrowings[index].Name == name && this.ContainerOf(this._narrowings[index].Type) is { } narrowed
          && (MemberOf(narrowed, member) is not null || this.MethodsOf(narrowed, member) is not null))
        return new IrCast(this._narrowings[index].Type, receiver);

    return receiver;
  }

  #endregion

}
