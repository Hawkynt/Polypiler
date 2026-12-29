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
/// integer index whose range lies inside the shortest literal it is made as, a store at the counter (or the counter plus a steady
/// offset) of a loop counting up by one that its body runs before anything may leave the pass, when the loop starts at 0 or at the
/// length the statement before it reached, a store at the length the statement before it reached - <c>y+1</c> after a store at
/// <c>y</c>, the bound of a fill loop without <c>break</c> - and stores at <c>p++</c> of a counter from 0 that steps nowhere else,
/// as every store into the Array is. An Array
/// <c>new Array(n)</c> makes, whose own holes read as the zeros of its elements, keeps the write that traps past its length.
/// </summary>
internal sealed partial class TypeInference {

  /// <summary>The stores that may leave holes, which the lowering grows the list with up to the index.</summary>
  private readonly HashSet<AssignmentExpression> _holes = new(ReferenceEqualityComparer.Instance);

  /// <summary>The stores no proof keeps inside an Array made with elements, which the lowering checks: past the length they throw.</summary>
  private readonly HashSet<AssignmentExpression> _pastEnd = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether a store into an element of a list may leave holes before the element it writes (#2732).</summary>
  public bool Holes(AssignmentExpression store) => this._holes.Contains(store);

  /// <summary>
  /// Whether a store into an element of a list is not proven inside its length, where the Array is made with elements: the store
  /// appends at the length, sets below it and throws past it, and the elements stay what they are (#2732).
  /// </summary>
  public bool PastEnd(AssignmentExpression store) => this._pastEnd.Contains(store);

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
    // A growth of a field of the name through any object counts: which class an object is of is known only as the inference goes on,
    // and a field of one class may be reached through another, so only no growth of the name at all lets holes be fixed.
    var grown = this._models.Values.SelectMany(each => each.Flows).Any(flow => flow.Kind == FlowKind.FieldGrow
      && flow.Source is MemberExpression member && Binder.KeyOf(member) == field.Key);
    return this.Leaves(model, field.Variable, store, [.. this.Made(field)], stores, grown,
      measured => measured is MemberExpression { Computed: false } read && Binder.KeyOf(read) == field.Key && (read.Object, held.Object) switch {
        (ThisExpression, ThisExpression) => true,
        (Identifier reader, Identifier holder) => model.Bindings.GetValueOrDefault(reader) is Variable variable && model.Bindings.GetValueOrDefault(holder) == variable,
        _ => false
      });
  }

  /// <summary>Joins <c>undefined</c> into the elements of a list a store may leave holes in, and records the store; says whether the type changed.</summary>
  private bool Leaves(FunctionModel model, Variable array, AssignmentExpression store, List<Node> made, List<AssignmentExpression> stores, bool grown, Func<Expression, bool> isArray) {
    if (array.Type is not { Kind: JsKind.Array, IsPlain: true, IsGrowable: true, Element: { } element }
        || !this.MayLeaveHoles(model, store, made, stores, grown, isArray, expression => this.Of(expression)))
      return false;

    // Holes a program can see are those of an Array it builds from nothing by index, as a table filled through a permutation. An
    // Array made with elements keeps them, and so does one a counter fills as it steps, a[n++] = v: a store no proof keeps inside
    // is checked instead, and throws where it would leave a hole.
    if (store.Left is MemberExpression { Property: UpdateExpression }
        || !made.TrueForAll(node => node is ArrayExpression { Elements.Count: 0 } or NewExpression { Arguments: [] or [NumericLiteral { Value: 0 }] })) {
      this._pastEnd.Add(store);
      return false;
    }

    this._holes.Add(store);
    return !element.IsHole && this.Reach(array, JsType.ListOf(JsType.Holed(element)), store);
  }

