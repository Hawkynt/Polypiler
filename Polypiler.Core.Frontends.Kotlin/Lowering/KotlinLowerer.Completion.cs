using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// What a class has of the members its interfaces declare and it does not write itself. The default body
/// that runs is the one of the interface closest to the class, whichever interface declared the member
/// first (#5022); an <c>abstract</c> class declares the members it leaves to the classes below (#5009).
/// An interface that declares an inherited member again has no second member of the name (#5010).
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>A member of an interface as an interface of a class declares it: its own, or an inherited one again.</summary>
  /// <param name="Contract">The interface.</param>
  /// <param name="Member">The member, of the interface that declared it first.</param>
  /// <param name="Body">The default body the interface gives it, or <see langword="null"/> where it is abstract there.</param>
  private sealed record InterfaceMember(Container Contract, IrMethod Member, Signature? Body);

  /// <summary>The function of the default body of a member of an interface, by the member's method.</summary>
  private readonly Dictionary<IrMethod, Signature> _defaults = new(ReferenceEqualityComparer.Instance);

  /// <summary>The methods a class was given for the members of its interfaces, each with the default body it calls.</summary>
  private readonly Dictionary<IrMethod, Signature> _delegates = new(ReferenceEqualityComparer.Instance);

  /// <summary>The members without a body the IR does not declare abstract, an accessor or an override: their body throws, and nothing runs it.</summary>
  private readonly HashSet<IrMethod> _unimplemented = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether a method has no body a call of it could run.</summary>
  private bool IsAbstract(IrMethod method) => method.Dispatch == IrDispatch.Abstract || this._unimplemented.Contains(method);

  /// <summary>The default body of a member of an interface: a function of the module whose first parameter is the receiver.</summary>
  private Signature DefaultBody(Container container, IrMethod method, KFunction declaration, IReadOnlyList<IrType> parameters, IrType? result, Signature? inherited = null) {
    var irName = this.TakeName((inherited is null && container.IrMethods.Contains(method) ? method.Function : $"{container.Interface!.Name}.{method.Function[(method.Function.LastIndexOf('.') + 1)..]}") + "_default");
    var signature = new Signature(declaration.Name, irName, parameters, [.. declaration.Parameters.Select(parameter => parameter.Default)], result ?? IrType.Void, true, declaration) {
      Owner = container, Kind = Callable.DefaultMethod, Infer = result is not null ? null : inherited is null ? this.Inferred : _ => inherited.Result
    };
    this._bodies.Add(signature);
    return signature;
  }

  #region Members an interface declares again

  /// <summary>Whether a property of an interface is one it inherits, of the same type and accessors, which it declares again: then it is that member, here with this default body or without one.</summary>
  private bool RedeclaresProperty(Container container, KProperty property, IrType type, KFunction getter) {
    if (!property.Modifiers.Contains("override") || MemberOf(container, property.Name) is not { } inherited || inherited.Type != type || inherited.Mutable != property.Mutable)
      return false;

    if (OverriddenAccessors(container, property.Name, member => member.Getter).Interfaces is not [var read])
      return false;

    container.Redeclared[read] = property.Getter is null ? null : this.DefaultBody(container, read, getter, [], type);
    if (inherited.Setter is { } written)
      container.Redeclared[written] = property.Setter is null ? null : this.DefaultBody(container, written, SetterDeclaration(property), [type], IrType.Void);

    return true;
  }

  /// <summary>Whether a function of an interface is one it inherits, of the same result, which it declares again. Without a declared result type the one of the inherited function stands.</summary>
  private bool RedeclaresFunction(Container container, KFunction function, IReadOnlyList<IrType> parameters, IrType? result) {
    if (!function.Modifiers.Contains("override") || this.Overridden(container, function.Name, parameters).Interfaces is not [var member])
      return false;

    var inherited = SignatureOf(container, member)!;
    if (result is not null && result != inherited.Result)
      return false;

    container.Redeclared[member] = function.Body is null && function.Expression is null ? null : this.DefaultBody(container, member, function, parameters, result, inherited);
    return true;
  }

  /// <summary>The signature of a function of an interface a class or an interface has.</summary>
  private static Signature? SignatureOf(Container container, IrMethod member)
    => container.Supers.SelectMany(super => super.Methods.GetValueOrDefault(member.Name) ?? []).FirstOrDefault(signature => ReferenceEquals(signature.Method, member));

  /// <summary>Every declaration of a member in the interfaces a class or an interface has.</summary>
  private IEnumerable<InterfaceMember> InterfaceMembers(Container container)
    => container.Supers.Where(super => super is { Interface: not null, Failed: false }).SelectMany(contract => contract.IrMethods.Select(member => new InterfaceMember(contract, member, this._defaults.GetValueOrDefault(member)))
      .Concat(contract.Redeclared.Select(again => new InterfaceMember(contract, again.Key, again.Value))));

  /// <summary>The declaration of a member that stands for a class: that of an interface no other one of them extends, one with a body first.</summary>
  private static InterfaceMember Closest(IReadOnlyList<InterfaceMember> declared)
    => declared.Where(member => !declared.Any(other => !ReferenceEquals(other.Contract, member.Contract) && other.Contract.Supers.Contains(member.Contract)))
      .OrderBy(member => member.Body is null).First();

  /// <summary>The default body a class or an interface has for a member of an interface, which <c>super</c> calls.</summary>
  private Signature? DefaultIn(Container container, IrMethod member)
    => this.InterfaceMembers(container).Where(declared => ReferenceEquals(declared.Member, member)).ToList() is { Count: > 0 } declared ? Closest(declared).Body : null;

  #endregion

  #region Members a class does not write

  /// <summary>
  /// Gives a class the members of its interfaces that it does not write, once its own are declared and
  /// before a class below looks for what it overrides: those with a default body as methods that call it,
  /// one its base class has under the same name as an override that calls that, and in an abstract class
  /// the others as abstract members.
  /// </summary>
  private void Complete(Container container, bool accessors) {
    if (container.Type is null || container.Class is null)
      return;

    var groups = new List<List<InterfaceMember>>();
    foreach (var declared in this.InterfaceMembers(container).Where(declared => declared.Member.Kind != IrMethodKind.Method == accessors)) {
      var group = groups.FirstOrDefault(others => others[0].Member.Kind == declared.Member.Kind && others[0].Member.Name == declared.Member.Name && ParametersOf(container, others[0]).SequenceEqual(ParametersOf(container, declared)));
      if (group is null)
        groups.Add(group = []);

      group.Add(declared);
    }

    foreach (var group in groups)
      this.Guard(container.Class, () => this.Complete(container, group));
  }

  /// <summary>The types that tell a member from another of its name: the parameters of a function, the type of a property.</summary>
  private static IReadOnlyList<IrType> ParametersOf(Container container, InterfaceMember declared)
    => declared.Member.Kind == IrMethodKind.Method ? SignatureOf(container, declared.Member)!.Parameters : [MemberOf(declared.Contract, declared.Member.Name)!.Type];

  private void Complete(Container container, List<InterfaceMember> group) {
    var closest = Closest(group);
    List<IrMethod> members = [.. group.Select(declared => declared.Member).Distinct()];
    var present = Lineage(container).SelectMany(type => type.IrMethods).FirstOrDefault(method => method.Implements.Any(members.Contains));

    // A base class that calls the body of a wider interface, or leaves the member out, gives way to a closer body.
    var replaced = closest.Body is { } body && present is not null && !container.IrMethods.Contains(present)
      && (this._delegates.TryGetValue(present, out var called) ? !ReferenceEquals(called, body) : this._unimplemented.Contains(present) || present.Dispatch == IrDispatch.Abstract);
    var missing = replaced ? members : members.Where(member => !Lineage(container).Any(type => type.IrMethods.Any(method => method.Implements.Contains(member)))).ToList();
    if (missing.Count == 0)
      return;

    var parameters = ParametersOf(container, closest);
    var inherited = Lineage(container).Skip(1).Select(type => OwnMethod(type, closest.Member, parameters)).FirstOrDefault(method => method is not null);
    if (closest.Body is null && (inherited is null || this.IsAbstract(inherited)) && !container.IsAbstract || container.IrMethods.Any(method => method.Implements.Any(members.Contains)))
      return;

    if (inherited is { IsVirtual: false } or { IsSealedOverride: true })
      throw Refuse(KotlinFrontend.Type, container.Class!, $"the class '{container.Name}' implements '{closest.Member.Name}' of '{closest.Contract.Name}' by a member of a base class that is not open, which is outside the imported subset");

    this.AddInherited(container, closest, missing, inherited);
  }

  /// <summary>A class and its base classes, the nearest first.</summary>
  private static IEnumerable<Container> Lineage(Container container) => container.Supers.TakeWhile(super => super.Interface is null);

  /// <summary>The public method or accessor a class itself has with the name and the types of a member of an interface.</summary>
  private static IrMethod? OwnMethod(Container type, IrMethod member, IReadOnlyList<IrType> parameters) {
    if (member.Kind == IrMethodKind.Method)
      return type.Methods.GetValueOrDefault(member.Name)?.FirstOrDefault(signature => signature.IsPublic && signature.Parameters.SequenceEqual(parameters))?.Method;

    return type.Members.GetValueOrDefault(member.Name) is { Private: false } property && property.Type == parameters[0] ? member.Kind == IrMethodKind.Getter ? property.Getter : property.Setter : null;
  }

  /// <summary>The method of a class for a member of its interfaces it does not write: it calls the default body or the base class's method, or is abstract.</summary>
  private void AddInherited(Container container, InterfaceMember closest, IReadOnlyList<IrMethod> implemented, IrMethod? overridden) {
    var at = container.Class!.At;
    var member = closest.Member;
    var irName = this.TakeName($"{container.Type!.Name}.{member.Kind switch { IrMethodKind.Getter => "get_", IrMethodKind.Setter => "set_", _ => "" }}{member.Name}");
    var body = closest.Body;
    var written = body is not null || overridden is not null && !this.IsAbstract(overridden);
    var method = new IrMethod(member.Name, irName, false) {
      Kind = member.Kind, Implements = [.. implemented], Overrides = overridden, IsSealedOverride = overridden is not null && !container.IsOpen,
      Dispatch = overridden is not null ? IrDispatch.Override : !written && member.Kind == IrMethodKind.Method ? IrDispatch.Abstract : container.IsOpen ? IrDispatch.Virtual : IrDispatch.Instance
    };
    this.Declare(container, method);
    if (body is not null)
      this._delegates[method] = body;
    else if (!written && method.Dispatch != IrDispatch.Abstract)
      this._unimplemented.Add(method);

    if (member.Kind != IrMethodKind.Method) {
      var type = MemberOf(closest.Contract, member.Name)!.Type;
      this._bodies.Add(this.AccessorOf(container, member.Name, method, type, written ? this.SuperAccess(member, type, body is null ? null : closest.Contract, at) : null, at));
      if (implemented.Any(this._charGetters.Contains))
        this._charGetters.Add(method);

      return;
    }

    var source = SignatureOf(container, member)!;
    var parameters = (body ?? source).Declaration.Parameters.Select(parameter => parameter with { Default = null }).ToList();
    var called = new KCall(new KMember(SuperOf(body is null ? null : closest.Contract, at), member.Name, false) { At = at }, [.. parameters.Select(parameter => (KExpression)new KName(parameter.Name) { At = at })], null) { At = at };
    var signature = new Signature(member.Name, irName, source.Parameters, source.Defaults, IrType.Void, true, new KFunction(member.Name, parameters, source.Declaration.Result, null, written ? called : null) { At = at }) {
      Owner = container, Kind = Callable.Method, Method = method, Infer = own => this.ResultLike(source, own)
    };
    if (!container.Methods.TryGetValue(member.Name, out var overloads))
      container.Methods[member.Name] = overloads = [];

    overloads.Add(signature);
  }

  /// <summary>The result of a method that stands for another one, a character where that one's is.</summary>
  private IrType ResultLike(Signature source, Signature own) {
    var result = source.Result;
    if (this._charResults.Contains(source))
      this._charResults.Add(own);

    return result;
  }

  private static KSuper SuperOf(Container? contract, KPosition at) => new(contract is null ? null : new KTypeRef(contract.Name, [], false) { At = at }) { At = at };

  /// <summary><c>super&lt;I&gt;.p</c>, or <c>super&lt;I&gt;.p = value</c>, as the body of an accessor.</summary>
  private KFunction SuperAccess(IrMethod member, IrType type, Container? contract, KPosition at) {
    var target = new KMember(SuperOf(contract, at), member.Name, false) { At = at };
    return member.Kind == IrMethodKind.Getter ? new KFunction(member.Name, [], null, null, target) { At = at }
      : SetterOf(member.Name, target, at);
  }

  /// <summary>A setter that assigns its value to a place.</summary>
  private static KFunction SetterOf(string name, KExpression place, KPosition at) {
    var value = new KName("value") { At = at };
    var parameter = new KParameter(value.Name, new KTypeRef("Any", [], false) { At = at }, null) { At = at };
    return new KFunction(name, [parameter], new KTypeRef("Unit", [], false) { At = at }, new KBlock([new KAssignment(place, "=", value) { At = at }]) { At = at }, null) { At = at };
  }

  /// <summary>An accessor without a body, or with the one given, as a member of its class: the getter with the property, the setter added to it.</summary>
  private Signature AccessorOf(Container container, string name, IrMethod method, IrType type, KFunction? body, KPosition at) {
    if (method.Kind == IrMethodKind.Getter) {
      container.IrProperties.Add(new IrProperty(name, type) { Getter = method });
      container.Members[name] = new InstanceProperty(name, type, null, method, false, false, false, container);
      return new Signature(name, method.Function, [], [], type, true, body ?? new KFunction(name, [], null, null, null) { At = at }) { Owner = container, Kind = Callable.Getter, Method = method };
    }

    if (method.Kind == IrMethodKind.Setter) {
      var index = container.IrProperties.FindIndex(property => property.Name == name);
      container.IrProperties[index] = container.IrProperties[index] with { Setter = method, HasSetter = true };
    }

    container.Members[name] = container.Members[name] with { Mutable = true, Setter = method };
    return new Signature(name, method.Function, [type], [null], IrType.Void, true, body ?? SetterOf(name, new KName(name) { At = at }, at) with { Body = null }) { Owner = container, Kind = Callable.Method, Method = method };
  }

  /// <summary>An <c>abstract</c> property of a class (#5021): accessors a class below overrides.</summary>
  private void AddAbstract(Container container, KProperty property) {
    if (!container.IsAbstract)
      throw Refuse(KotlinFrontend.Type, property, $"the abstract property '{property.Name}' of the class '{container.Name}', which is not abstract");

    if (property.Type is null || property.Initializer is not null || (property.Getter ?? property.Setter) is not null)
      throw Refuse(KotlinFrontend.Type, property, $"the abstract property '{property.Name}' declares its type and has neither an initializer nor accessors");

    if (container.Members.ContainsKey(property.Name))
      throw Refuse(KotlinFrontend.Function, property, $"the property '{property.Name}' is declared twice");

    var type = this.TypeOf(property.Type);
    var (read, written) = this.OverriddenBy(container, property.Name, type, property.Modifiers, property.Mutable, privateSetter: false, property);
    List<IrMethod> accessors = [this.DeclareAccessor(container, property.Name, IrMethodKind.Getter, read)];
    if (property.Mutable)
      accessors.Add(this.DeclareSetter(container, property.Name, read, written));

    foreach (var method in accessors) {
      this._unimplemented.Add(method);
      this._bodies.Add(this.AccessorOf(container, property.Name, method, type, null, property.At));
    }

    this.MarkCharGetter(container.Members[property.Name].Getter!, property.Type);
  }

  /// <summary>Refuses a class with instances that lacks a member of its interfaces or an abstract one of its base classes.</summary>
  private void Implement(Container container) {
    foreach (var nested in container.Nested.Values)
      this.Implement(nested);

    if (container.Type is null || container.Failed || container.Class is not { } declaration || container.IsAbstract)
      return;

    var methods = Lineage(container).SelectMany(type => type.IrMethods).ToList();
    foreach (var (contract, member, _) in this.InterfaceMembers(container).DistinctBy(declared => declared.Member))
      if (methods.FirstOrDefault(method => method.Implements.Contains(member)) is not { } implementation || this.IsAbstract(implementation))
        this.Guard(declaration, () => throw Refuse(KotlinFrontend.Type, declaration, $"the class '{container.Name}' does not implement '{member.Name}' of '{contract.Name}'"));

    foreach (var abstraction in methods.Where(method => method.Implements.Count == 0 && this.IsAbstract(method) && ReferenceEquals(methods.First(other => ReferenceEquals(other.Root, method.Root)), method)))
      this.Guard(declaration, () => throw Refuse(KotlinFrontend.Type, declaration, $"the class '{container.Name}' does not implement the abstract '{abstraction.Name}'"));
  }

  #endregion

}
