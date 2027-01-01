using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;

namespace Polypiler.Core.Frontends.JavaScript;

internal sealed partial class Lowering {

  /// <summary>A call, its arguments and the function they go to.</summary>
  private sealed record HandOver(Node Site, IReadOnlyList<Node> Arguments, FunctionModel Target);

  /// <summary>
  /// Whether nobody can tell the copies of the rows of an array literal from the rows (#3131): the function only reads them, and
  /// the array a copied row views or is keeps its elements from the copy to the end of the call. That array is a local or a
  /// parameter of the caller no field takes, the function is not declared inside the caller, whose variables it would reach, no
  /// other argument that may be the same array goes to a parameter the function writes, and nothing evaluated after the copy is
  /// handed the array to write. What another holder of a parameter's array writes is not followed, as for an Array copied at the
  /// boundary (#2431).
  /// </summary>
  private bool RowsStay(ArrayExpression literal, IEnumerable<Node> copied, HandOver? call)
    => copied.Select(this.Held).Where(held => !IsMade(held)).ToList() is var held
      && (held.Count == 0 || call is not null && !this.IsInner(call.Target) && held.TrueForAll(array => this.Stays(array, literal, call)));

  private bool Stays(Node array, ArrayExpression literal, HandOver call) {
    if (this.LocalOf(array) is not { } local || this.IsKept(local) || !this.IsOwn(local, call, []))
      return false;

    for (var index = 0; index < call.Arguments.Count; ++index) {
      var other = call.Arguments[index];
      if (other != literal && types.Of(other).Kind == JsKind.Array && this.MayBe(other, array)
          && (call.Target.Parameters.ElementAtOrDefault(index) is not { } parameter || !types.OnlyReads(parameter)))
        return false;

      if (Below(other).Any(node => this.Writes(node, array)))
        return false;
    }

    return true;
  }

  /// <summary>Whether an expression among the arguments may write an array: a store, or a call that is handed the array and does not only read it.</summary>
  private bool Writes(Node node, Node array) => node switch {
    AssignmentExpression { Left: MemberExpression } or UpdateExpression { Argument: MemberExpression } => true,
    CallExpression { Callee: var callee, Arguments: var given } => types.Names.Callee(callee) is { } named && this.IsInner(types.ModelOf(named))
      || given.Where((argument, index) => types.Of(argument).Kind == JsKind.Array && this.MayBe(argument, array)
        && !(types.Names.Callee(callee) is { } called && types.ModelOf(called).Parameters.ElementAtOrDefault(index) is { } parameter && types.OnlyReads(parameter))).Any(),
    _ => false
  };

  /// <summary>
  /// Whether two expressions may hold parts of one array. An array made where a <c>const</c> is declared is no other such array and
  /// none a parameter holds; two parameters, a variable that is assigned, or the result of a call that is handed it may hold the same one.
  /// </summary>
  private bool MayBe(Node first, Node second) {
    var (one, other) = (this.Held(first), this.Held(second));
    if (IsMade(one) || IsMade(other))
      return false;
    if (this.LocalOf(one) is not { } left || this.LocalOf(other) is not { } right)
      return true;

    return left == right || !(this.IsMade(left) && this.IsElsewhere(right, left)) && !(this.IsMade(right) && this.IsElsewhere(left, right));
  }

