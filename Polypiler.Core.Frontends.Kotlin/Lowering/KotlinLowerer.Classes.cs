using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  /// <summary>
  /// A scope of declarations: the file, an object or a class with its companion. Its static members -
  /// the functions and properties of the file, of an object and of a companion - are looked up by
  /// name; the instance members of a class through a receiver. The file and the object named as the
  /// file have no class of the IR: their members are the module's own.
  /// </summary>
  private sealed class Container(string name, Container? outer) {

    /// <summary>The Kotlin name, the names of the declarations around it in front: <c>Outer.Inner</c>.</summary>
    public string Name { get; } = name;

    /// <summary>The simple name.</summary>
    public string SimpleName => this.Name[(this.Name.LastIndexOf('.') + 1)..];

    public Container? Outer { get; } = outer;

    /// <summary>The class of the IR; <see langword="null"/> for the file and the module object.</summary>
    public IrClassType? Type { get; set; }

    /// <summary>The class declaration whose instances the container has, or <see langword="null"/> for an object.</summary>
    public KClass? Class { get; set; }

    /// <summary>Whether the declaration is private to the container around it.</summary>
    public bool IsPrivate { get; set; }

    public Dictionary<string, List<Signature>> Functions { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, Property> Properties { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, List<Signature>> Methods { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, InstanceProperty> Members { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, Container> Nested { get; } = new(StringComparer.Ordinal);

    /// <summary>The static members and the bodies declared into the container, in source order: its own and its companion's.</summary>
    public List<KDeclaration> Statics { get; } = [];

    public List<IrField> Fields { get; } = [];

    public List<IrMethod> IrMethods { get; } = [];

    public List<IrProperty> IrProperties { get; } = [];

    public List<IrGlobal> StaticFields { get; } = [];

    /// <summary>Whether the fields of the class were refused, so that its members are not declared.</summary>
    public bool Failed { get; set; }

    /// <summary>The primary constructor, for a class.</summary>
    public Signature? Constructor { get; set; }

    /// <summary>Whether this container is, or lies inside, another.</summary>
    public bool Within(Container other) {
      for (var container = this; container is not null; container = container.Outer)
        if (ReferenceEquals(container, other))
          return true;

      return false;
    }

  }

  /// <summary>
  /// A property of an instance: a field, or a getter without one. A <c>val</c> is written only by the
  /// constructor; a private setter only by the members of its class.
  /// </summary>
  private sealed record InstanceProperty(string Name, IrType Type, IrField? Field, IrMethod? Getter, bool Mutable, bool PrivateSetter, bool Private, Container Owner);

  /// <summary>What a signature is: a function of the module, a method, a getter or a constructor of a class.</summary>
  private enum Callable { Function, Method, Getter, Constructor }

  /// <summary>The annotations without an effect on what a program computes.</summary>
  private static readonly HashSet<string> _inertAnnotations = new(StringComparer.Ordinal) {
    "JvmStatic", "JvmField", "JvmOverloads", "JvmName", "Suppress", "SuppressWarnings", "Deprecated", "file", "kotlin.jvm.JvmStatic", "kotlin.Suppress"
  };

  /// <summary>The modifiers of a class or object the subset reads; any other is refused.</summary>
  private static readonly HashSet<string> _classModifiers = new(StringComparer.Ordinal) { "public", "internal", "private", "final", "companion" };

  /// <summary>The modifiers of a member the subset reads; any other is refused.</summary>
  private static readonly HashSet<string> _memberModifiers = new(StringComparer.Ordinal) { "public", "internal", "private", "final", "const", "inline", "operator", "infix", "tailrec" };

  private readonly Container _file = new("", null);
  private readonly List<IrTypeDeclaration> _types = [];
  private readonly Dictionary<IrClassType, Container> _byType = new(ReferenceEqualityComparer.Instance);

  /// <summary>The container whose members the body being lowered sees first.</summary>
  private Container _container = null!;

  /// <summary>The receiver of the member being lowered, or <see langword="null"/> outside an instance member.</summary>
  private IrLocal? _this;

  /// <summary>The containers the body being lowered sees, innermost first.</summary>
  private IEnumerable<Container> Containers {
    get {
      for (var container = this._container; container is not null; container = container.Outer)
        yield return container;
    }
  }

  /// <summary>Refuses an annotation that changes what a program computes.</summary>
  private static void CheckAnnotations(IEnumerable<string> annotations, KNode at) {
    foreach (var annotation in annotations)
      if (!_inertAnnotations.Contains(annotation))
        throw Refuse(KotlinFrontend.Type, at, $"the annotation '@{annotation}' is outside the imported subset");
  }

  private static void CheckModifiers(KDeclaration declaration, HashSet<string> allowed, string what) {
    if (declaration.Modifiers.FirstOrDefault(modifier => !allowed.Contains(modifier)) is { } other)
      throw Refuse(KotlinFrontend.Type, declaration, $"the modifier '{other}' of {what} is outside the imported subset");
  }

  #region Declaration

  /// <summary>
  /// Declares the objects and classes of a container, their own nested ones and the static members
  /// of each: a class of the IR for every class and every object but the module object, whose
  /// members are the module's.
  /// </summary>
  private void DeclareTypes(IReadOnlyList<KDeclaration> declarations, Container owner) {
    foreach (var declaration in declarations) {
      switch (declaration) {
        case KObject { Companion: true } companion:
          this.Guard(companion, () => {
            if (owner.Class is null)
              throw Refuse(KotlinFrontend.Type, companion, "a companion object outside a class");

            this.CheckObject(companion);
            owner.Statics.AddRange(companion.Members.Where(member => member is not (KClass or KObject)));
            this.DeclareTypes([.. companion.Members.Where(member => member is KClass or KObject)], owner);
          });
          break;
        case KObject named:
          this.Guard(named, () => {
            this.CheckObject(named);
            var container = this.Nest(owner, named.Name!, named);
            container.IsPrivate = named.Modifiers.Contains("private");
            if (!(ReferenceEquals(owner, this._file) && named.Name == this._moduleName)) {
              container.Type = new IrClassType(this.TypeName(container)) { IsSealed = true, Visibility = container.IsPrivate ? IrVisibility.Private : IrVisibility.Public };
              this.Register(container);
            }

            container.Statics.AddRange(named.Members.Where(member => member is not (KClass or KObject)));
            this.DeclareTypes([.. named.Members.Where(member => member is KClass or KObject)], container);
          });
          break;
        case KClass type:
          this.Guard(type, () => {
            this.CheckClass(type);
            var container = this.Nest(owner, type.Name, type);
            container.Class = type;
            container.IsPrivate = type.Modifiers.Contains("private");
            container.Type = new IrClassType(this.TypeName(container)) { IsSealed = true, Visibility = container.IsPrivate ? IrVisibility.Private : IrVisibility.Public };
            this.Register(container);
            foreach (var member in type.Members.Where(member => member is KObject { Companion: false } or KClass))
              this.DeclareTypes([member], container);

            foreach (var member in type.Members.OfType<KObject>().Where(member => member.Companion))
              this.DeclareTypes([member], container);
          });
          break;
      }
    }
  }

  private Container Nest(Container owner, string name, KDeclaration declaration) {
    if (owner.Nested.ContainsKey(name))
      throw Refuse(KotlinFrontend.Type, declaration, $"the name '{name}' is declared twice");

    var container = new Container(owner.Name.Length == 0 ? name : owner.Name + "." + name, owner);
    owner.Nested[name] = container;
    return container;
  }

  private void Register(Container container) {
    this._types.Add(container.Type!);
    this._byType[container.Type!] = container;
  }

  /// <summary>The name of the class of the IR: the Kotlin name with the containers' names joined by <c>_</c>, unique among the module's names.</summary>
  private string TypeName(Container container) => this.TakeName(container.Name.Replace('.', '_'));

  private void CheckObject(KObject declaration) {
    CheckAnnotations(declaration.Annotations, declaration);
    CheckModifiers(declaration, _classModifiers, "an object");
    if (declaration.Supertypes.Count > 0)
      throw Refuse(KotlinFrontend.Type, declaration.Supertypes[0], $"the supertype of the object '{declaration.Name ?? "Companion"}' is outside the imported subset");
  }

  private void CheckClass(KClass declaration) {
    CheckAnnotations(declaration.Annotations.Concat(declaration.ConstructorAnnotations), declaration);
    var kind = declaration.Modifiers.Contains("data") ? "data class" : declaration.Modifiers.Contains("enum") ? "enum class" : "class";
    if (kind != "class")
      throw Refuse(KotlinFrontend.Type, declaration, $"the {kind} '{declaration.Name}' is outside the imported subset");

    CheckModifiers(declaration, _classModifiers, $"the class '{declaration.Name}'");
    if (declaration.TypeParameters.Count > 0)
      throw Refuse(KotlinFrontend.Type, declaration, $"the generic class '{declaration.Name}' is outside the imported subset");

    if (declaration.Supertypes.Count > 0)
      throw Refuse(KotlinFrontend.Type, declaration.Supertypes[0], $"the supertype of the class '{declaration.Name}' is outside the imported subset");
  }

  /// <summary>Gives every class its fields, from the parameters of its primary constructor and the properties of its body.</summary>
  private void DeclareFields(Container container) {
    foreach (var nested in container.Nested.Values)
      this.DeclareFields(nested);

    if (container.Type is not { IsDefined: false } declared)
      return;

    if (container.Class is not { } type) {
      declared.Define([]);
      return;
    }

    try {
      this.Guard(type, () => {
        try {
          this.Fields(container, type);
        } catch {
          container.Failed = true;
          throw;
        }
      });
    } finally {
      this._this = null;
      this._container = this._file;
      if (!declared.IsDefined)
        declared.Define([]);
    }
  }

  private void Fields(Container container, KClass type) {
    this._container = container;
    foreach (var parameter in type.Constructor ?? []) {
      CheckAnnotations(parameter.Annotations, parameter);
      if (parameter.Binding is null)
        continue;

      if (parameter.Modifiers.FirstOrDefault(modifier => !_memberModifiers.Contains(modifier)) is { } modifier)
        throw Refuse(KotlinFrontend.Type, parameter, $"the modifier '{modifier}' of the property '{parameter.Name}' is outside the imported subset");

      this.AddMember(container, parameter.Name, this.TypeOf(parameter.Type), parameter.Binding == "var", parameter.Modifiers.Contains("private"), privateSetter: false, parameter);
    }

    foreach (var property in type.Members.OfType<KProperty>()) {
      CheckAnnotations(property.Annotations.Concat(property.Getter?.Annotations ?? []).Concat(property.Setter?.Annotations ?? []), property);
      CheckModifiers(property, _memberModifiers, $"the property '{property.Name}'");
      if (property.Modifiers.Contains("const"))
        throw Refuse(KotlinFrontend.Type, property, $"the const property '{property.Name}' outside an object");

      if (property.Setter is { } setter && (setter.Body is not null || setter.Expression is not null))
        throw Refuse(KotlinFrontend.Type, setter, $"a custom setter of the property '{property.Name}' is outside the imported subset");

      if (property.Getter is { Body: null, Expression: null } getterOnly)
        throw Refuse(KotlinFrontend.Type, getterOnly, $"a getter without a body of the property '{property.Name}' is outside the imported subset");

      if (property.Getter is not null && property.Initializer is not null)
        throw Refuse(KotlinFrontend.Type, property.Getter, $"the getter of the property '{property.Name}' has a backing field, which is outside the imported subset");

      if (property.Getter is not null) {
        if (property.Mutable)
          throw Refuse(KotlinFrontend.Type, property, $"the var '{property.Name}' with a getter is outside the imported subset");

        var getterType = property.Type is { } declaredType ? this.TypeOf(declaredType)
          : throw Refuse(KotlinFrontend.Function, property, $"the property '{property.Name}' has a getter without a declared type, which the frontend does not infer");
        this.AddGetter(container, property, getterType);
        continue;
      }

      if (property.Initializer is null)
        throw Refuse(KotlinFrontend.Function, property, $"the property '{property.Name}' has no initializer");

      var fieldType = property.Type is { } explicitType ? this.TypeOf(explicitType) : this.InitializerType(container, type, property);
      this.AddMember(container, property.Name, fieldType, property.Mutable, property.Modifiers.Contains("private"), property.Setter?.Modifiers.Contains("private") == true, property);
    }

    container.Type!.Define(container.Fields);
  }

  /// <summary>
  /// The type of a property of a class without a declared type: that of its initializer, which is
  /// lowered for its type alone in the scope of the constructor, where the plain parameters are visible.
  /// </summary>
  private IrType InitializerType(Container container, KClass type, KProperty property) {
    this.BeginFunction(null);
    this._container = container;
    this._this = this.NewLocal("this", IrType.Object(container.Type!), declare: false);
    return this.Probe(() => this.Scoped(() => {
      foreach (var parameter in type.Constructor ?? [])
        this.Scope.Add(parameter.Name, new Variable(this.NewLocal(parameter.Name, this.TypeOf(parameter.Type), declare: false), false));

      return this.Expression(property.Initializer!, null).Type;
    }));
  }

  private void AddMember(Container container, string name, IrType type, bool mutable, bool isPrivate, bool privateSetter, KNode at) {
    if (container.Members.ContainsKey(name))
      throw Refuse(KotlinFrontend.Function, at, $"the property '{name}' is declared twice");

    var field = new IrField(name, type, !mutable) { Visibility = isPrivate ? IrVisibility.Private : IrVisibility.Public };
    container.Fields.Add(field);
    if (!isPrivate)
      container.IrProperties.Add(new IrProperty(name, type) { BackingField = field, HasSetter = mutable });

    container.Members[name] = new InstanceProperty(name, type, field, null, mutable, privateSetter, isPrivate, container);
  }

  private void AddGetter(Container container, KProperty property, IrType type) {
    if (container.Members.ContainsKey(property.Name))
      throw Refuse(KotlinFrontend.Function, property, $"the property '{property.Name}' is declared twice");

    var isPrivate = property.Modifiers.Contains("private");
    var irName = this.TakeName($"{container.Type!.Name}.get_{property.Name}");
    var getter = new IrMethod(property.Name, irName, false) { Kind = IrMethodKind.Getter, Visibility = isPrivate ? IrVisibility.Private : IrVisibility.Public };
    container.IrMethods.Add(getter);
    container.IrProperties.Add(new IrProperty(property.Name, type) { Getter = getter, Visibility = getter.Visibility });
    container.Members[property.Name] = new InstanceProperty(property.Name, type, null, getter, false, false, isPrivate, container);
    var body = new KFunction(property.Name, [], property.Type, property.Getter!.Body, property.Getter.Expression) { At = property.At };
    this._bodies.Add(new Signature(property.Name, irName, [], [], type, !isPrivate, body) { Owner = container, Kind = Callable.Getter, Method = getter });
  }

  /// <summary>The bodies the module lowers besides the functions of the file: methods, getters and constructors, in declaration order.</summary>
  private readonly List<Signature> _bodies = [];

  /// <summary>
  /// Declares the functions of a container and of the containers inside it: those of the file and of
  /// the module object as functions of the module, those of an object or a companion as static
  /// methods, those of a class as instance methods, and the primary constructor.
  /// </summary>
  private void DeclareFunctions(Container container) {
    foreach (var function in container.Statics.OfType<KFunction>())
      this.Guard(function, () => this.DeclareFunction(function, container, instance: false));

    if (container.Class is { } type && !container.Failed) {
      foreach (var function in type.Members.OfType<KFunction>())
        this.Guard(function, () => this.DeclareFunction(function, container, instance: true));

      this.Guard(type, () => this.DeclareConstructor(container, type));
      foreach (var unsupported in type.Members.OfType<KUnsupportedDeclaration>())
        this.Guard(unsupported, () => throw Refuse(KotlinFrontend.Type, unsupported, $"the {unsupported.Kind} of the class '{type.Name}' is outside the imported subset"));
    }

    foreach (var unsupported in container.Statics.OfType<KUnsupportedDeclaration>())
      this.Guard(unsupported, () => throw Refuse(KotlinFrontend.Type, unsupported, $"the {unsupported.Kind} '{unsupported.Name}' is outside the imported subset"));

    foreach (var nested in container.Nested.Values)
      this.DeclareFunctions(nested);
  }

  private void DeclareFunction(KFunction function, Container container, bool instance) {
    CheckAnnotations(function.Annotations, function);
    if (!ReferenceEquals(container, this._file))
      CheckModifiers(function, _memberModifiers, $"the function '{function.Name}'");

    this._container = container;
    try {
      var parameters = function.Parameters.Select(parameter => this.TypeOf(parameter.Type!)).ToList();
      var result = function.Result is { } declared ? this.TypeOf(declared) : function.Expression is null ? IrType.Void
        : throw Refuse(KotlinFrontend.Function, function, $"the function '{function.Name}' has an expression body without a declared result type, which the frontend does not infer");
      var table = instance ? container.Methods : container.Functions;
      if (!table.TryGetValue(function.Name, out var overloads))
        table[function.Name] = overloads = [];

      if (overloads.Any(other => other.Parameters.SequenceEqual(parameters)))
        throw Refuse(KotlinFrontend.Function, function, $"the function '{function.Name}' is declared twice with the same parameters");

      var stem = container.Type is { } owner ? $"{owner.Name}.{function.Name}" : function.Name;
      var irName = this.TakeName(overloads.Count == 0 ? stem : stem + "_" + string.Join("_", parameters.Select(type => type.ToString())));
      var isPublic = !function.Modifiers.Contains("private");
      IrMethod? method = null;
      if (container.Type is not null) {
        method = new IrMethod(function.Name, irName, !instance) { Visibility = isPublic ? IrVisibility.Public : IrVisibility.Private };
        container.IrMethods.Add(method);
      }

      overloads.Add(new Signature(function.Name, irName, parameters, [.. function.Parameters.Select(parameter => parameter.Default)], result, isPublic, function) {
        Owner = container, Kind = method is null ? Callable.Function : Callable.Method, Method = method
      });
    } finally {
      this._container = this._file;
    }
  }

  /// <summary>The primary constructor of a class: its parameters, then the properties and <c>init</c> blocks of the body in declaration order.</summary>
  private void DeclareConstructor(Container container, KClass type) {
    this._container = container;
    try {
      var parameters = (type.Constructor ?? []).Select(parameter => new KParameter(parameter.Name, parameter.Type, parameter.Default) { At = parameter.At }).ToList();
      var types = parameters.Select(parameter => this.TypeOf(parameter.Type!)).ToList();
      var irName = this.TakeName(container.Type!.Name + ".ctor");
      var creator = new IrConstructor(irName);
      var body = new KFunction("<init>", parameters, null, new KBlock([]), null) { At = type.At };
      container.Constructor = new Signature(type.Name, irName, types, [.. parameters.Select(parameter => parameter.Default)], IrType.Void, true, body) {
        Owner = container, Kind = Callable.Constructor, Creator = creator
      };
    } finally {
      this._container = this._file;
    }
  }

  /// <summary>Gives every class of a container its members, once the signatures are declared.</summary>
  private void DefineMembers(Container container) {
    if (container.Type is { HasMembers: false } type)
      type.DefineMembers(container.Constructor?.Creator is { } creator ? [creator] : [], container.IrMethods, container.IrProperties, container.StaticFields);

    foreach (var nested in container.Nested.Values)
      this.DefineMembers(nested);
  }

  /// <summary>The containers in declaration order: the file, then each one before those inside it.</summary>
  private IEnumerable<Container> AllContainers(Container container) {
    yield return container;
    foreach (var nested in container.Nested.Values)
      foreach (var inner in this.AllContainers(nested))
        yield return inner;
  }

  #endregion

  #region Static properties

  /// <summary>
  /// The static properties of the objects and companions, in declaration order: in the file and the
  /// module object constants and globals of the module, as the file's own properties are; in any other
  /// object or companion static fields of its class.
  /// </summary>
  private void LowerStatics(Container container) {
    foreach (var property in container.Statics.OfType<KProperty>())
      this.Guard(property, () => {
        CheckAnnotations(property.Annotations, property);
        CheckModifiers(property, _memberModifiers, $"the property '{property.Name}'");
        if (property.Getter is not null || property.Setter is not null)
          throw Refuse(KotlinFrontend.Type, (KNode?)property.Getter ?? property.Setter!, $"an accessor of the property '{property.Name}' of an object is outside the imported subset");

        this._container = container;
        try {
          this.LowerProperty(property, container);
        } finally {
          this._container = this._file;
        }
      });

    foreach (var nested in container.Nested.Values)
      this.LowerStatics(nested);
  }

  #endregion

  #region Bodies

  /// <summary>
  /// The body of a constructor: the parameters that are properties stored, then the initializers of
  /// the properties and the <c>init</c> blocks in the order they stand in.
  /// </summary>
  private void ConstructorBody(Container container, IrLocal self, IReadOnlyList<IrLocal> parameters, List<IrStmt> body) {
    var type = container.Class!;
    for (var index = 0; index < parameters.Count; ++index)
      if (type.Constructor![index].Binding is not null)
        body.Add(new IrFieldStore(new IrLocalRef(self), container.Members[type.Constructor[index].Name].Field!, new IrLocalRef(parameters[index])));

    foreach (var member in type.Members) {
      switch (member) {
        case KProperty { Getter: null, Initializer: { } initializer } property: {
          var field = container.Members[property.Name].Field!;
          var value = this.Coerce(this.Expression(initializer, field.Type), field.Type, initializer);
          this.Flush(body);
          body.Add(new IrFieldStore(new IrLocalRef(self), field, value));
          break;
        }
        case KInit init:
          this.Block(init.Body, body);
          break;
      }
    }
  }

  #endregion

  #region Members

  /// <summary>The receiver through which the body being lowered reaches the instance members of a class: <c>this</c> where the body is a member of it.</summary>
  private IrExpr? ThisOf(Container container)
    => this._this is { } self && self.Type.ClassType is { } type && ReferenceEquals(type, container.Type) ? new IrLocalRef(self) : null;

  /// <summary>The container of a class of the IR.</summary>
  private Container? ContainerOf(IrType type) => type.ClassType is { } declared && this._byType.TryGetValue(declared, out var container) ? container : null;

  /// <summary>The object or class a name or a qualified name stands for, where no variable or property of that name hides it.</summary>
  private Container? StaticContainer(KExpression expression) {
    switch (expression) {
      case KName { Name: var name } when this.Scope.Find(name) is null && !this.IsValueName(name):
        foreach (var container in this.Containers) {
          if (container.Nested.TryGetValue(name, out var nested))
            return nested;

          if (container.SimpleName == name && !ReferenceEquals(container, this._file))
            return container;
        }

        return null;
      case KMember { Safe: false, Receiver: var receiver, Name: var name } when this.StaticContainer(receiver) is { } outer:
        return outer.Nested.GetValueOrDefault(name);
      default:
        return null;
    }
  }

  /// <summary>Whether a name is a property the body sees, which hides a class or object of the name.</summary>
  private bool IsValueName(string name) => this.Containers.Any(container => container.Properties.ContainsKey(name) || container.Members.ContainsKey(name) && this.ThisOf(container) is not null);

  /// <summary>Refuses a private member reached from outside its container.</summary>
  private void CheckAccess(bool isPrivate, Container owner, string name, KNode at) {
    if (isPrivate && !this._container.Within(owner))
      throw Refuse(KotlinFrontend.Function, at, $"'{name}' is private in '{owner.Name}'");
  }

  /// <summary>The value of a property of an instance: its field, or a call of its getter.</summary>
  private IrExpr Read(InstanceProperty member, IrExpr target, KNode at) {
    this.CheckAccess(member.Private, member.Owner, member.Name, at);
    return member.Field is { } field ? new IrFieldLoad(target, field) : new IrMethodCall(member.Type, member.Getter!, target, []);
  }

  /// <summary>The value of a static property of a container.</summary>
  private IrExpr ReadStatic(Property property, Container owner, string name, KNode at) {
    this.CheckAccess(property.IsPrivate, owner, name, at);
    return property.Constant is { } constant ? new IrConstRef(constant) : new IrGlobalRef(property.Global!);
  }

  /// <summary>The place a property of an instance is: its type and the statement that stores a value into it.</summary>
  private (IrType Type, Func<IrExpr, IrStmt> Store) MemberPlace(InstanceProperty member, IrExpr target, KNode at) {
    this.CheckAccess(member.Private, member.Owner, member.Name, at);
    if (!member.Mutable || member.Field is null)
      throw Refuse(KotlinFrontend.Function, at, $"'{member.Name}' is a val and cannot be reassigned");

    this.CheckAccess(member.PrivateSetter, member.Owner, member.Name + "'s setter", at);
    var field = member.Field;
    return (member.Type, value => new IrFieldStore(target, field, value));
  }

  /// <summary>The place a static property is.</summary>
  private (IrType Type, Func<IrExpr, IrStmt> Store) StaticPlace(Property property, Container owner, string name, KNode at) {
    this.CheckAccess(property.IsPrivate, owner, name, at);
    if (!property.Mutable)
      throw Refuse(KotlinFrontend.Function, at, $"'{name}' is a val and cannot be reassigned");

    var global = property.Global!;
    return (global.Type, value => new IrGlobalAssign(global, value));
  }

  /// <summary>A name the body sees that is a property: of the instance through <c>this</c>, of a container, or <see langword="null"/>.</summary>
  private IrExpr? PropertyName(KName name) {
    foreach (var container in this.Containers) {
      if (container.Members.TryGetValue(name.Name, out var member) && this.ThisOf(container) is { } self)
        return this.Read(member, self, name);

      if (container.Properties.TryGetValue(name.Name, out var property))
        return this.ReadStatic(property, container, name.Name, name);
    }

    return null;
  }

  /// <summary>The place a name the body sees is, or <see langword="null"/>.</summary>
  private (IrType Type, Func<IrExpr, IrStmt> Store)? PropertyPlace(KName name) {
    foreach (var container in this.Containers) {
      if (container.Members.TryGetValue(name.Name, out var member) && this.ThisOf(container) is { } self)
        return this.MemberPlace(member, self, name);

      if (container.Properties.TryGetValue(name.Name, out var property))
        return this.StaticPlace(property, container, name.Name, name);
    }

    return null;
  }

  /// <summary><c>Owner.name</c> as a property of an object or a class, or <see langword="null"/> where the receiver names none.</summary>
  private IrExpr? StaticMemberRead(KMember member) {
    if (this.StaticContainer(member.Receiver) is not { } owner)
      return null;

    return owner.Properties.TryGetValue(member.Name, out var property)
      ? this.ReadStatic(property, owner, member.Name, member)
      : throw Refuse(KotlinFrontend.Function, member, $"'{owner.Name}' has no property '{member.Name}'");
  }

  /// <summary><c>receiver.name</c> as a property of an instance, or <see langword="null"/> where the receiver is no instance of a class.</summary>
  private IrExpr? InstanceMemberRead(IrExpr receiver, KMember member) {
    if (this.ContainerOf(receiver.Type) is not { } container)
      return null;

    return container.Members.TryGetValue(member.Name, out var found)
      ? this.Read(found, receiver, member)
      : throw Refuse(KotlinFrontend.Function, member, $"the class '{container.Name}' has no property '{member.Name}'");
  }

  /// <summary>The place <c>receiver.name</c> is - its type, the store into it and the read of it - or <see langword="null"/> where the receiver is no object, class or instance.</summary>
  private (IrType Type, Func<IrExpr, IrStmt> Store, Func<IrExpr> Load)? MemberPlace(KMember member, bool once) {
    if (member.Safe)
      return null;

    if (this.StaticContainer(member.Receiver) is { } owner) {
      if (!owner.Properties.TryGetValue(member.Name, out var property))
        throw Refuse(KotlinFrontend.Function, member, $"'{owner.Name}' has no property '{member.Name}'");

      var (type, store) = this.StaticPlace(property, owner, member.Name, member);
      return (type, store, () => this.ReadStatic(property, owner, member.Name, member));
    }

    var receiver = this.Expression(member.Receiver, null);
    if (this.ContainerOf(receiver.Type) is not { } container)
      return null;

    if (!container.Members.TryGetValue(member.Name, out var found))
      throw Refuse(KotlinFrontend.Function, member, $"the class '{container.Name}' has no property '{member.Name}'");

    var target = once ? this.Once(receiver, "receiver") : receiver;
    var (memberType, memberStore) = this.MemberPlace(found, target, member);
    return (memberType, memberStore, () => this.Read(found, target, member));
  }

  /// <summary>A call by a simple name of a method of the instance, a function of a container or a constructor, or <see langword="null"/>.</summary>
  private IrExpr? ContainerCall(string name, KCall call) {
    foreach (var container in this.Containers) {
      if (container.Methods.TryGetValue(name, out var methods) && this.ThisOf(container) is { } self)
        return this.UserCall(name, methods, call, self);

      if (container.Functions.TryGetValue(name, out var functions))
        return this.UserCall(name, functions, call, null);

      if (container.Nested.TryGetValue(name, out var nested))
        return this.Construct(nested, call);
    }

    return null;
  }

  /// <summary>A call of the constructor of a class.</summary>
  private IrExpr Construct(Container type, KCall call) {
    if (type.Constructor is not { } constructor)
      throw Refuse(KotlinFrontend.Type, call, type.Failed ? $"the class '{type.Name}' is outside the imported subset" : $"the object '{type.Name}' is no class and has no constructor");

    this.CheckAccess(type.IsPrivate, type.Outer!, type.Name, call);
    return this.UserCall(type.Name, [constructor], call, null);
  }

  /// <summary><c>Owner.f(…)</c> as a call of a function of an object or a class, or of a nested class's constructor; <see langword="null"/> where the receiver names none.</summary>
  private IrExpr? StaticMemberCall(KMember member, KCall call) {
    if (this.StaticContainer(member.Receiver) is not { } owner)
      return null;

    if (owner.Functions.TryGetValue(member.Name, out var functions))
      return this.UserCall(member.Name, functions, call, null);

    if (owner.Nested.TryGetValue(member.Name, out var nested))
      return this.Construct(nested, call);

    throw Refuse(KotlinFrontend.Function, call, $"'{owner.Name}' has no function '{member.Name}'");
  }

  /// <summary><c>receiver.f(…)</c> as a call of a method of an instance, or <see langword="null"/> where the receiver is no instance of a class.</summary>
  private IrExpr? InstanceMemberCall(IrExpr receiver, KMember member, KCall call) {
    if (this.ContainerOf(receiver.Type) is not { } container)
      return null;

    return container.Methods.TryGetValue(member.Name, out var methods)
      ? this.UserCall(member.Name, methods, call, receiver)
      : throw Refuse(KotlinFrontend.Function, call, $"the class '{container.Name}' has no function '{member.Name}'");
  }

  /// <summary>A call of a signature: of a function of the module, a method on its receiver, or a constructor.</summary>
  private IrExpr Invoke(Signature signature, IrExpr? receiver, List<IrExpr> arguments, KNode at) {
    this.CheckAccess(!signature.IsPublic, signature.Owner, signature.Name, at);
    return signature.Kind switch {
      Callable.Constructor => new IrNew(IrType.Object(signature.Owner.Type!), signature.Creator!, arguments),
      Callable.Method => new IrMethodCall(signature.Result, signature.Method!, signature.Method!.IsStatic ? null : receiver, arguments),
      _ => new IrCall(signature.IrName, signature.Result, arguments)
    };
  }

  #endregion

}
