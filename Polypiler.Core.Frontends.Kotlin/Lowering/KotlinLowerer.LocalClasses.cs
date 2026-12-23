using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

internal sealed partial class KotlinLowerer {

  #region Local classes

  /// <summary>The scope of the classes declared in a function, by the function and by each local function inside it.</summary>
  private readonly Dictionary<KFunction, Container> _localScopes = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// The classes declared in the bodies of functions (#2683), <c>fun f() { data class V(…) … }</c>:
  /// each a class of the module named after the function and itself, <c>f_V</c>, declared with the
  /// classes of the file so that its members are lowered as theirs are. The classes of a function sit
  /// in a scope of their own, a container named after the function inside the function's own, which
  /// the body of the function sees first; two functions with local classes of one name therefore
  /// have two classes. A local class may read nothing of the function's locals, which a class of the
  /// module could not reach; one that does is refused, and so are a local enum class, which kotlinc
  /// refuses too, and a local interface.
  /// </summary>
  private void DeclareLocalClasses(IEnumerable<KDeclaration> declarations, Container owner) {
    foreach (var declaration in declarations) {
      switch (declaration) {
        case KFunction function:
          this.DeclareLocalClasses(function, owner);
          break;
        case KObject { Companion: true } companion:
          this.DeclareLocalClasses(companion.Members, owner);
          break;
        case KObject { Name: { } name } named when owner.Nested.TryGetValue(name, out var nested):
          this.DeclareLocalClasses(named.Members, nested);
          break;
        case KClass type when owner.Nested.TryGetValue(type.Name, out var nested):
          this.DeclareLocalClasses(type.Members, nested);
          break;
      }
    }
  }

  /// <summary>The classes declared in one function, in the scope of the function.</summary>
  private void DeclareLocalClasses(KFunction function, Container owner) {
    var locals = KotlinAstWalker.Descendants(function).Select(pair => pair.Node).OfType<KLocalClass>().ToList();
    if (locals.Count == 0)
      return;

    var scope = new Container(owner.Name.Length == 0 ? function.Name : owner.Name + "." + function.Name, owner);
    var key = HiddenMark + function.Name;
    for (var suffix = 2; owner.Nested.ContainsKey(key); ++suffix)
      key = $"{HiddenMark}{function.Name}{HiddenMark}{suffix}";

    owner.Nested[key] = scope;
    foreach (var inner in KotlinAstWalker.Descendants(function).Select(pair => pair.Node).OfType<KFunction>().Prepend(function))
      this._localScopes[inner] = scope;

    var outside = LocalNames(function, locals);
    foreach (var local in locals)
      this.Guard(local, () => {
        var type = CheckLocalClass(local, outside);
        this.DeclareTypes([type], scope);
        if (scope.Nested.TryGetValue(type.Name, out var declared))
          this.DeclareLocalClasses(type.Members, declared);
      });
  }

  /// <summary>The class a local declaration is, refused where it is no class the subset hoists.</summary>
  private static KClass CheckLocalClass(KLocalClass local, HashSet<string> outside) {
    var type = local.Class;
    if (type.IsInterface)
      throw Refuse(KotlinFrontend.Type, local, $"the local interface '{type.Name}' is outside the imported subset");

    if (type.Modifiers.Contains("enum"))
      throw Refuse(KotlinFrontend.Type, local, $"the local enum class '{type.Name}' is refused, as kotlinc refuses it");

    var own = BoundNames(type);
    var nodes = (type.Constructor ?? []).Select(parameter => parameter.Default).OfType<KNode>()
      .Concat(type.Supertypes.SelectMany(super => super.Arguments ?? []))
      .Concat(type.Entries.SelectMany(entry => entry.Arguments))
      .Concat(type.Members);
    foreach (var node in nodes)
      foreach (var name in KotlinAstWalker.Descendants(node).Select(pair => pair.Node).Prepend(node).OfType<KName>())
        if (outside.Contains(name.Name) && !own.Contains(name.Name))
          throw Refuse(KotlinFrontend.Type, name, $"the local class '{type.Name}' reads '{name.Name}' of the function around it, which is outside the imported subset");

    return type;
  }

  /// <summary>The names a function binds outside its local classes: its parameters, its variables, the parameters of its lambdas and its local functions.</summary>
  private static HashSet<string> LocalNames(KFunction function, IReadOnlyList<KLocalClass> locals) {
    var names = function.Parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
    var inside = locals.SelectMany(local => KotlinAstWalker.Descendants(local).Select(pair => pair.Node)).ToHashSet(ReferenceEqualityComparer.Instance);
    foreach (var node in KotlinAstWalker.Descendants(function).Select(pair => pair.Node).Where(node => !inside.Contains(node)))
      names.UnionWith(Bound(node));

    return names;
  }

  /// <summary>The names a class binds itself, which hide those of the function around it: its parameters, its members, and every name bound in them.</summary>
  private static HashSet<string> BoundNames(KClass type) {
    var names = (type.Constructor ?? []).Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
    foreach (var member in type.Members) {
      names.UnionWith(Bound(member));
      foreach (var node in KotlinAstWalker.Descendants(member).Select(pair => pair.Node))
        names.UnionWith(Bound(node));
    }

    return names;
  }

  /// <summary>The names a node binds.</summary>
  private static IEnumerable<string> Bound(KNode node) => node switch {
    KVariable variable => [variable.Name],
    KDestructuring destructuring => destructuring.Names,
    KFor loop => [loop.Variable, .. loop.Names],
    KLambda lambda => lambda.Parameters.Select(parameter => parameter.Name),
    KFunction function => [function.Name, .. function.Parameters.Select(parameter => parameter.Name)],
    KProperty property => [property.Name],
    KCatch clause => [clause.Name],
    KWhenVariable variable => [variable.Name],
    _ => []
  };

  /// <summary>The scope of the local classes the body being lowered sees, or <see langword="null"/>.</summary>
  private Container? LocalScope => this._function?.Declaration is { } declaration ? this._localScopes.GetValueOrDefault(declaration) : null;

  #endregion

}
