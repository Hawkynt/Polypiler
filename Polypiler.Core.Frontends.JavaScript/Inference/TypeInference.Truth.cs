using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

internal sealed partial class TypeInference {

  private readonly Dictionary<Variable, bool> _truths = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// Whether a <c>const</c> holds <c>a &amp;&amp; b</c> or <c>a || b</c> and is read, only as a condition (#2930): an <c>if</c>, a
  /// loop or a <c>?:</c> tests it, <c>!</c> negates it, or a <c>&amp;&amp;</c> or <c>||</c> that is itself a condition takes it.
  /// Only its truth is seen, so it holds that: <c>const useHmac = salt &amp;&amp; salt.length &gt; 0</c> is a boolean, which an
  /// array or <c>null</c> beside a boolean is not.
  /// </summary>
  public bool IsTruth(Variable variable) {
    if (this._truths.TryGetValue(variable, out var known))
      return known;

    var truth = variable is { IsConstant: true, IsParameter: false, Declaration: Identifier declared }
      && this._binders.Keys.FirstOrDefault(model => model.Bindings.GetValueOrDefault(declared) == variable) is { } model
      && this.Parents(model) is var parents
      && parents.GetValueOrDefault(declared) is VariableDeclarator { Init: LogicalExpression { Operator: Operator.LogicalAnd or Operator.LogicalOr } } declarator
      && declarator.Id == declared
      && parents.Keys.OfType<Identifier>().Where(node => node != declared && node.Name == variable.Name && this.Bound(model, node, parents) == variable && !Declares(node, parents)).ToList() is { Count: > 0 } reads
      && reads.TrueForAll(node => Tested(node, parents));
    this._truths[variable] = truth;
    return truth;
  }

  /// <summary>Whether only the truth of an expression is seen where it stands.</summary>
  private static bool Tested(Node node, Dictionary<Node, Node> parents) => parents.GetValueOrDefault(node) switch {
    IfStatement test => test.Test == node,
    WhileStatement loop => loop.Test == node,
    DoWhileStatement loop => loop.Test == node,
    ForStatement loop => loop.Test == node,
    ConditionalExpression choice => choice.Test == node,
    UnaryExpression { Operator: Operator.LogicalNot } => true,
    LogicalExpression { Operator: Operator.LogicalAnd or Operator.LogicalOr } logical => Tested(logical, parents),
    _ => false
  };

}
