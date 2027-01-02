using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// The arrays that change their length (#1328): a <c>push</c>, <c>pop</c> or <c>splice</c> of the array
/// a variable holds, a write of its <c>length</c> or at <c>a[a.length]</c>, makes it a list, and what is
/// pushed or inserted joins its elements. An array that becomes a list makes every variable it came
/// from a list too - a variable assigned to it, an argument passed for it, a returned variable - so
/// that one array is one list wherever it is held.
/// </summary>
internal sealed partial class TypeInference {

  /// <summary>Makes the array of a flow of <see cref="FlowKind.Grow"/> a list with what it adds; says whether its type changed.</summary>
  private bool Grow(FunctionModel model, Flow flow) {
    // m.set(k, v) and s.add(x) join what they insert into the keys, values and elements (#1328).
    if (flow.Node is CallExpression { Callee: MemberExpression { Property: Identifier { Name: var inserting } } } insertion) {
      var arguments = insertion.Arguments;
      if (flow.Target!.Type is { Kind: JsKind.Map } map && inserting == "set" && arguments.Count == 2)
        return this.Reach(flow.Target, JsType.MapOf(JsType.Join(map.Key!, this.Of(arguments[0])), JsType.Join(map.Element!, this.Of(arguments[1]))), flow.Node);

      if (flow.Target!.Type is { Kind: JsKind.Set } set && inserting == "add" && arguments.Count == 1)
        return this.Reach(flow.Target, JsType.SetOf(JsType.Join(set.Element!, this.Of(arguments[0]))), flow.Node);
    }

    if (flow.Node is CallExpression { Callee: MemberExpression { Property: Identifier { Name: "set" or "add" } } })
      return false;

    // A typed array has no push, pop, shift, unshift or splice: a T[] JSDoc states that grows is an Array (#2805).
    if (flow.Target!.Type is not ({ Kind: JsKind.Array, IsPlain: true } or { Kind: JsKind.Array, IsStated: true, IsView: false }) || flow.Target.Type is not { } held)
      return false;

    IEnumerable<Node> added = flow.Node switch {
      CallExpression apply when Binder.PushApply(apply) is { Spread: var spread } => [spread],
      CallExpression { Callee: MemberExpression { Property: Identifier { Name: "push" or "unshift" } } } push => push.Arguments,
      CallExpression { Callee: MemberExpression { Property: Identifier { Name: "splice" } } } splice => splice.Arguments.Skip(2),
      _ => []
    };
    // A spread argument adds the elements of its array.
    var element = added.Aggregate(held.Element!, (type, argument) => JsType.Join(type, argument is SpreadElement spread
      ? this.Of(spread.Argument) is { Kind: JsKind.Array, Element: { } spreadElement } ? spreadElement : JsType.Unknown
      : this.Of(argument)));
    var changed = this.Reach(flow.Target, JsType.ListOf(element), flow.Node);
    // Either array a spread choice gives holds what the choice does, as a choice assigned does (#2569).
    foreach (var spread in added.OfType<SpreadElement>().Where(spread => spread.Argument is ConditionalExpression or LogicalExpression))
      changed |= this.Alias(model, spread.Argument, this.Of(spread.Argument));
    // An array pushed into a list of lists is a list itself, as one assigned to an element of it is (#2431).
    if (flow.Target.Type.Element is { Kind: JsKind.Array, IsPlain: true } inner)
      foreach (var argument in added)
        changed |= argument is not SpreadElement && this.Alias(model, argument, inner);
    // A parameter that grows takes a list, which its callers' arguments then become (#2372), and one that grows by wider numbers
    // than JSDoc states takes those, which its callers' lists then hold (#2428).
    if (flow.Target is { IsParameter: true, Type.Element: { } holds, Entry: { Kind: JsKind.Array, IsView: false } entry } parameter && (entry.IsPlain || entry.IsStated)
        && (holds.Kind == JsKind.Number && entry.Element is { Kind: JsKind.Number } entered && JsType.Join(entered, holds) is var wider && wider != entered ? JsType.ListOf(wider) : JsType.ListOf(entry.Element!)) is var list
        && (!entry.IsGrowable || list.Element != entry.Element)) {
      parameter.Entry = entry.MayBeNull ? JsType.Join(list, JsType.Null) : list;
      parameter.HoldsWider |= list.Element != entry.Element;
      this._known.Clear();
      changed = true;
    }

    return changed;
  }

