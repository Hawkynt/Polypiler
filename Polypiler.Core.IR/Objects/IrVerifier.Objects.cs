using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrVerifier {

  /// <summary>What a function of the module is to a class: a constructor, an instance method or a static method.</summary>
  /// <param name="Owner">The class.</param>
  /// <param name="IsConstructor">Whether it is a constructor.</param>
  /// <param name="IsStatic">Whether it is a static method, which has no receiver.</param>
  /// <param name="Method">The method, for a method.</param>
  private sealed record Member(IrClassType Owner, bool IsConstructor, bool IsStatic, IrMethod? Method);

  /// <summary>
  /// Checks the members of the classes of a module: every constructor and method names a function of
  /// the module that no other member names, a constructor's and an instance method's function take
  /// the receiver of the class first, a constructor returns nothing, an accessor has the shape of
  /// its kind, an auto-property's field is the class's own and of its type, and a static field is a
  /// global of the module.
  /// </summary>
  /// <returns>Each member function by name.</returns>
  private static Dictionary<string, Member> Members(IrModule module, TypeTable types, Dictionary<string, IrFunction> functions, List<Diagnostic> diagnostics) {
    var members = new Dictionary<string, Member>();
    var globals = module.Globals.ToHashSet();
    foreach (var type in types.Classes) {
      void Require(bool holds, string message) {
        if (!holds)
          diagnostics.Add(Error(type.Name, message));
      }

      void Add(string function, Member member) {
        Require(members.TryAdd(function, member), $"the function '{function}' is the body of two members");
        if (!functions.TryGetValue(function, out var body)) {
          Require(false, $"the function '{function}' of a member does not exist");
          return;
        }

        if (!member.IsStatic)
          Require(body.Parameters.Count > 0 && body.Parameters[0].Type.Representation == IrType.Object(type), $"the function '{function}' does not take the receiver of {type.Name} first");

        if (member.IsConstructor)
          Require(body.ReturnType.Representation == IrType.Void, $"the constructor '{function}' returns a value");

        var arity = body.Parameters.Count;
        switch (member.Method?.Kind) {
          case IrMethodKind.Getter:
            Require(arity == 1 && body.ReturnType.Representation != IrType.Void, $"the getter '{function}' takes a value or returns none");
            break;
          case IrMethodKind.Setter:
            Require(arity == 2 && body.ReturnType.Representation == IrType.Void, $"the setter '{function}' does not take one value and return nothing");
            break;
        }
      }

      foreach (var constructor in type.Constructors)
        Add(constructor.Function, new(type, true, false, null));

      foreach (var method in type.Methods)
        Add(method.Function, new(type, false, method.IsStatic, method));

      foreach (var property in type.Properties) {
        Require(property.BackingField is null || (type.Owns(property.BackingField) && property.BackingField.Type == property.Type),
          $"the property '{property.Name}' is backed by a field that is not one of its class's own of its type");
        Require(property.BackingField is not null || property.Getter is not null || property.Setter is not null, $"the property '{property.Name}' has neither a field nor an accessor");
        foreach (var accessor in new[] { property.Getter, property.Setter }.OfType<IrMethod>())
          Require(type.Methods.Contains(accessor), $"an accessor of the property '{property.Name}' is not a method of {type.Name}");
      }

      foreach (var global in type.StaticFields)
        Require(globals.Contains(global), $"the static field '{global.Name}' is not a global of the module");
    }

    Instances(module, types, functions, diagnostics);
    Values(module, types, functions, members, diagnostics);
    return members;
  }

  /// <summary>
  /// Checks the values of the classes (<see cref="IrClassType.Equality"/>, <see cref="IrClassType.Text"/>):
  /// the equality is a function of the module and no member, <c>(T, T) → bool</c>, of no record; its fields
  /// are the class's own, and there are none without it; the text is a function of the module and no member,
  /// <c>T → str</c>. And the optional parameters of every function (<see cref="IrFunction.OptionalParameters"/>):
  /// no more than it has after the receiver, each of an optional type.
  /// </summary>
  private static void Values(IrModule module, TypeTable types, Dictionary<string, IrFunction> functions, Dictionary<string, Member> members, List<Diagnostic> diagnostics) {
    foreach (var type in types.Classes.Where(type => type.HasValue)) {
      void Require(bool holds, string message) {
        if (!holds)
          diagnostics.Add(Error(type.Name, message));
      }

      var self = IrType.Object(type);
      bool Takes(string name, int count) => !members.ContainsKey(name) && functions.GetValueOrDefault(name) is { } body && body.Parameters.Count == count
        && body.Parameters.All(parameter => parameter.Type.Representation == self);
      if (type.Equality is { } equality)
        Require(!type.IsRecord && Takes(equality, 2) && functions[equality].ReturnType.Representation == IrType.Bool,
          $"the equality '{equality}' is no function of the module that compares two objects of the class, or the class is a record");

      foreach (var field in type.EqualityFields.Where(field => type.Equality is null || !type.Owns(field)).Take(1))
        Require(false, $"the equality compares a field '{field.Name}' that is not the class's, or the class has no equality");

      if (type.Text is { } text)
        Require(Takes(text, 1) && functions[text].ReturnType.Representation == IrType.String, $"the text '{text}' is no function of the module that writes an object of the class");
    }

    foreach (var function in module.Functions.Where(function => function.OptionalParameters != 0)) {
      var after = members.TryGetValue(function.Name, out var member) && !member.IsStatic ? function.Parameters.Count - 1 : function.Parameters.Count;
      if (function.OptionalParameters < 0 || function.OptionalParameters > after || function.Parameters.TakeLast(function.OptionalParameters).Any(parameter => !parameter.Type.IsOptional))
        diagnostics.Add(Error(function.Name, $"{function.OptionalParameters} optional parameters, which are not that many of its last ones of an optional type"));
    }
  }

  /// <summary>
  /// Checks the classes with one instance (<see cref="IrClassType.Instance"/>): the instance is a global of
  /// the module without an initializer, of the class's own type, which is no abstract class and has a
  /// constructor that takes nothing; the module's initializer makes it with that constructor in one of the
  /// statements it begins with, each of which makes an instance; and no other statement makes an object of
  /// the class or writes the global.
  /// </summary>
  private static void Instances(IrModule module, TypeTable types, Dictionary<string, IrFunction> functions, List<Diagnostic> diagnostics) {
    var singles = types.Classes.Where(type => type.Instance is not null).ToList();
    if (singles.Count == 0)
      return;

    var globals = module.Globals.ToHashSet();
    var instances = singles.Select(type => type.Instance!).ToHashSet();
    var initializer = module.Initializer is { } name ? functions.GetValueOrDefault(name) : null;
    var leading = (initializer?.Body.Statements ?? []).TakeWhile(statement => statement is IrGlobalAssign { Value: IrNew { Arguments.Count: 0 } } assignment && instances.Contains(assignment.Global)).Cast<IrGlobalAssign>().ToList();
    var all = module.Functions.SelectMany(function => function.Body.Statements.SelectMany(Statements)).ToList();
    foreach (var type in singles) {
      void Require(bool holds, string message) {
        if (!holds)
          diagnostics.Add(Error(type.Name, message));
      }

      var instance = type.Instance!;
      Require(globals.Contains(instance) && instance.Initializer is null && instance.Type.Representation == IrType.Object(type),
        $"the instance '{instance.Name}' is no global of the module of the class's type without an initializer");
      Require(!type.IsAbstract && type.Constructors.Any(constructor => functions.GetValueOrDefault(constructor.Function) is { Parameters.Count: 1 }),
        $"the class with one instance is abstract or has no constructor that takes nothing");
      var made = leading.Where(assignment => assignment.Global == instance).ToList();
      Require(made is [{ Value: IrNew creation }] && creation.Type.ClassType == type, $"the initializer of the module does not make the instance '{instance.Name}' first, once");
      Require(all.OfType<IrGlobalAssign>().Count(assignment => assignment.Global == instance) == 1
        && all.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes).OfType<IrNew>().Count(creation => creation.Type.ClassType == type) == 1,
        $"an object of the class with one instance is made, or its instance '{instance.Name}' written, outside the initializer's first statements");
    }
  }

  private sealed partial class FunctionCheck {

    /// <summary>The functions of the module that are members of a class.</summary>
    public IReadOnlyDictionary<string, Member> Members { get; init; } = new Dictionary<string, Member>();

    /// <summary>What the function checked is to its class, or <see langword="null"/> for a function of the module.</summary>
    private Member? Self => this.Members.GetValueOrDefault(function.Name);

    /// <summary>The receiver of the function checked, which it never assigns; <see langword="null"/> where it has none.</summary>
    private IrLocal? Receiver => this.Self is { IsStatic: false } ? function.Parameters[0] : null;

    /// <summary>Whether a field may be written through a target: a writable one anywhere, a read-only one of a class only by a constructor of that class through its new object.</summary>
    private bool MayWrite(IrExpr target, IrField field)
      => !field.IsReadOnly || (target.Type.IsObject && this.Self is { IsConstructor: true } self && target.Type.ClassType == self.Owner
        && target is IrLocalRef reference && reference.Local == this.Receiver);

    /// <summary>The checks of the nodes of objects.</summary>
    private void Object(IrExpr expression) {
      switch (expression) {
        case IrNew creation:
          foreach (var argument in creation.Arguments)
            this.Expression(argument);

          if (this.Class(creation.Type) is { IsLibrary: true } library) {
            this.LibraryNew(creation, library);
          } else if (this.Class(creation.Type) is { } created) {
            this.Require(created.Constructors.Contains(creation.Constructor), $"a constructor that is not one of {created.Name} makes an object of it");
            this.Require(!created.IsAbstract, $"an object of the abstract class {created.Name} is made");
            if (functions.TryGetValue(creation.Constructor.Function, out var body))
              this.Arguments(creation.Arguments, body.Parameters.Skip(1), $"the constructor of {created.Name}");
          }

          break;
        case IrNull value:
          this.Reference(value.Type);
          break;
        case IrMethodCall call:
          this.MethodCall(call);
          break;
        default:
          var identity = (IrReferenceEquals)expression;
          this.Expression(identity.Left);
          this.Expression(identity.Right);
          // A list, a map or a set is a reference too, whose identity JavaScript's === compares (#1639).
          if (identity.Left.Type.IsCollection)
            this.Declared(identity.Left.Type);
          else
            this.Reference(identity.Left.Type);
          this.Require(identity.Right.Type.IsAssignableTo(identity.Left.Type) || identity.Left.Type.IsAssignableTo(identity.Right.Type),
            $"a reference to {identity.Left.Type} is compared with one of the type {identity.Right.Type}");
          break;
      }
    }

    private void MethodCall(IrMethodCall call) {
      if (call.Target is not null)
        this.Expression(call.Target);

      foreach (var argument in call.Arguments)
        this.Expression(argument);

      IrTypeDeclaration? owner = types.Classes.FirstOrDefault(type => type.Methods.Contains(call.Method));
      owner ??= types.Interfaces.FirstOrDefault(type => type.Methods.Contains(call.Method));
      if (owner is null || !functions.TryGetValue(call.Method.Function, out var body)) {
        this.Require(false, $"the method '{call.Method.Name}' is not one of a class of the module");
        return;
      }

      var method = call.Method;
      this.Require(method.IsStatic == call.Target is null, $"the method '{method.Name}' is called {(call.Target is null ? "without" : "with")} a receiver");
      var reference = owner is IrClassType type ? IrType.Object(type) : IrType.Object((IrInterfaceType)owner);
      if (call.Target is { } target)
        this.Require(target.Type.IsAssignableTo(reference), $"the method '{method.Name}' of {owner.Name} is called on the type {target.Type}");

      switch (call.Kind) {
        case IrMethodCallKind.Direct:
          this.Require(!method.IsVirtual, $"the virtual method '{method.Name}' is called directly");
          break;
        case IrMethodCallKind.Virtual:
          this.Require(method.IsVirtual && owner is IrClassType, $"the method '{method.Name}', which is no virtual method of a class, is called virtually");
          break;
        case IrMethodCallKind.Interface:
          this.Require(owner is IrInterfaceType, $"the method '{method.Name}', which is no method of an interface, is called through one");
          break;
        default:
          this.Require(owner is IrClassType && method.Dispatch is not (IrDispatch.Abstract or IrDispatch.Static) && call.Target is IrLocalRef { Local: var self } && self == this.Receiver
            && this.Self?.Owner is { } caller && caller != owner && caller.DerivesFrom((IrClassType)owner),
            $"the method '{method.Name}' is no method with a body of a base class called on the receiver");
          break;
      }

      this.Require(call.Type == body.ReturnType, $"the call of '{method.Name}' has the type {call.Type}, the method returns {body.ReturnType}");
      this.Arguments(call.Arguments, body.Parameters.Skip(method.IsStatic ? 0 : 1), $"the method '{method.Name}'");
    }

    private void Arguments(IReadOnlyList<IrExpr> arguments, IEnumerable<IrLocal> parameters, string what)
      => this.Require(Assignable(arguments, [.. parameters]), $"the arguments of {what} do not match its parameters");

    /// <summary>Whether there is one argument per parameter, each of the parameter's type or converting to it without an effect.</summary>
    private static bool Assignable(IReadOnlyList<IrExpr> arguments, IReadOnlyList<IrLocal> parameters)
      => arguments.Count == parameters.Count && arguments.Zip(parameters).All(pair => pair.First.Type.IsAssignableTo(pair.Second.Type));

    /// <summary>The class of a reference type the module declares, or <see langword="null"/> after reporting that it is none.</summary>
    private IrClassType? Class(IrType type) {
      this.Require(type.IsObject && type.InterfaceType is null, $"a reference to an object of a class is expected, not the type {type}");
      this.Declared(type);
      return type.ClassType is { } named && types.Declares(named) ? named : null;
    }

    /// <summary>A reference type the module declares: of a class or of an interface.</summary>
    private void Reference(IrType type) {
      this.Require(type.IsNullable, $"a reference to an object is expected, not the type {type}");
      this.Declared(type);
    }

    /// <summary>
    /// A call by name of the function of a member: allowed only as the first statement of a
    /// constructor, of another constructor of its class or of a constructor of its base class on the
    /// new object, which is how one chains to another and how an object of a derived class is made.
    /// </summary>
    private void CallOfMember(IrCall call, bool chains) {
      if (!this.Members.TryGetValue(call.Function, out var callee))
        return;

      this.Require(chains && callee.IsConstructor && this.Self is { IsConstructor: true } self && (self.Owner == callee.Owner || self.Owner.Base == callee.Owner)
        && call.Arguments is [IrLocalRef { Local: var receiver }, ..] && receiver == this.Receiver,
        $"the function '{call.Function}' of a member is called by name");
    }

    /// <summary>
    /// The statements of a constructor that does not chain write every read-only array field of its
    /// class, which no default could fill, at the top level of its body; a constructor of a derived
    /// class begins with the call of a constructor of its base class or of another of its own.
    /// </summary>
    private void Constructed() {
      if (this.Self is not { IsConstructor: true } self)
        return;

      if (self.Owner.Constructors.FirstOrDefault(constructor => constructor.Function == function.Name) is { SkipsBase: true }) {
        // A constructor that runs none of its lineage begins with no call of another and stands in no class of the library's (#1388).
        this.Require(!(function.Body.Statements is [IrExprStmt { Expression: IrCall first }, ..] && this.Members.TryGetValue(first.Function, out var chained) && chained.IsConstructor),
          "the constructor that skips its base classes calls a constructor");
        this.Require(!self.Owner.Lineage.Any(type => type.IsLibrary), $"the constructor of {self.Owner.Name} skips the constructor of a class of the library");
        this.Require(self.Owner.Constructors.Count == 1, $"the class {self.Owner.Name} has a constructor that skips its base classes beside another");
      } else if (self.Owner.Base is { } @base) {
        this.Require(function.Body.Statements is [IrExprStmt { Expression: IrCall first }, ..]
          && ((this.Members.TryGetValue(first.Function, out var called) && called.IsConstructor && (called.Owner == self.Owner || called.Owner == @base))
            || (IrExceptionClass.ConstructorOf(first.Function) is { } library && @base.Constructors.Contains(library))),
          $"the constructor does not begin with the call of a constructor of {@base.Name} or of {self.Owner.Name}");
      }

      if (this.Chains(function.Body, self.Owner))
        return;

      var written = function.Body.Statements.OfType<IrFieldStore>().Where(store => store.Target is IrLocalRef reference && reference.Local == this.Receiver).Select(store => store.Field).ToHashSet();
      foreach (var field in self.Owner.Fields.Where(field => field.IsReadOnly && field.Type.IsArray && !written.Contains(field)))
        this.Require(false, $"the constructor does not give the read-only field '{field.Name}' an array");
    }

    /// <summary>Whether a body begins with a call of the function of another constructor of its class.</summary>
    private bool Chains(IrBlock body, IrClassType owner)
      => body.Statements is [IrExprStmt { Expression: IrCall call }, ..] && this.Members.TryGetValue(call.Function, out var callee) && callee.IsConstructor && callee.Owner == owner;

  }

  /// <summary>The classes among the declarations of a module.</summary>
  private sealed partial class TypeTable {

    private readonly HashSet<IrClassType> _classes = new(ReferenceEqualityComparer.Instance);

    public IEnumerable<IrClassType> Classes => this._classes;

    public void Add(IrClassType type) => this._classes.Add(type);

    /// <summary>Whether the module may name a class: one it declares, or a library class (<see cref="IrExceptionClass"/>), which every module may name.</summary>
    public bool Declares(IrClassType type) => type.IsLibrary || this._classes.Contains(type);

    private readonly HashSet<IrInterfaceType> _interfaces = new(ReferenceEqualityComparer.Instance);

    public IEnumerable<IrInterfaceType> Interfaces => this._interfaces;

    public void Add(IrInterfaceType type) => this._interfaces.Add(type);

    public bool Declares(IrInterfaceType type) => this._interfaces.Contains(type);

  }

}
