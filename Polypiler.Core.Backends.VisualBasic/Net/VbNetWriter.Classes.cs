using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

/// <summary>
/// The classes and interfaces of a module (#3202) as classes and interfaces nested in the Visual Basic
/// module: fields, properties, constructors and methods with their names, their hierarchy and their
/// dispatch, as the lowering table of <c>docs/architecture/VISUALBASIC-BACKEND.md</c> states them.
/// </summary>
internal sealed partial class VbNetWriter {

  /// <summary>The names of the members of a class or an interface and of what it inherits.</summary>
  private sealed class MemberNames(MemberNames? inherited) {

    /// <summary>The name of each field, property, method and static field, by the member itself.</summary>
    public Dictionary<object, string> Names { get; } = inherited is null ? new(ReferenceEqualityComparer.Instance) : new(inherited.Names, ReferenceEqualityComparer.Instance);

    /// <summary>Every name a member has, inherited ones among them.</summary>
    public HashSet<string> Taken { get; } = inherited is null ? new(StringComparer.OrdinalIgnoreCase) : new(inherited.Taken, StringComparer.OrdinalIgnoreCase);

    /// <summary>The methods of a name, which overload one another: the name in the source and the types of the parameters of each.</summary>
    public Dictionary<string, (string Source, List<string> Signatures)> Groups { get; }
      = inherited is null ? new(StringComparer.OrdinalIgnoreCase) : inherited.Groups.ToDictionary(pair => pair.Key, pair => (pair.Value.Source, pair.Value.Signatures.ToList()), StringComparer.OrdinalIgnoreCase);

    /// <summary>The names of methods of a base class the class itself has another method of.</summary>
    public HashSet<string> Overloading { get; } = new(StringComparer.OrdinalIgnoreCase);

  }

  private readonly Dictionary<IrTypeDeclaration, MemberNames> _memberNames = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<string, IrClassType> _owners = new(StringComparer.Ordinal);
  private readonly Dictionary<string, IrInterfaceType> _contracts = new(StringComparer.Ordinal);
  private readonly Dictionary<string, (IrClassType Owner, IrGlobal Global)> _staticFields = new(StringComparer.Ordinal);
  private readonly Dictionary<string, IrFunction> _bodies = new(StringComparer.Ordinal);
  private readonly HashSet<IrClassType> _skipped = new(ReferenceEqualityComparer.Instance);
  private IrModule _module = null!;
  private string _moduleName = "";
  private IrClassType? _class;

  /// <summary>Whether a function is the body of a member of a class or the signature of one of an interface, which the module itself does not declare.</summary>
  private bool IsMember(IrFunction function) => this._owners.ContainsKey(function.Name) || this._contracts.ContainsKey(function.Name);

  /// <summary>The classes and interfaces that are written as such: not the records of shapes and not <c>IDisposable</c>.</summary>
  private static bool IsWrittenClass(IrTypeDeclaration declaration) => declaration is IrClassType && !IsShape(declaration) || declaration is IrInterfaceType { IsDisposable: false };

  /// <summary>Finds the class of each member, before any name is given.</summary>
  private void FindMembers(IrModule module) {
    this._module = module;
    foreach (var function in module.Functions)
      this._bodies[function.Name] = function;
    foreach (var contract in module.Types.OfType<IrInterfaceType>())
      foreach (var function in contract.Functions)
        this._contracts[function] = contract;

    foreach (var type in module.Types.OfType<IrClassType>().Where(IsWrittenClass)) {
      foreach (var function in type.Functions)
        this._owners[function] = type;
      foreach (var global in type.StaticFields)
        this._staticFields[global.Name] = (type, global);
      if (type.Constructors.Any(constructor => constructor.SkipsBase))
        this._skipped.UnionWith(type.Lineage.Skip(1));
    }
  }

  /// <summary>A name of the module where an expression stands: through the module where a member of the class being written has the name too.</summary>
  private VnExpression Outer(string name)
    => this._class is { } type && (this.MembersOf(type).Taken.Contains(name) || VbNetNaming.IsInherited(name, IrExceptionClass.IsException(type)))
      ? new VnMember(new VnName(this._moduleName), name) : new VnName(name);

  /// <summary>A global: a variable of the module, or the shared field of the class that owns it.</summary>
  private VnExpression Global(IrGlobal global)
    => this._staticFields.TryGetValue(global.Name, out var field)
      ? new VnMember(this.Outer(this._typeNames[field.Owner]), this.MembersOf(field.Owner).Names[field.Global])
      : this.Outer(this._globals[global.Name]);

