using System;
using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// The holes of an Array built by index (#2732). JavaScript grows an Array that a store writes past its length, and the elements it
/// skips read <c>undefined</c>. An Array of numbers that every function of the file grows by indexed stores alone - no <c>push</c>,
/// <c>pop</c>, <c>splice</c> or write of its length, so that it never shrinks - and makes empty or of known elements, holds
/// <c>undefined</c> as well where a store into it is not proven at or inside its length; the lowering grows it with holes there.
/// Proven at or inside are a store inside the length the Array is made with (<see cref="Bounds"/>), one at <c>a.length</c>, one at an
/// integer index whose range lies inside the shortest literal it is made as, the only store into the Array at the counter of a loop
/// from 0 that its body runs before anything may leave the pass, and stores at <c>p++</c> of a counter from 0 that steps nowhere
/// else, as every store into the Array is. An Array
/// <c>new Array(n)</c> makes, whose own holes read as the zeros of its elements, keeps the write that traps past its length.
/// </summary>
internal sealed partial class TypeInference {

  /// <summary>The stores that may leave holes, which the lowering grows the list with up to the index.</summary>
  private readonly HashSet<AssignmentExpression> _holes = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether a store into an element of a list may leave holes before the element it writes (#2732).</summary>
  public bool Holes(AssignmentExpression store) => this._holes.Contains(store);

  /// <summary>Lets a store into the Array a variable holds leave holes where it may; says whether the type of the variable changed.</summary>
  private bool Holes(FunctionModel model, Variable array, AssignmentExpression store) {
    if (array.IsParameter || store.Left is not MemberExpression { Object: Identifier holder } || model.Bindings.GetValueOrDefault(holder) != array)
      return false;

    var flows = this._models.Values.SelectMany(each => each.Flows).Where(flow => flow.Target == array).ToList();
    var made = flows.Where(flow => flow.Kind == FlowKind.Assign).Select(flow => flow.Node).ToList();
    var stores = flows.Where(flow => flow.Kind == FlowKind.Store).Select(flow => (AssignmentExpression)flow.Node).ToList();
    // A store at a[a.length] is a growth as well, and appends.
    var grown = flows.Exists(flow => flow.Kind == FlowKind.Grow && flow.Node is not AssignmentExpression { Left: MemberExpression { Computed: true } });
    return this.Leaves(model, array, store, made, stores, grown, measured => measured is Identifier name && model.Bindings.GetValueOrDefault(name) == array);
  }

  /// <summary>Lets a store into the Array a field holds leave holes where it may; says whether the type of the field changed.</summary>
  private bool Holes(FunctionModel model, ClassField field, AssignmentExpression store, MemberExpression held) {
    var flows = this._models.Values.SelectMany(each => each.Flows).Where(flow => flow.Kind is FlowKind.FieldElement or FlowKind.FieldGrow
      && flow.Source is MemberExpression member && Binder.KeyOf(member) == field.Key && ReferenceEquals(this.Of(member.Object).Class?.Field(field.Key), field)).ToList();
    var stores = flows.Where(flow => flow.Kind == FlowKind.FieldElement).Select(flow => (AssignmentExpression)flow.Node).ToList();
    return this.Leaves(model, field.Variable, store, [.. this.Made(field)], stores, flows.Exists(flow => flow.Kind == FlowKind.FieldGrow),
      measured => measured is MemberExpression { Computed: false } read && Binder.KeyOf(read) == field.Key && (read.Object, held.Object) switch {
        (ThisExpression, ThisExpression) => true,
        (Identifier reader, Identifier holder) => model.Bindings.GetValueOrDefault(reader) is Variable variable && model.Bindings.GetValueOrDefault(holder) == variable,
        _ => false
      });
  }

  /// <summary>Joins <c>undefined</c> into the elements of a list a store may leave holes in, and records the store; says whether the type changed.</summary>
  private bool Leaves(FunctionModel model, Variable array, AssignmentExpression store, List<Node> made, List<AssignmentExpression> stores, bool grown, Func<Expression, bool> isArray) {
    if (array.Type is not { Kind: JsKind.Array, IsPlain: true, IsGrowable: true, Element: { } element }
        || !MayLeaveHoles(model, store, made, stores, grown, isArray, expression => this.Of(expression)))
      return false;

    this._holes.Add(store);
    return !element.IsHole && this.Reach(array, JsType.ListOf(JsType.Holed(element)), store);
  }

  /// <summary>Whether a store of a number into an Array built by index alone is not proven at or inside its length.</summary>
  /// <param name="model">The function of the store.</param>
  /// <param name="store">The store.</param>
  /// <param name="made">Every value the Array is made as.</param>
  /// <param name="stores">Every store into the Array, in every function of the file.</param>
  /// <param name="grown">Whether anything but a store changes the length of the Array.</param>
  /// <param name="isArray">Whether an expression reads the Array.</param>
  /// <param name="of">The type of an expression.</param>
  private static bool MayLeaveHoles(FunctionModel model, AssignmentExpression store, List<Node> made, List<AssignmentExpression> stores, bool grown, Func<Expression, bool> isArray, Func<Expression, JsType> of) {
    if (grown || made.Count == 0 || store.Operator != Operator.Assignment || of(store.Right) is not { Kind: JsKind.Number, IsAbsent: false } || store.Left is not MemberExpression { Computed: true, Property: var index })
      return false;

    if (!made.TrueForAll(node => (node is ArrayExpression { Elements: var elements } && elements.All(element => element is not (null or SpreadElement)))
        || node is NewExpression { Callee: Identifier { Name: "Array" }, Arguments: [] or [NumericLiteral { Value: 0 }] }))
      return false;

    if ((index is MemberExpression { Computed: false, Object: var measured, Property: Identifier { Name: "length" } } && isArray(measured)) || Bounds.Inside(model, made, store, isArray))
      return false;

    // An integer index whose range lies inside the shortest literal the Array is made as, which nothing shortens: P[i] of a table of
    // the positions of a literal of four elements. An index no value has reached yet decides nothing until one does.
    var shortest = made.Min(node => node is ArrayExpression { Elements.Count: var count } ? count : 0);
    var range = of(index);
    if (range.Kind == JsKind.Unknown || (range is { IsInteger: true, IsUnbounded: false } && range.Low >= 0 && range.High < shortest))
      return false;

    // A counter from 0 that steps by one past every store never runs ahead of the length, whatever the literal starts it at.
    return !(Counted(model, store, index, stores) || Appended(model, index, stores));
  }

  /// <summary>Whether the store, the only one into the Array, is at the counter of a loop from 0 whose body runs it before anything may leave the pass.</summary>
  private static bool Counted(FunctionModel model, AssignmentExpression store, Expression index, List<AssignmentExpression> stores) {
    if (stores.Count != 1 || index is not Identifier counted || model.Bindings.GetValueOrDefault(counted) is not Variable counter)
      return false;

    foreach (var (update, loop) in model.Counters) {
      if (update.Argument is not Identifier stepped || model.Bindings.GetValueOrDefault(stepped) != counter || update.Operator != Operator.Increment
          || loop is not { Up: true, Start: NumericLiteral { Value: 0 } } || Loop(model, update) is not { } statement || Writes(model, statement.Body, counter))
        continue;

      IEnumerable<Statement> body = statement.Body is BlockStatement block ? block.Body : [statement.Body];
      foreach (var part in body) {
        if (part is ExpressionStatement { Expression: var expression } && expression == store)
          return true;

        if (Nodes(part).Any(node => node == store || node is ContinueStatement or BreakStatement or ReturnStatement or ThrowStatement))
          break;
      }
    }

    return false;
  }

  /// <summary>Whether every store into the Array is at <c>p++</c> of one counter from 0 that nothing else writes.</summary>
  private static bool Appended(FunctionModel model, Expression index, List<AssignmentExpression> stores) {
    if (index is not UpdateExpression { Operator: Operator.Increment, Prefix: false, Argument: Identifier counted } || model.Bindings.GetValueOrDefault(counted) is not Variable counter)
      return false;

    var steps = new HashSet<Node>(ReferenceEqualityComparer.Instance);
    foreach (var each in stores) {
      if (each.Left is not MemberExpression { Property: UpdateExpression { Operator: Operator.Increment, Prefix: false, Argument: Identifier other } step }
          || model.Bindings.GetValueOrDefault(other) != counter)
        return false;

      steps.Add(step);
    }

    var writes = model.Flows.Where(flow => flow.Target == counter).ToList();
    return writes.Count(flow => flow.Kind == FlowKind.Assign) == 1 && writes.TrueForAll(flow => flow.Kind switch {
      FlowKind.Assign => flow.Node is NumericLiteral { Value: 0 },
      FlowKind.Step => steps.Contains(flow.Node),
      _ => false
    });
  }

  /// <summary>The <c>for</c> loop of a function whose update is the one given.</summary>
  private static ForStatement? Loop(FunctionModel model, UpdateExpression update)
    => Nodes(model.Candidate.Function.Body).OfType<ForStatement>().FirstOrDefault(loop => loop.Update == update);

  /// <summary>Whether a statement assigns or steps a variable.</summary>
  private static bool Writes(FunctionModel model, Node statement, Variable variable)
    => Nodes(statement).Any(node => (node is AssignmentExpression { Left: Identifier assigned } && model.Bindings.GetValueOrDefault(assigned) == variable)
      || (node is UpdateExpression { Argument: Identifier stepped } && model.Bindings.GetValueOrDefault(stepped) == variable));

  /// <summary>A node and every node inside it.</summary>
  private static IEnumerable<Node> Nodes(Node node) {
    var pending = new Stack<Node>([node]);
    while (pending.Count > 0) {
      var next = pending.Pop();
      yield return next;
      foreach (var child in next.ChildNodes)
        pending.Push(child);
    }
  }

}