  /// <summary>
  /// <c>rows[r].push(x)</c> and the other changes of length of an array an element of a variable or a field holds (#2532): the
  /// arrays the holder holds are lists, of what is added as well. Says whether a type changed.
  /// </summary>
  private bool ElementGrow(FunctionModel model, Flow flow)
    => flow.Source is Identifier name ? this.ElementGrow(model, flow, (Variable)model.Bindings[name])
      : this.FieldsOf((MemberExpression)flow.Source!).Aggregate(false, (changed, field) => changed | this.ElementGrow(model, flow, field.Variable));

  /// <summary>The growth of an array an element of one holder holds, a variable or a field; says whether its type changed.</summary>
  private bool ElementGrow(FunctionModel model, Flow flow, Variable holder) {
    if (holder.Type is not { Kind: JsKind.Array, IsPlain: true, Element: { Kind: JsKind.Array, IsPlain: true } inner } outer)
      return false;

    // A write into a row joins the value into the rows, which are lists unless it is proven inside the row (#2513).
    if (flow.Node is AssignmentExpression store) {
      var written = JsType.Join(inner.Element!, Binder.Compound(store.Operator) is null ? this.Of(store.Right) : this.Combined(store));
      var row = inner.IsGrowable || !this.RowInside(model, holder, store) ? JsType.ListOf(written) : JsType.ArrayOf(written, true);
      return this.Reach(holder, outer.IsGrowable ? JsType.ListOf(row) : JsType.ArrayOf(row, true), store);
    }

    IEnumerable<Node> added = flow.Node switch {
      CallExpression { Callee: MemberExpression { Property: Identifier { Name: "push" or "unshift" } } } push => push.Arguments,
      CallExpression { Callee: MemberExpression { Property: Identifier { Name: "splice" } } } splice => splice.Arguments.Skip(2),
      _ => []
    };
    var element = added.Aggregate(inner.Element!, (type, argument) => JsType.Join(type, argument is SpreadElement spread
      ? this.Of(spread.Argument) is { Kind: JsKind.Array, Element: { } spreadElement } ? spreadElement : JsType.Unknown
      : this.Of(argument)));
    var lists = JsType.ListOf(element);
    return this.Reach(holder, outer.IsGrowable ? JsType.ListOf(lists) : JsType.ArrayOf(lists, true), flow.Node);
  }

