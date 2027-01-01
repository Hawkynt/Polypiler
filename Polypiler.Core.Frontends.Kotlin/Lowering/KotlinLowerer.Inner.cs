using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Inner classes (#2725): <c>inner class I</c> of a class <c>C</c> holds the instance of <c>C</c> it
/// was made by, the way the JVM's <c>this$0</c> does. The lowering writes that instance out as a
/// private <c>val</c> the primary constructor takes first, named so that no name of the source hides
/// or is hidden by it; a call of the constructor passes <c>this@C</c> or the receiver of
/// <c>c.I(…)</c> in front of its own arguments. Inside <c>I</c>, the members of <c>C</c> and
/// <c>this@C</c> are reached through that property, after the members of <c>I</c> itself. An inner
/// class of a generic class, of an enum class, of an interface or of an object, an inner data or enum
/// class keep the modifier, which is refused.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Inner classes

  /// <summary>
  /// The name of the property that holds the instance around an inner class: <c>outer</c>, or the
  /// first <c>outerN</c> the source does not use. A class whose base class is an inner class holds an
  /// instance of its own under the next of the names, as the two may be of different classes (#4742).
  /// Empty where the files have no inner class and no object expression (#3383).
  /// </summary>
  private readonly List<string> _outerNames = [];

  /// <summary>The files with their inner classes taking the instance around them as the first parameter of their constructors.</summary>
  private IReadOnlyList<KFile> Innered(IReadOnlyList<KFile> files) {
    if (!files.Any(file => HasInner(file.Declarations) || HoldsObject(file.Declarations)))
      return files;

    var used = new HashSet<string>(StringComparer.Ordinal);
    foreach (var file in files)
      UsedNames(file.Declarations, used);

    var classes = files.SelectMany(file => Classes(file.Declarations)).ToLookup(type => type.Name, StringComparer.Ordinal);
    // One more than the deepest class takes: an object expression may derive from it.
    var count = classes.SelectMany(named => named).Max(type => (int?)InnerBases(type, classes, [])) + 2 ?? 1;
    for (var index = 1; this._outerNames.Count < count; ++index) {
      var name = index == 1 ? "outer" : "outer" + index;
      if (!used.Contains(name))
        this._outerNames.Add(name);
    }

    return [.. files.Select(file => file with { Declarations = this.Innered(file.Declarations, null, classes) })];
  }

  /// <summary>The classes the declarations hold, in their classes and objects too.</summary>
  private static IEnumerable<KClass> Classes(IEnumerable<KDeclaration> declarations)
    => declarations.SelectMany(declaration => declaration switch {
      KClass type => Classes(type.Members).Prepend(type),
      KObject value => Classes(value.Members),
      _ => []
    });

  /// <summary>How many inner classes a class derives from, by the names of its supertypes: of two classes of a name the one with more.</summary>
  private static int InnerBases(KClass type, ILookup<string, KClass> classes, HashSet<KClass> seen) {
    if (!seen.Add(type))
      return 0;

    var bases = type.Supertypes.Where(supertype => supertype.Arguments is not null)
      .SelectMany(supertype => classes[supertype.Type.Name[(supertype.Type.Name.LastIndexOf('.') + 1)..]])
      .Select(@base => InnerBases(@base, classes, seen) + (@base.Modifiers.Contains("inner") ? 1 : 0)).ToList();
    seen.Remove(type);
    return bases.Count == 0 ? 0 : bases.Max();
  }

  /// <summary>The name of the instance around a class that derives from another one: none of those its base classes hold theirs by.</summary>
  private string OuterNameBeside(Container? @base)
    => this._outerNames.First(name => @base?.Supers.Any(super => this.IsInner(super) && super.Class!.Constructor![0].Name == name) != true);

  private static bool HasInner(IEnumerable<KDeclaration> declarations)
    => declarations.Any(declaration => declaration switch {
      KClass type => type.Modifiers.Contains("inner") || HasInner(type.Members),
      KObject value => HasInner(value.Members),
      _ => false
    });

  /// <summary>Whether the declarations hold an object expression, which may capture the instance around it as an inner class does.</summary>
  private static bool HoldsObject(IEnumerable<KDeclaration> declarations)
    => declarations.Any(declaration => declaration switch {
      KClass type => HoldsObject(type.Members),
      KObject value => HoldsObject(value.Members),
      _ => KotlinAstWalker.Descendants(declaration).Any(pair => pair.Node is KObjectExpression)
    });

  /// <summary>Every name the declarations use or declare, in their classes and objects too.</summary>
  private static void UsedNames(IEnumerable<KDeclaration> declarations, HashSet<string> into) {
    foreach (var declaration in declarations) {
      switch (declaration) {
        case KClass type:
          into.Add(type.Name);
          foreach (var parameter in type.Constructor ?? []) {
            into.Add(parameter.Name);
            if (parameter.Default is { } value)
              UsedNames(value, into);
          }

          foreach (var super in type.Supertypes)
            foreach (var argument in super.Arguments ?? [])
              UsedNames(argument, into);

          UsedNames(type.Members, into);
          continue;
        case KObject value:
          if (value.Name is { } named)
            into.Add(named);

          UsedNames(value.Members, into);
          continue;
        case KFunction function:
          into.Add(function.Name);
          foreach (var parameter in function.Parameters)
            into.Add(parameter.Name);
          break;
        case KProperty property:
          into.Add(property.Name);
          break;
      }

      UsedNames(declaration, into);
    }
  }

  private static void UsedNames(KNode node, HashSet<string> into) {
    foreach (var (child, _) in KotlinAstWalker.Descendants(node).Prepend((node, node)))
      switch (child) {
        case KName name:
          into.Add(name.Name);
          break;
        case KMember member:
          into.Add(member.Name);
          break;
        case KVariable variable:
          into.Add(variable.Name);
          break;
        case KParameter parameter:
          into.Add(parameter.Name);
          break;
        case KLambda lambda:
          foreach (var parameter in lambda.Parameters)
            into.UnionWith([parameter.Name, .. parameter.Destructured]);
          break;
        case KObjectExpression expression:
          UsedNames(expression.Members, into);
          break;
        case KLocalClass local:
          UsedNames([local.Class], into);
          break;
        case KLocalFunction local:
          UsedNames([local.Function], into);
          break;
      }
  }

  /// <summary>The declarations of a container, the inner classes of the class <paramref name="owner"/> taking its instance first.</summary>
  private List<KDeclaration> Innered(IReadOnlyList<KDeclaration> declarations, KClass? owner, ILookup<string, KClass> classes) {
    var rewritten = new List<KDeclaration>(declarations.Count);
    foreach (var declaration in declarations)
      switch (declaration) {
        case KClass type when owner is not null && type.Modifiers.Contains("inner") && IsInnerShape(type): {
          var outer = new KClassParameter(this._outerNames[InnerBases(type, classes, [])], "val", new KTypeRef(owner.Name, [], false) { At = type.At }, null) { At = type.At, Modifiers = ["private"] };
          var inner = type with { Modifiers = [.. type.Modifiers.Where(modifier => modifier != "inner")], Constructor = [outer, .. type.Constructor ?? []] };
          rewritten.Add(inner with { Members = this.Innered(inner.Members, inner, classes) });
          break;
        }
        case KClass type:
          rewritten.Add(type with { Members = this.Innered(type.Members, IsOwnerShape(type) ? type : null, classes) });
          break;
        case KObject value:
          rewritten.Add(value with { Members = this.Innered(value.Members, null, classes) });
          break;
        // The type of an object expression is its supertype's: a class if it has one, else the first interface (#3383).
        case KProperty { Type: null, Initializer: KObjectExpression { Supertypes: { Count: > 0 } supertypes } } property:
          rewritten.Add(property with { Type = (supertypes.FirstOrDefault(supertype => supertype.Arguments is not null) ?? supertypes[0]).Type });
          break;
        default:
          rewritten.Add(declaration);
          break;
      }

    return rewritten;
  }

  /// <summary>Whether a class can have inner classes the lowering writes out: a class of no type parameters, no interface and no enum class.</summary>
  private static bool IsOwnerShape(KClass type) => type.TypeParameters.Count == 0 && !type.IsInterface && !type.Modifiers.Contains("enum");

  /// <summary>Whether an inner class is one the lowering writes out: no data or enum class, with no type parameters of its own.</summary>
  private static bool IsInnerShape(KClass type)
    => type.TypeParameters.Count == 0 && !type.IsInterface && !type.Modifiers.Contains("data") && !type.Modifiers.Contains("enum");

  /// <summary>Whether a container is an inner class, whose first property holds the instance around it.</summary>
  private bool IsInner(Container container) => container.Class?.Constructor is [{ Name: var first }, ..] && this._outerNames.Contains(first);

  /// <summary>
  /// The instance around the inner class of an instance: the property holding it, <see langword="null"/>
  /// where the class is no inner class.
  /// </summary>
  private IrExpr? OuterOf(Container container, IrExpr instance)
    => !this.IsInner(container) ? null
      : this._baseArguments is { } made && instance is IrLocalRef { Local: var local } && ReferenceEquals(local, made.Self) ? new IrLocalRef(made.Outer)
      : new IrFieldLoad(instance, container.Members[container.Class!.Constructor![0].Name].Field!);

  /// <summary>
  /// The instance a constructor of an inner class makes and its parameter for the instance around it, while the arguments for the
  /// base class are lowered: they are computed before the property is stored, so they read the parameter.
  /// </summary>
  private (IrLocal Self, IrLocal Outer)? _baseArguments;

  /// <summary><c>this@L</c>: the instance of the class <c>L</c> the body is a member of, itself or one around it.</summary>
  private IrExpr LabeledThis(KName name) {
    var label = name.Name["this@".Length..];
    if (this._nearest.TryGetValue(label, out var nearest))
      return nearest();

    IrExpr? Labeled(Container container, IrLocal? instance, bool around) => instance is null ? null : this.Through(instance, container, around, labeled: true);

    foreach (var container in this.Containers)
      // In an extension of a class the label of the class is the instance, also where the receiver is of the class too (#4301).
      if (container.SimpleName == label && (Labeled(container, this._dispatch, true) ?? Labeled(container, this._this, !this._extending)) is { } self)
        return self;

    throw Refuse(KotlinFrontend.Function, name, $"'{name.Name}' names no class whose instance the body has");
  }

  /// <summary>
  /// The instances around inner classes that a call of their constructor does not name, by labels no
  /// source can write (<see cref="Around"/>).
  /// </summary>
  private readonly Dictionary<string, Func<IrExpr>> _nearest = new(StringComparer.Ordinal);

  /// <summary>An expression of the source that stands for an instance the lowering has found.</summary>
  private KName Around(Func<IrExpr> instance, KNode at) {
    var label = $"$around{this._nearest.Count}";
    this._nearest.Add(label, instance);
    return new KName("this@" + label) { At = at.At };
  }

  /// <summary>
  /// The call of the constructor of a base class with the instance around it in front of its arguments
  /// where it is an inner class (#4742): of the instances around the class that derives from it the
  /// nearest one of the class the base class is declared in, or of a class derived from that. The
  /// instance being made is none of them, as Kotlin has it not yet.
  /// </summary>
  private KCall WithOuterOfBase(Container @base, KCall call) {
    if (!this.IsInner(@base))
      return call;

    if (this._baseArguments is not { } made || this.Through(made.Outer, @base.Outer!, around: true) is null)
      throw Refuse(KotlinFrontend.Type, call, $"the inner class '{@base.Name}' as the base class of one that no instance of '{@base.Outer!.Name}' is around");

    return call with { Arguments = [this.Around(() => this.Through(made.Outer, @base.Outer!, around: true)!, call), .. call.Arguments] };
  }

  /// <summary>
  /// The arguments of a call of the constructor of an inner class: the instance around it - the
  /// receiver bound to a variable, or the nearest instance of the class around it, which may be of a
  /// class derived from that - in front of the call's own.
  /// </summary>
  private KCall WithOuter(Container type, KCall call, IrExpr? receiver) {
    KExpression outer;
    if (receiver is null)
      outer = this.ThisOf(type.Outer!) is null ? new KName("this@" + type.Outer!.SimpleName) { At = call.At } : this.Around(() => this.ThisOf(type.Outer!)!, call);
    else {
      var local = receiver is IrLocalRef { Local: var existing } ? existing : this.NewLocal("outer", receiver.Type);
      if (receiver is not IrLocalRef)
        this._pending.Add(new IrDeclare(local, receiver));

      var hidden = $"$outer{this._outerReceivers++}";
      this.Scope.Add(hidden, new Variable(local, false));
      outer = new KName(hidden) { At = call.At };
    }

    return call with { Arguments = [outer, .. call.Arguments] };
  }

  /// <summary>How many receivers of inner-class constructors the lowering has bound to a variable, for their hidden names.</summary>
  private int _outerReceivers;

  #endregion

}
