using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Delegated properties (#2553): <c>val x: T by lazy { … }</c> of a file, an object or a class is the
/// property it stands for, written out - a private flag, a private optional field and a getter that
/// runs the lambda's body on the first read, stores its value and raises the flag, and answers the
/// stored value on every read. A body that throws leaves the flag down, so the next read runs it
/// again, as <c>lazy</c> does. Any other delegate stays a declaration outside the subset.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Delegated properties

  /// <summary>A file with its delegated properties written out, in its classes and objects too.</summary>
  private static KFile Undelegated(KFile file) => file with { Declarations = Undelegated(file.Declarations) };

  private static List<KDeclaration> Undelegated(IReadOnlyList<KDeclaration> declarations) {
    var expanded = new List<KDeclaration>();
    foreach (var declaration in declarations)
      switch (declaration) {
        case KProperty { Delegate: { } } property:
          expanded.AddRange(Lazy(property));
          break;
        case KClass type:
          expanded.Add(type with { Members = Undelegated(type.Members) });
          break;
        case KObject value:
          expanded.Add(value with { Members = Undelegated(value.Members) });
          break;
        default:
          expanded.Add(declaration);
          break;
      }

    return expanded;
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