  /// <summary>
  /// Whether a write into a row of a variable, <c>rows[r][c] = x</c>, is proven inside the row (#2513), given every row the variable
  /// takes: the elements of the literal it is made as, what is stored into it and pushed onto it, each a literal, a <c>new Array</c>,
  /// a copy, a variable made as one of those, or what a function of the file returns. A holder the function does not make, and a
  /// row of any other making - a method's result, a parameter - is not decided here.
  /// </summary>
  private bool RowInside(FunctionModel model, Variable holder, AssignmentExpression store) {
    if (holder.IsParameter)
      return true;

    bool IsHolder(Expression read) => read is Identifier name && model.Bindings.GetValueOrDefault(name) == holder;
    var rows = new List<Node>();
    foreach (var flow in model.Flows) {
      if (flow.Kind == FlowKind.Assign && flow.Target == holder)
        rows.AddRange(flow.Node is ArrayExpression literal ? literal.Elements.OfType<Node>() : []);
      else if (flow.Kind == FlowKind.Store && flow.Target == holder && flow.Node is AssignmentExpression { Left: MemberExpression { Object: var into }, Right: var stored } && IsHolder(into))
        rows.Add(stored);
      else if (flow.Kind == FlowKind.Grow && flow.Target == holder && flow.Node is CallExpression { Callee: MemberExpression { Property: Identifier { Name: "push" or "unshift" } } } push)
        rows.AddRange(push.Arguments);
    }

    // A row a variable holds is what the variable is made as, one a function of the file returns what it returns.
    static IEnumerable<Node> Made(FunctionModel within, Node given)
      => given is Identifier name && within.Bindings.GetValueOrDefault(name) is Variable { IsParameter: false } named
        ? within.Flows.Where(flow => flow.Kind == FlowKind.Assign && flow.Target == named).Select(flow => flow.Node) : [given];
    var made = rows.SelectMany(given => given is CallExpression call && this.Names.Callee(call.Callee) is { } callee && this.ModelOf(callee) is var called
      ? called.Flows.Where(flow => flow.Kind == FlowKind.Return).Select(Returned).OfType<Node>().SelectMany(returned => Made(called, returned))
      : Made(model, given)).ToList();
    var row = ((MemberExpression)((MemberExpression)store.Left).Object).Property;
    return Bounds.Inside(model, made, store, measured => measured is MemberExpression { Computed: true, Object: var outer, Property: var at } && IsHolder(outer)
      && (at, row) switch {
        (Identifier reader, Identifier writer) => model.Bindings.GetValueOrDefault(reader) is Variable variable && model.Bindings.GetValueOrDefault(writer) == variable,
        (NumericLiteral reader, NumericLiteral writer) => reader.Value == writer.Value,
        _ => false
      });
  }

  /// <summary>
  /// An Array with the null and the undefined the elements of another may be, at any depth of Arrays of Arrays (#4964): where both are
  /// one array, a helper that stores null into its parameter stores it into the array of its caller. Only strings, objects and arrays
  /// take them, whose type in the IR holds them already; <see langword="null"/> where the elements are such values already or none.
  /// </summary>
  private static JsType? WithAbsences(JsType array, JsType other) {
    if (array is not { Kind: JsKind.Array, IsPlain: true, IsView: false, Element: { Kind: JsKind.String or JsKind.Object or JsKind.Array } held }
        || other is not { Kind: JsKind.Array, IsPlain: true, IsView: false, Element: { } reached } || held.Kind != reached.Kind)
      return null;

    var element = WithAbsences(held, reached) ?? held;
    if (reached.MayBeNull)
      element = JsType.Join(element, JsType.Null);
    if (reached.MayBeUndefined && !reached.IsHole)
      element = JsType.Join(element, JsType.UndefinedValue);
    return element == held ? null : array.Holding(element);
  }