  /// <summary>The expression that holds the array a view is of: past every <c>subarray</c>, and past a <c>const</c> that names another.</summary>
  private Node Held(Node node) => node switch {
    CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "subarray" }, Object: var viewed } } => this.Held(viewed),
    Identifier when this.LocalOf(node) is { IsConstant: true } local && this.Initial(local) is Identifier or MemberExpression
      or CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "subarray" } } } => this.Held(this.Initial(this.LocalOf(node)!)!),
    _ => node
  };

  /// <summary>The local or the parameter of the caller a name stands for: a variable of the module, or of a function around the caller, other functions reach.</summary>
  private Variable? LocalOf(Node node)
    => node is Identifier && this._model.Bindings.GetValueOrDefault(node) is Variable variable && (this._model.Locals.Contains(variable) || this._model.Parameters.Contains(variable)) ? variable : null;

  private Node? Initial(Variable local)
    => Below((Node)this._model.Candidate.Function).OfType<VariableDeclarator>().FirstOrDefault(declarator => declarator.Id == local.Declaration)?.Init;

  /// <summary>Whether an expression makes an array of its own: <c>new</c> of a length or of the elements of another, not over a buffer.</summary>
  private static bool IsMade(Node node)
    => node is NewExpression { Arguments: var given } && (given.Count == 0 || given is [var only] && !Below(only).Any(part => part is MemberExpression { Property: Identifier { Name: "buffer" } }));

  /// <summary>Whether a variable is a <c>const</c> whose array is made where it is declared.</summary>
  private bool IsMade(Variable variable) => variable.IsConstant && this.Initial(variable) is { } made && IsMade(made);

  /// <summary>
  /// Whether a variable holds another array than one made where <paramref name="made"/> is declared: one made where it is declared
  /// itself, the one the caller was given, or the result of a call that names neither that array nor a variable that may hold it.
  /// </summary>
  private bool IsElsewhere(Variable variable, Variable made)
    => this.IsMade(variable) || variable.IsParameter && !this.Assigned(variable).Any()
      || variable.IsConstant && this.Initial(variable) is CallExpression call && !Below(call).Any(node => node is IFunction
        || this.LocalOf(node) is { } named && (named == made || types.Of(node).Kind == JsKind.Array && !named.IsParameter && !this.IsMade(named)));

  private IEnumerable<AssignmentExpression> Assigned(Variable variable)
    => Below((Node)this._model.Candidate.Function).OfType<AssignmentExpression>().Where(assigned => this.LocalOf(assigned.Left) == variable);

  /// <summary>
  /// Whether a variable holds no array a field, a list or a variable other functions reach holds: every value it is declared with or
  /// assigned is a new array, the result of a call, null, another such variable, or the field of an object only the caller has: a
  /// <c>const</c> with the result of a call, or a new object, that the call does not name. A parameter holds what the caller was given.
  /// </summary>
  private bool IsOwn(Variable variable, HandOver call, HashSet<Variable> seen) {
    bool Own(Node value) => this.Held(value) switch {
      ConditionalExpression chosen => Own(chosen.Consequent) && Own(chosen.Alternate),
      LogicalExpression either => Own(either.Left) && Own(either.Right),
      AssignmentExpression { Left: Identifier } assigned => Own(assigned.Right),
      Identifier { Name: "undefined" } or NullLiteral => true,
      Identifier named => this.LocalOf(named) is { } other && this.IsOwn(other, call, seen),
      CallExpression => true,
      MemberExpression { Computed: false, Object: Identifier from } => this.LocalOf(from) is { IsConstant: true, IsParameter: false } owner && !this.IsKept(owner)
        && this.Initial(owner) is CallExpression or NewExpression && !Below(call.Site).Any(node => this.LocalOf(node) == owner),
      var made => IsMade(made)
    };

    return !seen.Add(variable) || (this.Initial(variable) is not { } initial || Own(initial))
      && this.Assigned(variable).All(assigned => Own(assigned.Right));
  }

  /// <summary>Whether the caller stores the array of a variable into a field or an element, through which the function may reach it.</summary>
  private bool IsKept(Variable variable)
    => Below((Node)this._model.Candidate.Function).Any(node => node is AssignmentExpression { Left: MemberExpression, Right: var stored } && this.LocalOf(this.Held(stored)) == variable);

  /// <summary>Whether a function is declared inside the one that is lowered.</summary>
  private bool IsInner(FunctionModel target)
    => target != this._model && Below((Node)this._model.Candidate.Function).Contains((Node)target.Candidate.Function);

  private static IEnumerable<Node> Below(Node node) => node.DescendantNodesAndSelf();

}