  /// <summary>A name of a member no other member of the class or of its bases has, but for the methods it overloads.</summary>
  private static string TakeMember(MemberNames members, string source, string fallback) {
    var name = VbNetNaming.Free(VbNetNaming.Member(source, fallback), members.Taken.Contains);
    members.Taken.Add(name);
    return name;
  }

  /// <summary>The name of a method: the one of the methods it overloads, or one of its own where Visual Basic could not tell two of them apart.</summary>
  private string TakeMethod(MemberNames members, IrMethod method, HashSet<string> own) {
    var function = this._bodies[method.Function];
    var signature = string.Join(", ", function.Parameters.Skip(method.IsStatic ? 0 : 1).Select(parameter => this.TypeName(parameter.Type)));
    var wanted = VbNetNaming.Member(method.Name, "Method");
    if (members.Groups.TryGetValue(wanted, out var group) && group.Source == method.Name && !group.Signatures.Contains(signature, StringComparer.OrdinalIgnoreCase)) {
      group.Signatures.Add(signature);
      if (!own.Contains(wanted))
        members.Overloading.Add(wanted);
      return wanted;
    }

    var name = TakeMember(members, method.Name, "Method");
    members.Groups[name] = (method.Name, [signature]);
    own.Add(name);
    return name;
  }

  /// <summary>
  /// The names of the members of a class, those of its bases included, or of an interface: a method
  /// that overrides has the name of the method it overrides, the methods and properties choose before the
  /// fields, and a name that differs from another one in nothing but its case takes a number.
  /// </summary>
  private MemberNames MembersOf(IrTypeDeclaration declaration) {
    if (this._memberNames.TryGetValue(declaration, out var known))
      return known;

    var type = declaration as IrClassType;
    var members = new MemberNames(type?.Base is { IsLibrary: false } @base ? this.MembersOf(@base) : null);
    this._memberNames[declaration] = members;
    if (declaration is IrInterfaceType { BaseInterfaces: var bases })
      foreach (var inherited in bases)
        members.Taken.UnionWith(this.MembersOf(inherited).Taken);
    members.Taken.Add(this._moduleName);
    if (type is not null && IrExceptionClass.IsException(type))
      members.Taken.UnionWith(VbNetNaming.ExceptionMembers);
    members.Taken.UnionWith(VbNetNaming.ObjectMembers);

    var methods = type?.Methods ?? ((IrInterfaceType)declaration).Methods;
    var properties = type?.Properties ?? ((IrInterfaceType)declaration).Properties;
    foreach (var property in properties)
      if ((property.Getter ?? property.Setter)?.Overrides?.Root is { } overridden && this._owners.TryGetValue(overridden.Function, out var owner))
        members.Names[property] = this.MembersOf(owner).Names[owner.PropertyOf(overridden)!];
      else {
        members.Names[property] = TakeMember(members, property.Name, "Property");
        // The compiler names the field of an auto-property so.
        if (property.BackingField is not null)
          members.Taken.Add("_" + VbNetNaming.Bare(members.Names[property]));
      }

    var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var method in methods.Where(method => method.Kind == IrMethodKind.Method))
      members.Names[method] = method.Overrides?.Root is { } root ? this.MembersOf(this._owners[root.Function]).Names[root] : this.TakeMethod(members, method, own);

    if (type is null)
      return members;