  /// <summary>
  /// Makes the variable a value is read from, or the result of the function of the file it is the
  /// result of, a list where the place it goes to is one: the array is the one that changes its length
  /// there. Says whether a type changed.
  /// </summary>
  private bool Alias(FunctionModel model, Node source, JsType place) {
    // Either array a choice gives is the array it reaches, as each of a || b and a ?? b is (#2569).
    if (source is ConditionalExpression choice)
      return this.Alias(model, choice.Consequent, place) | this.Alias(model, choice.Alternate, place);
    if (source is LogicalExpression { Operator: Operator.LogicalOr or Operator.NullishCoalescing } either)
      return this.Alias(model, either.Left, place) | this.Alias(model, either.Right, place);

    // The arrays an Array literal holds are its elements themselves: where it is one of lists, each element is that list (#2431).
    if (source is ArrayExpression literal && place is { Kind: JsKind.Array, IsPlain: true, Element: { Kind: JsKind.Array } inner })
      return literal.Elements.OfType<Expression>().Aggregate(false, (changed, element) => changed | this.Alias(model, element, inner));

    // An Array or a list is the one array wherever it goes: one of narrower numbers that reaches a place of wider ones holds those,
    // the numbers JSDoc states for it a hint the values overrule, as JavaScript stores any Number in an Array (ADR 0300, #2428).
    // So does one of 64-bit BigInts that reaches a place of any BigInts (#2527).
    if (place is { Kind: JsKind.Array, IsPlain: true, Element: { Kind: JsKind.Number or JsKind.BigInt } wider } && this.Of(source) is { Kind: JsKind.Array, IsPlain: true, Element: { Kind: JsKind.Number or JsKind.BigInt } narrower } given
        && narrower.Kind == wider.Kind && given.IsGrowable == place.IsGrowable && narrower != wider && JsType.Join(narrower, wider) == wider)
      return this.Widen(model, source, place.IsGrowable ? JsType.ListOf(wider) : JsType.ArrayOf(wider, true));

    // So does one of BigInts or of Numbers that reaches a place of both, as an Array of BigInts a helper clears with the Number 0 (#3015).
    if (place is { Kind: JsKind.Array, IsPlain: true, Element: { IsBigOrNumber: true } both } && this.Of(source) is { Kind: JsKind.Array, IsPlain: true, IsView: false, Element: { Kind: JsKind.Number or JsKind.BigInt or JsKind.Conflict } kept } passed
        && passed.IsGrowable == place.IsGrowable && kept != both && JsType.Join(kept, both) == both)
      return this.Widen(model, source, place.IsGrowable ? JsType.ListOf(both) : JsType.ArrayOf(both, true));

    // So does one of any kind that reaches a place of variants, as an Array of strings a helper clears with the Number 0 (#4159).
    if (place is { Kind: JsKind.Array, IsPlain: true, IsView: false, Element: { IsDynamic: true } variant } && this.Of(source) is { Kind: JsKind.Array, IsPlain: true, IsView: false, Wrapped: null, Element: { } single } singles
        && single != variant && (single.Kind == JsKind.Unknown || single.IsHeld) && JsType.Join(single, variant) == variant)
      return this.Widen(model, source, place.IsGrowable || singles.IsGrowable ? JsType.ListOf(variant) : JsType.ArrayOf(variant, true));

    // So does one whose elements a place holds null or undefined of, which its tests for them see wherever they stand (#4964).
    if (WithAbsences(this.Of(source), place) is { } absences && this.Widen(model, source, absences))
      return true;

    // So do rows of narrower numbers that reach rows of wider ones, which a write into a row widens (#2513).
    if (place is { Kind: JsKind.Array, IsPlain: true, Element: { Kind: JsKind.Array, IsPlain: true, Element: { Kind: JsKind.Number } widerRow } placeRow }
        && this.Of(source) is { Kind: JsKind.Array, IsPlain: true, Element: { Kind: JsKind.Array, IsPlain: true, Element: { Kind: JsKind.Number } narrowerRow } givenRow } givenRows
        && givenRows.IsGrowable == place.IsGrowable && givenRow.IsGrowable == placeRow.IsGrowable && narrowerRow != widerRow && JsType.Join(narrowerRow, widerRow) == widerRow)
      return this.Widen(model, source, place.IsGrowable ? JsType.ListOf(placeRow) : JsType.ArrayOf(placeRow, true));

    // An Array of arrays that reaches a place of lists holds those lists: the place it is read from holds lists as well (#2511).
    if (place is { Kind: JsKind.Array, IsPlain: true, Element: { Kind: JsKind.Array, IsPlain: true, IsGrowable: true } }
        && this.Of(source) is { Kind: JsKind.Array, IsPlain: true, IsView: false, Element: { Kind: JsKind.Array, IsPlain: true, IsGrowable: false, IsView: false } nested } holder)
      return this.Widen(model, source, holder.IsGrowable ? JsType.ListOf(nested.Grown) : JsType.ArrayOf(nested.Grown, true));

    // An Array no element has reached yet is the array of the place it is stored into: the elements stored through
    // the place - this.rk[i] = … after this.rk = roundKeys - are its own (#2632). So is one only null has reached, as
    // block/bassomatic.js clears its tables before it fills them through the field (#2654).
    if (source is Identifier unfilled && model.Bindings.GetValueOrDefault(unfilled) is Variable { IsParameter: false, Type: { Kind: JsKind.Array, IsPlain: true, IsView: false } stored } empty
        && (stored.Element!.Kind is JsKind.Unknown or JsKind.Null || empty.IsFilledThrough)
        && place is { Kind: JsKind.Array, IsPlain: true, IsView: false, Element.Kind: not JsKind.Unknown and not JsKind.Conflict }) {
      empty.IsFilledThrough = true;
      return this.Reach(empty, place, source);
    }

    // So is the one a function of the file returns, newCvStack() of a helper that makes the empty stack.
    if (source is CallExpression making && this.Names.Callee(making.Callee) is { } maker && this.ModelOf(maker) is { Result: { Kind: JsKind.Array, IsPlain: true, IsView: false } made } makes
        && (made.Element!.Kind == JsKind.Unknown || makes.IsFilledThrough)
        && place is { Kind: JsKind.Array, IsPlain: true, IsView: false, Element.Kind: not JsKind.Unknown and not JsKind.Conflict }) {
      makes.IsFilledThrough = true;
      return this.Widened(makes, place);
    }

    if (!place.IsGrowable)
      return false;

    // The array a for…of yields, and an element read of an Array of arrays, is the list it reaches: the Array holds lists (#2511).
    var outer = source switch {
      ForOfStatement { Right: var iterated } => iterated,
      MemberExpression { Computed: true, Object: var indexed } => indexed,
      _ => null
    };
    if (outer is not null && this.Of(outer) is { Kind: JsKind.Array, IsPlain: true, IsView: false, Element: { Kind: JsKind.Array, IsPlain: true, IsGrowable: false, IsView: false } each } arrays)
      return this.Widen(model, outer, arrays.IsGrowable ? JsType.ListOf(each.Grown) : JsType.ArrayOf(each.Grown, true));

    // The new array of map, filter or flatMap is the list it is assigned to (#1329).
    if (this.GrowCall(source))
      return true;

    // The array a function of the file returns is the one its return statements return.
    if (source is CallExpression call && this.Names.Callee(call.Callee) is { } callee && this.ModelOf(callee) is { Result: { Kind: JsKind.Array, IsPlain: true, IsGrowable: false } result } returning) {
      returning.Result = result.Grown;
      this._known.Clear();
      return true;
    }

    // The array a method of a class returns, and the array a field holds, are the list as well (#2372).
    if (source is CallExpression { Callee: MemberExpression { Computed: false } invoked } && this.Of(invoked.Object).Class is { } type && Binder.KeyOf(invoked) is { } name
        && this.MethodOf(type, name) is { } method && this.ModelOf(method) is { Result: { Kind: JsKind.Array, IsPlain: true, IsGrowable: false } yielded } called) {
      called.Result = yielded.Grown;
      this._known.Clear();
      return true;
    }

    // The array a static getter returns is the list as well (#2494).
    if (source is MemberExpression { Computed: false } got && this.Names.StaticGetter(got) is { } getter
        && this.ModelOf(getter) is { Result: { Kind: JsKind.Array, IsPlain: true, IsGrowable: false } gotten } reading) {
      reading.Result = gotten.Grown;
      this._known.Clear();
      return true;
    }

    if (source is MemberExpression { Computed: false } read && this.FieldsOf(read).Where(field => field.Variable.Type is { Kind: JsKind.Array, IsPlain: true, IsGrowable: false }).ToList() is { Count: > 0 } fields)
      return fields.Aggregate(false, (changed, field) => changed | this.Reach(field.Variable, field.Variable.Type.Grown, source));

    // A parameter takes the list from its callers, whose arguments are the list in turn; one JSDoc states as T[] that
    // nothing decided is that list (#2372).
    if (source is Identifier parameterName && model.Bindings.GetValueOrDefault(parameterName) is Variable { IsParameter: true, Type: { Kind: JsKind.Array, IsGrowable: false, IsView: false } stated } parameter
        && (stated.IsPlain || stated.IsStated) && parameter.Entry is { Kind: JsKind.Array, IsGrowable: false, IsView: false } entry && (entry.IsPlain || entry.IsStated)) {
      // The null or undefined a call may pass stays one the list may be (#2521).
      parameter.Entry = entry.Grown;
      parameter.Type = stated.Grown;
      this._known.Clear();
      return true;
    }

    if (source is not Identifier named || model.Bindings.GetValueOrDefault(named) is not Variable { Type: { Kind: JsKind.Array, IsPlain: true, IsGrowable: false } array } variable)
      return false;

    return this.Reach(variable, array.Grown, source);
  }

