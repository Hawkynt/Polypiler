using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  #region Generic classes

  /// <summary>
  /// How many rounds <see cref="KotlinFrontend"/> lowers a file at most: each round knows the
  /// instantiations the ones before it met, so instantiations that make ever new ones end here.
  /// </summary>
  internal const int InstanceRounds = 8;

  /// <summary>The generic classes of the file, by name: each type and constructor call that names one with type arguments is an instantiation of it.</summary>
  private readonly Dictionary<string, KClass> _classTemplates = new(StringComparer.Ordinal);

  /// <summary>The generic class every instantiation of one template states as its origin's <see cref="IrGenericOrigin.ClassTemplate"/>.</summary>
  private readonly Dictionary<KClass, IrGenericClassTemplate> _classOrigins = new(ReferenceEqualityComparer.Instance);

  /// <summary>The instantiations this round declares, by their key (<see cref="Display"/>): those the rounds before it met.</summary>
  private readonly HashSet<string> _known = new(StringComparer.Ordinal);

  /// <summary>The instantiations declared, by their key.</summary>
  private readonly Dictionary<string, Container> _instances = new(StringComparer.Ordinal);

  /// <summary>The instantiations this round met and did not know, by their key.</summary>
  private readonly Dictionary<string, KTypeRef> _missing = new(StringComparer.Ordinal);

  /// <summary>
  /// The instantiations of generic classes this round met that the rounds before it did not know,
  /// their type arguments canonical; empty when the module is complete. The next round is given them.
  /// </summary>
  public IReadOnlyList<KTypeRef> MissingInstances => [.. this._missing.Values];

  /// <summary>
  /// A generic class of the file, <c>class G&lt;T&gt;(…)</c>, kept as it is written: each list of type
  /// arguments the file uses makes a class of its own (<see cref="Instance(KClass, IReadOnlyList{IrType}, KNode)"/>).
  /// Variance, bounds, supertypes, a class that may be inherited, a generic class inside another
  /// declaration and the members whose lowering is keyed by their declaration - nested declarations,
  /// generic functions, local functions and object expressions - are refused.
  /// </summary>
  private void DeclareTemplate(KClass type, Container owner) {
    this.CheckClass(type);
    if (!ReferenceEquals(owner, this._file))
      throw Refuse(KotlinFrontend.Type, type, $"the generic class '{type.Name}' inside '{owner.Name}' is outside the imported subset; a generic class of the file is in it");

    if (type.IsInterface)
      throw Refuse(KotlinFrontend.Type, type, $"the generic interface '{type.Name}' is outside the imported subset");

    if (type.Modifiers.FirstOrDefault(modifier => modifier is "open" or "abstract" or "sealed") is { } inherited)
      throw Refuse(KotlinFrontend.Type, type, $"the {inherited} generic class '{type.Name}', which may be inherited, is outside the imported subset");

    if (type.Supertypes.Count > 0)
      throw Refuse(KotlinFrontend.Type, type.Supertypes[0], $"the supertype of the generic class '{type.Name}' is outside the imported subset");

    foreach (var parameter in type.TypeParameterDeclarations) {
      if (parameter.Variance is { } variance)
        throw Refuse(KotlinFrontend.Type, parameter, $"the variance '{variance}' of the type parameter '{parameter.Name}' of '{type.Name}' is outside the imported subset");

      if (parameter.Bound is { } bound)
        throw Refuse(KotlinFrontend.Type, bound, $"the bound of the type parameter '{parameter.Name}' of '{type.Name}' is outside the imported subset");
    }

    if (type.TypeParameters.Distinct(StringComparer.Ordinal).Count() != type.TypeParameters.Count)
      throw Refuse(KotlinFrontend.Type, type, $"the generic class '{type.Name}' names a type parameter twice");

    if (type.Members.FirstOrDefault(member => member is KClass or KObject) is { } nested)
      throw Refuse(KotlinFrontend.Type, nested, $"a class or object inside the generic class '{type.Name}' is outside the imported subset");

    if (type.Members.OfType<KFunction>().FirstOrDefault(function => function.TypeParameters.Count > 0) is { } generic)
      throw Refuse(KotlinFrontend.Type, generic, $"the generic function '{generic.Name}' of the generic class '{type.Name}' is outside the imported subset");

    foreach (var member in type.Members)
      foreach (var (node, _) in KotlinAstWalker.Descendants(member))
        if (node is KObjectExpression or KFunction)
          throw Refuse(KotlinFrontend.Type, node, $"{(node is KFunction ? "a local function" : "an object expression")} in the generic class '{type.Name}' is outside the imported subset");

    if (owner.Nested.ContainsKey(type.Name) || !this._classTemplates.TryAdd(type.Name, type))
      throw Refuse(KotlinFrontend.Type, type, $"the name '{type.Name}' is declared twice");

    this._classOrigins[type] = new IrGenericClassTemplate();
  }

  /// <summary>Declares the instantiations the rounds before this one met, before anything is inherited or given fields.</summary>
  private void DeclareInstances(IReadOnlyList<KTypeRef> known) {
    foreach (var reference in known)
      this._known.Add(Display(reference));

    this._container = this._file;
    foreach (var reference in known)
      if (this._classTemplates.TryGetValue(reference.Name, out var template))
        this.Guard(template, () => this.Instance(template, reference));
  }

  /// <summary>The instantiation a type names, <c>G&lt;A&gt;</c>: its arguments typed where the type stands.</summary>
  private Container Instance(KClass template, KTypeRef type) {
    if (type.Arguments.Count != template.TypeParameters.Count)
      throw Refuse(KotlinFrontend.Type, type, $"'{template.Name}' takes {template.TypeParameters.Count} type arguments, not {type.Arguments.Count}");

    if (type.Arguments.FirstOrDefault(argument => argument.Name == "*") is { } star)
      throw Refuse(KotlinFrontend.Type, star, $"the star projection of the generic class '{template.Name}' is outside the imported subset");

    return this.Instance(template, [.. type.Arguments.Select(this.TypeOf)], type);
  }

  /// <summary>
  /// The class of the IR an instantiation is: one per list of type arguments, named after them
  /// as the IR names an instantiation (<c>Place&lt;str&gt;</c>), its origin the generic class. One the rounds before did not meet is noted
  /// for the next round and refused in this one; past <see cref="InstanceRounds"/> that refusal stands.
  /// </summary>
  private Container Instance(KClass template, IReadOnlyList<IrType> arguments, KNode at) {
    var canonical = arguments.Select(argument => this.Canonical(argument, template, at)).ToList();
    var reference = new KTypeRef(template.Name, canonical, false);
    var key = Display(reference);
    if (this._instances.TryGetValue(key, out var made))
      return made;

    if (!this._known.Contains(key)) {
      this._missing.TryAdd(key, reference);
      throw Refuse(KotlinFrontend.Type, at, $"the instantiations of the generic class '{template.Name}' do not end: '{key}' makes one more");
    }

    var container = new Container(key, this._file) {
      GenericName = template.Name, Reference = reference,
      TypeArguments = template.TypeParameters.Zip(canonical).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal),
      Class = template, IsPrivate = template.Modifiers.Contains("private")
    };
    container.Type = new IrClassType(this.TakeName(IrGenerics.Mangle(template.Name, arguments))) {
      IsSealed = true, Visibility = this.VisibilityOf(container),
      Origin = new IrGenericOrigin(template.Name, template.TypeParameters, arguments, []) { ClassTemplate = this._classOrigins[template] }
    };
    this._file.Nested[key] = container;
    this._instances[key] = container;
    this.Register(container);
    return container;
  }

  /// <summary>
  /// The type arguments of a constructor call of a generic class: as written, <c>G&lt;A&gt;(…)</c>, or
  /// inferred from the arguments against the types of the primary constructor's parameters.
  /// </summary>
  private List<IrType> ClassTypeArguments(KClass template, KCall call) {
    var names = template.TypeParameters;
    if (call.TypeArguments.Count > 0)
      return call.TypeArguments.Count != names.Count
        ? throw Refuse(KotlinFrontend.Function, call, $"'{template.Name}' takes {names.Count} type arguments, not {call.TypeArguments.Count}")
        : [.. call.TypeArguments.Select(this.TypeOf)];

    var bound = new Dictionary<string, IrType>(StringComparer.Ordinal);
    var parameters = template.Constructor ?? [];
    for (var position = 0; position < call.Arguments.Count; ++position) {
      var argument = call.Arguments[position];
      var index = argument is KNamedArgument named ? Enumerable.Range(0, parameters.Count).FirstOrDefault(candidate => parameters[candidate].Name == named.Name, -1) : position;
      var value = argument is KNamedArgument { Value: var inner } ? inner : argument;
      if (index < 0 || index >= parameters.Count || value is KLambda || this.TypeOfArgument(value) is not { } type)
        continue;

      this.Unify(parameters[index].Type, type, names, bound, $"the constructor call of '{template.Name}'", value);
    }

    var missing = names.FirstOrDefault(name => !bound.ContainsKey(name));
    return missing is not null
      ? throw Refuse(KotlinFrontend.Type, call, $"the type argument '{missing}' of the constructor call of '{template.Name}' is not inferred from its arguments; give it as {template.Name}<…>(…)")
      : [.. names.Select(name => bound[name])];
  }

  /// <summary>The type a type parameter of the instantiation being lowered stands for, from the innermost container out; <see langword="null"/> for any other name.</summary>
  private KTypeRef? TypeArgumentOf(string name) {
    for (var container = this._container; container is not null; container = container.Outer)
      if (container.TypeArguments.TryGetValue(name, out var argument))
        return argument;

    return null;
  }

  /// <summary>The instantiation of a generic class the body being lowered is inside, or <see langword="null"/>.</summary>
  private Container? OwnInstance(KClass template) {
    for (var container = this._container; container is not null; container = container.Outer)
      if (ReferenceEquals(container.Class, template) && container.Reference is not null)
        return container;

    return null;
  }

  /// <summary>
  /// The type of the IR as Kotlin writes it, the same in every round: a scalar by its name, an
  /// optional as a nullable type, a list as <c>List&lt;E&gt;</c>, a class or enum of the file by its
  /// name and an instantiation as its <see cref="Container.Reference"/>. A <c>Char</c>, which the IR
  /// keeps as a number marked where it stands, a class of the library the lowering makes, as of a
  /// <c>Pair</c> or a <c>Result</c>, and any other type are refused as type arguments.
  /// </summary>
  private KTypeRef Canonical(IrType type, KClass template, KNode at) {
    if (type.IsOptional)
      return this.Canonical(type.Underlying!, template, at) with { Nullable = true };

    var scalar = type == IrType.I32 ? "Int" : type == IrType.I64 ? "Long" : type == IrType.I16 ? "Short" : type == IrType.I8 ? "Byte"
      : type == IrType.F64 ? "Double" : type == IrType.F32 ? "Float" : type == IrType.Bool ? "Boolean" : type == IrType.String ? "String" : null;
    if (scalar is not null)
      return new KTypeRef(scalar, [], false);

    if (type.IsList && type.Element is { } element)
      return new KTypeRef("List", [this.Canonical(element, template, at)], false);

    return this.ContainerOf(type) switch {
      { Reference: { } reference } => reference,
      { Class: not null } container when this._file.Nested.TryGetValue(container.Name, out var declared) && ReferenceEquals(declared, container)
        => new KTypeRef(container.Name, [], false) { NamedIn = KNode.NoImports },
      _ => throw Refuse(KotlinFrontend.Type, at, $"the type argument {this.Spelled(type)} of the generic class '{template.Name}' is outside the imported subset")
    };
  }

  /// <summary>The key of an instantiation and the name it is shown by: <c>Place&lt;List&lt;Int&gt;?&gt;</c>.</summary>
  private static string Display(KTypeRef type)
    => type.Name + (type.Arguments.Count > 0 ? "<" + string.Join(", ", type.Arguments.Select(Display)) + ">" : "") + (type.Nullable ? "?" : "");

  #endregion

}