    foreach (var field in type.Fields)
      if (type.PropertyOf(field) is { } property)
        members.Names[field] = this.IsAuto(property) ? members.Names[property] : "_" + VbNetNaming.Bare(members.Names[property]);
      else
        members.Names[field] = TakeMember(members, field.Name, "Field");
    foreach (var global in type.StaticFields)
      members.Names[global] = TakeMember(members, global.Name[(type.Name.Length + 1)..], "Field");
    return members;
  }

  /// <summary>Whether the compiler of the profile declares the field of a property itself; not that of a memory, which starts with a value of its own (#3267).</summary>
  private bool IsAuto(IrProperty property) => !property.Type.IsMemory && this.Has(property.HasSetter ? VbNetCapabilities.AutoProperty : VbNetCapabilities.ReadOnlyAutoProperty);

  /// <summary>
  /// The member of an object a field is: its own name, or its property where the profile keeps the
  /// value of the property in a private field and the object is not the one the class itself reads.
  /// </summary>
  private string MemberOf(IrExpr target, IrField field) {
    if (target.Type.ClassType is not { IsLibrary: false } type || IsShape(type))
      return this.FieldName(field);

    if (type.OwnerOf(field) is not { IsLibrary: false } owner)
      return this.FieldName(field);

    var names = this.MembersOf(owner).Names;
    return owner.PropertyOf(field) is { } property && !ReferenceEquals(owner, this._class) ? names[property] : names[field];
  }

  private static string Modifier(IrVisibility visibility) => visibility switch {
    IrVisibility.Public => "Public",
    IrVisibility.Internal => "Friend",
    IrVisibility.Protected => "Protected",
    _ => "Private"
  };

  /// <summary>Who may name a type; one only its declaring class may is the assembly's, as the types stand side by side.</summary>
  private static string TypeModifier(IrVisibility visibility) => visibility == IrVisibility.Private ? "Friend" : Modifier(visibility);

  /// <summary>The modifiers of a method or of the property of an accessor. A class nothing derives from declares nothing <c>Overridable</c>.</summary>
  private static string Modifiers(IrMethod method, bool isSealed, bool overloads) {
    var dispatch = method.Dispatch switch {
      IrDispatch.Static => " Shared",
      IrDispatch.Abstract => " MustOverride",
      IrDispatch.Virtual when !isSealed => " Overridable",
      IrDispatch.Override when method.IsSealedOverride && !isSealed => " NotOverridable Overrides",
      IrDispatch.Override => " Overrides",
      _ => ""
    };
    return Modifier(method.Visibility) + (overloads ? " Overloads" : "") + dispatch;
  }

  /// <summary>An interface: its methods and properties without bodies.</summary>
  private VnInterface Interface(IrInterfaceType type) {
    var names = this.MembersOf(type).Names;
    var members = new List<VnDeclaration>();
    foreach (var method in type.Methods.Where(method => method.Kind == IrMethodKind.Method))
      members.Add(this.Method(this._bodies[method.Function], names[method], "", 1, true));
    foreach (var property in type.Properties)
      members.Add(new VnProperty("", names[property], this.TypeName(property.Type)) { IsReadOnly = property.Setter is null, IsWriteOnly = property.Getter is null });
    return new VnInterface(TypeModifier(type.Visibility), this._typeNames[type], [.. type.BaseInterfaces.Select(this.InterfaceName)], members);
  }

  private string InterfaceName(IrInterfaceType type) => type.IsDisposable ? "System.IDisposable" : this._typeNames[type];

  /// <summary>A class with its members: the shared fields, the fields, the constructors, the properties and the methods.</summary>
  private VnClass Class(IrClassType type) {
    this._class = type;
    var members = this.MembersOf(type);
    var names = members.Names;
    var isSealed = !type.IsAbstract && !this._module.Types.OfType<IrClassType>().Any(other => ReferenceEquals(other.Base, type));
    var declared = new List<VnDeclaration>();
    this.BeginFunction(type.Name, []);
    foreach (var global in type.StaticFields)
      declared.Add(new VnField(this.StaticFieldModifiers(type, global), names[global], this.TypeName(global.Type), global.Initializer is null ? this.Default(global.Type) : this.Expression(global.Initializer)));
    foreach (var field in type.Fields)
      if (type.PropertyOf(field) is not { } property)
        // The equality of a record reads its fields from the module.
        declared.Add(new VnField((type.IsRecord && field.Visibility == IrVisibility.Private ? "Friend" : Modifier(field.Visibility)) + (field.IsReadOnly ? " ReadOnly" : ""), names[field], this.TypeName(field.Type), this.EmptyMemory(field.Type)));
      else if (!this.IsAuto(property))
        declared.Add(new VnField(property.HasSetter ? "Private" : "Private ReadOnly", names[field], this.TypeName(field.Type), this.EmptyMemory(field.Type)));

    // The initializer of the module gives the shared fields their values, which a use of the class alone does not run.
    if (type.StaticFields.Count > 0 && this._module.Initializer is not null)
      declared.Add(new VnMethod("Shared", "New", [], null, [new VnCallStatement(Call("System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor", new VnMember(Call("GetType", new VnName(this._moduleName)), "TypeHandle")))]));
    declared.AddRange(this.Constructors(type));
    foreach (var property in type.Properties)
      declared.AddRange(this.Property(type, property, isSealed));
    foreach (var method in type.Methods.Where(method => method.Kind == IrMethodKind.Method))
      declared.Add(this.Method(this._bodies[method.Function], names[method], Modifiers(method, isSealed, members.Overloading.Contains(names[method])), method.IsStatic ? 0 : 1, method.Dispatch == IrDispatch.Abstract) with {
        Implements = this.Implemented(type, [method])
      });

    this._class = null;
    this._function = "";
    return new VnClass(TypeModifier(type.Visibility) + (type.IsAbstract ? " MustInherit" : isSealed ? " NotInheritable" : ""), this._typeNames[type],
      type.Base is null ? null : this.TypeName(IrType.Object(type.Base)), [.. type.Interfaces.Select(this.InterfaceName)], declared);
  }

  /// <summary>The modifiers of a shared field: a private one code outside the class names is the assembly's, one nothing writes read-only.</summary>
  private string StaticFieldModifiers(IrClassType type, IrGlobal global) {
    bool Reads(IrExpr node) => node is IrGlobalRef reference && reference.Global.Name == global.Name;
    bool Names(IrStmt statement) => statement is IrGlobalAssign assign && assign.Global.Name == global.Name
      || (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement).SelectMany(nested => nested.Statements)).Any(Names);
    var visibility = Modifier(global.Visibility);
    if (global.Visibility == IrVisibility.Private
        && (this._module.Functions.Where(function => !type.Functions.Contains(function.Name)).Any(function => IrTree.Nodes(function.Body).Any(Reads) || Names(function.Body))
          || this._module.Globals.Where(other => !type.StaticFields.Contains(other)).Any(other => other.Initializer is not null && IrTree.Nodes(other.Initializer).Any(Reads))))
      visibility = "Friend";
    return visibility + " Shared" + (global.Mutability != IrGlobalMutability.Mutable && global.Initializer is not null ? " ReadOnly" : "");
  }

  /// <summary>
  /// The constructors. One that does nothing and is the only one is what the compiler writes itself. A
  /// class below that skips its bases (#1388) reaches them through a constructor that runs no code.
  /// </summary>
  private IEnumerable<VnMethod> Constructors(IrClassType type) {
    var isSkipped = this._skipped.Contains(type);
    foreach (var constructor in type.Constructors) {
      var function = this._bodies[constructor.Function];
      this.BeginMember(function, "New", 1);
      var parameters = this.Parameters(function, 1);
      var chain = function.Body.Statements is [IrExprStmt { Expression: IrCall call }, ..] && (this._owners.ContainsKey(call.Function) || IrExceptionClass.ConstructorOf(call.Function) is not null) ? call : null;
      var body = new List<VnStatement>();
      if (constructor.SkipsBase && type.Base is not null)
        body.Add(Chained("MyBase", [Typed(new VnLiteral("Nothing"), this.Uninitialized())]));
      else if (chain is not null) {
        var target = this._owners.GetValueOrDefault(chain.Function);
        var arguments = chain.Arguments.Skip(1).Select(argument => this.Argument(argument, target is not null && this.HasOverloads(target))).ToList();
        if (ReferenceEquals(target, type))
          body.Add(Chained("Me", arguments));
        else if (arguments.Count > 0)
          body.Add(Chained("MyBase", arguments));
      }

      body.AddRange(this.Statements(chain is null ? function.Body : new IrBlock([.. function.Body.Statements.Skip(1)])));
      if (type.Constructors.Count > 1 || isSkipped || parameters.Count > 0 || body.Count > 0 || constructor.Visibility != IrVisibility.Public)
        yield return new VnMethod(Modifier(constructor.Visibility), "New", parameters, null, body);
    }

    if (isSkipped)
      yield return new VnMethod("Protected", "New", [new("uninitialized", this.Uninitialized())], null, type.Base is null ? [] : [Chained("MyBase", [new VnName("uninitialized")])]);
  }

  private static VnCallStatement Chained(string target, IReadOnlyList<VnExpression> arguments) => new(new VnInvoke(new VnMember(new VnName(target), "New"), arguments));

  /// <summary>The class that marks the constructor that runs no code, which the module then declares.</summary>
  private string Uninitialized() {
    this._needsUninitialized = true;
    return VbNetHelpers.Uninitialized;
  }

  private bool _needsUninitialized;

  /// <summary>Whether a class has more than one constructor to choose from.</summary>
  private bool HasOverloads(IrClassType type) => type.Constructors.Count > 1 || this._skipped.Contains(type);

  private static VnInvoke Typed(VnExpression value, string type) => new(new VnName("DirectCast"), [value, new VnName(type)]);

  /// <summary>An argument; <c>Nothing</c> with its type where an overload has to be chosen by it.</summary>
  private VnExpression Argument(IrExpr argument, bool isOverloaded) {
    if (!isOverloaded && argument is IrLambda or IrFunctionRef or IrBoundMethod)
      return this.Untyped(argument);

    var value = this.Expression(argument);
    return isOverloaded && value is VnLiteral { Text: "Nothing" } ? Typed(value, this.TypeName(argument.Type)) : value;
  }

  /// <summary>Starts the names of a member: its receiver is <c>Me</c>, and no variable has the name of the member, which stands for its result.</summary>
  private void BeginMember(IrFunction function, string name, int receivers) {
    this.BeginFunction(function.Name, [name]);
    if (receivers > 0)
      this._locals[function.Parameters[0]] = "Me";
  }

  private List<VnParameter> Parameters(IrFunction function, int skipped) => [.. function.Parameters.Skip(skipped).Select(parameter => new VnParameter(this.LocalName(parameter), this.TypeName(parameter.Type)))];

  /// <summary>A method of a class, or of an interface or an abstract one, which has no body.</summary>
  private VnMethod Method(IrFunction function, string name, string modifiers, int receivers, bool isDeclaration) {
    this.BeginMember(function, name, receivers);
    return new VnMethod(modifiers, name, this.Parameters(function, receivers), this.ResultName(function), isDeclaration ? [] : this.Body(function)) { IsDeclaration = isDeclaration };
  }

  /// <summary>
  /// A property: one the compiler keeps the field of, one over its private field where the language
  /// has none, or its accessors. A setter of another type than the getter's is a method, <c>set_name</c>
  /// (#2376), as a property has one type.
  /// </summary>
  private IEnumerable<VnDeclaration> Property(IrClassType type, IrProperty property, bool isSealed) {
    var name = this.MembersOf(type).Names[property];
    var typeName = this.TypeName(property.Type);
    var implemented = this.Implemented(type, [.. new[] { property.Getter, property.Setter }.OfType<IrMethod>()]);
    var accessor = property.Getter ?? property.Setter;
    var modifiers = accessor is null ? Modifier(property.Visibility) : Modifiers(accessor, isSealed, false);
    if (property.BackingField is { } field) {
      var backing = new VnMember(new VnName("Me"), this.MembersOf(type).Names[field]);
      yield return new VnProperty(modifiers, name, typeName) {
        IsReadOnly = !property.HasSetter, Implements = implemented,
        Getter = this.IsAuto(property) ? null : [new VnReturn(backing)],
        Setter = this.IsAuto(property) || !property.HasSetter ? null : new(new("value", typeName), [new VnAssign(backing, "=", new VnName("value"))])
      };
      yield break;
    }

    var apart = property.Setter is { } setter && this.SetsApart(setter, property);
    List<VnStatement>? getter = null;
    VnSetter? written = null;
    if (property.Getter is { Dispatch: not IrDispatch.Abstract } get) {
      this.BeginMember(this._bodies[get.Function], name, 1);
      getter = this.AccessorBody(get);
    }

    if (property.Setter is { Dispatch: not IrDispatch.Abstract } set && !apart) {
      var function = this._bodies[set.Function];
      this.BeginMember(function, name, 1);
      written = new(this.Parameters(function, 1)[0], this.AccessorBody(set));
    }

    yield return new VnProperty(modifiers, name, typeName) {
      IsReadOnly = property.Setter is null || apart, IsWriteOnly = property.Getter is null, Getter = getter, Setter = written, Implements = implemented
    };
    if (apart)
      yield return this.Method(this._bodies[property.Setter!.Function], SetterName(name), Modifiers(property.Setter, isSealed, false), 1, property.Setter.Dispatch == IrDispatch.Abstract);
  }

  /// <summary>The accessor whose body is being written inside its property, or <see langword="null"/>.</summary>
  private IrMethod? _accessor;

  private List<VnStatement> AccessorBody(IrMethod accessor) {
    this._accessor = accessor;
    var body = this.Body(this._bodies[accessor.Function]);
    this._accessor = null;
    return body;
  }

  /// <summary>
  /// The object an accessor is called on (#3314): <c>Me</c> with its class named where the accessor calls
  /// itself, which the compiler takes for a mistake (BC42026) when the property is one of a bare <c>Me</c>.
  /// </summary>
  private VnExpression Receiver(VnExpression target, IrMethod called)
    => target is VnName { Name: "Me" } && this._accessor is { } accessor && accessor.Kind == called.Kind && accessor.Root.Function == called.Root.Function
      ? Call("DirectCast", target, this.Outer(this._typeNames[this._class!])) : target;

  private static string SetterName(string property) => "set_" + VbNetNaming.Bare(property);

  /// <summary>Whether a setter takes a value of another type than its property gives.</summary>
  private bool SetsApart(IrMethod setter, IrProperty property) => property.Getter is not null && this._bodies[setter.Function].Parameters[1].Type != property.Type;

  /// <summary>The members of interfaces a method or the accessors of a property are written to implement: those of the interfaces the class itself names.</summary>
  private List<string> Implemented(IrClassType type, IReadOnlyList<IrMethod> methods) {
    var named = type.Interfaces.SelectMany(contract => contract.Closure).ToHashSet();
    return [.. methods.SelectMany(method => method.Implements).Where(member => named.Contains(this._contracts[member.Function])).Select(this.ContractMember).Distinct(StringComparer.Ordinal)];
  }

  /// <summary>The name of a member of an interface with its interface: <c>I.M</c>.</summary>
  private string ContractMember(IrMethod member) {
    var contract = this._contracts[member.Function];
    return this.InterfaceName(contract) + "." + (contract.IsDisposable ? "Dispose" : this.MembersOf(contract).Names[contract.PropertyOf(member) ?? (object)member]);
  }

  /// <summary>
  /// A call of a method: on its object, on its class where it is shared, on <c>MyBase</c> for a base
  /// call; an accessor is its property, a setter an assignment, which only a statement writes.
  /// </summary>
  private VnExpression MethodCall(IrMethodCall call) {
    var (member, isOverloaded, _) = this.Callee(call);
    return call.Method.Kind == IrMethodKind.Getter ? member : new VnInvoke(member, [.. call.Arguments.Select(argument => this.Argument(argument, isOverloaded))]);
  }

  /// <summary>The member a call names, whether other methods of the class have its name, and whether it is a property.</summary>
  private (VnMember Member, bool IsOverloaded, bool IsProperty) Callee(IrMethodCall call) {
    var method = call.Method;
    IrTypeDeclaration declaration = this._owners.TryGetValue(method.Function, out var owner) ? owner : this._contracts[method.Function];
    var target = call.Kind == IrMethodCallKind.Base ? new VnName("MyBase") : call.Target is null ? this.Outer(this._typeNames[declaration]) : this.Expression(call.Target);
    if (declaration is IrInterfaceType { IsDisposable: true })
      return (new VnMember(target, "Dispose"), false, false);

    var members = this.MembersOf(declaration);
    var property = declaration is IrInterfaceType contract ? contract.PropertyOf(method) : owner!.PropertyOf(method);
    var name = members.Names[property ?? (object)method];
    if (property is not null)
      return method.Kind == IrMethodKind.Setter && this.SetsApart(method, property) ? (new VnMember(target, SetterName(name)), false, false) : (new VnMember(this.Receiver(target, method), name), false, true);

    // The receiver's own class may have added overloads the declaring class does not know.
    var receiver = call.Target?.Type.ClassType is { IsLibrary: false } type && !ReferenceEquals(type, declaration) ? this.MembersOf(type) : members;
    return (new VnMember(target, name), receiver.Groups.TryGetValue(name, out var group) && group.Signatures.Count > 1, false);
  }

  /// <summary>A call as a statement: a setter as an assignment, a getter evaluated and dropped.</summary>
  private void MethodStatement(IrMethodCall call, List<VnStatement> statements) {
    if (call.Method.Kind == IrMethodKind.Getter)
      statements.Add(new VnCallStatement(new VnInvoke(this.Helper(VbNetHelpers.Discard), [this.MethodCall(call)])));
    else if (this.Callee(call) is { IsProperty: true, Member: var member })
      statements.Add(new VnAssign(member with { Target = this.Place(member.Target, call.Target!.Type, statements) }, "=", this.Argument(call.Arguments[0], false)));
    else
      statements.Add(new VnCallStatement(this.MethodCall(call)));
  }

  /// <summary>A target an assignment may begin with: a variable that holds it where the statement would begin with <c>New</c>, <c>If(…)</c> or a parenthesis.</summary>
  private VnExpression Place(VnExpression target, IrType type, List<VnStatement> statements) {
    if (VnPrinter.CanBegin(target))
      return target;

    var name = this.Fresh("target");
    statements.Add(new VnDim(name, this.TypeName(type), target));
    return new VnName(name);
  }

}
