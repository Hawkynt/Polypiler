using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Objects with supertypes (#2580): <c>object O : I { … }</c> and <c>data object O : S</c> are a class
/// with one instance. The declaration is read as the class it stands for, whose constructor takes
/// nothing; the module's initializer (#2579) makes the instance into a global, and <c>O</c> as a value,
/// as a receiver and in a <c>when</c> is that global, which the class names as its
/// <see cref="IrClassType.Instance"/> (#2598). Its members are the instance's.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Objects with supertypes

  /// <summary>The classes that stand for objects with supertypes, by their declaration.</summary>
  private readonly HashSet<KClass> _singletonClasses = new(ReferenceEqualityComparer.Instance);

  /// <summary>The classes that stand for data objects, whose text is their name (#2599).</summary>
  private readonly HashSet<KClass> _dataObjects = new(ReferenceEqualityComparer.Instance);

  /// <summary>The global of the one instance of each object with supertypes, by its container.</summary>
  private readonly Dictionary<Container, IrGlobal> _singletons = new(ReferenceEqualityComparer.Instance);

  /// <summary>A file whose objects with supertypes are classes, in its classes, objects and interfaces too.</summary>
  private KFile Singled(KFile file) => file with { Declarations = this.Singled(file.Declarations) };

  private List<KDeclaration> Singled(IReadOnlyList<KDeclaration> declarations) {
    var singled = new List<KDeclaration>();
    foreach (var declaration in declarations)
      singled.Add(declaration switch {
        KObject { Companion: false, Name: { } name, Supertypes.Count: > 0 } value => this.SingletonClass(value, name),
        KClass type => type with { Members = this.Singled(type.Members) },
        KObject value => value with { Members = this.Singled(value.Members) },
        _ => declaration
      });

    return singled;
  }

  /// <summary>The class an object with supertypes stands for: its members the instance's, a <c>const val</c> a <c>val</c> of it.</summary>
  private KClass SingletonClass(KObject value, string name) {
    var members = this.Singled(value.Members).Select(member => member is KProperty property && property.Modifiers.Contains("const")
      ? property with { Modifiers = [.. property.Modifiers.Where(modifier => modifier != "const")] }
      : member).ToList();
    var type = new KClass(name, [], [], value.Supertypes, members, []) {
      At = value.At, Modifiers = [.. value.Modifiers.Where(modifier => modifier != "data")], Annotations = value.Annotations
    };
    this._singletonClasses.Add(type);
    if (value.Modifiers.Contains("data"))
      this._dataObjects.Add(type);

    return type;
  }

  /// <summary>Whether a container is an object with supertypes that could be declared, whether its global exists yet or not.</summary>
  private bool IsSingleton(Container container)
    => container is { Class: { } type, Type: not null, Failed: false } && this._singletonClasses.Contains(type);

  /// <summary>The global of the instance of every object with supertypes, declared before any body is lowered.</summary>
  private void DeclareSingletons(Container container) {
    foreach (var nested in container.Nested.Values)
      this.DeclareSingletons(nested);

    if (this.IsSingleton(container))
      this._singletons[container] = new IrGlobal(this.TakeName(container.Name.Replace('.', '_') + "_INSTANCE"), ReferenceOf(container), null);
  }

  /// <summary>
  /// The instances, made by the module's initializer before any other property it computes, since one of
  /// those may read an object; their globals come before every other global for the same reason.
  /// </summary>
  private void MakeSingletons() {
    if (this._singletons.Count == 0)
      return;

    var statements = new List<IrStmt>();
    this.BeginFunction(null);
    foreach (var container in this.SingletonsInOrder()) {
      var global = this._singletons[container];
      this.Guard(container.Class!, () => {
        var made = this.Invoke(container.Constructor ?? throw Refuse(KotlinFrontend.Type, container.Class!, $"the object '{container.Name}' has no constructor"), null, [], container.Class!);
        this.Flush(statements);
        // The superclasses are initialized where the instance is used (#3879), as only making it stands here.
        statements.Add(new IrGlobalAssign(global, made is IrBlockValue { Value: var instance } ? instance : made));
      });
      this._initialized.Add(global);
    }

    this._initialization.InsertRange(0, statements);
    this._initializationLocals.AddRange(this._locals);
    this._globals.InsertRange(0, this._singletons.Values);
  }

  /// <summary>
  /// The objects with supertypes in the order their instances are made (#4337): each after those its
  /// initializers name, in the classes they construct and derive from too, else as declared. Objects
  /// that need each other keep the order the first of them is reached in, as Kotlin's first use has it;
  /// what the functions they call read is not followed, nor what a function or a lambda they only keep
  /// reads, which runs later.
  /// </summary>
  private List<Container> SingletonsInOrder() {
    var (ordered, seen, outer) = (new List<Container>(), new HashSet<Container>(ReferenceEqualityComparer.Instance), this._container);
    foreach (var singleton in this._singletons.Keys)
      Visit(singleton);

    this._container = outer;
    return ordered;

    void Visit(Container container) {
      if (container.Class is not { } type || !seen.Add(container))
        return;

      if (container.Base is { } super)
        Visit(super);

      foreach (var initializer in Initializers(type))
        Read(initializer, called: false, container);

      if (this._singletons.ContainsKey(container))
        ordered.Add(container);
    }

    void Read(KNode node, bool called, Container container) {
      if (node is KFunction || node is KLambda && !called)
        return;

      this._container = container;
      if (node is KExpression expression && this.NamedContainer(expression) is { } named)
        Visit(named);

      foreach (var child in KotlinAstWalker.Children(node))
        Read(child, node is KCall || called && node is KNamedArgument, container);
    }

    static IEnumerable<KNode> Initializers(KClass type) => [
      .. type.Supertypes.SelectMany(super => super.Arguments ?? []),
      .. (type.Constructor ?? []).Select(parameter => parameter.Default).OfType<KNode>(),
      .. type.Members.Select(member => member switch { KProperty { Initializer: { } value } => value, KInit init => init.Body, _ => (KNode?)null }).OfType<KNode>()
    ];
  }

  /// <summary>The data object a type names, or <see langword="null"/>.</summary>
  private Container? DataObjectOf(IrType type) => this.ContainerOf(type) is { Class: { } declared } container && this._dataObjects.Contains(declared) ? container : null;

  /// <summary>The function of the module that writes a data object as Kotlin's generated toString does: its name.</summary>
  private string DataObjectText(Container data)
    => this.Helper($"text {data.Type!.Name}", IrType.String, [new IrLocal("value", IrType.Object(data.Type))], _ => [new IrReturn(new IrStrConst(data.SimpleName))]);

  /// <summary>
  /// The instance of the object with supertypes an expression names, or <see langword="null"/>; its use
  /// initializes the companions of the superclasses first (#3879).
  /// </summary>
  /// <remarks>
  /// While the types of the fields are worked out, before the globals are declared, an object with supertypes is a value of
  /// its class that is never evaluated (#4337): the initializer is lowered for its type alone.
  /// </remarks>
  private IrExpr? SingletonValue(KExpression expression) {
    if (this.NamedContainer(expression) is not { } container)
      return null;

    // Inside the object its name is the instance itself, whose global the initializer stores once it is made (#4337).
    if (this.IsSingleton(container) && this.ThisOf(container) is { } self)
      return self;

    if (this._singletons.TryGetValue(container, out var global))
      return this.Initialized(container, new IrGlobalRef(global));

    return this._typingFields && this.IsSingleton(container)
      ? new IrThrowExpression(ReferenceOf(container), new IrConst(IrType.I32, 0))
      : null;
  }

  /// <summary>Whether a class is a superclass of an object with supertypes, whose instance a target may make before the class is initialized.</summary>
  private bool IsSingletonBase(Container container) {
    foreach (var singleton in this._singletons.Keys)
      for (var type = singleton.Base; type is not null; type = type.Base)
        if (ReferenceEquals(type, container))
          return true;

    return false;
  }

  #endregion
}
