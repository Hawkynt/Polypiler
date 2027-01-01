using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// An Array of values of one kind a function of the file stores values of another into, as <c>OpCodes.ClearArray</c> clears a list of
/// strings with the Number 0 (#4159). It is one Array wherever it is held, so its elements are variants everywhere: in the function,
/// in its callers and in every variable, field and result that holds it. A read then gives what the element holds at that moment, before
/// the store or after it, whatever the order the program runs in.
/// </summary>
internal sealed partial class TypeInference {

  /// <summary>
  /// Once the types are settled, gives every parameter whose elements a function stores another kind into the variants that hold both,
  /// which its callers' arrays then hold as well (<see cref="Alias"/>); whether there was one. A function whose calls pass arrays of two
  /// kinds is left to its copies, one per kind (#2611), and one JSDoc states the elements of keeps what it states.
  /// </summary>
  private bool WidenStoredInto(IEnumerable<FunctionModel> models) {
    var widened = false;
    foreach (var parameter in models.SelectMany(model => model.Parameters)) {
      // An Array no call puts an element into takes what the function stores, which is nothing where it is empty.
      if (parameter is { Declared: null, Type: { Kind: JsKind.Array, IsPlain: true, IsGrowable: false, Element: { Kind: JsKind.Number } stores } filled, Entry: { Kind: JsKind.Array, IsPlain: true, IsView: false, IsGrowable: false, IsAbsent: false, Element.Kind: JsKind.Unknown } }) {
        parameter.Entry = JsType.ArrayOf(stores, filled.IsPlain);
        parameter.HoldsWider = widened = true;
        continue;
      }

      if (parameter is not { Declared: null, Type: { Kind: JsKind.Array, IsPlain: true, Element: { IsDynamic: true } holds } type, Entry: { Kind: JsKind.Array, IsPlain: true, IsView: false, Wrapped: null, Element: { } entered } entry }
          || entered.Kind is JsKind.Unknown or JsKind.Conflict || !entered.IsHeld)
        continue;

      parameter.Entry = type.IsGrowable || entry.IsGrowable ? JsType.ListOf(holds) : JsType.ArrayOf(holds, true);
      if (entry.MayBeNull)
        parameter.Entry = JsType.Join(parameter.Entry, JsType.Null);
      if (entry.MayBeUndefined)
        parameter.Entry = JsType.Join(parameter.Entry, JsType.UndefinedValue);
      parameter.HoldsWider = widened = true;
    }

    if (widened)
      this._known.Clear();

    return widened;
  }

  /// <summary>
  /// Whether the Array a parameter takes holds variants already, as the stores of a function made its callers' arrays do
  /// (<see cref="WidenStoredInto"/>): the parameter is that one Array, whoever stores into it.
  /// </summary>
  public static bool HoldsStoredKinds(Variable parameter)
    => parameter is { Declared: null, Entry: { Kind: JsKind.Array, Element.IsDynamic: true } entry } && parameter.Type.Element == entry.Element;

  /// <summary>The element reads of the strings an Array starts with, by function (<see cref="StillStrings"/>).</summary>
  private readonly Dictionary<FunctionModel, HashSet<Node>> _stillStrings = [];

  /// <summary>
  /// Whether an element read of an Array of variants is a string for certain: the Array is a literal of strings a local of the function
  /// starts with, the index a literal of one of them, and everything the function does with it up to there reads an element or the length. In
  /// a loop the declaration stands outside of, all of the loop comes before the read. A variable a nested function names may be stored into
  /// by any call.
  /// </summary>
  public bool StillStrings(MemberExpression member) {
    if (this._scope is not { } model || member is not { Computed: true, Object: Identifier })
      return false;

    if (!this._stillStrings.TryGetValue(model, out var reads))
      this._stillStrings[model] = reads = model.Candidate.Function is { Body: Node body } ? this.ReadsOfStrings(model, body) : [];

    return reads.Contains(member);
  }

  private HashSet<Node> ReadsOfStrings(FunctionModel model, Node body) {
    var literals = new Dictionary<Variable, VariableDeclarator>();
    var mentions = new List<(Variable Variable, Node Name, MemberExpression? Read, List<Node> Loops)>();
    var unknown = new HashSet<string>();
    var loops = new Dictionary<Variable, List<Node>>();
    void Walk(Node node, Node? parent, Node? above, List<Node> around, bool nested) {
      if (node is Identifier name) {
        if (nested)
          unknown.Add(name.Name);
        else if (model.Bindings.GetValueOrDefault(name) is Variable variable && !(parent is VariableDeclarator started && started.Id == name))
          mentions.Add((variable, name, parent is MemberExpression { Optional: false } read && read.Object == name && (read.Computed || read.Property is Identifier { Name: "length" }) && !IsTarget(read, above) ? read : null, around));
      }

      if (node is VariableDeclarator { Id: Identifier declared, Init: ArrayExpression { Elements: { Count: > 0 } elements } } declarator && !nested && elements.All(element => element is StringLiteral)
          && model.Bindings.GetValueOrDefault(declared) is Variable local) {
        // A variable declared twice starts twice.
        if (!literals.TryAdd(local, declarator))
          unknown.Add(declared.Name);
        loops[local] = around;
      }

      var inside = node is ForStatement or WhileStatement or DoWhileStatement or ForInStatement or ForOfStatement ? [.. around, node] : around;
      foreach (var child in node.ChildNodes)
        Walk(child, node, parent, inside, nested || node is FunctionDeclaration or FunctionExpression or ArrowFunctionExpression or ClassDeclaration or ClassExpression);
    }

    Walk(body, null, null, [], false);
    var reads = new HashSet<Node>(ReferenceEqualityComparer.Instance);
    foreach (var (variable, name, read, around) in mentions) {
      if (read is not { Computed: true, Property: NumericLiteral { Value: var index } } || variable.IsParameter || unknown.Contains(variable.Name) || !literals.TryGetValue(variable, out var declarator) || name.Start < declarator.End
          || index != System.Math.Floor(index) || index >= ((ArrayExpression)declarator.Init!).Elements.Count)
        continue;

      var end = around.Except(loops[variable]).Select(loop => loop.End).Append(name.Start).Max();
      if (mentions.TrueForAll(other => other.Variable != variable || other.Read is not null || other.Name.Start > end))
        reads.Add(read);
    }

    return reads;
  }

  /// <summary>Whether a member is what a node writes, or the object of a call, which hands the Array or the string on as <c>this</c>.</summary>
  private static bool IsTarget(MemberExpression member, Node? above) => above switch {
    AssignmentExpression store => store.Left == member,
    CallExpression call => call.Callee == member,
    UpdateExpression or ForInStatement or ForOfStatement or AssignmentProperty or ArrayPattern or ObjectPattern or AssignmentPattern or RestElement => true,
    UnaryExpression { Operator: Acornima.Operator.Delete } => true,
    _ => false
  };

}
