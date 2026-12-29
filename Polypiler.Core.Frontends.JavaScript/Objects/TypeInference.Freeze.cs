using System.Linq;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// <c>Object.freeze</c> of an object of a class of the file (#2879). Freezing makes every later write of a property throw a
/// <c>TypeError</c> in strict code (ECMA-262 §10.1.6.3 and §7.3.4), so the freeze is the object itself exactly where nothing writes
/// it afterwards.
/// </summary>
internal sealed partial class TypeInference {

  /// <summary>
  /// Whether an object of a class may be frozen with nothing writing a field of it afterwards: no field of the class, of a class it
  /// derives from or of one derived from it is stored, stepped or deleted outside a constructor of them, nor by such a constructor through
  /// anything but <c>this</c>. A freeze of <c>this</c>, <paramref name="freezing"/>, needs besides no store of a field of <c>this</c>
  /// behind it in the constructor, and no class derived from the class, whose constructor would store after it.
  /// </summary>
  public bool Freezable(ClassModel type, CallExpression? freezing = null) {
    var family = this.Classes.Values.Distinct().Where(other => other.Lineage.Contains(type) || type.Lineage.Contains(other)).ToList();
    if (freezing is not null && family.Any(other => other != type && other.Lineage.Contains(type)))
      return false;

    var keys = family.SelectMany(other => other.Fields).Select(field => field.Key).ToHashSet();
    foreach (var model in this._binders.Keys)
      foreach (var flow in model.Flows.Where(flow => flow.Kind is FlowKind.FieldStore or FlowKind.FieldStep or FlowKind.Delete)) {
        var written = flow.Node switch {
          AssignmentExpression { Left: MemberExpression stored } => stored,
          UpdateExpression { Argument: MemberExpression stepped } => stepped,
          UnaryExpression { Argument: MemberExpression removed } => removed,
          _ => null
        };
        if (written is null || Binder.DeletedKey(written) is not { } key || !keys.Contains(key))
          continue;

        var constructing = model.Candidate is { Member: MemberKind.Constructor, Class: { } owner } && family.Contains(owner) && written.Object is ThisExpression;
        if (!constructing || freezing is not null && model.Candidate.Class == type && flow.Node.Start > freezing.Start)
          return false;
      }

    return true;
  }
}