  /// <summary>Whether a store of a number or of an array (#3952) into an Array built by index alone is not proven at or inside its length.</summary>
  /// <param name="model">The function of the store.</param>
  /// <param name="store">The store.</param>
  /// <param name="made">Every value the Array is made as.</param>
  /// <param name="stores">Every store into the Array, in every function of the file.</param>
  /// <param name="grown">Whether anything but a store changes the length of the Array.</param>
  /// <param name="isArray">Whether an expression reads the Array.</param>
  /// <param name="of">The type of an expression.</param>
  private bool MayLeaveHoles(FunctionModel model, AssignmentExpression store, List<Node> made, List<AssignmentExpression> stores, bool grown, Func<Expression, bool> isArray, Func<Expression, JsType> of) {
    if (grown || made.Count == 0 || store.Operator != Operator.Assignment || of(store.Right) is not { Kind: JsKind.Number or JsKind.Array, IsAbsent: false } || store.Left is not MemberExpression { Computed: true, Property: var index })
      return false;

    if (!made.TrueForAll(node => (node is ArrayExpression { Elements: var elements } && elements.All(element => element is not (null or SpreadElement)))
        || node is NewExpression { Callee: Identifier { Name: "Array" }, Arguments: [] or [NumericLiteral { Value: 0 }] }))
      return false;

    // Nothing is before the first element.
    if (index is NumericLiteral { Value: 0 })
      return false;

    if ((index is MemberExpression { Computed: false, Object: var measured, Property: Identifier { Name: "length" } } && isArray(measured)) || Bounds.Inside(model, made, store, isArray))
      return false;

    // An integer index whose range lies inside the shortest literal the Array is made as, which nothing shortens: P[i] of a table of
    // the positions of a literal of four elements. An index no value has reached yet decides nothing until one does.
    var shortest = made.Min(node => node is ArrayExpression { Elements.Count: var count } ? count : 0);
    var range = of(index);
    if (range.Kind == JsKind.Unknown || (range is { Kind: JsKind.Number, IsAbsent: false, IsUnbounded: false } && (range.IsInteger || range.IsWhole) && range.Low >= 0 && range.High < shortest))
      return false;

    // The remainder of an integer never negative by a number is below the number: (a + 1) % 4 into a literal of four.
    if (index is BinaryExpression { Operator: Operator.Remainder, Left: var dividend, Right: NumericLiteral { Value: var divisor } }
        && of(dividend) is { Kind: JsKind.Number, IsAbsent: false, IsUnbounded: false } part && (part.IsInteger || part.IsWhole) && part.Low >= 0
        && divisor >= 1 && divisor == Math.Floor(divisor) && Int128.Min(part.High, (Int128)divisor - 1) < shortest)
      return false;

    // A counter from 0 that steps by one past every store never runs ahead of the length, whatever the literal starts it at; nor
    // does a store right after statements that fill the Array up to its index.
    return !(this.Filled(model, store, index, isArray) || this.ReadFirst(model, store, index, isArray) || this.Appended(model, index, stores));
  }

  /// <summary>
  /// Whether the element the store writes is read first: in its value, as <c>a[i] = a[i] ^ k</c>, or in a statement before it in its
  /// block with no write of the index between, as a swap reads both. A read past the length traps in the translation, and a store at
  /// the index before leaves the length past it, so the store runs only at a position inside the length.
  /// </summary>
  private bool ReadFirst(FunctionModel model, AssignmentExpression store, Expression index, Func<Expression, bool> isArray) {
    var position = this.Position(index);
    bool Reads(Node node) => Unconditional(node).OfType<MemberExpression>().Any(read => read.Computed && read != store.Left && isArray(read.Object)
      && read.Property is Expression at && this.Position(at) == position);

    if (index is UpdateExpression || !this.Steady(model, store.Right, index))
      return false;

    if (Reads(store.Right))
      return true;

    if (Nodes(model.Candidate.Function.Body).OfType<ExpressionStatement>().FirstOrDefault(statement => statement.Expression == store) is not { } stored)
      return false;

    for (var before = Previous(model, stored); before is not null; before = Previous(model, before)) {
      if (before is VariableDeclaration or ExpressionStatement && Reads(before))
        return true;

      if (!this.Steady(model, before, index))
        return false;
    }

    return false;
  }

  /// <summary>The nodes of a statement or expression that run whenever it does: none inside a function, a branch or a short circuit.</summary>
  private static IEnumerable<Node> Unconditional(Node node) {
    var pending = new Stack<Node>([node]);
    while (pending.Count > 0) {
      var next = pending.Pop();
      yield return next;
      if (next is IFunction or ConditionalExpression or LogicalExpression or IfStatement or SwitchStatement or ForStatement or WhileStatement
          or DoWhileStatement or ForInStatement or ForOfStatement or TryStatement)
        continue;

      foreach (var child in next.ChildNodes)
        pending.Push(child);
    }
  }

