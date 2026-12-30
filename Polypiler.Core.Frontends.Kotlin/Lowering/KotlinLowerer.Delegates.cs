using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Delegated properties (#2553): <c>val x: T by lazy { … }</c> of a file, an object or a class is the
/// property it stands for, written out - a private flag, a private optional field and a getter that
/// runs the lambda's body on the first read, stores its value and raises the flag, and answers the
/// stored value on every read. A body that throws leaves the flag down, so the next read runs it
/// again, as <c>lazy</c> does.
/// <para>
/// <c>var x: T by Delegates.observable(v) { property, old, new -&gt; … }</c> and <c>vetoable</c>
/// (#2566) are a private field of the value and the property's getter and setter: observable's setter
/// stores and then runs the lambda's body, vetoable's runs it and stores only where its last
/// expression is true. A delegate of a class of the file, <c>var x: T by Own()</c>, is a private field
/// made once with the property and a getter and a setter that call its <c>getValue</c> and
/// <c>setValue</c>. The <c>KProperty</c> those take, and the lambdas' first parameter, is a class of
/// the module holding the property's name, <c>property.name</c>; <c>thisRef</c>, of <c>Any?</c>, which
/// the subset has not, is dropped from the operator functions where they never read it. Any other
/// delegate stays a declaration outside the subset.
/// </para>
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Delegated properties

  /// <summary>The name of the class of the module that stands for <c>kotlin.reflect.KProperty</c>, of the property's name (#2566).</summary>
  private const string PropertyClass = "KProperty";

  /// <summary>
  /// A file with its delegated properties written out, in its classes and objects too, the operator
  /// functions of its delegate classes taking the property's name, and the class of that name declared
  /// first where anything takes it and the file declares no class of the name at its top level.
  /// </summary>
  private static KFile Undelegated(KFile file) {
    var delegates = new HashSet<string>(StringComparer.Ordinal);
    Delegates(file.Declarations, delegates);
    var named = false;
    var declarations = Undelegated(file.Declarations, delegates, ref named);
    // A class of the name the file declares at its top level is the one the name means; one nested in another is not.
    if (named && !file.Declarations.Any(declaration => declaration is KClass { Name: PropertyClass } or KObject { Name: PropertyClass })) {
      var at = file.Declarations[0].At;
      var holder = new KClass(PropertyClass, [], [new KClassParameter("name", "val", new KTypeRef("String", [], false) { At = at }, null) { At = at }], [], [], []) { At = at };
      declarations.Insert(0, holder);
    }

    return file with { Declarations = declarations };
  }

  /// <summary>The classes of the declarations, nested ones among them, that are delegates: an <c>operator fun getValue</c> among their members.</summary>
  private static void Delegates(IEnumerable<KDeclaration> declarations, HashSet<string> into) {
    foreach (var declaration in declarations) {
      if (declaration is KClass type && type.Members.Any(member => member is KFunction { Name: "getValue" } function && function.Modifiers.Contains("operator")))
        into.Add(type.Name);
      if (declaration is KClass or KObject)
        Delegates(declaration is KClass outer ? outer.Members : ((KObject)declaration).Members, into);
    }
  }

  private static List<KDeclaration> Undelegated(IReadOnlyList<KDeclaration> declarations, HashSet<string> delegates, ref bool named) {
    var expanded = new List<KDeclaration>();
    foreach (var declaration in declarations)
      switch (declaration) {
        case KProperty { Delegate: KCall { Callee: KMember { Receiver: KName { Name: "Delegates" }, Name: "observable" or "vetoable" } } } property:
          expanded.AddRange(Observed(property, ref named));
          break;
        case KProperty { Delegate: KCall { Callee: KName { Name: var made } } } property when delegates.Contains(made):
          named = true;
          expanded.AddRange(Custom(property));
          break;
        case KProperty { Delegate: { } } property:
          expanded.AddRange(Lazy(property));
          break;
        case KClass type:
          var members = Undelegated(type.Members, delegates, ref named);
          if (delegates.Contains(type.Name)) {
            named = true;
            members = [.. members.Select(Operator)];
          }

          expanded.Add(type with { Members = members });
          break;
        case KObject value:
          expanded.Add(value with { Members = Undelegated(value.Members, delegates, ref named) });
          break;
        default:
          expanded.Add(declaration);
          break;
      }

    return expanded;
  }

  /// <summary>
  /// An operator function of a delegate class, <c>getValue(thisRef, property)</c> or
  /// <c>setValue(thisRef, property, value)</c>, as one that takes the property alone - of the class of
  /// its name - and the value; one that reads <c>thisRef</c> stays outside the subset. Any other member is
  /// left as it is.
  /// </summary>
  private static KDeclaration Operator(KDeclaration member) {
    if (member is not KFunction { Name: "getValue" or "setValue" } function || !function.Modifiers.Contains("operator"))
      return member;

    var expected = function.Name == "getValue" ? 2 : 3;
    var thisRef = function.Parameters.Count == expected ? function.Parameters[0].Name : null;
    if (thisRef is null || KotlinAstWalker.Descendants(function).Any(pair => pair.Node is KName name && name.Name == thisRef))
      return new KUnsupportedDeclaration($"operator function {function.Name} that reads its receiver, or of other parameters", function.Name) { At = function.At, Modifiers = function.Modifiers, Annotations = function.Annotations };

    var property = function.Parameters[1];
    var typed = property with { Type = new KTypeRef(PropertyClass, [], false) { At = property.At } };
    return function with { Parameters = [typed, .. function.Parameters.Skip(2)] };
  }

  /// <summary>The property's name as the class that holds it, <c>KProperty("x")</c>.</summary>
  private static KCall PropertyOf(KProperty property)
    => new(new KName(PropertyClass) { At = property.At }, [new KString(property.Name) { At = property.At }], null) { At = property.At };

  /// <summary>
  /// <c>var x: T by Own(…)</c> or <c>val x: T by Own(…)</c>: the delegate made once into a private field, and
  /// the property's getter <c>x_delegate.getValue(KProperty("x"))</c> and, of a var, setter
  /// <c>x_delegate.setValue(KProperty("x"), value)</c>. A property without a declared type is outside the subset.
  /// </summary>
  private static IEnumerable<KDeclaration> Custom(KProperty property) {
    if (property.Type is null) {
      yield return new KUnsupportedDeclaration("delegated property without a declared type", property.Name) { At = property.At, Modifiers = property.Modifiers, Annotations = property.Annotations };
      yield break;
    }

    var at = property.At;
    var holder = property.Name + "_delegate";
    var written = property.Name + "_delegateNew";
    KName Name(string name) => new(name) { At = at };
    // Of the delegate's class, stated: a field's type is worked out before the constructors are declared.
    var made = ((KName)((KCall)property.Delegate!).Callee).Name;
    yield return new KProperty(false, holder, new KTypeRef(made, [], false) { At = at }, property.Delegate) { At = at, Modifiers = ["private"] };
    var read = new KCall(new KMember(Name(holder), "getValue", false) { At = at }, [PropertyOf(property)], null) { At = at };
    var write = new KCall(new KMember(Name(holder), "setValue", false) { At = at }, [PropertyOf(property), Name(written)], null) { At = at };
    yield return new KProperty(property.Mutable, property.Name, property.Type, null) {
      At = at, Modifiers = property.Modifiers, Annotations = property.Annotations,
      Getter = new KAccessor("get", [], null, null, read) { At = at },
      Setter = property.Mutable ? new KAccessor("set", [], written, new KBlock([new KExpressionStatement(write) { At = at }]) { At = at }, null) { At = at } : null
    };
  }

  /// <summary>
  /// <c>var x: T by Delegates.observable(v) { property, old, new -&gt; body }</c> and <c>vetoable</c>: a
  /// private field of the value, the getter that reads it, and the setter that binds the lambda's
  /// parameters - the property's name, the value before and the value given - and runs its body after the
  /// store, or, vetoable, before it, storing only where the body's last expression is true. A <c>val</c>,
  /// a property without a declared type, a lambda of other than three parameters, one that returns from
  /// itself and a vetoable one that does not end with its answer are outside the subset.
  /// </summary>
  private static IEnumerable<KDeclaration> Observed(KProperty property, ref bool named) {
    var call = (KCall)property.Delegate!;
    var vetoable = ((KMember)call.Callee).Name == "vetoable";
    var (initial, lambda) = call switch {
      { Arguments: [var value], Trailing: { } trailing } => (value, trailing),
      { Arguments: [var value, KLambda argument], Trailing: null } => (value, argument),
      _ => ((KExpression?)null, (KLambda?)null)
    };
    string? reason = null;
    if (lambda is null)
      reason = "delegated property";
    else if (!property.Mutable)
      reason = $"{(vetoable ? "vetoable" : "observable")} val";
    else if (property.Type is null)
      reason = "delegated property without a declared type";
    else if (lambda.Parameters.Count != 3 || KotlinAstWalker.Descendants(lambda).Any(pair => pair.Node is KReturn))
      reason = "observed property whose lambda takes other than the property, the old and the new value, or returns from itself";
    else if (vetoable && lambda.Body.LastOrDefault() is not KExpressionStatement)
      reason = "vetoable property whose lambda does not end with its answer";

    if (reason is not null) {
      return [new KUnsupportedDeclaration(reason, property.Name) { At = property.At, Modifiers = property.Modifiers, Annotations = property.Annotations }];
    }

    var at = property.At;
    var type = property.Type!;
    var stored = property.Name + "_delegateValue";
    var written = property.Name + "_delegateNew";
    KName Name(string name) => new(name) { At = at };
    var (named0, old, given) = (lambda!.Parameters[0].Name, lambda.Parameters[1].Name, lambda.Parameters[2].Name);
    named |= named0 != "_";
    var binding = new List<KStatement>();
    if (named0 != "_")
      binding.Add(new KVariable(false, named0, null, PropertyOf(property)) { At = at });
    if (old != "_")
      binding.Add(new KVariable(false, old, type, Name(stored)) { At = at });
    if (given != "_")
      binding.Add(new KVariable(false, given, type, Name(written)) { At = at });

    KStatement store = new KAssignment(Name(stored), "=", Name(written)) { At = at };
    List<KStatement> body = vetoable
      ? [.. binding, .. lambda.Body.Take(lambda.Body.Count - 1), new KExpressionStatement(new KIf(((KExpressionStatement)lambda.Body[^1]).Expression, new KBlock([store]) { At = at }, null) { At = at }) { At = at }]
      : [.. binding, store, .. lambda.Body];
    return [
      new KProperty(true, stored, type, initial) { At = at, Modifiers = ["private"] },
      new KProperty(true, property.Name, type, null) {
        At = at, Modifiers = property.Modifiers, Annotations = property.Annotations,
        Getter = new KAccessor("get", [], null, null, Name(stored)) { At = at },
        Setter = new KAccessor("set", [], written, new KBlock(body) { At = lambda.At }, null) { At = at }
      }
    ];
  }

  /// <summary>
  /// <c>val x: T by lazy { body }</c> as its flag, its field and its getter. A <c>var</c>, a delegate
  /// other than <c>lazy</c> with one lambda and no parameters, a property without a declared type, a
  /// lambda that does not end with its value or returns from itself are outside the subset.
  /// </summary>
  private static IEnumerable<KDeclaration> Lazy(KProperty property) {
    var lambda = property.Delegate switch {
      KCall { Callee: KName { Name: "lazy" }, Arguments: [], Trailing: { } trailing } => trailing,
      KCall { Callee: KName { Name: "lazy" }, Arguments: [KLambda argument], Trailing: null } => argument,
      _ => null
    };
    string? reason = null;
    if (lambda is null)
      reason = "delegated property";
    else if (property.Mutable)
      reason = "lazy var";
    else if (property.Type is null)
      reason = "lazy property without a declared type";
    else if (lambda.Parameters.Count > 0 || lambda.Body.LastOrDefault() is not KExpressionStatement
      || KotlinAstWalker.Descendants(lambda).Any(pair => pair.Node is KReturn))
      reason = "lazy property whose lambda does not end with its value";

    if (reason is not null) {
      yield return new KUnsupportedDeclaration(reason, property.Name) { At = property.At, Modifiers = property.Modifiers, Annotations = property.Annotations };
      yield break;
    }

    var at = property.At;
    var type = property.Type!;
    var done = property.Name + "_lazyDone";
    var stored = property.Name + "_lazyValue";
    KName Name(string name) => new(name) { At = at };
    yield return new KProperty(true, done, new KTypeRef("Boolean", [], false) { At = at }, new KBoolean(false) { At = at }) { At = at, Modifiers = ["private"] };
    yield return new KProperty(true, stored, type with { Nullable = true }, new KNull { At = at }) { At = at, Modifiers = ["private"] };
    var body = lambda!.Body;
    var value = ((KExpressionStatement)body[^1]).Expression;
    List<KStatement> first = [
      .. body.Take(body.Count - 1),
      new KAssignment(Name(stored), "=", value) { At = value.At },
      new KAssignment(Name(done), "=", new KBoolean(true) { At = at }) { At = at }
    ];
    KExpression answer = type.Nullable ? Name(stored) : new KPostfix(Name(stored), "!!") { At = at };
    var getter = new KBlock([
      new KExpressionStatement(new KIf(new KPrefix("!", Name(done)) { At = at }, new KBlock(first) { At = lambda.At }, null) { At = at }) { At = at },
      new KReturn(answer) { At = at }
    ]) { At = at };
    yield return new KProperty(false, property.Name, type, null) {
      At = at, Modifiers = property.Modifiers, Annotations = property.Annotations, Getter = new KAccessor("get", [], null, getter, null) { At = at }
    };
  }

  #endregion

}
