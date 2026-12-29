using System.Collections.Generic;
using System.Linq;
using Acornima;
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

  /// <summary>
  /// The integer a member of a frozen object of a class of the file always holds (#4129), the shape of an enum written as a class:
  /// <c>const M = new Modes()</c>, whose constructor stores <c>this.ADD = 0</c> as a statement of its own and then freezes
  /// <c>this</c>, no <c>return</c> before that. Nothing else in the module stores the member, the class derives from none and none from it, and no accessor stands
  /// for the member, so <c>M.ADD</c> is 0 wherever it is read; <see langword="null"/> for any other expression.
  /// </summary>
  public long? FrozenConstant(Expression expression) {
    if (expression is not MemberExpression { Computed: false, Object: Identifier holder, Property: Identifier { Name: var key } }
      || this._scope?.Bindings.GetValueOrDefault(holder) is not Variable { IsConstant: true }
      || this.Of(holder) is not { Kind: JsKind.Object, IsAbsent: false, Class: { Base: null, Constructor: { } constructor } type }
      || type.Fields.FirstOrDefault(field => field.Key == key) is not { IsVirtual: false })
      return null;

    // Every store of a field of that name, of any class: a step, a compound or a second store leaves the value open.
    var stores = this._binders.Keys.SelectMany(model => model.Flows)
      .Where(flow => flow.Kind is FlowKind.FieldStore or FlowKind.FieldStep && flow.Node switch {
        AssignmentExpression { Left: MemberExpression stored } => Binder.KeyOf(stored),
        UpdateExpression { Argument: MemberExpression stepped } => Binder.KeyOf(stepped),
        _ => key
      } == key).Select(flow => flow.Node).Distinct().ToList();
    if (stores is not [AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Object: ThisExpression }, Right: { } value } store]
      || Integer(value) is not { } constant)
      return null;

    // The constructor of a class is a function with a block for its body; its store and its freeze are statements of their own there.
    var built = this._binders.Keys.First(model => model.Candidate == constructor);
    var statements = ((BlockStatement)constructor.Function.Body).Body.OfType<ExpressionStatement>().Select(statement => statement.Expression).ToList();
    var at = statements.IndexOf(store);
    var freezing = statements.Skip(at + 1).OfType<CallExpression>().FirstOrDefault(call => this._binders[built].Builtin(call) == "Object.freeze"
      && call.Arguments is [ThisExpression]);
    // A freeze the import takes is one Freezable allows, nothing storing a field behind it; the import refuses any other.
    return at >= 0 && freezing is not null && !constructor.Function.Body.DescendantNodes().Any(node => node is ReturnStatement && node.Start < freezing.Start) ? constant : null;

    // A whole number of 32 bits, written as it is or negated; -0 is none, as no integer is.
    static long? Integer(Expression literal) {
      var number = literal switch {
        NumericLiteral { Value: double plain } => plain,
        UnaryExpression { Operator: Operator.UnaryNegation, Argument: NumericLiteral { Value: double negated } } => -negated,
        _ => double.NaN
      };
      return number == System.Math.Floor(number) && number >= int.MinValue && number <= int.MaxValue && !(number == 0 && double.IsNegative(number)) ? (long)number : null;
    }
  }
}