  /// <summary>
  /// Whether the store is proven by what runs before it: it is the store of a loop that fills the Array from a position its length
  /// has reached (<see cref="Fill"/>), or the statement before it leaves the Array at least as long as its index.
  /// </summary>
  private bool Filled(FunctionModel model, AssignmentExpression store, Expression index, Func<Expression, bool> isArray) {
    foreach (var loop in Nodes(model.Candidate.Function.Body).OfType<ForStatement>())
      if (this.Fill(model, loop, isArray) is { } fill && fill.Store == store && this.Started(model, loop, fill.Start, isArray))
        return true;

    return Nodes(model.Candidate.Function.Body).OfType<ExpressionStatement>().FirstOrDefault(statement => statement.Expression == store) is { } stored
      && Previous(model, stored) is { } before && this.Reaches(model, before, isArray) == this.Position(index);
  }

  /// <summary>Whether the length of the Array has reached the first position a loop fills when the loop starts.</summary>
  private bool Started(FunctionModel model, ForStatement loop, string start, Func<Expression, bool> isArray)
    => start is "0" or "-0" || (Previous(model, loop) is { } before && this.Reaches(model, before, isArray) == start);

  /// <summary>
  /// The length the Array has at least once a statement has run, as the text of an expression without spaces: <c>y+1</c> after a
  /// store <c>a[y] = v</c>, the bound of a loop that fills it from a position its length has reached; <see langword="null"/> for
  /// any other statement.
  /// </summary>
  private string? Reaches(FunctionModel model, Statement statement, Func<Expression, bool> isArray) {
    if (statement is ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Computed: true, Object: var target, Property: var at } } assignment }
        && isArray(target) && this.Steady(model, assignment.Right, at))
      return Number(at) is { } fixedAt ? Format(fixedAt + 1) : $"{this.Position(at)}+1";

    return statement is ForStatement loop && this.Fill(model, loop, isArray) is { End: { } end } fill
      && !Nodes(loop.Body).Any(node => node is BreakStatement) && this.Started(model, loop, fill.Start, isArray) ? end : null;
  }

  /// <summary>
  /// What a loop that counts up by one fills: its first statement that may not leave the pass stores into the Array at the counter,
  /// or at the counter plus a number or a variable the body does not write. The positions are texts without spaces: the first, and
  /// the one past the last for a loop of <c>i &lt; n</c> the body leaves <c>n</c> alone.
  /// </summary>
  private (string Start, string? End, AssignmentExpression Store)? Fill(FunctionModel model, ForStatement loop, Func<Expression, bool> isArray) {
    // The loop's own start, test and step: a counter a var declares may be written by other loops, but not while this one runs.
    if (loop.Update is not UpdateExpression { Operator: Operator.Increment, Argument: Identifier stepped }
        || model.Bindings.GetValueOrDefault(stepped) is not Variable variable || Writes(model, loop.Body, variable)
        || loop.Test is not BinaryExpression { Operator: Operator.LessThan or Operator.LessThanOrEqual, Left: Identifier tested, Right: var bound } test
        || model.Bindings.GetValueOrDefault(tested) != variable)
      return null;

    Expression? first = loop.Init switch {
      VariableDeclaration { Declarations: [{ Id: Identifier declared, Init: { } value }] } when model.Bindings.GetValueOrDefault(declared) == variable => value,
      AssignmentExpression { Operator: Operator.Assignment, Left: Identifier assigned, Right: var value } when model.Bindings.GetValueOrDefault(assigned) == variable => value,
      _ => null
    };
    if (first is null)
      return null;

    IEnumerable<Statement> body = loop.Body is BlockStatement block ? block.Body : [loop.Body];
    foreach (var part in body) {
      if (part is ExpressionStatement { Expression: AssignmentExpression { Operator: Operator.Assignment, Left: MemberExpression { Computed: true, Object: var target, Property: var at } } store }
          && isArray(target) && Offset(model, at, variable) is var (indexed, offset, minus) && indexed && (offset is null || this.Steady(model, loop.Body, offset))) {
        var start = this.Combine(offset, minus, first);
        var end = test.Operator == Operator.LessThanOrEqual || !this.Steady(model, loop.Body, bound) ? null : this.Combine(offset, minus, bound);
        return (start, end, store);
      }

      if (Nodes(part).Any(node => node is ContinueStatement or BreakStatement or ReturnStatement or ThrowStatement || (node is AssignmentExpression { Left: MemberExpression { Object: var written } } && isArray(written))))
        return null;
    }

    return null;
  }

  /// <summary>Whether an index is the counter, or the counter plus or minus a number or a variable, which it gives.</summary>
  private static (bool Indexed, Expression? Offset, bool Minus) Offset(FunctionModel model, Expression index, Variable counter) {
    bool Counter(Expression expression) => expression is Identifier name && model.Bindings.GetValueOrDefault(name) == counter;
    return index switch {
      _ when Counter(index) => (true, null, false),
      BinaryExpression { Operator: Operator.Addition, Left: var left, Right: var right } when Counter(right) && left is NumericLiteral or Identifier => (true, left, false),
      BinaryExpression { Operator: Operator.Addition, Left: var left, Right: var right } when Counter(left) && right is NumericLiteral or Identifier => (true, right, false),
      BinaryExpression { Operator: Operator.Subtraction, Left: var left, Right: var right } when Counter(left) && right is NumericLiteral or Identifier => (true, right, true),
      _ => (false, null, false)
    };
  }

  /// <summary>The position a counter at a value gives with an offset: a number where both are numbers, else the texts joined.</summary>
  private string Combine(Expression? offset, bool minus, Expression value) {
    if (offset is null)
      return this.Position(value);

    if (Number(offset) is { } shift && Number(value) is { } at)
      return Format(minus ? at - shift : at + shift);

    return minus ? $"{this.Position(value)}-{this.Position(offset)}" : Number(value) == 0 ? this.Position(offset) : $"{this.Position(offset)}+{this.Position(value)}";
  }

  /// <summary>A position as it compares: the number a sum or difference of numbers is, or the text of the expression without spaces.</summary>
  private string Position(Expression expression) => Number(expression) is { } value ? Format(value) : this.Compact(expression);

  /// <summary>The value of a number, or of a sum or difference of numbers; <see langword="null"/> for anything else.</summary>
  private static double? Number(Expression expression) => expression switch {
    NumericLiteral literal => literal.Value,
    BinaryExpression { Operator: Operator.Addition, Left: var left, Right: var right } => Number(left) + Number(right),
    BinaryExpression { Operator: Operator.Subtraction, Left: var left, Right: var right } => Number(left) - Number(right),
    _ => null
  };

  private static string Format(double value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

  /// <summary>Whether a statement writes none of the variables an expression reads.</summary>
  private bool Steady(FunctionModel model, Node statement, Expression expression)
    => Nodes(expression).OfType<Identifier>().All(name => model.Bindings.GetValueOrDefault(name) is not Variable variable || !Writes(model, statement, variable));

  /// <summary>The statement before one in the block that holds it, or <see langword="null"/>.</summary>
  private static Statement? Previous(FunctionModel model, Statement statement) {
    foreach (var block in Nodes(model.Candidate.Function.Body).OfType<BlockStatement>()) {
      var at = block.Body.ToList().IndexOf(statement);
      if (at >= 0)
        return at > 0 ? block.Body[at - 1] : null;
    }

    return null;
  }

  /// <summary>The text of an expression without spaces, which compares two positions as written.</summary>
  private string Compact(Node node) => this.Text(node).Replace(" ", "", StringComparison.Ordinal);

  /// <summary>Whether the store is at <c>p++</c> of a counter from 0 that steps only at such stores into the Array and nothing else writes.</summary>
  private bool Appended(FunctionModel model, Expression index, List<AssignmentExpression> stores) {
    if (index is not UpdateExpression { Operator: Operator.Increment, Prefix: false, Argument: Identifier counted } || model.Bindings.GetValueOrDefault(counted) is not Variable counter)
      return false;

    // Other stores into the Array only lengthen it, so the counter stays at or below the length as long as it steps only here.
    var steps = new HashSet<Node>(ReferenceEqualityComparer.Instance);
    foreach (var each in stores)
      if (each.Left is MemberExpression { Property: UpdateExpression { Operator: Operator.Increment, Prefix: false, Argument: Identifier other } step }
          && this._models.Values.Any(function => function.Bindings.GetValueOrDefault(other) == counter))
        steps.Add(step);

    // A counter a nested function steps is written in both: every function of the file is searched.
    var writes = this._models.Values.SelectMany(each => each.Flows).Where(flow => flow.Target == counter).ToList();
    return writes.Count(flow => flow.Kind == FlowKind.Assign) == 1 && writes.TrueForAll(flow => flow.Kind switch {
      FlowKind.Assign => flow.Node is NumericLiteral { Value: 0 },
      FlowKind.Step => steps.Contains(flow.Node),
      _ => false
    });
  }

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