  /// <summary>
  /// Makes the place an array is read from - a variable, a field, the result of a function or a method of the file - the
  /// given array of wider numbers (#2428). Says whether a type changed.
  /// </summary>
  private bool Widen(FunctionModel model, Node source, JsType list) {
    switch (source) {
      case Identifier named when model.Bindings.GetValueOrDefault(named) is Variable variable:
        if (variable.IsParameter && JsType.Join(variable.Entry, list) is var entry && entry != variable.Entry) {
          variable.Entry = entry;
          this._known.Clear();
          return this.Reach(variable, list, source) | true;
        }

        return this.Reach(variable, list, source);
      // The array a static getter returns widens what it returns, as a function's does (#2494).
      case MemberExpression { Computed: false } got when this.Names.StaticGetter(got) is { } getter:
        return this.Widened(this.ModelOf(getter), list);
      case MemberExpression { Computed: false } read when this.FieldsOf(read) is { Count: > 0 } fields:
        return fields.Aggregate(false, (changed, field) => changed | this.Reach(field.Variable, list, source));
      // An element of an Array of arrays widens the elements of the Array it is read of (#2438).
      case MemberExpression { Computed: true, Object: var outer } when this.Of(outer) is { Kind: JsKind.Array, IsPlain: true, IsView: false, Element.Kind: JsKind.Array } held:
        return this.Widen(model, outer, held.IsGrowable ? JsType.ListOf(list) : JsType.ArrayOf(list, true));
      // The array a for…of yields widens the elements of the Array it iterates (#2511).
      case ForOfStatement { Right: var iterated } when this.Of(iterated) is { Kind: JsKind.Array, IsPlain: true, IsView: false, Element.Kind: JsKind.Array } iterating:
        return this.Widen(model, iterated, iterating.IsGrowable ? JsType.ListOf(list) : JsType.ArrayOf(list, true));
      case CallExpression call when this.Names.Callee(call.Callee) is { } callee:
        return this.Widened(this.ModelOf(callee), list);
      // The array a call of a function value returns - return finalize(…) of a method that hands its last step to a callback, as
      // BlockAbsorber.Finish does - widens what each function the value may be returns (#2809).
      case CallExpression { Callee: Identifier } through when this.Of(through.Callee) is { Kind: JsKind.Function, Callable: { } shape }:
        return shape.Members.Aggregate(false, (changed, member) => changed | this.Widened(this.ModelOf(member), list));
      case CallExpression { Callee: MemberExpression { Computed: false } invoked } when this.Of(invoked.Object).Class is { } type && Binder.KeyOf(invoked) is { } name
          && this.MethodOf(type, name) is { } method:
        return this.Widened(this.ModelOf(method), list);
      default:
        return false;
    }
  }

