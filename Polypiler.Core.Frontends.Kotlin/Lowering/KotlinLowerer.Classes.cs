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

    /// <summary>The simple name: of an instantiation of a generic class the generic class's.</summary>
    public string SimpleName => this.GenericName ?? this.Name[(this.Name.LastIndexOf('.') + 1)..];

    /// <summary>The name of the generic class an instantiation is one of, or <see langword="null"/>.</summary>
    public string? GenericName { get; init; }

    /// <summary>The type an instantiation of a generic class is, <c>Place&lt;String&gt;</c>, its arguments the canonical types (<see cref="Canonical"/>); <see langword="null"/> for any other.</summary>
    public KTypeRef? Reference { get; init; }

    /// <summary>The types the type parameters of an instantiation stand for, by name; empty for any other.</summary>
    public IReadOnlyDictionary<string, KTypeRef> TypeArguments { get; init; } = new Dictionary<string, KTypeRef>(StringComparer.Ordinal);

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

    /// <summary>The properties without an initializer that an <c>init</c> block assigns, which its constructor stores once.</summary>
    public HashSet<string> AssignedInInit { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, Container> Nested { get; } = new(StringComparer.Ordinal);

    /// <summary>The static members and the bodies declared into the container, in source order: its own and its companion's.</summary>
    public List<KDeclaration> Statics { get; } = [];

    public List<IrField> Fields { get; } = [];

    public List<IrMethod> IrMethods { get; } = [];

    /// <summary>The generic functions declared into the container, by name, and whether each is a method of its instances (#2565).</summary>
    public Dictionary<string, (KFunction Function, bool Instance)> Generics { get; } = new(StringComparer.Ordinal);

    public List<IrProperty> IrProperties { get; } = [];

    public List<IrGlobal> StaticFields { get; } = [];

    /// <summary>The enum of the IR of an enum class, whose values are the ordinals of its entries.</summary>
    public IrEnumType? Enum { get; set; }

    /// <summary>The properties of the primary constructor of an enum class: each entry's constant value, by name.</summary>
    public Dictionary<string, (IrType Type, IrExpr[] Values)> EnumProperties { get; } = new(StringComparer.Ordinal);

    /// <summary>The properties of the body of an enum class, each the function of its getter, by name.</summary>
    public Dictionary<string, KFunction> EnumGetters { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether the fields of the class were refused, so that its members are not declared.</summary>
    public bool Failed { get; set; }

    /// <summary>The primary constructor, for a class.</summary>
    public Signature? Constructor { get; set; }

    /// <summary>The interface of the IR, for an interface.</summary>
    public IrInterfaceType? Interface { get; set; }

    /// <summary>The supertypes the declaration names, <c>: B(…), I</c>.</summary>
    public IReadOnlyList<KSupertype> Supertypes { get; set; } = [];

    /// <summary>The class it derives from, or <see langword="null"/>.</summary>
    public Container? Base { get; set; }

    /// <summary>The exception class of the IR's library it derives from in the place of a class of the module (#2699), or <see langword="null"/>.</summary>
    public IrClassType? LibraryBase { get; set; }

    /// <summary>The interfaces it names as implemented or, for an interface, extended.</summary>
    public List<Container> Interfaces { get; } = [];

    /// <summary>The members of wider interfaces an interface declares again, each with the default body it has here, or <see langword="null"/> (#5010).</summary>
    public Dictionary<IrMethod, Signature?> Redeclared { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The element type of the <c>Comparator</c> it implements (#3191), or <see langword="null"/>.</summary>
    public IrType? Compared { get; set; }

    /// <summary>Whether classes may derive from it: an <c>open</c>, <c>abstract</c> or <c>sealed</c> class, or an interface.</summary>
    public bool IsOpen { get; set; }

    /// <summary>Whether it has no instances of its own: an <c>abstract</c> or <c>sealed</c> class, or an interface.</summary>
    public bool IsAbstract { get; set; }

    /// <summary>Whether its subtypes are those of the module alone, which a <c>when</c> over them names exhaustively: a <c>sealed</c> class or interface.</summary>
    public bool IsSealedHierarchy { get; set; }

    /// <summary>The class or interface itself, then its base classes, then every interface any of them implements, each once.</summary>
    public IEnumerable<Container> Supers {
      get {
        var seen = new HashSet<Container>(ReferenceEqualityComparer.Instance);
        var lineage = new List<Container>();
        for (var type = this; type is not null && seen.Add(type); type = type.Base) {
          lineage.Add(type);
          yield return type;
        }

        var pending = new Queue<Container>(lineage.SelectMany(type => type.Interfaces));
        while (pending.TryDequeue(out var next)) {
          if (!seen.Add(next))
            continue;

          yield return next;
          foreach (var inherited in next.Interfaces)
            pending.Enqueue(inherited);
        }
      }
    }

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
  private sealed record InstanceProperty(string Name, IrType Type, IrField? Field, IrMethod? Getter, bool Mutable, bool PrivateSetter, bool Private, Container Owner) {

    /// <summary>The setter of a computed <c>var</c>, which every store calls (#2566).</summary>
    public IrMethod? Setter { get; init; }

  }

  /// <summary>What a signature is: a function of the module, a method, a getter or a constructor of a class, a member function of an enum class (a function of the module whose first parameter is the receiver).</summary>
  private enum Callable { Function, Method, Getter, Constructor, EnumMethod, DefaultMethod, Extension }

  /// <summary>The annotations without an effect on what a program computes.</summary>
  private static readonly HashSet<string> _inertAnnotations = new(StringComparer.Ordinal) {
    "JvmStatic", "JvmField", "JvmOverloads", "JvmName", "Suppress", "SuppressWarnings", "Deprecated", "file", "kotlin.jvm.JvmStatic", "kotlin.Suppress",
    "OptIn", "kotlin.OptIn", "androidx.annotation.OptIn", "Throws", "kotlin.Throws", "kotlin.jvm.Throws",
    "PublishedApi", "kotlin.PublishedApi", "JvmSynthetic", "kotlin.jvm.JvmSynthetic", "JvmWildcard", "JvmSuppressWildcards", "Strictfp", "kotlin.jvm.Strictfp",
    "SinceKotlin", "Keep", "VisibleForTesting", "RequiresApi", "ChecksSdkIntAtLeast", "CallSuper", "CheckResult", "MainThread", "WorkerThread", "UiThread",
    "AnyThread", "Nullable", "NonNull"
  };

  /// <summary>The annotation of a volatile property, whose field or global the IR marks volatile (#2362).</summary>
  private static readonly HashSet<string> _volatileAnnotations = new(StringComparer.Ordinal) { "Volatile", "kotlin.jvm.Volatile" };

  /// <summary>The annotation of a synchronized function: a monitor on the receiver of a member function (#2362), a warning that the lock is dropped anywhere else.</summary>
  private static readonly HashSet<string> _droppedAnnotations = new(StringComparer.Ordinal) { "Synchronized", "kotlin.jvm.Synchronized" };

  /// <summary>Whether annotations make a property volatile.</summary>
  private static bool IsVolatile(IEnumerable<string> annotations) => annotations.Any(_volatileAnnotations.Contains);

  /// <summary>
  /// Whether the lock of a function is dropped, with a warning: it is <c>@Synchronized</c> but no member of a class, so it has
  /// no instance to hold the monitor of - a function of the file, an object or a companion, an extension.
  /// </summary>
  private static bool Unlocked(KFunction function, Container container, bool instance)
    => IsSynchronized(function.Annotations) && !(instance && container.Type is not null && function.Receiver is null);

  /// <summary>Whether annotations make a function synchronized.</summary>
  private static bool IsSynchronized(IEnumerable<string> annotations) => annotations.Any(_droppedAnnotations.Contains);

  /// <summary>The modifiers of a class or object the subset reads; any other is refused.</summary>
  private static readonly HashSet<string> _classModifiers = new(StringComparer.Ordinal) { "public", "internal", "private", "final", "companion", "enum", "data", "open", "abstract", "sealed" };

  /// <summary>The modifiers of a member the subset reads; any other is refused.</summary>
  private static readonly HashSet<string> _memberModifiers = new(StringComparer.Ordinal) { "public", "internal", "private", "final", "const", "inline", "operator", "infix", "tailrec", "open", "abstract", "override" };

  private readonly Container _file = new("", null);
  private readonly List<IrTypeDeclaration> _types = [];
  private readonly Dictionary<IrClassType, Container> _byType = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrEnumType, Container> _byEnum = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<IrInterfaceType, Container> _byInterface = new(ReferenceEqualityComparer.Instance);

  /// <summary>The container whose members the body being lowered sees first.</summary>
  private Container _container = null!;

  /// <summary>The receiver of the member being lowered, or <see langword="null"/> outside an instance member.</summary>
  private IrLocal? _this;

  /// <summary>The containers the body being lowered sees, innermost first.</summary>
  private IEnumerable<Container> Containers {
    get {
      // The body of an extension of a class sees the class's members first, through its receiver.
      if (this._extended is { } extended)
        yield return extended;

      // The body of a function sees the classes declared in it before any other.
      if (this.LocalScope is { } local)
        yield return local;

      for (var container = this._container; container is not null; container = container.Outer) {
        // What the file imports by its name wins over the declarations at the top of the files (#4320).
        if (ReferenceEquals(container, this._file) && this.Imported is { } imported)
          yield return imported;

        if (!ReferenceEquals(container, this._extended))
          yield return container;
      }
    }
  }

  /// <summary>
  /// Drops the annotations of a declaration. Those that change nothing a program computes
  /// (<c>@OptIn</c>, <c>@Throws</c> …) go silently; <c>@Volatile</c> marks the field or global of its property (#2362).
  /// <c>@Synchronized</c> of a function is the function's to lower (<paramref name="function"/>); on anything else it is
  /// kept with a warning that its lock is dropped. Any other (<c>@Serializable</c>, <c>@Inject</c>, one of the program)
  /// goes with a warning that what it means is dropped.
  /// </summary>
  private void CheckAnnotations(IEnumerable<string> annotations, KNode at, bool function = false) {
    foreach (var annotation in annotations)
      if (_droppedAnnotations.Contains(annotation)) {
        if (!function)
          this.Report(KotlinFrontend.DroppedGuarantee, at.At, $"the lock of '@{annotation}' is dropped: the translated code does not synchronize");
      } else if (!_inertAnnotations.Contains(annotation) && !_volatileAnnotations.Contains(annotation))
        this.Report(KotlinFrontend.DroppedGuarantee, at.At, $"the annotation '@{annotation}' is dropped: the translated code does nothing it would generate or mean");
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
            if (companion.Modifiers.Contains("private"))
              this._privateStatics.UnionWith(companion.Members.OfType<KProperty>());
            this.DeclareTypes([.. companion.Members.Where(member => member is KClass or KObject)], owner);
          });
          break;
        case KObject named:
          this.Guard(named, () => {
            this.CheckObject(named);
            var container = this.Nest(owner, named.Name!, named);
            container.IsPrivate = named.Modifiers.Contains("private");
            if (!(ReferenceEquals(owner, this._file) && named.Name == this._moduleName)) {
              container.Type = new IrClassType(this.TypeName(container)) { IsSealed = true, Visibility = this.VisibilityOf(container) };
              this.NestIn(container.Type, owner, named.Name!);
              this.Register(container);
            }

            container.Statics.AddRange(named.Members.Where(member => member is not (KClass or KObject)));
            this.DeclareTypes([.. named.Members.Where(member => member is KClass or KObject)], container);
          });
          break;
        case KClass { TypeParameters.Count: > 0 } generic:
          this.Guard(generic, () => this.DeclareTemplate(generic, owner));
          break;
        case KClass type:
          this.Guard(type, () => {
            this.CheckClass(type);
            var container = this.Nest(owner, type.Name, type);
            container.Class = type;
            container.IsPrivate = type.Modifiers.Contains("private");
            container.Supertypes = type.Supertypes;
            container.IsSealedHierarchy = type.Modifiers.Contains("sealed");
            container.IsAbstract = type.IsInterface || type.Modifiers.Contains("abstract") || container.IsSealedHierarchy;
            container.IsOpen = container.IsAbstract || type.Modifiers.Contains("open");
            if (type.Modifiers.Contains("enum")) {
              container.Enum = new IrEnumType(this.TypeName(container), IrType.I32, [.. type.Entries.Select((entry, ordinal) => new IrEnumMember(entry.Name, ordinal))]) { IsPublic = !container.IsPrivate };
              this.NestIn(container.Enum, owner, type.Name);
              this._types.Add(container.Enum);
              this._byEnum[container.Enum] = container;
            } else if (type.IsInterface) {
              container.Interface = new IrInterfaceType(this.TypeName(container)) { Visibility = this.VisibilityOf(container) };
              this.NestIn(container.Interface, owner, type.Name);
              this._types.Add(container.Interface);
              this._byInterface[container.Interface] = container;
            } else {
              container.Type = new IrClassType(this.TypeName(container)) {
                IsSealed = !container.IsOpen, IsAbstract = container.IsAbstract, Visibility = this.VisibilityOf(container)
              };
              if (!this._objectTypes.Contains(type))
                this.NestIn(container.Type, owner, type.Name);

              this.Register(container);
            }

            foreach (var member in type.Members.Where(member => member is KObject { Companion: false } or KClass))
              this.DeclareTypes([member], container);

            foreach (var member in type.Members.OfType<KObject>().Where(member => member.Companion))
              this.DeclareTypes([member], container);
          });
          break;
      }
    }
  }

  /// <summary>
  /// Places a declaration where Kotlin declares it (#2601): inside the class, the object or the
  /// interface around it, or inside the class of the module where that is the object the module is
  /// named after; one of the file or of an enum class stands on its own.
  /// </summary>
  private void NestIn(IrTypeDeclaration declaration, Container owner, string name) {
    // A class declared in a function is one of the module named after the function (#2683), not nested.
    if (ReferenceEquals(owner, this._file) || owner.Enum is not null || this._localScopes.ContainsValue(owner))
      return;

    var module = ReferenceEquals(owner.Outer, this._file) && owner.Class is null && owner.Type is null && owner.Interface is null;
    if (((IrTypeDeclaration?)owner.Type ?? owner.Interface) is { } outer)
      declaration.Nest(new IrNesting(name, outer));
    else if (module)
      declaration.Nest(new IrNesting(name, null));
  }

  /// <summary>The properties of private companion objects, which are private to the class in a target that has its statics in it (#2601).</summary>
  private readonly HashSet<KProperty> _privateStatics = new(ReferenceEqualityComparer.Instance);

  /// <summary>Who may name a class: a private one of the file is the file's, which is the module's in a target without files of their own.</summary>
  private IrVisibility VisibilityOf(Container container)
    => !container.IsPrivate ? IrVisibility.Public
      : ReferenceEquals(container.Outer, this._file) || container.Class is { } declared && this._objectTypes.Contains(declared) ? IrVisibility.Internal : IrVisibility.Private;

  /// <summary>
  /// Who may use a private member of a class or an object: the class alone, or the module where code
  /// inside it that the lowering puts in a class of its own may use it as Kotlin lets it - an object
  /// expression, a local class, or a local function, which is a function of the module (#2717).
  /// </summary>
  private IrVisibility Hidden(Container container) {
    if (!this._opened.TryGetValue(container, out var opened)) {
      // A nested class stays nested in the class around it (#2601) and reads its private members as
      // they are. The walker does not enter a class: its members are walked one by one.
      // An extension function of the class is a function of the module that reads them through its instance (#4301).
      var members = container.Class is { } declared ? declared.Members.Cast<KNode>() : container.Statics.Cast<KNode>();
      opened = members.Any(node => node is KFunction { Receiver: not null }
        || KotlinAstWalker.Descendants(node).Any(pair => pair.Node is KObjectExpression or KLocalFunction or KLocalClass));
      this._opened[container] = opened;
    }

    return opened ? IrVisibility.Internal : IrVisibility.Private;
  }

  /// <summary>Whether a class or an object holds code the lowering puts in another class, by the container.</summary>
  private readonly Dictionary<Container, bool> _opened = [];

  private Container Nest(Container owner, string name, KDeclaration declaration) {
    if (owner.Nested.ContainsKey(name) || ReferenceEquals(owner, this._file) && this._classTemplates.ContainsKey(name))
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
    if (declaration.Modifiers.Contains("data")) {
      if (declaration.Constructor is not [_, ..] parameters)
        throw Refuse(KotlinFrontend.Type, declaration, $"the data class '{declaration.Name}' needs a parameter of its primary constructor");

      if (parameters.FirstOrDefault(parameter => parameter.Binding is null) is { } plain)
        throw Refuse(KotlinFrontend.Type, plain, $"the parameter '{plain.Name}' of the data class '{declaration.Name}' is no val or var");
    }

    if (declaration.Entries.FirstOrDefault(entry => entry.HasBody) is { } bodied)
      throw Refuse(KotlinFrontend.Type, bodied, $"the entry '{bodied.Name}' of the enum class '{declaration.Name}' with a body of its own is outside the imported subset");

    if (declaration.Modifiers.Contains("enum") && declaration.Entries.Count == 0)
      throw Refuse(KotlinFrontend.Type, declaration, $"the enum class '{declaration.Name}' without entries is outside the imported subset");

    CheckModifiers(declaration, _classModifiers, $"the class '{declaration.Name}'");

    if (declaration.Supertypes.Count > 0 && declaration.Modifiers.Contains("enum"))
      throw Refuse(KotlinFrontend.Type, declaration.Supertypes[0], $"the supertype of the enum class '{declaration.Name}' is outside the imported subset");
  }

  private readonly HashSet<Container> _fielded = new(ReferenceEqualityComparer.Instance);

  /// <summary>The classes whose properties are being declared.</summary>
  private readonly HashSet<Container> _fielding = new(ReferenceEqualityComparer.Instance);

  /// <summary>The classes whose properties wait for those of a base class around them, each with that class (#5021).</summary>
  private readonly List<(Container Waiting, Container For)> _waiting = [];

  /// <summary>Gives every class its fields, from the parameters of its primary constructor and the properties of its body.</summary>
  private void DeclareFields(Container container) {
    // A class nested in the one it derives from waits for the properties of that one, which it may override (#5021).
    if (!this._fielded.Contains(container) && container.Supers.Skip(1).FirstOrDefault(this._fielding.Contains) is { } unfinished) {
      this._waiting.Add((container, unfinished));
      return;
    }

    if (!this._fielded.Add(container))
      return;

    // A base class and the interfaces first: a property that overrides one of theirs finds it.
    foreach (var super in container.Supers.Skip(1))
      this.DeclareFields(super);

    // The properties of an interface come before the classes in it, which may override them (#5006).
    if (container.Interface is null) {
      this._fielding.Add(container);
      foreach (var nested in container.Nested.Values)
        this.DeclareFields(nested);
    }

    try {
      this.DeclareOwnFields(container);
    } finally {
      this._fielding.Remove(container);
    }

    foreach (var (waiting, _) in this._waiting.Where(pair => ReferenceEquals(pair.For, container)).ToList()) {
      this._waiting.RemoveAll(pair => ReferenceEquals(pair.Waiting, waiting));
      this.DeclareFields(waiting);
    }
  }

  private void DeclareOwnFields(Container container) {

    if (container.Interface is not null) {
      this.Guard(container.Class!, () => {
        try {
          this.InterfaceProperties(container, container.Class!);
        } catch {
          container.Failed = true;
          throw;
        } finally {
          this._container = this._file;
        }
      });
      foreach (var nested in container.Nested.Values)
        this.DeclareFields(nested);

      return;
    }

    if (container.Enum is not null && container.Class is { } enumClass) {
      this.Guard(enumClass, () => {
        try {
          this.EnumFields(container, enumClass);
        } catch {
          container.Failed = true;
          throw;
        } finally {
          this._container = this._file;
        }
      });
      return;
    }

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
          this.Complete(container, accessors: true);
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

      this.AddMember(container, parameter.Name, this.TypeOf(parameter.Type), parameter.Binding == "var", parameter.Modifiers.Contains("private"), privateSetter: false, parameter, parameter.Modifiers, IsVolatile(parameter.Annotations));
      if (Unqualified(parameter.Type.Name) == "Char")
        this._charFields.Add(container.Fields[^1]);
    }

    foreach (var property in type.Members.OfType<KProperty>()) {
      if (property.Receiver is not null)
        throw Refuse(KotlinFrontend.Type, property, $"the extension property '{property.Receiver.Name}.{property.Name}' of a class, which has two receivers, is outside the imported subset");

      CheckAnnotations(property.Annotations.Concat(property.Getter?.Annotations ?? []).Concat(property.Setter?.Annotations ?? []), property);
      CheckModifiers(property, _memberModifiers, $"the property '{property.Name}'");
      if (property.Modifiers.Contains("const"))
        throw Refuse(KotlinFrontend.Type, property, $"the const property '{property.Name}' outside an object");

      if (property.Modifiers.Contains("abstract")) {
        this.AddAbstract(container, property);
        continue;
      }

      if (IsComputedVar(property)) {
        this.AddAccessors(container, property, this.TypeOf(property.Type!));
        continue;
      }

      if (property.Setter is { } setter && (setter.Body is not null || setter.Expression is not null))
        throw Refuse(KotlinFrontend.Type, setter, $"a custom setter of the property '{property.Name}' is outside the imported subset");

      if (property.Getter is { Body: null, Expression: null } getterOnly)
        throw Refuse(KotlinFrontend.Type, getterOnly, $"a getter without a body of the property '{property.Name}' is outside the imported subset");

      if (property.Getter is not null && property.Initializer is not null)
        throw Refuse(KotlinFrontend.Type, property.Getter, $"the getter of the property '{property.Name}' has a backing field, which is outside the imported subset");

      if (property.Getter is not null) {
        if (property.Mutable)
          throw Refuse(KotlinFrontend.Type, property, $"the var '{property.Name}' with a getter is outside the imported subset");

        // Without a declared type, an expression body's type, as Kotlin reads it, lowered as an initializer is for its type (#4359).
        var inferredChar = false;
        var getterType = property.Type is { } declaredType ? this.TypeOf(declaredType)
          : property.Getter.Expression is { } expression ? this.InitializerType(container, type, property with { Initializer = expression, Getter = null }, out inferredChar)
          : throw Refuse(KotlinFrontend.Function, property, $"the property '{property.Name}' has a getter with a block body and no declared type, which kotlinc refuses as well");
        this.AddGetter(container, property, getterType, this.OverriddenBy(container, property.Name, getterType, property.Modifiers, mutable: false, privateSetter: false, property).Read);
        if (inferredChar)
          this._charGetters.Add(container.Members[property.Name].Getter!);

        continue;
      }

      if (property.Initializer is null) {
        if (property.Type is null || !AssignsInInit(type, property.Name))
          throw Refuse(KotlinFrontend.Function, property, $"the property '{property.Name}' has no initializer");

        container.AssignedInInit.Add(property.Name);
      }

      var isChar = property.Type is { Name: var typeName } && Unqualified(typeName) == "Char";
      var fieldType = property.Type is { } explicitType ? this.TypeOf(explicitType) : this.InitializerType(container, type, property, out isChar);
      this.AddMember(container, property.Name, fieldType, property.Mutable, property.Modifiers.Contains("private"), property.Setter?.Modifiers.Contains("private") == true, property, property.Modifiers, IsVolatile(property.Annotations));
      if (isChar)
        this._charFields.Add(container.Fields[^1]);
    }

    container.Type!.Define(container.Fields);
  }

  /// <summary>
  /// The properties of an enum class: each <c>val</c> of its primary constructor, whose value for every
  /// entry is a constant - the entry's argument, by position or by name, or the default; and each
  /// <c>val</c> of the body (<see cref="EnumGetter"/>).
  /// </summary>
  private void EnumFields(Container container, KClass type) {
    this._container = container;
    foreach (var property in type.Members.OfType<KProperty>())
      container.EnumGetters[property.Name] = EnumGetter(property, type);

    var parameters = type.Constructor ?? [];
    foreach (var parameter in parameters) {
      CheckAnnotations(parameter.Annotations, parameter);
      if (parameter.Binding == "var")
        throw Refuse(KotlinFrontend.Type, parameter, $"the var '{parameter.Name}' of the enum class '{type.Name}' is outside the imported subset");
    }

    var types = parameters.Select(parameter => this.TypeOf(parameter.Type)).ToList();
    var values = parameters.Select(_ => new IrExpr[type.Entries.Count]).ToList();
    for (var ordinal = 0; ordinal < type.Entries.Count; ++ordinal) {
      var entry = type.Entries[ordinal];
      var given = new KExpression?[parameters.Count];
      for (var position = 0; position < entry.Arguments.Count; ++position) {
        var argument = entry.Arguments[position];
        var index = argument is KNamedArgument named ? Enumerable.Range(0, parameters.Count).FirstOrDefault(candidate => parameters[candidate].Name == named.Name, -1) : position;
        if (index < 0 || index >= parameters.Count || given[index] is not null)
          throw Refuse(KotlinFrontend.Function, argument, $"the arguments of the entry '{entry.Name}' do not fit the constructor of '{type.Name}'");

        given[index] = argument is KNamedArgument { Value: var value } ? value : argument;
      }

      for (var index = 0; index < parameters.Count; ++index) {
        var argument = given[index] ?? parameters[index].Default
          ?? throw Refuse(KotlinFrontend.Function, entry, $"the entry '{entry.Name}' gives no value for '{parameters[index].Name}'");
        this.BeginFunction(null);
        this._container = container;
        var lowered = this.Coerce(this.Expression(argument, types[index]), types[index], argument);
        values[index][ordinal] = this._pending.Count == 0 && IsConstantValue(lowered) ? lowered
          : throw Refuse(KotlinFrontend.Function, argument, $"the value of '{parameters[index].Name}' of the entry '{entry.Name}' is no constant, which the imported subset needs");
      }
    }

    for (var index = 0; index < parameters.Count; ++index)
      if (parameters[index].Binding is not null)
        container.EnumProperties[parameters[index].Name] = (types[index], values[index]);
  }

  /// <summary>
  /// The type of a property of a class without a declared type: that of its initializer, which is
  /// lowered for its type alone in the scope of the constructor, where the plain parameters are visible;
  /// and whether the value is a character, which its type does not say (#3187).
  /// </summary>
  private IrType InitializerType(Container container, KClass type, KProperty property, out bool isChar) {
    isChar = false;
    if (this.ConstructedType(property.Initializer!) is { } constructed)
      return constructed;

    this.BeginFunction(null);
    this._container = container;
    this._this = this.NewLocal("this", IrType.Object(container.Type!), declare: false);
    this._typingFields = true;
    try {
      (var result, isChar) = this.ProbedType(type, property.Initializer!);
      return result;
    } finally {
      this._typingFields = false;
    }
  }

  /// <summary>The type of the value of a property of a class, lowered for it alone where the plain parameters are visible, and whether it is a character.</summary>
  private (IrType Type, bool IsChar) ProbedType(KClass type, KExpression initializer)
    => this.Probe(() => this.Scoped(() => {
      foreach (var parameter in type.Constructor ?? []) {
        var local = this.NewLocal(parameter.Name, this.TypeOf(parameter.Type), declare: false);
        this.MarkChar(local, parameter.Type);
        this.Scope.Add(parameter.Name, this.ConstructorVariable(local, parameter));
      }

      // Array(n) { … }: the type of the elements alone, so that the length may be a constant declared later.
      if (initializer is KCall { Callee: KName { Name: "Array" }, Arguments.Count: 1, Trailing: { } elements, TypeArguments.Count: 0 })
        return (this.Arrayed(this.InitializedType(elements), initializer), false);

      var value = this.Expression(initializer, null);
      return (value.Type, this.IsChar(value));
    }));

  /// <summary>
  /// A property of a class or an interface whose fields are not declared yet, read while the type of
  /// another field is worked out (#4337): a value of its declared type, else of the type of its
  /// initializer or its getter's expression, that is never evaluated; <see langword="null"/> where the
  /// property is declared already or no supertype has one of the name.
  /// </summary>
  private IrExpr? LaterMember(Container container, string name) {
    foreach (var owner in container.Supers) {
      if (owner.Members.ContainsKey(name))
        return null;

      if (owner.Class is not { } type)
        continue;

      var declared = (type.Constructor ?? []).FirstOrDefault(parameter => parameter.Binding is not null && parameter.Name == name)?.Type;
      var property = type.Members.OfType<KProperty>().FirstOrDefault(member => member.Receiver is null && member.Name == name);
      if (declared is null && property is null)
        continue;

      var (result, isChar) = this.LaterMemberType(owner, type, declared ?? property!.Type, property);
      var value = new IrThrowExpression(result, new IrConst(IrType.I32, 0));
      return isChar ? this.Char(value) : value;
    }

    return null;
  }

  private (IrType Type, bool IsChar) LaterMemberType(Container owner, KClass type, KTypeRef? declared, KProperty? property) {
    var (outerContainer, outerThis, outerScope) = (this._container, this._this, this._scope);
    var added = false;
    try {
      this._container = owner;
      if (declared is not null)
        return (this.TypeOf(declared), Unqualified(declared.Name) == "Char");

      if ((property!.Initializer ?? property.Getter?.Expression) is not { } value || !(added = this._typingStatics.Add(property)))
        throw Refuse(KotlinFrontend.Function, property, $"the type of the property '{property.Name}' is needed before it is declared");

      if (this.ConstructedType(value) is { } constructed)
        return (constructed, false);

      this._this = this.NewLocal("this", ReferenceOf(owner), declare: false);
      this._scope = new Names(null);
      return this.ProbedType(type, value);
    } finally {
      (this._container, this._this, this._scope) = (outerContainer, outerThis, outerScope);
      if (added)
        this._typingStatics.Remove(property!);
    }
  }

  /// <summary>
  /// The type of an array a property's initializer constructs, read from the call alone - <c>IntArray(n)</c>,
  /// <c>Array(n) { IntArray(m) }</c>, <c>arrayOfNulls&lt;T&gt;(n)</c> - so that the length and the elements may
  /// use the companion's constants and the class's methods, which are declared after the fields (#2578);
  /// <see langword="null"/> where the initializer has to be lowered for its type.
  /// </summary>
  private IrType? ConstructedType(KExpression initializer) => initializer switch {
    // C(…) of a class of the module, whose constructor is declared after the fields (#2702).
    KCall { Callee: KName { Name: var name }, TypeArguments.Count: 0 } when this.ConstructedClass(name) is { } constructed => constructed,
    KCall { Callee: KMember { Receiver: KName { Name: var outer }, Name: var name, Safe: false }, TypeArguments.Count: 0 } when this.Scope.Find(outer) is null && this.ConstructedClass($"{outer}.{name}") is { } constructed => constructed,
    KCall { Callee: KName { Name: var name }, Arguments.Count: 1 } when name.EndsWith("Array", StringComparison.Ordinal) && name != "Array" && Scalar(name[..^5]) is not null
      => this.TypeOf(new KTypeRef(name, [], false) { At = initializer.At }),
    KCall { Callee: KName { Name: "Array" }, Arguments.Count: 1, Trailing: not null, TypeArguments: [var element] } => this.Arrayed(this.TypeOf(element), initializer),
    KCall { Callee: KName { Name: "Array" }, Arguments.Count: 1, Trailing: { Body: [.., KExpressionStatement { Expression: var last }] } } when this.ConstructedType(last) is { } element
      => this.Arrayed(element, initializer),
    KCall { Callee: KName { Name: "arrayOfNulls" }, Arguments.Count: 1, Trailing: null, TypeArguments: [var element] } => this.Arrayed(this.TypeOf(element with { Nullable = true }), initializer),
    _ => null
  };

  /// <summary>The type of an instance of a class the name stands for, which its constructor makes; <see langword="null"/> for any other name.</summary>
  private IrType? ConstructedClass(string name)
    => !name.Contains('.') && this.DeclaresFunction(name) ? null
      : this.TypeNamed(name) is { Type: { } type, Class: not null, Interface: null, Enum: null, IsAbstract: false, Failed: false } ? IrType.Object(type) : null;

  private void AddMember(Container container, string name, IrType type, bool mutable, bool isPrivate, bool privateSetter, KNode at, IReadOnlyList<string>? modifiers = null, bool isVolatile = false) {
    if (container.Members.ContainsKey(name))
      throw Refuse(KotlinFrontend.Function, at, $"the property '{name}' is declared twice");

    // kotlinc refuses @Volatile on a val: nothing writes it after its initialization.
    if (isVolatile && !mutable)
      throw Refuse(KotlinFrontend.Type, at, $"the val '{name}' is @Volatile, which only a var may be");

    var (read, written) = this.OverriddenBy(container, name, type, modifiers ?? [], mutable, privateSetter, at);
    var hasAccessors = read.HasAccessors(container);

    // A property that overrides another one or may be overridden keeps its value in a field of its own
    // name and is read through its getter.
    var field = new IrField(hasAccessors ? name + "_" : name, type, !mutable) { Visibility = isPrivate ? this.Hidden(container) : IrVisibility.Public, IsVolatile = isVolatile };
    container.Fields.Add(field);
    IrMethod? getter = null, setter = null;
    if (hasAccessors) {
      this.NoteField(read);
      this.NoteField(written);
      // A base class that has the property keeps its own value in a field of the name.
      while (container.Supers.Skip(1).Any(super => super.Fields.Any(inherited => inherited.Name == field.Name)))
        container.Fields[^1] = field = new IrField(field.Name + "_", type, !mutable) { Visibility = field.Visibility, IsVolatile = isVolatile };

      var self = new KMember(new KName("this") { At = at.At }, name, false) { At = at.At };
      getter = this.Accessor(container, name, this.DeclareAccessor(container, name, IrMethodKind.Getter, read), type, new KFunction(name, [], null, null, self) { At = at.At });
      // Whoever may write the property does it through a setter, as an interface's var and a class below ask (#5006).
      if (mutable && !privateSetter)
        setter = this.Accessor(container, name, this.DeclareSetter(container, name, read, written), type, SetterOf(name, self, at.At));

      container.IrProperties.Add(new IrProperty(name, type) { Getter = getter, Setter = setter?.Kind == IrMethodKind.Setter ? setter : null, HasSetter = setter?.Kind == IrMethodKind.Setter });
    } else if (!isPrivate) {
      container.IrProperties.Add(new IrProperty(name, type) { BackingField = field, HasSetter = mutable });
    }

    container.Members[name] = new InstanceProperty(name, type, field, getter, mutable, privateSetter, isPrivate, container) { Setter = setter };
  }

  /// <summary>Adds an accessor to its class and notes the one of a base class it overrides.</summary>
  private void Declare(Container container, IrMethod accessor) {
    container.IrMethods.Add(accessor);
    if (accessor.Overrides is { } overridden)
      this._overriddenAccessors.Add(overridden);
  }

  /// <summary>An accessor of a class with what it overrides, without its body.</summary>
  private IrMethod DeclareAccessor(Container container, string name, IrMethodKind kind, Overriding overridden, IrVisibility visibility = IrVisibility.Public) {
    var method = new IrMethod(name, this.TakeName($"{container.Type!.Name}.{(kind == IrMethodKind.Getter ? "get" : "set")}_{name}"), false) {
      Kind = kind, Visibility = visibility, Overrides = overridden.Base, Implements = overridden.Interfaces, IsSealedOverride = overridden.IsSealed(container), Dispatch = overridden.Dispatch(container)
    };
    this.Declare(container, method);
    return method;
  }

  /// <summary>
  /// The setter of a <c>var</c>. Where the property of the base class it overrides is a <c>val</c> it is a method of its
  /// own, <c>setX</c> as on the JVM: C# adds no setter to an overridden property, and neither do others (#5021).
  /// </summary>
  private IrMethod DeclareSetter(Container container, string name, Overriding read, Overriding written, IrVisibility visibility = IrVisibility.Public) {
    if (read.Base is null || written.Base is { Kind: IrMethodKind.Setter })
      return this.DeclareAccessor(container, name, IrMethodKind.Setter, written, visibility);

    if (written.Interfaces.Count > 0)
      throw Refuse(KotlinFrontend.Type, container.Class!, $"the var '{name}' of '{container.Name}' that overrides the val of a base class and implements the var of an interface is outside the imported subset");

    var own = "set" + char.ToUpperInvariant(name[0]) + name[1..];
    var method = new IrMethod(own, this.TakeName($"{container.Type!.Name}.{own}"), false) {
      Visibility = visibility, Overrides = written.Base, IsSealedOverride = written.IsSealed(container), Dispatch = written.Dispatch(container)
    };
    this.Declare(container, method);
    return method;
  }

  /// <summary>The accessors of properties a class below keeps in a field, which has no value while its base class is made.</summary>
  private readonly HashSet<IrMethod> _fieldBelow = new(ReferenceEqualityComparer.Instance);

  /// <summary>Notes what the accessor of a property with a field overrides, up to the first declaration.</summary>
  private void NoteField(Overriding overridden) {
    for (var method = overridden.Base; method is not null; method = method.Overrides)
      this._fieldBelow.Add(method);
  }

  /// <summary>An accessor of a property with a field that overrides another property: a method of the class with the body given.</summary>
  private IrMethod Accessor(Container container, string name, IrMethod method, IrType type, KFunction body) {
    var reads = method.Kind == IrMethodKind.Getter;
    this._bodies.Add(new Signature(name, method.Function, reads ? [] : [type], reads ? [] : [null], reads ? type : IrType.Void, true, body) { Owner = container, Kind = reads ? Callable.Getter : Callable.Method, Method = method });
    return method;
  }

  /// <summary>The accessors a property declared <c>override</c> overrides, none of any other, and whether a class below may override it.</summary>
  private (Overriding Read, Overriding Written) OverriddenBy(Container container, string name, IrType type, IReadOnlyList<string> modifiers, bool mutable, bool privateSetter, KNode at) {
    var overrides = modifiers.Contains("override");
    var open = !modifiers.Contains("final") && (overrides || modifiers.Contains("open") || modifiers.Contains("abstract"));
    if (!overrides)
      return (Overriding.None with { Open = open }, Overriding.None with { Open = open });

    var (read, written) = (OverriddenAccessors(container, name, member => member.Getter) with { Open = open }, OverriddenAccessors(container, name, member => member.Setter) with { Open = open });
    if (read.Base is null && read.Interfaces.Count == 0)
      throw Refuse(KotlinFrontend.Type, at, $"the property '{name}' overrides no property of a supertype of '{container.Name}'");

    if (container.Supers.Skip(1).Select(super => super.Members.GetValueOrDefault(name)).FirstOrDefault(member => member is not null && member.Type != type) is { } wider)
      throw Refuse(KotlinFrontend.Type, at, $"the property '{name}', {this.An(type)}, that overrides {this.An(wider.Type)} is outside the imported subset");

    return written.Base is null && written.Interfaces.Count == 0 || mutable && !privateSetter ? (read, written)
      : throw Refuse(KotlinFrontend.Type, at, $"the property '{name}' of '{container.Name}' overrides a var, so it needs a setter as visible as that, which kotlinc asks for as well");
  }

  private void AddGetter(Container container, KProperty property, IrType type, Overriding overridden) {
    if (container.Members.ContainsKey(property.Name))
      throw Refuse(KotlinFrontend.Function, property, $"the property '{property.Name}' is declared twice");

    var isPrivate = property.Modifiers.Contains("private");
    var getter = this.DeclareAccessor(container, property.Name, IrMethodKind.Getter, overridden, isPrivate ? this.Hidden(container) : IrVisibility.Public);
    container.IrProperties.Add(new IrProperty(property.Name, type) { Getter = getter, Visibility = getter.Visibility });
    container.Members[property.Name] = new InstanceProperty(property.Name, type, null, getter, false, false, isPrivate, container);
    this.MarkCharGetter(getter, property.Type);
    var body = new KFunction(property.Name, [], property.Type, property.Getter!.Body, property.Getter.Expression) { At = property.At };
    this._bodies.Add(new Signature(property.Name, getter.Function, [], [], type, !isPrivate, body) { Owner = container, Kind = Callable.Getter, Method = getter });
  }

  /// <summary>
  /// A computed <c>var</c> of a class (<see cref="IsComputedVar"/>): a getter as <see cref="AddGetter"/>
  /// makes and a setter method of the instances that takes the value, both accessors of one property (#2566).
  /// </summary>
  private void AddAccessors(Container container, KProperty property, IrType type) {
    var overridden = this.OverriddenBy(container, property.Name, type, property.Modifiers, mutable: true, property.Setter!.Modifiers.Contains("private"), property);
    this.AddGetter(container, property, type, overridden.Read);
    var read = container.Members[property.Name];
    var setter = this.DeclareSetter(container, property.Name, overridden.Read, overridden.Written, read.Getter!.Visibility);
    if (setter.Kind == IrMethodKind.Setter) {
      var index = container.IrProperties.FindIndex(declared => declared.Getter == read.Getter);
      container.IrProperties[index] = new IrProperty(property.Name, type) { Getter = read.Getter, Setter = setter, HasSetter = true, Visibility = read.Getter.Visibility };
    }

    container.Members[property.Name] = read with { Mutable = true, Setter = setter };
    this._bodies.Add(new Signature(property.Name, setter.Function, [type], [null], IrType.Void, !property.Modifiers.Contains("private"), SetterDeclaration(property)) { Owner = container, Kind = Callable.Method, Method = setter });
  }

  private readonly HashSet<Container> _declared = new(ReferenceEqualityComparer.Instance);

  /// <summary>The bodies the module lowers besides the functions of the file: methods, getters and constructors, in declaration order.</summary>
  private readonly List<Signature> _bodies = [];

  /// <summary>
  /// Declares the functions of a container and of the containers inside it: those of the file and of
  /// the module object as functions of the module, those of an object or a companion as static
  /// methods, those of a class as instance methods, and the primary constructor.
  /// </summary>
  private void DeclareFunctions(Container container) {
    if (!this._declared.Add(container))
      return;

    // A base class and the interfaces first: an override finds what it overrides.
    foreach (var super in container.Supers.Skip(1))
      this.DeclareFunctions(super);

    foreach (var function in container.Statics.OfType<KFunction>().Where(function => !this._declaredEarly.Contains(function)))
      this.Guard(function, () => this.DeclareFunction(function, container, instance: false));

    foreach (var property in container.Statics.OfType<KProperty>().Where(property => property.Receiver is not null))
      this.Guard(property, () => this.DeclareExtensionProperty(property, container));

    if (container.Class is { } type && !container.Failed) {
      foreach (var function in type.Members.OfType<KFunction>().Concat(container.EnumGetters.Values).Where(function => !this._declaredEarly.Contains(function)))
        this.Guard(function, () => this.DeclareFunction(function, container, instance: true));

      if (container.Enum is null && container.Interface is null && !this._constructedEarly.Contains(container))
        this.Guard(type, () => this.DeclareConstructor(container, type));

      if (type.Modifiers.Contains("data"))
        foreach (var function in this.DataFunctions(type).Where(function => !container.Methods.ContainsKey(function.Name)))
          this.Guard(type, () => this.DeclareFunction(function, container, instance: true));

      foreach (var unsupported in type.Members.OfType<KUnsupportedDeclaration>())
        this.Guard(unsupported, () => throw Refuse(KotlinFrontend.Type, unsupported, $"the {unsupported.Kind} of the class '{type.Name}' is outside the imported subset"));

      foreach (var alias in type.Members.OfType<KTypeAlias>())
        this.Guard(alias, () => throw NestedAlias(alias));
    }

    if (!container.Failed)
      this.Complete(container, accessors: false);

    foreach (var unsupported in container.Statics.OfType<KUnsupportedDeclaration>())
      this.Guard(unsupported, () => throw Refuse(KotlinFrontend.Type, unsupported, $"the {unsupported.Kind} '{unsupported.Name}' is outside the imported subset"));

    foreach (var alias in container.Statics.OfType<KTypeAlias>())
      this.Guard(alias, () => throw NestedAlias(alias));

    foreach (var nested in container.Nested.Values)
      this.DeclareFunctions(nested);
  }

  private void DeclareFunction(KFunction function, Container container, bool instance, string? stem = null) {
    CheckAnnotations(function.Annotations, function, function: !Unlocked(function, container, instance));
    if (!ReferenceEquals(container, this._file))
      CheckModifiers(function, _memberModifiers, $"the function '{function.Name}'");

    if (function.TypeParameters.Count > 0) {
      this.DeclareGeneric(function, container, instance);
      return;
    }

    this._container = container;
    try {
      List<IrType> parameters = IsAnyEquals(function, container, instance) ? [EqualsParameter(container)] : [.. function.Parameters.Select(this.ParameterType)];
      var result = this.ResultOf(function);
      if (function.Receiver is not null) {
        if (instance && container.Interface is not null)
          throw Refuse(KotlinFrontend.Type, function, $"the extension function '{function.Receiver.Name}.{function.Name}' of an interface, which has two receivers, is outside the imported subset");

        // It is a function of the module, which no instance chooses (#4301).
        if (instance && function.Modifiers.Contains("override"))
          throw Refuse(KotlinFrontend.Type, function, $"the extension function '{function.Receiver.Name}.{function.Name}' that overrides one of a base class is outside the imported subset");

        // Of a class, its instance is the second receiver, the dispatch receiver (#4301).
        this.DeclareExtension(function, container, this._extensions, parameters, result, instance ? container : null);
        return;
      }

      if (container.Generics.ContainsKey(function.Name))
        throw Refuse(KotlinFrontend.Type, function, $"the generic function '{function.Name}' has an overload, which is outside the imported subset");

      var table = instance ? container.Methods : container.Functions;
      if (!table.TryGetValue(function.Name, out var overloads))
        table[function.Name] = overloads = [];

      if (overloads.Any(other => other.Parameters.SequenceEqual(parameters)))
        throw Refuse(KotlinFrontend.Function, function, $"the function '{function.Name}' is declared twice with the same parameters");

      if (container.Interface is not null && this.RedeclaresFunction(container, function, parameters, result))
        return;

      var own = stem ?? function.Name;
      stem = container.Type is { } owner ? $"{owner.Name}.{own}" : container.Enum is { } enumeration ? $"{enumeration.Name}.{own}" : own;
      var irName = this.TakeName(overloads.Count == 0 ? stem : stem + "_" + string.Join("_", parameters.Select(type => type.ToString())));
      var isPublic = !function.Modifiers.Contains("private");
      if (function.Body is null && function.Expression is null && !(instance && (container.Interface is not null || function.Modifiers.Contains("abstract"))))
        throw Refuse(KotlinFrontend.Function, function, $"the function '{function.Name}' has no body");

      IrMethod? method = null;
      if (container.Type is not null || container.Interface is not null) {
        method = this.MethodOf(function, container, instance, irName, parameters, isPublic);
        container.IrMethods.Add(method);
        if (container.Interface is not null && (function.Body is not null || function.Expression is not null))
          this._defaults[method] = this.DefaultBody(container, method, function, parameters, result);
      }

      var signature = new Signature(function.Name, irName, parameters, [.. function.Parameters.Select(parameter => parameter.Default)], result ?? IrType.Void, isPublic, function) {
        Owner = container, Kind = method is not null ? Callable.Method : instance && container.Enum is not null ? Callable.EnumMethod : Callable.Function, Method = method,
        Infer = result is null ? this.Inferred : null
      };
      overloads.Add(signature);
      if (method is not null && container.Interface is null && function.Modifiers.Contains("override") && IsAnyMember(function, container, parameters) && method.Overrides is null && method.Implements.Count == 0) {
        this.CheckAnyResult(function, result);
        this._anyMembers.Add(signature);
      } else if (method?.Overrides is { } overridden && this._anyMembers.Any(member => ReferenceEquals(member.Method, overridden))) {
        this._anyMembers.Add(signature);
      }
    } finally {
      this._container = this._file;
    }
  }

  /// <summary>
  /// The method of a function of a class or an interface: abstract in an interface or where declared
  /// so, an override of the base class's method it overrides, virtual where a derived class may
  /// override it, and the implementation of the interfaces' methods it overrides.
  /// </summary>
  private IrMethod MethodOf(KFunction function, Container container, bool instance, string irName, IReadOnlyList<IrType> parameters, bool isPublic) {
    var visibility = isPublic ? IrVisibility.Public : this.Hidden(container);
    if (!instance)
      return function.Modifiers.FirstOrDefault(modifier => modifier is "open" or "abstract" or "override") is { } modifier
        ? throw Refuse(KotlinFrontend.Type, function, $"the {modifier} function '{function.Name}' of an object")
        : new IrMethod(function.Name, irName, true) { Visibility = visibility };

    if (container.Interface is not null) {
      var member = new IrMethod(function.Name, irName, false) { Visibility = visibility, Dispatch = IrDispatch.Abstract };
      this._interfaceMethods.Add(member);
      return member;
    }

    var isAbstract = function.Modifiers.Contains("abstract");
    if (isAbstract && !container.IsAbstract)
      throw Refuse(KotlinFrontend.Type, function, $"the abstract function '{function.Name}' of the class '{container.Name}', which is not abstract");

    if (isAbstract && (function.Body is not null || function.Expression is not null))
      throw Refuse(KotlinFrontend.Type, function, $"the abstract function '{function.Name}' has a body");

    var isOverride = function.Modifiers.Contains("override");
    var (overridden, implemented) = isOverride ? this.Overridden(container, function.Name, parameters) : (null, []);
    if (isOverride && overridden is null && implemented.Count == 0 && !IsAnyMember(function, container, parameters) && !IsComparatorCompare(container, function.Name, parameters))
      throw Refuse(KotlinFrontend.Type, function, $"the function '{function.Name}' overrides nothing of a supertype of '{container.Name}'");

    var open = container.IsOpen && (isAbstract || function.Modifiers.Contains("open") || isOverride && !function.Modifiers.Contains("final"));
    var method = new IrMethod(function.Name, irName, false) {
      Visibility = visibility, Overrides = overridden, Implements = implemented, IsSealedOverride = overridden is not null && !open,
      Dispatch = isAbstract && overridden is null ? IrDispatch.Abstract : overridden is not null ? IrDispatch.Override : open ? IrDispatch.Virtual : IrDispatch.Instance
    };
    if (isAbstract && overridden is not null)
      this._unimplemented.Add(method);

    return method;
  }

  /// <summary>
  /// The functions Kotlin gives a data class, written as its own: <c>componentN()</c>, the N-th
  /// property of the primary constructor, and <c>copy(…)</c>, a new instance whose every parameter
  /// defaults to the receiver's property. Where no property is nullable, a parameter of <c>copy</c> is
  /// the nullable type and <c>null</c> keeps the property, so a caller in another language may leave it
  /// out (#2599, <see cref="IrFunction.Defaults"/>); Kotlin's calls pass <c>null</c> for an
  /// argument they leave out. A nullable property may be copied as <c>null</c>, so there every
  /// parameter is the property's type and Kotlin's calls pass the receiver's property.
  /// </summary>
  private IEnumerable<KFunction> DataFunctions(KClass type) {
    var parameters = type.Constructor!;
    KExpression Own(KClassParameter parameter) => new KMember(new KName("this") { At = type.At }, parameter.Name, false) { At = type.At };
    for (var index = 0; index < parameters.Count; ++index)
      yield return new KFunction($"component{index + 1}", [], parameters[index].Type, null, Own(parameters[index])) { At = type.At };

    var keeps = parameters.All(parameter => parameter.Type is { Nullable: false });
    var copied = parameters.Select(parameter => keeps
      ? new KParameter(parameter.Name, parameter.Type! with { Nullable = true }, new KNull { At = parameter.At }) { At = parameter.At }
      : new KParameter(parameter.Name, parameter.Type, Own(parameter)) { At = parameter.At }).ToList();
    KExpression Argument(KClassParameter parameter) => keeps
      ? new KBinary(new KName(parameter.Name) { At = type.At }, "?:", Own(parameter)) { At = type.At }
      : new KName(parameter.Name) { At = type.At };
    var made = new KCall(new KName(type.Name) { At = type.At }, [.. parameters.Select(Argument)], null) { At = type.At };
    yield return new KFunction("copy", copied, new KTypeRef(type.Name, [], false) { At = type.At }, null, made) { At = type.At };
  }

  /// <summary>
  /// The data class a type names, or null for any other type and for a data class that was refused: its
  /// properties are missing, and its refusal already stands where they are declared (#3516).
  /// </summary>
  private Container? DataClassOf(IrType type)
    => this.ContainerOf(type) is { Class: { } declared, Failed: false } container && declared.Modifiers.Contains("data") ? container : null;

  /// <summary>
  /// Whether two instances of a data class are equal as Kotlin's generated <c>equals</c> says: every
  /// property of the primary constructor equal - a floating-point one as <c>Double.equals</c> compares,
  /// NaN equal to NaN and -0.0 not to 0.0; another data class by its own equality; any other object and
  /// an array by identity.
  /// </summary>
  private string DataEquals(Container container) {
    var key = container.Type!.Name + ".equals";
    if (this._enumHelpers.TryGetValue(key, out var name)) {
      // Made before, or being made: a class of a property of a list of its own class compares through itself.
      if (this._helpers.ContainsKey(name) || this._building.Contains(name))
        return name;
    } else {
      // The library's own class has a helper of the frontend's naming, not one of a class of the program (#3865).
      name = this.TakeName(this.IsGroup(IrType.Object(container.Type)) ? "kotlin_match_group_equals" : key);
      this._enumHelpers[key] = name;
    }

    this._building.Add(name);
    var type = IrType.Object(container.Type);
    var (left, right) = (new IrLocal("a", type), new IrLocal("b", type));
    IrExpr all = new IrConst(IrType.Bool, 1);
    foreach (var parameter in container.Class!.Constructor!.Reverse()) {
      var field = container.Members[parameter.Name].Field!;
      IrExpr a = new IrFieldLoad(new IrLocalRef(left), field), b = new IrFieldLoad(new IrLocalRef(right), field);
      var same = this.Same(a, b, field.Type);
      all = all is IrConst ? same : new IrBinary(IrBinaryOp.LogicalAnd, same, all);
    }

    this._building.Remove(name);
    this._helpers[name] = new IrFunction(name, false, IrType.Bool, [left, right], [], new IrBlock([new IrReturn(all)]));
    return name;
  }

  /// <summary>The helper functions whose bodies are being made, which a call inside them names before they exist.</summary>
  private readonly HashSet<string> _building = new(StringComparer.Ordinal);

  /// <summary>The bits of a floating-point value, as an integer of its width.</summary>
  private static IrExpr Bits(IrExpr value)
    => new IrIntrinsic(IrIntrinsicOp.FloatBits, value.Type == IrType.F32 ? IrType.I32 : IrType.I64, [value]);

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
    if (container.Type is { HasMembers: false } type) {
      type.DefineMembers(container.Constructor?.Creator is { } creator ? [creator] : [], container.IrMethods, container.IrProperties, container.StaticFields);
      // An object with supertypes is its class's one instance (#2598).
      if (this._singletons.TryGetValue(container, out var instance))
        type.DefineInstance(instance);
    }

    if (container.Interface is { HasMembers: false } contract)
      contract.DefineMembers(container.IrMethods, container.IrProperties, [.. container.Interfaces.Select(super => super.Interface!)]);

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
    // The statements of an object or a companion's class run in its own initializer, on its first use (#3879).
    var outer = this._initOwner;
    this._initOwner = container.Type is not null && !ReferenceEquals(container, this._file) ? container : null;
    try {
      foreach (var member in container.Statics.Where(member => member is KInit || member is KProperty { Receiver: null } property && !this._constantsFirst.Contains(property)))
        this.Guard(member, () => {
          if (member is KInit init)
            this.LowerStaticInit(init, container);
          else
            this.LowerStatic((KProperty)member, container);
        });
    } finally {
      this._initOwner = outer;
    }

    this._staticsLowered.Add(container);
    foreach (var nested in container.Nested.Values)
      this.LowerStatics(nested);
  }

  /// <summary>
  /// An <c>init</c> block of an object or a companion (#3879): its statements join the initializer of the
  /// object in source order, with the properties around it; of the module object, it is refused.
  /// </summary>
  private void LowerStaticInit(KInit init, Container container) {
    if (this._initOwner is null)
      throw Refuse(KotlinFrontend.Function, init, "an init block of the file's object, or of the companion of an enum class or an interface, is outside the imported subset");

    this.BeginFunction(null);
    this._localNames.UnionWith(this.InitLocalNames);
    this._container = container;
    try {
      var statements = new List<IrStmt>();
      this.Block(init.Body, statements);
      this.Initialize(statements);
    } finally {
      this._container = this._file;
    }
  }

  /// <summary>Whether an <c>init</c> block assigns a property by its name, <c>x = …</c> or <c>this.x = …</c>.</summary>
  private static bool Assigns(KInit init, string name)
    => KotlinAstWalker.Descendants(init.Body).Any(pair => pair.Node is KAssignment { Operator: "=" } assignment
      && assignment.Target switch {
        KName target => target.Name == name,
        KMember { Receiver: KName { Name: "this" } } member => member.Name == name,
        _ => false
      });

  /// <summary>
  /// A property of an object without an initializer that an <c>init</c> block assigns (#3879): a global
  /// at the zero of its declared type until the block runs; an array is refused, as its global holds one
  /// array for its whole life.
  /// </summary>
  private void InitAssignedProperty(KProperty property, Container container, IrType type) {
    if (type.IsArray)
      throw Refuse(KotlinFrontend.Function, property, $"the array property '{property.Name}' that an init block assigns is outside the imported subset");

    var isPrivate = property.Modifiers.Contains("private");
    var global = new IrGlobal(this.TakeName($"{container.Type!.Name}.{property.Name}"), type, StartOf(type)) {
      Mutability = IrGlobalMutability.Mutable, Visibility = isPrivate || this._privateStatics.Contains(property) ? IrVisibility.Private : IrVisibility.Public,
      IsVolatile = IsVolatile(property.Annotations)
    };
    if (Unqualified(property.Type!.Name) == "Char")
      this._charStatics.Add(global);

    this._globals.Add(global);
    container.StaticFields.Add(global);
    this._initialized.Add(global);
    container.Properties[property.Name] = new Property(type, null, global, property.Mutable) {
      IsPrivate = isPrivate, PrivateSetter = property.Setter?.Modifiers.Contains("private") == true
    };
  }

  /// <summary>A property of an object or a companion, checked, then lowered as a static.</summary>
  private void LowerStatic(KProperty property, Container container) {
    CheckAnnotations(property.Annotations, property);
    CheckModifiers(property, _memberModifiers, $"the property '{property.Name}'");
    // A setter without a body only narrows who assigns the field: var x = … private set (#3568).
    var narrowed = property is { Getter: null, Mutable: true, Setter: { Body: null, Expression: null } };
    if (!narrowed && property is not { Getter: { Body: not null } or { Expression: not null }, Setter: null, Mutable: false, Initializer: null } && !IsComputedVar(property) && (property.Getter is not null || property.Setter is not null))
      throw Refuse(KotlinFrontend.Type, (KNode?)property.Getter ?? property.Setter!, $"an accessor of the property '{property.Name}' of an object is outside the imported subset");

    this._container = container;
    try {
      this.LowerProperty(property, container);
    } finally {
      this._container = this._file;
    }
  }

  /// <summary>The declarations of the file whose statics <see cref="LowerStaticsOf"/> has taken, done or under way.</summary>
  private readonly HashSet<KDeclaration> _staticsTaken = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// The statics of a declaration of the file in source order - a property of the file, or the
  /// properties of a class's companion or of an object and of the objects in it - after those of
  /// every top-level object their initializers read (#3862). Kotlin initialises an object when it is
  /// first used, so the read initialises an object declared further down first; the module's
  /// initializer computes its statics first in the same way. Two objects that read each other have
  /// no such order: the one taken second finds the first unlowered and is refused where it stands.
  /// </summary>
  private void LowerStaticsOf(KDeclaration declaration) {
    if (!this._staticsTaken.Add(declaration))
      return;

    var container = declaration switch {
      KClass type => this._file.Nested.GetValueOrDefault(type.Name),
      KObject { Name: { } name } => this._file.Nested.GetValueOrDefault(name),
      _ => null
    };
    // An init block of an object reads others as an initializer does (#3879).
    var initializers = container is null
      ? declaration is KProperty { Receiver: null, Initializer: { } own } ? [own] : []
      : this.AllContainers(container).SelectMany(inner => inner.Statics)
        .Select(member => member switch { KProperty { Receiver: null } property => (KNode?)property.Initializer, KInit init => init.Body, _ => null }).OfType<KNode>().ToList();
    foreach (var read in initializers.SelectMany(this.ObjectsRead).Distinct())
      this.LowerStaticsOf(read);

    if (declaration is KProperty { Receiver: null } property && !this._constantsFirst.Contains(property))
      this.Guard(declaration, () => this.LowerProperty(property, this._file));
    else if (container is not null)
      this.LowerStatics(container);
  }

  /// <summary>The top-level classes and objects of the file whose static property an initializer or an <c>init</c> block reads as <c>Owner.name</c>.</summary>
  private IEnumerable<KDeclaration> ObjectsRead(KNode initializer)
    => KotlinAstWalker.Descendants(initializer).Select(pair => pair.Node)
      .OfType<KMember>().Where(member => member.Receiver is KName)
      .Select(member => (Owner: ((KName)member.Receiver).Name, member.Name))
      .Where(read => this._file.Nested.GetValueOrDefault(read.Owner) is { } owner
        && owner.Statics.OfType<KProperty>().Any(property => property.Receiver is null && property.Name == read.Name))
      .Select(read => this._topLevel.GetValueOrDefault(read.Owner)).OfType<KDeclaration>();

  /// <summary>The top-level classes and objects of the file by their names.</summary>
  private readonly Dictionary<string, KDeclaration> _topLevel = [];

  /// <summary>The <c>const val</c>s lowered before every other property, which the source-order pass skips.</summary>
  private readonly HashSet<KProperty> _constantsFirst = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// The <c>const val</c>s of the file, the objects and the companions, before any other property: Kotlin
  /// lets an initializer read a constant declared further down (#2702). A constant that reads another one
  /// below it is taken in a later round; what no round lowers is left to the source-order pass, which
  /// reports its refusal where it stands.
  /// </summary>
  private void LowerConstantsFirst(IReadOnlyList<KDeclaration> declarations) {
    var pending = declarations.OfType<KProperty>().Where(IsConstant).Select(property => (Property: property, Container: this._file))
      .Concat(this.AllContainers(this._file).Skip(1).SelectMany(container => container.Statics.OfType<KProperty>().Where(IsConstant).Select(property => (Property: property, Container: container))))
      .ToList();
    while (pending.Count > 0) {
      var left = pending.Where(item => !this.LoweredFirst(item.Property, item.Container)).ToList();
      if (left.Count == pending.Count)
        return;

      pending = left;
    }
  }

  private static bool IsConstant(KProperty property) => property is { Receiver: null, Mutable: false } && property.Modifiers.Contains("const");

  /// <summary>Lowers a constant ahead of the others, <see langword="false"/> where it cannot be yet.</summary>
  private bool LoweredFirst(KProperty property, Container container) {
    try {
      if (ReferenceEquals(container, this._file))
        this.LowerProperty(property, container);
      else
        this.LowerStatic(property, container);
    } catch (KotlinRefusal) {
      this._container = this._file;
      return false;
    }

    this._constantsFirst.Add(property);
    return true;
  }

  #endregion

  #region Bodies

  /// <summary>
  /// The body of a constructor: the parameters that are properties stored, then the initializers of
  /// the properties and the <c>init</c> blocks in the order they stand in.
  /// </summary>
  private void ConstructorBody(Container container, IrLocal self, IReadOnlyList<IrLocal> parameters, List<IrStmt> body) {
    var type = container.Class!;
    this._baseArguments = this.IsInner(container) ? (self, parameters[0]) : null;
    if (container.Base is { } @base) {
      // The constructor of the base class first, with the arguments the supertype gives it.
      var supertype = container.Supertypes.First(supertype => supertype.Arguments is not null);
      var constructor = @base.Constructor ?? throw Refuse(KotlinFrontend.Type, supertype, $"the class '{@base.Name}' has no constructor to call");
      var call = this.WithOuterOfBase(@base, new KCall(new KName(@base.Name) { At = supertype.At }, supertype.Arguments!, null) { At = supertype.At });
      var arguments = (this.Arguments(constructor, call, null, strict: true)
        ?? throw Refuse(KotlinFrontend.Type, supertype, $"the arguments for the constructor of '{@base.Name}' do not fit it")).Values;
      this.Flush(body);
      body.Add(new IrExprStmt(new IrCall(constructor.Creator!.Function, IrType.Void, [new IrLocalRef(self), .. arguments])));
    } else if (container.LibraryBase is { } library) {
      // The constructor of the exception class of the library, with no message or with one (#2699).
      var supertype = container.Supertypes.First(supertype => supertype.Arguments is not null);
      IrExpr[] arguments = supertype.Arguments switch {
        [] => [],
        [var message] when message is not (KNamedArgument or KSpread or KLambda) => [this.Expression(message, IrType.String) is { Type.IsString: true } text
          ? text : throw Refuse(KotlinFrontend.Type, message, $"the message of '{supertype.Type.Name}' is a String that is not null here")],
        _ => throw Refuse(KotlinFrontend.Type, supertype, $"the constructor of '{supertype.Type.Name}' with a cause or named arguments is outside the imported subset")
      };
      this.Flush(body);
      body.Add(new IrExprStmt(new IrCall(IrExceptionClass.Constructor(library, arguments.Length).Function, IrType.Void, [new IrLocalRef(self), .. arguments])));
    }

    this._baseArguments = null;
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
  /// <remarks>The body of an inner class reaches the members of the classes around it through the instances it holds of them (#2725).</remarks>
  private IrExpr? ThisOf(Container container)
    // The receiver of an extension is the value alone, not the instances around it.
    => (this._this is { } self ? this.Through(self, container, around: !this._extending) : null) ?? this.DispatchOf(container);

  /// <summary>The instance of a class the body of an extension of a class reaches through its dispatch receiver (#4301); <see langword="null"/> elsewhere.</summary>
  private IrExpr? DispatchOf(Container container) => this._dispatch is { } dispatch ? this.Through(dispatch, container, around: true) : null;

  /// <summary>
  /// The instance of a class that a receiver is, or with <paramref name="around"/> an instance around it. With <paramref name="labeled"/>
  /// an instance of a class derived from it is passed over, as a label names the class whose body it is (#4742).
  /// </summary>
  private IrExpr? Through(IrLocal self, Container container, bool around, bool labeled = false) {
    if (self.Type.EnumType is { } enumeration)
      return ReferenceEquals(enumeration, container.Enum) ? new IrLocalRef(self) : null;

    IrExpr instance = new IrLocalRef(self);
    for (var own = this.ContainerOf(self.Type); own is not null; own = own.Outer) {
      if (labeled ? ReferenceEquals(own, container) : own.Supers.Contains(container))
        return instance;

      if (!around || this.OuterOf(own, instance) is not { } outer)
        return null;

      instance = outer;
    }

    return null;
  }

  /// <summary>The container of a class of the IR.</summary>
  private Container? ContainerOf(IrType type)
    => type.ClassType is { } declared && this._byType.TryGetValue(declared, out var container) ? container
      : type.EnumType is { } enumeration && this._byEnum.TryGetValue(enumeration, out var enumClass) ? enumClass
      : type.InterfaceType is { } contract && this._byInterface.TryGetValue(contract, out var implemented) ? implemented : null;

  /// <summary>
  /// The object or class a name or a qualified name stands for, where no variable or property of that
  /// name hides it, through whose name its static members are reached: not an object with supertypes,
  /// whose name is its instance (#2580).
  /// </summary>
  private Container? StaticContainer(KExpression expression)
    => this.NamedContainer(expression) is { } container && !this._singletons.ContainsKey(container) && !(this._typingFields && this.IsSingleton(container)) ? container : null;

  /// <summary>The object or class a name or a qualified name stands for, where no variable or property of that name hides it.</summary>
  private Container? NamedContainer(KExpression expression) {
    switch (expression) {
      // The object itself in its init blocks and initializers, whose statics have no instance (#3879).
      case KName { Name: "this" } when this._this is null && this._builders.Count == 0 && this._initOwner is { } initialized && ReferenceEquals(this._container, initialized):
        return initialized;
      case KName { Name: var name } when this.Scope.Find(name) is null && !this.IsValueName(name) && this.PropertyOfReceiver(expression, name) is null:
        foreach (var container in this.Containers) {
          if (NestedOf(container, name) is { } nested)
            return nested;

          if (container.SimpleName == name && !ReferenceEquals(container, this._file) && !this.HiddenByImport(container))
            return container;
        }

        return null;
      case KMember { Safe: false, Receiver: var receiver, Name: var name } when this.NamedContainer(receiver) is { } outer:
        return outer.Nested.GetValueOrDefault(name);
      default:
        return null;
    }
  }

  /// <summary>Whether a name is a property the body sees, which hides a class or object of the name.</summary>
  private bool IsValueName(string name) => this.Containers.TakeWhile(container => !this.Imports(container, name))
    .Any(container => container.Properties.ContainsKey(name) || MemberOf(container, name) is not null && this.ThisOf(container) is not null);

  /// <summary>Whether a container is the scope of the imports and gives the name a type, which hides what the top of the files declares (#4320).</summary>
  private bool Imports(Container container, string name) => ReferenceEquals(container, this.Imported) && container.Nested.ContainsKey(name);

  /// <summary>Refuses a private member reached from outside its container.</summary>
  private void CheckAccess(bool isPrivate, Container owner, string name, KNode at) {
    if (isPrivate && !this._container.Within(owner))
      throw Refuse(KotlinFrontend.Function, at, $"'{name}' is private in '{owner.Name}'");
  }

  /// <summary>The value of a property of an instance: its field, or a call of its getter, a character where the getter is one's (#4357).</summary>
  private IrExpr Read(InstanceProperty member, IrExpr target, KNode at) {
    this.CheckAccess(member.Private, member.Owner, member.Name, at);
    if (member.Field is { } field && !this.IsOverridden(member, member.Getter, target, at))
      return new IrFieldLoad(target, field);

    if (this._unimplemented.Contains(member.Getter!) && this._fieldBelow.Contains(member.Getter!) && this.IsBeingMade(target))
      throw Refuse(KotlinFrontend.Type, at, $"the property '{member.Name}', which a class below '{member.Owner.Name}' keeps in a field, is outside the imported subset while an instance is made");

    var call = new IrMethodCall(member.Type, member.Getter!, target, []) { Kind = this.CallKind(member.Getter!) };
    return this._charGetters.Contains(member.Getter!) || member.Field is { } held && this._charFields.Contains(held) ? this.Char(call) : call;
  }

  /// <summary>The accessors of properties with a field that a class below overrides.</summary>
  private readonly HashSet<IrMethod> _overriddenAccessors = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// Whether a property with a field is another one in a class below, so that only its accessor reaches the field
  /// (#5006). Where the instance is still being made Kotlin calls the accessor of a class whose fields have no
  /// values yet, which is refused.
  /// </summary>
  private bool IsOverridden(InstanceProperty member, IrMethod? accessor, IrExpr target, KNode at) {
    if (accessor is null || !this._overriddenAccessors.Contains(accessor) || ReferenceEquals(this._function?.Method, accessor))
      return false;

    return !this.IsBeingMade(target) ? true
      : throw Refuse(KotlinFrontend.Type, at, $"the property '{member.Name}', which a class below '{member.Owner.Name}' overrides, is outside the imported subset while an instance is made");
  }

  /// <summary>Whether an instance is the one the constructor being lowered makes.</summary>
  private bool IsBeingMade(IrExpr target)
    => this._function is { Kind: Callable.Constructor } && target is IrLocalRef { Local: var local } && ReferenceEquals(local, this._this);

  /// <summary>The getters of properties declared <c>Char</c> or <c>Char?</c>, whose reads are characters, not numbers (#4357).</summary>
  private readonly HashSet<IrMethod> _charGetters = new(ReferenceEqualityComparer.Instance);

  /// <summary>Notes a getter as a character's where the property is declared <c>Char</c> or <c>Char?</c>.</summary>
  private void MarkCharGetter(IrMethod getter, KTypeRef? type) {
    if (type is { } declared && Unqualified(declared.Name) == "Char")
      this._charGetters.Add(getter);
  }

  /// <summary>The value of a static property of a container.</summary>
  private IrExpr ReadStatic(Property property, Container owner, string name, KNode at) {
    this.CheckAccess(property.IsPrivate, owner, name, at);
    // A const val is the constant itself, which initializes nothing, as in Kotlin; any other read is a use of the object (#3879).
    return property.Getter is { } getter ? this.Invoke(getter, null, [], at)
      : property.Constant is { } constant ? new IrConstRef(constant)
      : this._constantGlobals.Contains(property.Global!) ? new IrGlobalRef(property.Global!)
      : this.Initialized(owner, new IrGlobalRef(property.Global!));
  }

  /// <summary>
  /// Whether an <c>init</c> block of a class assigns a property, <c>x = …</c> or <c>this.x = …</c>,
  /// which makes one without an initializer a field its constructor stores; that every path assigns
  /// it once before it is read, kotlinc has checked.
  /// </summary>
  private static bool AssignsInInit(KClass type, string name)
    => type.Members.OfType<KInit>().Any(init => KotlinAstWalker.Descendants(init.Body).Any(pair => pair.Node is KAssignment { Operator: "=" } assignment
      && assignment.Target switch {
        KName target => target.Name == name,
        KMember { Receiver: KName { Name: "this" } } member => member.Name == name,
        _ => false
      }));

  /// <summary>
  /// The place a property of an instance is: its type and the statement that stores a value into it;
  /// a <c>val</c> an <c>init</c> block assigns is a place in the body of its class's constructor.
  /// </summary>
  private (IrType Type, Func<IrExpr, IrStmt> Store) MemberPlace(InstanceProperty member, IrExpr target, KNode at) {
    this.CheckAccess(member.Private, member.Owner, member.Name, at);
    var initializing = this._function is { Kind: Callable.Constructor } constructor && ReferenceEquals(constructor.Owner, member.Owner)
      && member.Owner.AssignedInInit.Contains(member.Name) && member.Field is not null;
    if (!initializing && member.Setter is { } setter && (member.Field is null || this.IsOverridden(member, setter, target, at) || !ReferenceEquals(this._function?.Method, setter) && !this.IsBeingMade(target)))
      return (member.Type, value => new IrExprStmt(new IrMethodCall(IrType.Void, setter, target, [value]) { Kind = this.CallKind(setter) }));

    if (!initializing && (!member.Mutable || member.Field is null))
      throw Refuse(KotlinFrontend.Function, at, $"'{member.Name}' is a val and cannot be reassigned");

    this.CheckAccess(member.PrivateSetter, member.Owner, member.Name + "'s setter", at);
    var field = member.Field!;
    return (member.Type, value => new IrFieldStore(target, field, value));
  }

  /// <summary>The place a static property is.</summary>
  private (IrType Type, Func<IrExpr, IrStmt> Store) StaticPlace(Property property, Container owner, string name, KNode at) {
    this.CheckAccess(property.IsPrivate, owner, name, at);
    // A val without an initializer is assigned by an init block of its object (#3879).
    if (!property.Mutable && !ReferenceEquals(this._initOwner, owner))
      throw Refuse(KotlinFrontend.Function, at, $"'{name}' is a val and cannot be reassigned");

    this.CheckAccess(property.PrivateSetter, owner, name + "'s setter", at);
    if (property.Setter is { } setter)
      return (property.Type, value => new IrExprStmt(this.Invoke(setter, null, [value], at)));

    var global = property.Global!;
    return (global.Type, value => this.Initialized(owner, new IrGlobalAssign(global, value)));
  }

  /// <summary>A name the body sees that is a property: of the instance through <c>this</c>, of a container, or <see langword="null"/>.</summary>
  private IrExpr? PropertyName(KName name) {
    foreach (var container in this.Containers) {
      if (this._typingFields && this.ThisOf(container) is not null && this.LaterMember(container, name.Name) is { } undeclared)
        return undeclared;

      if (MemberOf(container, name.Name) is { } member && this.ThisOf(container) is { } self)
        return this.Read(member, self, name);

      if (container.Enum is { } enumeration) {
        if (EntryOf(enumeration, name.Name) is { } entry)
          return entry;

        if (this.ThisOf(container) is { } receiver && this.EnumMember(container, receiver, name.Name) is { } value)
          return value;
      }

      if (container.Properties.TryGetValue(name.Name, out var property))
        return this.ReadStatic(property, container, name.Name, name);

      if (this._typingFields && LaterStatic(container, name.Name) is { } later)
        return this.LaterStaticValue(later, container);
    }

    return null;
  }

  /// <summary>Whether the type of a property's initializer is being worked out, before the statics of the file are lowered and the methods of the classes declared; <see cref="MethodsOf"/> then declares the methods it is asked for (#3365).</summary>
  private bool _typingFields;

  /// <summary>The statics whose type <see cref="LaterStaticType"/> is working out, so that two that read each other are refused rather than followed for ever.</summary>
  private readonly HashSet<KProperty> _typingStatics = [];

  /// <summary>A property of an object or a companion that is not lowered yet, or <see langword="null"/>.</summary>
  private static KProperty? LaterStatic(Container container, string name)
    => container.Statics.OfType<KProperty>().FirstOrDefault(property => property.Receiver is null && property.Name == name);

  /// <summary>
  /// A call of a method of the class whose fields are being typed, which <see cref="MethodsEarly"/> cannot
  /// declare before the class's own fields (#3368): the result of the method of its name and its number of
  /// arguments, in the class or a supertype, stands in for the value in the probe. The result is the declared
  /// one, or one read from a plain body (<see cref="ResultOf"/>). <see langword="null"/> where no method of the
  /// name takes the arguments.
  /// </summary>
  private IrExpr? LaterMethodCall(Container container, string name, KCall call) {
    if (!this._typingFields)
      return null;

    var given = call.Arguments.Count + (call.Trailing is null ? 0 : 1);
    var candidates = container.Supers.Where(super => super.Class is not null)
      .SelectMany(super => super.Class!.Members.OfType<KFunction>().Where(function => function.Name == name && function.Receiver is null
        && function.Parameters.Count >= given && function.Parameters.Skip(given).All(parameter => parameter.Default is not null)).Select(function => (super, function)))
      .ToList();
    if (candidates.Count == 0)
      return null;

    var outer = this._container;
    try {
      var results = candidates.Select(candidate => {
        this._container = candidate.super;
        return candidate.function.TypeParameters.Count == 0 ? this.ResultOf(candidate.function) : null;
      }).ToList();
      return results.Contains(null) || results.Distinct().Count() != 1
        ? throw Refuse(KotlinFrontend.Function, call, $"the result of the function '{name}' is needed before it is declared: declare its type")
        : new IrThrowExpression(results[0]!, new IrConst(IrType.I32, 0));
    } finally {
      this._container = outer;
    }
  }

  /// <summary>
  /// The type of a static the initializer of a field reads before the statics are lowered - a constant
  /// of the companion declared after the field, or of an object a nested class stands in (#2595): its
  /// declared type, else the type of its initializer, which stands in for the value in the probe, a
  /// character where the static is one.
  /// </summary>
  private IrThrowExpression LaterStaticValue(KProperty property, Container container) {
    var (type, isChar) = this.LaterStaticType(property, container);
    var value = new IrThrowExpression(type, new IrConst(IrType.I32, 0));
    return isChar ? this.Char(value) : value;
  }

  private (IrType Type, bool IsChar) LaterStaticType(KProperty property, Container container) {
    if (property.Type is { } declared)
      return (this.TypeOf(declared), Unqualified(declared.Name) == "Char");

    if (property.Initializer is null || !this._typingStatics.Add(property))
      throw Refuse(KotlinFrontend.Function, property, $"the type of the property '{property.Name}' is needed before it is declared");

    var (outerContainer, outerThis, outerScope) = (this._container, this._this, this._scope);
    try {
      this._container = container;
      this._this = null;
      this._scope = new Names(null);
      return this.Probe(() => {
        var value = this.Expression(property.Initializer, null);
        return (value.Type, this.IsChar(value));
      });
    } finally {
      (this._container, this._this, this._scope) = (outerContainer, outerThis, outerScope);
      this._typingStatics.Remove(property);
    }
  }

  /// <summary>The place a name the body sees is, or <see langword="null"/>.</summary>
  private (IrType Type, Func<IrExpr, IrStmt> Store)? PropertyPlace(KName name) {
    foreach (var container in this.Containers) {
      if (MemberOf(container, name.Name) is { } member && this.ThisOf(container) is { } self)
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

    if (owner.Enum is { } enumeration) {
      if (EntryOf(enumeration, member.Name) is { } entry)
        return entry;

      if (member.Name == "entries")
        return Entries(enumeration);
    }

    if (owner.Properties.TryGetValue(member.Name, out var property))
      return this.ReadStatic(property, owner, member.Name, member);

    return this._typingFields && LaterStatic(owner, member.Name) is { } later
      ? this.LaterStaticValue(later, owner)
      : throw Refuse(KotlinFrontend.Function, member, $"'{owner.Name}' has no property '{member.Name}'");
  }

  /// <summary><c>receiver.name</c> as a property of an instance, or <see langword="null"/> where the receiver is no instance of a class.</summary>
  private IrExpr? InstanceMemberRead(IrExpr receiver, KMember member) {
    if (this.ContainerOf(receiver.Type) is not { } container)
      return null;

    if (container.Enum is not null)
      return this.EnumMember(container, receiver, member.Name) ?? this.ExtensionRead(receiver, member)
        ?? throw Refuse(KotlinFrontend.Function, member, $"the enum class '{container.Name}' has no property '{member.Name}'");

    if (this.IsJavaFile(receiver.Type))
      return this.JavaFileProperty(receiver, member) ?? this.ExtensionRead(receiver, member) ?? throw JavaFileMemberRefused(member, member.Name);

    if (this.IsJavaProperties(receiver.Type))
      return this.JavaPropertiesProperty(receiver, member) ?? this.ExtensionRead(receiver, member) ?? throw JavaPropertiesMemberRefused(member, member.Name);

    if (this.IsJavaRandom(receiver.Type))
      return this.ExtensionRead(receiver, member) ?? throw JavaRandomMemberRefused(member, member.Name);

    if (this.IsJavaStream(receiver.Type))
      return this.JavaStreamProperty(receiver, member) ?? this.ExtensionRead(receiver, member) ?? throw JavaStreamMemberRefused(member, this.JavaStreamName(receiver.Type), member.Name);

    if (this.ResultValue(receiver.Type) is not null)
      return this.ResultProperty(receiver, member);

    if (this.IsMessageDigest(receiver.Type))
      return this.MessageDigestProperty(receiver, member) ?? this.ExtensionRead(receiver, member) ?? throw MessageDigestMemberRefused(member, member.Name);

    if (this.IsBufferView(receiver.Type))
      return this.ExtensionRead(receiver, member) ?? throw JavaNioMemberRefused(member, this.ViewValue(receiver.Type) + "Buffer", member.Name);

    if (this.IsByteBuffer(receiver.Type) || this.IsByteOrder(receiver.Type))
      return (this.IsByteBuffer(receiver.Type) ? this.ByteBufferProperty(receiver, member) : null) ?? this.ExtensionRead(receiver, member)
        ?? throw JavaNioMemberRefused(member, this.IsByteBuffer(receiver.Type) ? "ByteBuffer" : "ByteOrder", member.Name);

    if (this._typingFields && this.LaterMember(container, member.Name) is { } later)
      return later;

    return MemberOf(container, member.Name) is { } found
      ? this.Read(found, receiver, member)
      : this.ExtensionRead(receiver, member) ?? this.ExceptionMember(receiver, member) ?? throw Refuse(KotlinFrontend.Function, member, $"the class '{container.Name}' has no property '{member.Name}'");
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

    if (member.Receiver is KSuper super)
      return this.SuperPlace(super, member);

    var receiver = this.Value(this.Expression(member.Receiver, null));
    if (this.ContainerOf(receiver.Type) is not { } container)
      return null;

    if (MemberOf(container, member.Name) is not { } found)
      throw Refuse(KotlinFrontend.Function, member, $"the class '{container.Name}' has no property '{member.Name}'");

    var target = once ? this.Once(receiver, "receiver") : receiver;
    var (memberType, memberStore) = this.MemberPlace(found, target, member);
    return (memberType, memberStore, () => this.Read(found, target, member));
  }

  /// <summary>A call by a simple name of a method of the instance, a function of a container or a constructor, or <see langword="null"/>.</summary>
  /// <summary>
  /// Whether a name is a function the program declares where a call stands: a local function, or a
  /// function or method of a container around it. Such a function hides the standard library's of its
  /// name, as <c>check</c> and <c>require</c> (#2696).
  /// </summary>
  private bool DeclaresFunction(string name)
    => this.Scope.FindFunction(name) is not null || this.Containers.Any(container => this.MethodsOf(container, name) is not null || container.Functions.ContainsKey(name));

  private IrExpr? ContainerCall(string name, KCall call) {
    // The functions nearest to the call that do not take its arguments: what is refused where no container further out takes them either.
    Func<IrExpr>? unfit = null;
    var containers = this.Containers.ToList();
    for (var index = 0; index < containers.Count; ++index) {
      var container = containers[index];
      var levels = this.FunctionsOf(container, name).ToList();
      for (var level = 0; level < levels.Count; ++level) {
        var (overloads, self) = levels[level];
        // Kotlin looks further out for a function of the name that takes the arguments (#4806); nothing is probed where there is none.
        if (unfit is null && level == levels.Count - 1 && !containers.Skip(index + 1).Any(outer => this.FunctionsOf(outer, name).Any()) || this.Takes(overloads, call, self))
          return this.UserCall(name, overloads, call, self);

        unfit ??= () => this.UserCall(name, overloads, call, self);
      }

      if (levels.Count > 0)
        continue;

      if (container.Generics.TryGetValue(name, out var generic) && (!generic.Instance || this.ThisOf(container) is not null))
        return this.GenericCall(generic.Function, call, container, generic.Instance ? this.ThisOf(container) : null);

      if (ReferenceEquals(container, this._file) && this._classTemplates.TryGetValue(name, out var template))
        return this.Construct(this.Instance(template, this.ClassTypeArguments(template, call), call), call);

      if (NestedOf(container, name) is { } nested)
        return this.Construct(nested, call);
    }

    return unfit?.Invoke();
  }

  /// <summary>The functions of a name a container gives a call in the body being lowered, nearest first: the methods of the instance it reaches, with that instance, and the container's own, a companion's among them.</summary>
  private IEnumerable<(List<Signature> Overloads, IrExpr? Self)> FunctionsOf(Container container, string name) {
    if (this.MethodsOf(container, name) is { } methods && this.ThisOf(container) is { } self)
      yield return (methods, self);

    this.DeclareEarly(container, name);
    if (container.Functions.TryGetValue(name, out var functions))
      yield return (functions, null);
  }

  /// <summary>The functions of objects declared before their turn, by <see cref="DeclareEarly"/>.</summary>
  private readonly HashSet<KFunction> _declaredEarly = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// Declares the functions of an object of a name before the object's functions are declared: the
  /// type of a property of a class nested in the object is inferred from its initializer while the
  /// fields are declared, and the initializer may call them, <c>val luma = rgbToXyz(p)</c>.
  /// </summary>
  private void DeclareEarly(Container container, string name) {
    if (this._declared.Contains(container))
      return;

    var outer = this._container;
    try {
      foreach (var function in container.Statics.OfType<KFunction>().Where(function => function.Name == name && this._declaredEarly.Add(function)))
        this.Guard(function, () => this.DeclareFunction(function, container, instance: false));
    } finally {
      this._container = outer;
    }
  }

  /// <summary>
  /// Declares the methods of a name of a class before the class's functions are declared, as
  /// <see cref="DeclareEarly"/> does those of an object: the type of a property is inferred from its
  /// initializer while the fields are declared, and the initializer may call a method of another class,
  /// <c>val luma = m[1, 2]</c> or <c>m.get(1, 2)</c> (#3365). The fields of a class declared later are
  /// declared first, which its methods read; an override waits for its turn, when what it overrides is
  /// declared.
  /// </summary>
  private void MethodsEarly(Container container, string name) {
    if (this._declared.Contains(container) || container.Failed || container.Enum is not null || container.Class is not { } type)
      return;

    var typing = this._typingFields;
    try {
      this.Aside(() => {
        this.DeclareFields(container);
        if (container.Failed || container.Interface is null && container.Type is not { IsDefined: true })
          return;

        foreach (var function in type.Members.OfType<KFunction>().Where(function => function.Name == name && !function.Modifiers.Contains("override") && this._declaredEarly.Add(function)))
          this.Guard(function, () => this.DeclareFunction(function, container, instance: true));
      });
    } finally {
      this._typingFields = typing;
    }
  }

  /// <summary>The classes whose constructor <see cref="ConstructEarly"/> declared before their turn.</summary>
  private readonly HashSet<Container> _constructedEarly = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// Declares the constructor of a class called before the class's turn, as <see cref="DeclareEarly"/>
  /// does a function: from the initializer of a property typed with the fields, <c>val BT2020 =
  /// Primaries(…)</c> in a companion that another class's initializer reads.
  /// </summary>
  private void ConstructEarly(Container type) {
    if (type.Constructor is not null || type.Failed || type.Enum is not null || type.Interface is not null || type.Class is not { } declaration
      || this._declared.Contains(type) || !this._constructedEarly.Add(type))
      return;

    var outer = this._container;
    try {
      this.Guard(declaration, () => this.DeclareConstructor(type, declaration));
    } finally {
      this._container = outer;
    }
  }

  /// <summary>A call of the constructor of a class.</summary>
  private IrExpr Construct(Container type, KCall call, IrExpr? receiver = null) {
    this.ConstructEarly(type);
    if (type.Constructor is not { } constructor)
      throw Refuse(KotlinFrontend.Type, call, type.Failed ? $"the class '{type.Name}' is outside the imported subset"
        : type.Enum is not null ? $"the enum class '{type.Name}' has no constructor to call" : $"the object '{type.Name}' is no class and has no constructor");

    if (type.IsAbstract)
      throw Refuse(KotlinFrontend.Type, call, $"the abstract class '{type.Name}' has no instances of its own");

    this.CheckAccess(type.IsPrivate, type.Outer!, type.Name, call);
    return this.UserCall(type.Name, [constructor], this.IsInner(type) ? this.WithOuter(type, call, receiver) : call, null);
  }

  /// <summary><c>Owner.f(…)</c> as a call of a function of an object or a class, or of a nested class's constructor; <see langword="null"/> where the receiver names none.</summary>
  private IrExpr? StaticMemberCall(KMember member, KCall call) {
    if (this.StaticContainer(member.Receiver) is not { } owner)
      return null;

    if (owner.Enum is { } enumeration && member.Name is "values" or "valueOf" && !owner.Functions.ContainsKey(member.Name))
      return this.EnumFunction(enumeration, member.Name, call);

    if (owner.Functions.TryGetValue(member.Name, out var functions))
      return this.UserCall(member.Name, functions, call, null);

    if (owner.Generics.TryGetValue(member.Name, out var generic) && !generic.Instance)
      return this.GenericCall(generic.Function, call, owner, null);

    if (owner.Nested.TryGetValue(member.Name, out var nested))
      return this.IsInner(nested) ? throw Refuse(KotlinFrontend.Type, call, $"the inner class '{nested.Name}' is made by an instance of '{owner.Name}'") : this.Construct(nested, call);

    throw Refuse(KotlinFrontend.Function, call, $"'{owner.Name}' has no function '{member.Name}'");
  }

  /// <summary><c>receiver.f(…)</c> as a call of a method of an instance, or <see langword="null"/> where the receiver is no instance of a class.</summary>
  private IrExpr? InstanceMemberCall(IrExpr receiver, KMember member, KCall call) {
    if (this.ContainerOf(receiver.Type) is not { } container)
      return null;

    if (this.IsProgression(receiver.Type) && member.Name == "isEmpty" && call is { Arguments.Count: 0, Trailing: null })
      return this.ProgressionEmpty(receiver);

    if (this.IsProgression(receiver.Type) && this.ProgressionCall(receiver, member, call) is { } progressed)
      return progressed;

    if (this.IsRegex(receiver.Type))
      return this.RegexCall(receiver, member, call);

    if (this.IsJavaFile(receiver.Type))
      return this.JavaFileCall(receiver, member, call) ?? this.ExtensionCall(receiver, member, call) ?? throw JavaFileMemberRefused(call, member.Name);

    if (this.IsMessageDigest(receiver.Type))
      return this.MessageDigestCall(receiver, member, call) ?? this.ExtensionCall(receiver, member, call) ?? throw MessageDigestMemberRefused(call, member.Name);

    if (this.IsJavaProperties(receiver.Type))
      return this.JavaPropertiesCall(receiver, member, call) ?? this.ExtensionCall(receiver, member, call) ?? throw JavaPropertiesMemberRefused(call, member.Name);

    if (this.IsJavaRandom(receiver.Type))
      return this.JavaRandomCall(receiver, member, call) ?? this.ExtensionCall(receiver, member, call) ?? throw JavaRandomMemberRefused(call, member.Name);

    if (this.IsBufferView(receiver.Type))
      return this.BufferViewCall(receiver, member, call) ?? this.ExtensionCall(receiver, member, call) ?? throw JavaNioMemberRefused(call, this.ViewValue(receiver.Type) + "Buffer", member.Name);

    if (this.IsByteBuffer(receiver.Type))
      return this.ByteBufferCall(receiver, member, call) ?? this.ExtensionCall(receiver, member, call) ?? throw JavaNioMemberRefused(call, "ByteBuffer", member.Name);

    if (this.IsJavaStream(receiver.Type))
      return (this.IsInputStream(receiver.Type) ? this.InputStreamCall(receiver, member, call) : this.IsOutputStream(receiver.Type) ? this.OutputStreamCall(receiver, member, call) : this.FileChannelCall(receiver, member, call))
        ?? this.ExtensionCall(receiver, member, call) ?? throw JavaStreamMemberRefused(call, this.JavaStreamName(receiver.Type), member.Name);

    if (this.IsByteOrder(receiver.Type))
      return this.ByteOrderCall(receiver, member, call) ?? this.ExtensionCall(receiver, member, call) ?? throw JavaNioMemberRefused(call, "ByteOrder", member.Name);

    if (this.IsStringBuilder(receiver.Type))
      return this.StringBuilderCall(receiver, member, call) ?? this.ExtensionCall(receiver, member, call) ?? throw StringBuilderMemberRefused(call, member.Name);

    if (this.IsCharset(receiver.Type))
      return this.CharsetCall(receiver, member, call) ?? this.ExtensionCall(receiver, member, call)
        ?? throw Refuse(KotlinFrontend.Function, call, $"the member '{member.Name}' of java.nio.charset.Charset is outside the imported subset");

    if (container.Nested.TryGetValue(member.Name, out var inner) && this.IsInner(inner) && this.MethodsOf(container, member.Name) is null)
      return this.Construct(inner, call, receiver);

    // A method that does not take the arguments leaves the call to an extension that does (#4493).
    if (this.MethodsOf(container, member.Name) is { } methods && (this.ExtensionsOf(this._extensions, receiver.Type, member.Name) is not { } extensions
        || methods.Any(method => this.Takes(method, call)) || !extensions.Any(extension => this.Takes(extension, call))))
      return this.UserCall(member.Name, methods, call, receiver);

    // A generic method of the class or of a class it extends, specialized on its owner (#2565).
    return container.Supers.FirstOrDefault(super => super.Generics.GetValueOrDefault(member.Name) is { Instance: true }) is { } owner
      ? this.GenericCall(owner.Generics[member.Name].Function, call, owner, receiver)
      : this.ExtensionCall(receiver, member, call) ?? this.LaterMethodCall(container, member.Name, call) ?? throw Refuse(KotlinFrontend.Function, call, $"the class '{container.Name}' has no function '{member.Name}'");
  }

  /// <summary>The entry of an enum of a name, as a constant of the enum, or <see langword="null"/>.</summary>
  private static IrConst? EntryOf(IrEnumType enumeration, string name)
    => enumeration.Members.FirstOrDefault(member => member.Name == name) is { } entry ? new IrConst(IrType.Enum(enumeration), entry.Value) : null;

  /// <summary><c>E.entries</c> and <c>E.values()</c>: the entries in declaration order, in an array.</summary>
  private static IrExpr Entries(IrEnumType enumeration)
    => new IrIntrinsic(IrIntrinsicOp.EnumValues, IrType.Array(IrType.Enum(enumeration)), [new IrConst(IrType.Enum(enumeration), 0)]);

  /// <summary>The ordinal of a value of an enum.</summary>
  private static IrExpr Ordinal(IrExpr value)
    => value is IrConst constant ? new IrConst(IrType.I32, constant.Value) : new IrConvert(IrType.I32, value);

  /// <summary>
  /// Whether a value is computed from constants alone, so that computing it on each read of an entry's
  /// property is computing it once: <c>"a" + "b"</c>, <c>4f / 3f</c>, <c>null</c>, <c>-1</c>. An integer
  /// division or remainder by anything but a constant other than zero is not, since it may throw.
  /// </summary>
  private static bool IsConstantValue(IrExpr value)
    => IrTree.Nodes(value).All(node => node switch {
      IrConst or IrBigConst or IrStrConst or IrConstRef or IrNone or IrNull or IrSome or IrUnary or IrConvert => true,
      IrBinary { Op: IrBinaryOp.Divide or IrBinaryOp.Remainder } binary when !binary.Type.IsFloat => binary.Right is IrConst { Value: not 0 },
      IrBinary => true,
      IrIntrinsic { Op: IrIntrinsicOp.StrConcat } => true,
      _ => false
    });

  /// <summary>
  /// A <c>val</c> of the body of an enum class as the function of its getter, which every read calls:
  /// <c>val moving: Boolean get() = this == MOTION</c>, or <c>val size = label.length</c>, whose
  /// initializer reads the entry's constructor properties and constants only, so that computing it on
  /// each read is computing it once per entry. A <c>var</c>, a setter and an initializer that calls a
  /// function or makes a lambda are refused.
  /// </summary>
  private static KFunction EnumGetter(KProperty property, KClass type) {
    if (property.Mutable || property.Setter is not null)
      throw Refuse(KotlinFrontend.Type, property, $"the var '{property.Name}' of the body of the enum class '{type.Name}', whose entries would share it, is outside the imported subset");

    if (property.Receiver is not null)
      throw Refuse(KotlinFrontend.Type, property, $"the extension property '{property.Name}' of the enum class '{type.Name}' is outside the imported subset");

    if (property.Getter is { Body: null, Expression: null } or null && property.Initializer is null)
      throw Refuse(KotlinFrontend.Function, property, $"the property '{property.Name}' has no initializer");

    if (property.Getter is { } getter && (getter.Body is not null || getter.Expression is not null) && property.Initializer is not null)
      throw Refuse(KotlinFrontend.Type, getter, $"the getter of the property '{property.Name}' has a backing field, which is outside the imported subset");

    if (property.Initializer is { } initializer && KotlinAstWalker.Descendants(initializer).Select(pair => pair.Node).Prepend(initializer).Any(node => node is KCall or KLambda or KObjectExpression))
      throw Refuse(KotlinFrontend.Type, initializer, $"the initializer of the property '{property.Name}' of the enum class '{type.Name}' computes more than its entry's properties, which is outside the imported subset");

    return new KFunction(property.Name, [], property.Type, property.Getter?.Body, property.Getter?.Expression ?? property.Initializer) {
      At = property.At, Modifiers = property.Modifiers, Annotations = property.Annotations
    };
  }

  /// <summary><c>e.name</c>, <c>e.ordinal</c> and the properties of an enum class's constructor, or <see langword="null"/>.</summary>
  private IrExpr? EnumMember(Container container, IrExpr receiver, string name) {
    switch (name) {
      case "name":
        return new IrIntrinsic(IrIntrinsicOp.EnumToString, IrType.String, [receiver]);
      case "ordinal":
        return Ordinal(receiver);
    }

    if (container.EnumGetters.ContainsKey(name) && this.MethodsOf(container, name) is [{ Declaration.Parameters.Count: 0 } getter])
      return this.Invoke(getter, receiver, [], getter.Declaration);

    if (!container.EnumProperties.TryGetValue(name, out var property))
      return null;

    if (receiver is IrConst constant)
      return property.Values[constant.Value];

    var type = IrType.Enum(container.Enum!);
    return new IrCall(this.EnumHelper(container.Enum!, name, property.Type, type, !container.IsPrivate, self => {
      // The value of the entry: one return per entry but the last, whose value is the one that is left.
      var body = new List<IrStmt>();
      for (var index = 0; index < property.Values.Length - 1; ++index)
        body.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, Ordinal(self), new IrConst(IrType.I32, index)), new IrBlock([new IrReturn(property.Values[index])]), null));

      body.Add(new IrReturn(property.Values[^1]));
      return body;
    }), property.Type, [receiver]);
  }

  /// <summary>
  /// A function of the module for an enum - the getter of a property of its entries, <c>valueOf</c> -
  /// made once: a call of it evaluates its argument where it stands, as Kotlin does. The getter of a
  /// property of an enum class that is not private is public, the property's own API (#2723).
  /// </summary>
  private string EnumHelper(IrEnumType enumeration, string member, IrType result, IrType parameter, bool isPublic, Func<IrExpr, List<IrStmt>> body) {
    // Named once; made again where a probe, whose helpers go when it ends, made it.
    var key = $"{enumeration.Name}.{member}";
    if (!this._enumHelpers.TryGetValue(key, out var name)) {
      name = this.TakeName(key);
      this._enumHelpers[key] = name;
    } else if (this._helpers.ContainsKey(name))
      return name;

    var argument = new IrLocal(parameter.IsString ? "name" : "entry", parameter);
    this._helpers[name] = new IrFunction(name, isPublic, result, [argument], [], new IrBlock(body(new IrLocalRef(argument))));
    return name;
  }

  /// <summary>
  /// The getters of the properties of every enum class that is not private, made whether the file
  /// reads them or not: they are the enum's public API, which the callers of the translation use (#2723).
  /// </summary>
  private void PublishEnumProperties() {
    foreach (var container in this.AllContainers(this._file).Where(container => container is { Enum: not null, IsPrivate: false }))
      foreach (var name in container.EnumProperties.Keys)
        this.Guard(container.Class!, () => this.EnumMember(container, new IrLocalRef(new IrLocal("entry", IrType.Enum(container.Enum!))), name));
  }

  private readonly Dictionary<string, string> _enumHelpers = new(StringComparer.Ordinal);

  /// <summary><c>E.values()</c>, and <c>E.valueOf(name)</c>, which throws <c>IllegalArgumentException</c> for a name of no entry.</summary>
  private IrExpr EnumFunction(IrEnumType enumeration, string name, KCall call) {
    if (name == "values")
      return call.Arguments.Count == 0 ? Entries(enumeration) : throw Refuse(KotlinFrontend.Function, call, "values() takes no arguments");

    if (call.Arguments is not [var argument] || argument is KNamedArgument)
      throw Refuse(KotlinFrontend.Function, call, "valueOf takes one argument");

    var type = IrType.Enum(enumeration);
    var text = this.Coerce(this.Expression(argument, IrType.String), IrType.String, argument);
    return new IrCall(this.EnumHelper(enumeration, "valueOf", type, IrType.String, false, given => {
      var body = new List<IrStmt>();
      foreach (var member in enumeration.Members)
        body.Add(new IrIf(new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [given, new IrStrConst(member.Name)]), new IrBlock([new IrReturn(new IrConst(type, member.Value))]), null));

      body.Add(new IrThrow(this.NewException(IrExceptionClass.ArgumentException, $"No enum constant {enumeration.Name}")));
      return body;
    }), type, [text]);
  }

  /// <summary>A call of a signature: of a function of the module, a method on its receiver, or a constructor.</summary>
  private IrExpr Invoke(Signature signature, IrExpr? receiver, List<IrExpr> arguments, KNode at, IrExpr? dispatch = null) {
    this.CheckAccess(!signature.IsPublic, signature.Owner, signature.Name, at);
    IrExpr call = signature.Kind switch {
      // An instance of a class, or a call of a function of an object, is a use of it, which initializes a companion's statics or the object's first (#3879).
      Callable.Constructor => this.Initialized(signature.Owner, new IrNew(IrType.Object(signature.Owner.Type!), signature.Creator!, arguments)),
      Callable.Method when signature.Method!.IsStatic => this.Initialized(signature.Owner, new IrMethodCall(signature.Result, signature.Method!, null, arguments) { Kind = this.CallKind(signature.Method) }),
      Callable.Method => new IrMethodCall(signature.Result, signature.Method!, receiver, arguments) { Kind = this.CallKind(signature.Method) },
      Callable.DefaultMethod => new IrCall(signature.IrName, signature.Result, [receiver!, .. arguments]),
      Callable.EnumMethod => new IrCall(signature.IrName, signature.Result, [receiver!, .. arguments]),
      Callable.Extension => new IrCall(signature.IrName, signature.Result,
        [.. signature.Dispatch is null ? (IrExpr[])[] : [dispatch ?? this.Dispatching(signature.Dispatch)!], this.Coerce(receiver!, signature.Receiver!, at), .. arguments]),
      _ => new IrCall(signature.IrName, signature.Result, arguments)
    };
    // The result of a function declared Char, or whose expression body is one, is a character (#2703).
    return signature.Declaration.Result is { Nullable: false } declared && Unqualified(declared.Name) == "Char" || this._charResults.Contains(signature) ? this.Char(call) : call;
  }

  #endregion


  /// <summary>A type alias inside a class or an object, which only the top of a file declares here (#3830).</summary>
  private static KotlinRefusal NestedAlias(KTypeAlias alias)
    => Refuse(KotlinFrontend.Type, alias, $"the typealias '{alias.Name}' inside a class or an object is outside the imported subset: one at the top of a file is in it");
}
