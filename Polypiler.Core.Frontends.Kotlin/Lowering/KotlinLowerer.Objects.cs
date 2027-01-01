using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  #region Object expressions

  /// <summary>The types of references the lowering made up for itself, by the reference: the declared types of the values an object expression captures.</summary>
  private readonly Dictionary<KTypeRef, IrType> _preset = new(ReferenceEqualityComparer.Instance);

  /// <summary>The classes made up for object expressions, private to the module: the C# of one is a class of its namespace.</summary>
  private readonly HashSet<KClass> _objectTypes = new(ReferenceEqualityComparer.Instance);

  /// <summary>How many object expressions the file has had, for the names of their classes.</summary>
  private int _objectExpressions;

  /// <summary>The class of each object expression and what it captures, once declared: a probe that lowers one again finds it.</summary>
  private readonly Dictionary<KObjectExpression, (Container Class, List<(string Name, IrLocal Local)> Captures)> _objectClasses = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// <c>object : I { … }</c>: a private class of the module, declared where the expression stands,
  /// that derives from the supertypes and takes the values of the function it reads as constructor
  /// parameters, and a new instance of it. The value has the type expected, or else the first
  /// supertype's. A <c>var</c> it reads, which Kotlin shares with the function, is refused. The members of
  /// the class around it are reached through its instance, which the object holds as an inner class does
  /// (#3383). As the value of a property of a class it is made in the constructor, of an object, a companion
  /// or the file in their initializer.
  /// </summary>
  private IrExpr ObjectValue(KObjectExpression value, IrType? expected) {
    if (value.Supertypes.Count == 0)
      throw Refuse(KotlinFrontend.Type, value, "an object expression without a supertype, whose members only its function sees, is outside the imported subset");

    var (container, captures) = this._objectClasses.TryGetValue(value, out var known) ? known : this.ObjectClass(value);
    var creator = container.Constructor!;
    // The variables as this lowering has them: a probe that declared the class had its own.
    var made = this.Invoke(creator, null, [
      .. this.IsInner(container) ? (IrExpr[])[new IrLocalRef(this._this!)] : [], .. captures.Select(capture => (IrExpr)new IrLocalRef(this.Scope.Find(capture.Name)?.Local ?? capture.Local))
    ], value);
    // An object that is a Comparator alone is the comparator its compare is (#3191).
    if (container.Base is null && container.Interfaces.Count == 0)
      return this.ComparatorValue(made, value)!;

    var target = expected is { IsObject: true } ? expected : ReferenceOf(container.Base ?? container.Interfaces[0]);
    return this.Coerce(made, target, value);
  }

  /// <summary>The class of an object expression, declared, its members lowered, with the variables of the function it captures.</summary>
  private (Container Class, List<(string Name, IrLocal Local)> Captures) ObjectClass(KObjectExpression value) {
    var owner = this._container;
    string name;
    do
      name = $"{this._function?.Name ?? owner.Type?.Name ?? this._moduleName}_object{++this._objectExpressions}";
    while (owner.Nested.ContainsKey(name));

    var declared = value.Members.Select(member => member switch { KFunction function => function.Name, KProperty property => property.Name, _ => null })
      .OfType<string>().ToHashSet(StringComparer.Ordinal);
    var used = KotlinAstWalker.Descendants(value).Select(pair => pair.Node).OfType<KName>().Select(read => read.Name).Distinct(StringComparer.Ordinal)
      .Where(read => !declared.Contains(read)).ToList();

    var type = new KClass(name, [], [], value.Supertypes, value.Members, []) { At = value.At, Modifiers = ["private"] };
    this._objectTypes.Add(type);
    this.Aside(() => this.DeclareTypes([type], owner));
    // The class is no member of its owner: the owner's own declaring and lowering never meet it.
    var container = owner.Nested[name];
    owner.Nested.Remove(name);

    var (outerThis, atFile) = (this._this, this._function is null);
    this.Aside(() => this.Inherit(container));
    if (container.Base is null && container.Interfaces.Count == 0 && container.Compared is null)
      throw Refuse(KotlinFrontend.Type, value, "an object expression whose supertypes are all outside the imported subset");
    bool Inherited(string read) => container.Supers.Any(super => MemberOf(super, read) is not null || this.MethodsOf(super, read) is not null);

    var captures = new List<(string Name, IrLocal Local)>();
    var holdsOuter = false;
    foreach (var read in used.Where(read => !Inherited(read))) {
      if (this._builders.Count > 0 && this.Scope.Find(read) is null && this.ReadsReceiver(read))
        throw Refuse(KotlinFrontend.Type, value, $"an object expression that reads '{read}' of the receiver around it is outside the imported subset");

      if (this.Scope.Find(read) is { } variable && !this.IsConstructorProperty(read, variable.Local)) {
        if (variable.Mutable)
          throw Refuse(KotlinFrontend.Type, value, $"an object expression that reads the var '{read}', which Kotlin shares with its function, is outside the imported subset");

        captures.Add((read, variable.Local));
      } else if (outerThis is not null && (read.StartsWith("this@", StringComparison.Ordinal) || this.Containers.Any(around => this.ThisOf(around) is not null && this.HasMember(around, read)))) {
        // The receiver of an extension or of a lambda is no instance the class is nested in.
        if (this._extending || this.ContainerOf(outerThis.Type) is not { Enum: null } enclosing || !ReferenceEquals(enclosing, owner))
          throw Refuse(KotlinFrontend.Type, value, $"an object expression that reads '{read}' of the receiver around it is outside the imported subset");

        holdsOuter = true;
      }
    }

    // The constructor of an inner class as the base class takes the instance around it (#4742).
    if (container.Base is { } @base && this.IsInner(@base)) {
      if (outerThis is null || this._extending || this.ContainerOf(outerThis.Type) is not { Enum: null } around || !ReferenceEquals(around, owner))
        throw Refuse(KotlinFrontend.Type, value, $"an object expression that derives from the inner class '{@base.Name}' where no instance around it is the class's own is outside the imported subset");

      holdsOuter = true;
    }

    var parameters = captures.Select(capture => {
      var reference = new KTypeRef("captured", [], false) { At = value.At };
      this._preset[reference] = capture.Local.Type;
      return new KClassParameter(capture.Name, "val", reference, null) { At = value.At, Modifiers = ["private"] };
    }).ToList();
    if (holdsOuter) {
      var reference = new KTypeRef("captured", [], false) { At = value.At };
      this._preset[reference] = outerThis!.Type;
      parameters.Insert(0, new KClassParameter(this.OuterNameBeside(container.Base), "val", reference, null) { At = value.At, Modifiers = ["private"] });
    }

    container.Class = type with { Constructor = parameters };

    // Declaring the members lowers their initial values, which starts functions of its own.
    this.Aside(() => {
      var bodies = this._bodies.Count;
      this.DeclareFields(container);
      foreach (var capture in captures.Where(capture => this._charLocals.Contains(capture.Local)))
        this._charFields.Add(container.Members[capture.Name].Field!);

      this.DeclareFunctions(container);
      this.Implement(container);
      this.DefineMembers(container);
      var signatures = container.Functions.Values.Concat(container.Methods.Values).SelectMany(overloads => overloads)
        .Append(container.Constructor!).Concat(this._bodies.Skip(bodies)).ToList();

      // Lowered here, not by the file's lowering, which may come later and lower what it finds.
      this._bodies.RemoveRange(bodies, this._bodies.Count - bodies);
      if (atFile) {
        // The properties after this one are not declared yet: the bodies are lowered with those of the file.
        this._bodies.AddRange(signatures);
        return;
      }

      foreach (var signature in signatures)
        this.Guard(signature.Declaration, () => this._lowered.Add(this.LowerFunction(signature)));
    });

    this._objectClasses[value] = (container, captures);
    return (container, captures);
  }

  /// <summary>Whether a variable is the parameter of a constructor that is a property as well: an object reads the property, which may change.</summary>
  private bool IsConstructorProperty(string name, IrLocal variable)
    => this._function is { Kind: Callable.Constructor } constructor && !this._locals.Contains(variable) && constructor.Owner.Class?.Constructor?.Any(parameter => parameter.Name == name && parameter.Binding is not null) == true;

  /// <summary>Whether a class has a property or a function of a name for its instances.</summary>
  private bool HasMember(Container container, string name) => MemberOf(container, name) is not null || this.MethodsOf(container, name) is not null || container.Generics.TryGetValue(name, out var generic) && generic.Instance;

  /// <summary>Runs a step that lowers other functions while one is being lowered, and restores the state of the one.</summary>
  private void Aside(Action step) {
    var (function, self, extending, extended, scope, container, subject, dispatch) = (this._function, this._this, this._extending, this._extended, this._scope, this._container, this._whenSubject, this._dispatch);
    var (locals, names, flags, loops, pending, narrowings, lambdas) = (this._locals.ToList(), this._localNames.ToList(), this._flags.ToList(), this._loops.ToList(), this._pending.ToList(), this._narrowings.ToList(), this._lambdas.ToList());
    this._narrowings.Clear();
    this._lambdas.Clear();
    try {
      step();
    } finally {
      (this._function, this._this, this._extending, this._extended, this._scope, this._container, this._whenSubject, this._dispatch) = (function, self, extending, extended, scope, container, subject, dispatch);
      Restore(this._locals, locals);
      Restore(this._flags, flags);
      Restore(this._loops, loops);
      Restore(this._pending, pending);
      Restore(this._narrowings, narrowings);
      Restore(this._lambdas, lambdas);
      this._localNames.Clear();
      this._localNames.UnionWith(names);
    }

    static void Restore<T>(List<T> list, List<T> saved) {
      list.Clear();
      list.AddRange(saved);
    }
  }

  #endregion

}