  private bool Widened(FunctionModel called, JsType list) {
    var result = JsType.Join(called.Result, list);
    if (result == called.Result)
      return false;

    called.Result = result;
    this._known.Clear();
    return true;
  }

  /// <summary>
  /// The type of what a method of an array yields - <c>pop</c> the element or <c>undefined</c>,
  /// <c>indexOf</c> an <c>int32</c>, <c>includes</c> a truth value, <c>push</c> the new length - or
  /// <see langword="null"/> for any other call.
  /// </summary>
  private JsType? ListCall(CallExpression call) {
    if (call.Callee is not MemberExpression { Computed: false, Property: Identifier { Name: var method } } member
        || this.Of(member.Object) is not { Kind: JsKind.Array, IsPlain: true, Element: { } element })
      return null;

    return method switch {
      "pop" => JsType.Join(element.Float == 32 ? JsType.F64 : element, JsType.UndefinedValue),
      "push" or "indexOf" => JsType.I32,
      "includes" => JsType.Boolean,
      // A copy of a list is a new Array of its elements, which may grow as the list does (#1385).
      "slice" when this.Of(member.Object).IsGrowable => JsType.ListOf(element),
      // shift is pop at the other end; reverse yields the list itself, splice a new list of what it removes (#2488).
      "shift" when this.Of(member.Object).IsGrowable => JsType.Join(element.Float == 32 ? JsType.F64 : element, JsType.UndefinedValue),
      // reverse of an Array whose length never changes and of a typed array yields the array itself as well (#2639).
      "reverse" when !this.Of(member.Object).IsView && call.Arguments.Count == 0 => this.Of(member.Object),
      "splice" when this.Of(member.Object).IsGrowable && call.Arguments.Count is 1 or 2 => JsType.ListOf(element),
      _ => null
    };
  }


  /// <summary>The type of the key (index 0) or the value (1) of the entries of the <c>Map</c> a <c>for…of</c> destructures, joined into its variable.</summary>
  private bool Entry(Flow flow) {
    var loop = (ForOfStatement)flow.Node;
    var source = loop.Right is CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "entries" } } entries, Arguments.Count: 0 } ? entries.Object : loop.Right;
    return this.Of(source) is { Kind: JsKind.Map } map && this.Reach(flow.Target!, flow.Index == 0 ? map.Key! : map.Element!, loop);
  }

  /// <summary>What a <c>for…of</c> yields over a <c>Set</c>, <c>keys()</c> or <c>values()</c> of a <c>Map</c> or of a <c>Set</c>, or <see langword="null"/>.</summary>
  private JsType? Iterated(Node right) {
    if (right is CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: "keys" or "values" } method } member, Arguments.Count: 0 }) {
      var source = this.Of(member.Object);
      return source.Kind switch {
        JsKind.Map => method.Name == "keys" ? source.Key : source.Element,
        JsKind.Set => source.Element,
        _ => null
      };
    }

    return this.Of(right) is { Kind: JsKind.Set } set ? set.Element : null;
  }

  /// <summary>
  /// The type of an expression on a <c>Map</c> or a <c>Set</c>: a new one, with the entries or the
  /// elements of an array literal; its <c>size</c>; what <c>get</c>, <c>has</c> and <c>delete</c> yield.
  /// <see langword="null"/> for any other expression.
  /// </summary>
  private JsType? KeyedType(Node node) {
    switch (node) {
      case NewExpression { Callee: Identifier { Name: var name } constructor } creation when name is "Map" or "Set" && !this._scope!.Bindings.ContainsKey(constructor):
        var listed = creation.Arguments is [ArrayExpression literal] ? literal.Elements : [];
        if (name == "Set") {
          var element = creation.Arguments is [Node source] && source is not ArrayExpression && this.Of(source) is { Kind: JsKind.Array, Element: { } from } ? from : JsType.Unknown;
          return JsType.SetOf(listed.Aggregate(element, (type, item) => item is null or SpreadElement ? type : JsType.Join(type, this.Of(item))));
        }

        var (key, value) = (JsType.Unknown, JsType.Unknown);
        foreach (var entry in listed)
          if (entry is ArrayExpression { Elements: [Node first, Node second] } && first is not SpreadElement && second is not SpreadElement)
            (key, value) = (JsType.Join(key, this.Of(first)), JsType.Join(value, this.Of(second)));

        return JsType.MapOf(key, value);
      case MemberExpression { Computed: false, Property: Identifier { Name: "size" } } size when this.Of(size.Object).Kind is JsKind.Map or JsKind.Set:
        return JsType.I32;
      case CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: var method } } member } when this.Of(member.Object) is { Kind: JsKind.Map or JsKind.Set } keyed:
        return method switch {
          "get" when keyed.Kind == JsKind.Map => JsType.Join(keyed.Element!.Float == 32 ? JsType.F64 : keyed.Element, JsType.UndefinedValue),
          "has" or "delete" => JsType.Boolean,
          _ => JsType.Unknown
        };
      default:
        return null;
    }
  }

}
