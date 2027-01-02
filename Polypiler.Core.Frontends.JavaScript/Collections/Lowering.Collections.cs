using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The arrays that change their length, which are lists of the IR (#1328): a literal, <c>new Array()</c>
/// and <c>[...a]</c> make one; <c>a[i]</c>, <c>a.length</c>, <c>push</c> with one or more values,
/// <c>pop</c>, <c>shift</c>, <c>unshift</c>, <c>reverse</c>, <c>splice(i, 1)</c>, <c>splice(i, 0, x)</c>, <c>splice(i[, n])</c>,
/// <c>a.length = 0</c>, <c>a[a.length] = x</c>, <c>indexOf</c> and <c>includes</c> act on it, and <c>for…of</c> walks it live,
/// as JavaScript does.
/// An element read or written outside the list traps, under the caveat of the reads of arrays.
/// </summary>
internal sealed partial class Lowering {

  private static IrCollection ListOp(IrCollectionOp op, IrType list, params IrExpr[] arguments)
    => new(op, IrCollections.Signature(op, list).Result!, arguments);

  /// <summary>The list type of an expression whose array changes its length, or <see langword="null"/>.</summary>
  private IrType? ListOf(Node node) => types.Of(node) is { Kind: JsKind.Array, IsGrowable: true } list ? list.Ir : null;

  /// <summary>
  /// Refuses a change of a list a typed array may be (#2688) that the typed array would not make as the Array does: a change of its
  /// length, or a store of a value its elements would not hold as it is, which the typed array wraps and the Array keeps.
  /// </summary>
  /// <param name="list">The list changed.</param>
  /// <param name="change">The change.</param>
  /// <param name="stored">The type of the value stored, <see langword="null"/> for a change of the length.</param>
  private void Unwrapped(Node list, Node change, JsType? stored) {
    if (types.Of(list).Wrapped is not { } wraps)
      return;

    if (stored is null)
      throw this.Unsupported(change, $"{types.Text(change)} of a list that may be a typed array, whose length is fixed");

    if (wraps.IsInteger && !(stored.IsInteger && stored.Within(wraps)))
      throw this.Unsupported(change, $"a store of {stored.Describe()} into a list that may be a typed array of {wraps}, which would wrap it");
  }

  /// <summary>
  /// What a list gives as a value - an element, its length, the value of <c>pop</c>, <c>indexOf</c> or
  /// <c>includes</c> - or <see langword="null"/> where the expression is about no list. A literal and
  /// <c>new Array()</c> are lists where the place they go to is one (<see cref="Value"/>).
  /// </summary>
  private IrExpr? ListExpression(Node node) {
    if (this.KeyedExpression(node) is { } keyed)
      return keyed;

    switch (node) {
      case MemberExpression { Computed: true } element when this.ListOf(element.Object) is { } list:
        this.AccessesElements = true;
        var items = this.Listed(element.Object, list);
        var index = this.ListIndex(element.Property);
        if (list.Element == IrType.Variant && !this.InRange(element)) {
          // An element of variants outside the list is the undefined JavaScript reads there, which a variant holds (#4185).
          var (inside, read) = this.ListGuard(list, items, index);
          return new IrConditional(inside, read, _undefinedValue);
        }

        return list.Element!.IsObject && !this.InRange(element) ? this.Absent(element, list, items, index) : Read(ListOp(IrCollectionOp.ListGet, list, items, index));
      case MemberExpression { Computed: false, Property: Identifier { Name: "length" } } length when this.ListOf(length.Object) is { } list:
        return ListOp(IrCollectionOp.ListCount, list, this.Listed(length.Object, list));
      case CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: var method } } member } call when this.ListOf(member.Object) is { } list:
        return this.ListCall(call, method, member, list);
      // An array literal is searched where it stands, for a value that is a BigInt or a Number or among elements that are (#4394).
      case CallExpression { Callee: MemberExpression { Computed: false, Object: ArrayExpression, Property: Identifier { Name: ("indexOf" or "includes") and var search } } searching } sought:
        return this.UnionSearch(sought, search, searching);
      default:
        return null;
    }
  }

  /// <summary>
  /// <c>a.length = n</c> of a list (#2738, #2806), as ECMA-262 §10.4.2.4 sets it. A length that is no integer from 0 to 2^32 - 1
  /// throws the RangeError <c>Invalid array length</c>, which a catch catches. A shorter one removes the elements from <c>n</c> on,
  /// and an equal one changes nothing. A longer one leaves holes in JavaScript, which no list of the IR holds: it adds the value a
  /// new array of the IR holds there - zero, false, the empty string, the null reference (caveat js-oob-read) or, in a variant, the
  /// undefined JavaScript reads - and, for elements
  /// that have none, throws the RangeError a store past the end of a list throws (#2732).
  /// </summary>
  private void SetLength(AssignmentExpression assignment, IrType list, Node holder, Node value, List<IrStmt> into) {
    if (types.Of(value) is { Kind: not JsKind.Number } given)
      throw this.Unsupported(value, $"a length that is no number, which is {given.Describe()}");

    var element = list.Element!;
    IrExpr? hole = element switch {
      { IsFloat: true } => new IrConst(element, IrOperators.Bits(element, 0.0)),
      { IsInteger: true } => new IrConst(element, 0),
      { IsBigInt: true } => new IrBigConst(0),
      _ when element == IrType.Bool => new IrConst(IrType.Bool, 0),
      { IsString: true } => new IrStrConst(""),
      { IsNullable: true } => new IrNull(element),
      // A hole of variants is the undefined JavaScript reads there (#4185).
      _ when element == IrType.Variant => _undefinedValue,
      _ => null
    };
    var items = this.Once(this.Expression(holder), into);
    var wanted = this.Once(this.Float(this.Evaluate(value), value), into);
    IrStmt Thrown(string message) => new IrThrow(new IrNew(IrType.Object(IrExceptionClass.ArithmeticException), IrExceptionClass.Constructor(IrExceptionClass.ArithmeticException, 1), [new IrStrConst(message)]));
    // ToUint32(n) is n exactly for a valid length: a fraction, a NaN, a negative length and 2^32 or more are none.
    var valid = new IrBinary(IrBinaryOp.Equal, new IrConvert(IrType.F64, new IrConvert(IrType.U32, wanted, IrConversion.Saturate)), wanted);
    into.Add(new IrIf(new IrUnary(IrUnaryOp.LogicalNot, valid), new IrBlock([Thrown("Invalid array length")]), null));
    var target = this.Once(new IrConvert(IrType.I32, wanted, IrConversion.Saturate), into);
    IrExpr Count() => ListOp(IrCollectionOp.ListCount, list, items);
    into.Add(new IrWhile(new IrBinary(IrBinaryOp.Greater, Count(), target), new IrBlock([new IrExprStmt(ListOp(IrCollectionOp.ListRemoveAt, list, items, new IrBinary(IrBinaryOp.Subtract, Count(), I32(1))))])));
    into.Add(hole is null
      ? new IrIf(new IrBinary(IrBinaryOp.Less, Count(), target), new IrBlock([Thrown("store past the end leaves a hole")]), null)
      : new IrWhile(new IrBinary(IrBinaryOp.Less, Count(), target), new IrBlock([new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, items, hole))])));
  }

  /// <summary>
  /// An element of a list of objects at an index nothing proves inside it (#3372): JavaScript reads <c>undefined</c> outside, which
  /// the import reads as the null reference the type of the elements holds. Where the module tells the two apart at the value
  /// (<see cref="TypeInference.Told"/>), the read stays the element itself, which traps outside as a list of numbers does.
  /// </summary>
  private IrExpr Absent(MemberExpression element, IrType list, IrExpr items, IrExpr index) {
    if (types.Told(element))
      return ListOp(IrCollectionOp.ListGet, list, items, index);

    var (inside, read) = this.ListGuard(list, items, index);
    return new IrConditional(inside, read, new IrNull(list.Element!));
  }

  /// <summary>Whether an element read is at the variable of a loop the length of the list it reads bounds.</summary>
  private bool InRange(MemberExpression member) => member is { Object: Identifier array, Property: Identifier index }
    && this._model.Bindings.GetValueOrDefault(array) is { } arrayBinding && this._model.Bindings.GetValueOrDefault(index) is { } indexBinding
    && this._inRange.Contains((indexBinding, arrayBinding))
    || member is { Object: MemberExpression field, Property: Identifier at } && this.FieldListOf(field) is { } list && this._model.Bindings.GetValueOrDefault(at) is { } atBinding && this._inRange.Contains((atBinding, list));

  /// <summary>An index of a list as an <c>int32</c>; one outside the list traps.</summary>
  private IrExpr ListIndex(Node node) => Convert(this.Index(node), IrType.I32);

  /// <summary>
  /// The list an element, the length or a method is read of: a literal where it stands is the list the inference makes of it, as it is
  /// where a local holds it (#3678), and anything else its value.
  /// </summary>
  private IrExpr Listed(Node holder, IrType list)
    => holder is ArrayExpression literal && !this._substitutes.ContainsKey(holder) ? this.ListLiteral(literal, list) : this.Expression(holder);

  /// <summary>The value of a method of a list: <c>pop</c>, <c>indexOf</c>, <c>includes</c>; a push or a splice yields what nothing uses here.</summary>
  private IrExpr ListCall(CallExpression call, string method, MemberExpression member, IrType list) {
    var element = list.Element!;
    switch (method) {
      case "pop" when call.Arguments.Count == 0:
        // A list of arrays, lists or strings gives null for undefined, which the element's type holds (#2633); one whose elements
        // may be null would give null for both, which a test against null tells apart.
        if (IrCollections.Absent(element) is null && element.IsNullable && types.Of(member.Object).Element is { MayBeNull: false })
          return this.Popped(list, this.Listed(member.Object, list));
        if (IrCollections.Absent(element) is null)
          throw this.Unsupported(call, $"the value of pop of a list of {JsType.Spell(element)}");

        return ListOp(IrCollectionOp.ListRemoveLast, list, this.Listed(member.Object, list));
      case "indexOf" or "includes" when call.Arguments.Count == 1:
        if (element.IsStruct)
          throw this.Unsupported(call, $"{method} of a list of records, which compares them by identity");

        // Elements or a value that are BigInts and Numbers both are compared by their tags (#4394).
        if (this.UnionSearch(call, method, member) is { } searched)
          return searched;

        // The targets compare what a variant is written as - a pair, a boxed value -, which is not the === of the values (#4185).
        if (element == IrType.Variant)
          throw this.Unsupported(call, $"{method} of a list of variants");

        var op = method == "indexOf" ? IrCollectionOp.ListIndexOfStrict : IrCollectionOp.ListIncludesSameValueZero;
        return ListOp(op, list, this.Listed(member.Object, list), this.Value(call.Arguments[0], element));
      case "slice" when call.Arguments.Count <= 2:
        return this.Sliced(call, list, this.Listed(member.Object, list));
      case "reverse" when call.Arguments.Count == 0:
        return this.Reversed(list, this.Listed(member.Object, list));
      case "shift" when call.Arguments.Count == 0:
        return this.Shifted(call, list, this.Listed(member.Object, list));
      case "splice" when call.Arguments.Count is 1 or 2:
        return this.Spliced(call, list, this.Listed(member.Object, list));
      case "concat":
        return this.Concatenated(call)!;
      default:
        throw this.Unsupported(call, method is "push" or "pop" or "splice" ? $"the value of {types.Text(call)}" : $"{types.Text(call.Callee)} of a list");
    }
  }

  /// <summary>
  /// <c>slice</c> of a list, with its positions: ECMA-262 §23.1.3.28 makes both ToIntegerOrInfinity - a NaN 0, a fraction cut off,
  /// saturated - then clamps them into the list, a negative one counted from its end.
  /// </summary>
  private IrCall Sliced(CallExpression call, IrType list, IrExpr source)
    => new(this.ListSlice(list), list, [source, this.SlicePosition(call, 0, 0), this.SlicePosition(call, 1, int.MaxValue, true)]);

  /// <summary>An argument of <c>slice</c> or <c>splice</c> as ToIntegerOrInfinity makes it, saturated into an <c>int32</c>; the value given where it is missing, and the length where an end is undefined.</summary>
  private IrExpr SlicePosition(CallExpression call, int index, int missing, bool end = false) {
    if (index >= call.Arguments.Count)
      return I32(missing);

    var position = end ? this.End(call.Arguments[index]) : this.Evaluate(call.Arguments[index]);
    return position.Type.IsWord && position.Type.Within(IrType.I32) ? Convert(position.Expr, IrType.I32) : new IrConvert(IrType.I32, this.Float(position, call.Arguments[index]), IrConversion.Saturate);
  }

  /// <summary>
  /// A literal with spread elements of a list of what no array holds (ECMA-262 §13.2.4.1, ArrayAccumulation): a new list, to which
  /// each value and each element of a list or array spread is added, left to right; a spread of the list's own elements reads
  /// them before the literal adds any, as it is a new list. A spread of elements of another type is refused; where
  /// <paramref name="renest"/> allows it, one of arrays where lists are the elements, or of lists where arrays are, is spread
  /// as copies of them (#2759).
  /// </summary>
  private IrBlockValue SpreadList(ArrayExpression literal, IrType list, bool renest = false) {
    var element = list.Element!;
    var into = new List<IrStmt>();
    IrLocal Local(IrType type) {
      var local = new IrLocal($"$t{this._locals.Count}", type);
      this._locals.Add(local);
      return local;
    }

    var made = Local(list);
    into.Add(new IrDeclare(made, ListOp(IrCollectionOp.ListNew, list)));
    foreach (var item in literal.Elements) {
      if (item is not SpreadElement spread) {
        into.Add(new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, new IrLocalRef(made), this.Value(item!, element))));
        continue;
      }

      var source = this.Expression(spread.Argument);
      if (renest && Renests(source.Type, list))
        source = this.Renested(source, IrType.List(list.Element!));

      if (!(source.Type.IsList || source.Type.IsArray) || source.Type.Element != element)
        throw this.Unsupported(spread, $"a spread of {types.Of(spread.Argument).Describe()} in a literal of a list of {types.Of(literal).Element!.Describe()}");

      var held = Local(source.Type);
      var at = Local(IrType.I32);
      into.Add(new IrDeclare(held, source));
      into.Add(new IrDeclare(at, I32(0)));
      IrExpr length = source.Type.IsList ? ListOp(IrCollectionOp.ListCount, source.Type, new IrLocalRef(held)) : new IrArrayLength(new IrLocalRef(held));
      IrExpr read = source.Type.IsList ? ListOp(IrCollectionOp.ListGet, source.Type, new IrLocalRef(held), new IrLocalRef(at)) : new IrArrayLoad(new IrLocalRef(held), new IrLocalRef(at));
      into.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), length), new IrBlock([
        new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, new IrLocalRef(made), read)),
        new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), I32(1)))
      ])));
    }

    return new IrBlockValue(new IrBlock(into), new IrLocalRef(made));
  }

  /// <summary>A literal as a new list: its elements and the elements of the arrays it spreads, in order.</summary>
  private IrExpr ListLiteral(ArrayExpression literal, IrType list) {
    var element = list.Element!;
    if (literal.Elements.Count == 0)
      return ListOp(IrCollectionOp.ListNew, list);

    // Objects, arrays, collections and optional numbers, which no array holds, are the elements of a list of their own (#1365, #2732).
    if (element.IsCollection || element.IsObject || element.IsArray || element.IsOptional) {
      if (literal.Elements.Any(item => item is null))
        throw this.Unsupported(literal, "an array literal with a hole");

      if (literal.Elements.Any(item => item is SpreadElement))
        return this.SpreadList(literal, list);

      return new IrCollection(IrCollectionOp.ListOf, list, [.. literal.Elements.Select(item => this.Value(item!, element))]);
    }

    return ListOp(IrCollectionOp.ListFromArray, list, this.ArrayLiteral(literal, element));
  }

  /// <summary>
  /// A literal of a list of objects, arrays or collections that spreads a list or an array (#2808): a new list, onto which each
  /// element is appended in order and each spread source element by element, as ECMA-262 §13.2.4.1 evaluates the literal. The
  /// elements are the very objects and arrays the sources hold, as a spread copies only the outer level.
  /// </summary>
  private IrExpr SpreadList(ArrayExpression literal, IrType list) {
    var into = new List<IrStmt>();
    var made = this.Gathered(literal.Elements, list, into);
    return new IrBlockValue(new IrBlock(into), made);
  }

  /// <summary>
  /// A new list of the given type, which holds the values of the items in order - those of a spread list or array element by
  /// element - evaluated left to right into the given statements (#2808). A spread of rows of another kind or of other numbers than
  /// the list holds is refused: a copy of each row would hide the writes that reach it through the list, which only a parameter
  /// that reads them may take (#2759).
  /// </summary>
  private IrExpr Gathered(IEnumerable<Node?> items, IrType list, List<IrStmt> into) {
    var element = list.Element!;
    var made = new IrLocal($"$t{this._locals.Count}", list);
    this._locals.Add(made);
    into.Add(new IrDeclare(made, ListOp(IrCollectionOp.ListNew, list)));
    foreach (var item in items) {
      if (item is not SpreadElement { Argument: var spread }) {
        into.Add(new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, new IrLocalRef(made), this.Value(item!, element))));
        continue;
      }

      var source = this.Once(this.Expression(spread), into);
      if (!source.Type.IsList && !source.Type.IsArray || types.Of(spread).Element is not { } held)
        throw this.Unsupported(spread, $"a spread of {types.Of(spread).Describe()} into a list");

      if (source.Type.Element != element && source.Type.Element is { Kind: IrTypeKind.Array or IrTypeKind.List } && element.Kind is IrTypeKind.Array or IrTypeKind.List)
        throw this.Unsupported(spread, $"a spread of {types.Of(spread).Describe()} in a literal of a list of {JsType.Spell(element)}, whose rows would be copies");

      var at = new IrLocal($"$t{this._locals.Count}", IrType.I32);
      this._locals.Add(at);
      IrExpr index = new IrLocalRef(at);
      var count = source.Type.IsList ? ListOp(IrCollectionOp.ListCount, source.Type, source) : (IrExpr)new IrArrayLength(source);
      var read = source.Type.IsList ? ListOp(IrCollectionOp.ListGet, source.Type, source, index) : (IrExpr)new IrArrayLoad(source, index);
      into.Add(new IrDeclare(at, I32(0)));
      into.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, index, count), new IrBlock([
        new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, new IrLocalRef(made), this.To(new Typed(read, held), element, spread))),
        new IrAssign(at, new IrBinary(IrBinaryOp.Add, index, I32(1)))
      ])));
    }

    return new IrLocalRef(made);
  }

  /// <summary>
  /// <c>splice(start, count, ...items)</c> of a list as a statement (§23.1.3.31, #2808): the arguments first, the items gathered
  /// into a list of their own - a spread of the list itself sees its elements from before the change - then the start clamped
  /// against the length before the change, the elements from it removed as <c>splice(start, count)</c> removes them, and the
  /// items put in at the start, in order.
  /// </summary>
  private void SpliceItems(CallExpression call, IrType list, MemberExpression member, List<IrStmt> into) {
    var target = this.Once(this.Expression(member.Object), into);
    var start = this.Once(this.SlicePosition(call, 0, 0), into);
    var wanted = this.Once(this.SlicePosition(call, 1, int.MaxValue), into);
    var items = this.Gathered(call.Arguments.Skip(2), list, into);
    var length = ListOp(IrCollectionOp.ListCount, list, target);
    var clamped = new IrConditional(new IrBinary(IrBinaryOp.Less, start, I32(0)),
      new IrConvert(IrType.I32, Str(IrIntrinsicOp.Max, IrType.I64, new IrBinary(IrBinaryOp.Add, new IrConvert(IrType.I64, length, IrConversion.Wrap), new IrConvert(IrType.I64, start, IrConversion.Wrap)), new IrConst(IrType.I64, 0)), IrConversion.Wrap),
      Min(start, length));
    var at = this.Once(clamped, into);
    into.Add(new IrExprStmt(new IrCall(this.SpliceName(list), list, [target, start, wanted])));
    var position = new IrLocal($"$t{this._locals.Count}", IrType.I32);
    this._locals.Add(position);
    IrExpr index = new IrLocalRef(position);
    into.Add(new IrDeclare(position, I32(0)));
    into.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, index, ListOp(IrCollectionOp.ListCount, list, items)), new IrBlock([
      new IrExprStmt(ListOp(IrCollectionOp.ListInsert, list, target, new IrBinary(IrBinaryOp.Add, at, index), ListOp(IrCollectionOp.ListGet, list, items, index))),
      new IrAssign(position, new IrBinary(IrBinaryOp.Add, index, I32(1)))
    ])));
  }

  /// <summary>
  /// Pushes the values of arguments with spread elements onto a list: the receiver first, then every
  /// argument into one array, left to right, whose elements are then appended in order. A spread of the
  /// list itself sees its elements from before the push, as the arguments are complete before it starts.
  /// </summary>
  private void PushAll(Node receiver, IrType list, IReadOnlyList<Node?> items, List<IrStmt> into) {
    var target = this.Once(this.Expression(receiver), into);
    var values = this.Once(this.Spread(items, list.Element!, false), into);
    var at = new IrLocal($"$t{this._locals.Count}", IrType.I32);
    this._locals.Add(at);
    into.Add(new IrDeclare(at, I32(0)));
    into.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), new IrArrayLength(values)), new IrBlock([
      new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, target, new IrArrayLoad(values, new IrLocalRef(at)))),
      new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), I32(1)))
    ])));
  }

  /// <summary>
  /// A statement that changes a list: <c>push</c> of each value, <c>pop</c>, <c>splice(i, 1)</c>,
  /// <c>splice(i, 0, x)</c>, <c>a.length = 0</c>, <c>a[a.length] = x</c> and a write of an element.
  /// <see langword="false"/> for any other statement.
  /// </summary>
  private bool ListEffect(Expression expression, List<IrStmt> into) {
    if (this.KeyedEffect(expression, into))
      return true;

    switch (expression) {
      // a.push.apply(a, b), the push of every element of b before spread arguments existed.
      case CallExpression call when Binder.PushApply(call) is { } apply && this.ListOf(apply.Receiver) is { } pushed:
        this.Unwrapped(apply.Receiver, call, null);
        this.PushAll(apply.Receiver, pushed, [apply.Spread], into);
        return true;
      // A method with a callback stands as a statement as any call does (#1329).
      case CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: var method } } member } call when this.ListOf(member.Object) is { } list
          && !TypeInference.IsCallbackMethod(method):
        // fill stores its value as a store of an element does; every other change of a list is one of its length.
        this.Unwrapped(member.Object, call, method == "fill" && call.Arguments is [var filled, ..] ? types.Of(filled) : null);
        this.ListChange(call, method, member, list, into);
        return true;
      case AssignmentExpression { Left: MemberExpression { Computed: false, Property: Identifier { Name: "length" } } length } assignment when this.ListOf(length.Object) is { } list:
        this.Unwrapped(length.Object, assignment, null);
        if (assignment.Operator != Operator.Assignment)
          throw this.Unsupported(assignment, $"{types.Text(assignment)}, a length other than 0");

        if (assignment.Right is NumericLiteral { Value: 0 }) {
          into.Add(new IrExprStmt(ListOp(IrCollectionOp.ListClear, list, this.Expression(length.Object))));
          return true;
        }

        this.SetLength(assignment, list, length.Object, assignment.Right, into);
        return true;
      case AssignmentExpression { Left: MemberExpression { Computed: true } element } assignment when this.ListOf(element.Object) is { } list:
        this.ListStore(assignment, element, list, into);
        return true;
      case UpdateExpression { Argument: MemberExpression { Computed: true } stepped } step when this.ListOf(stepped.Object) is { } list:
        // a[i]++ reads and writes one element, in double arithmetic as every ++ of JavaScript; of a list a typed array may be the step
        // may leave the range of its elements.
        this.Unwrapped(stepped.Object, step, JsType.F64);
        // An element that is a BigInt or a Number steps by a one of its own kind (#4394).
        if (types.Of(stepped).IsBigOrNumber) {
          this.StepUnion(step, into, false);
          return true;
        }

        // A BigInt steps by 1n, which no helper of the table does yet (#4184).
        if (types.Of(stepped).MayBeBig)
          throw this.Unsupported(step, "a ++ or -- of a variant that may hold a BigInt");

        var target = this.Once(this.Expression(stepped.Object), into);
        var index = this.Once(this.ListIndex(stepped.Property), into);
        var current = this.Float(new Typed(Read(ListOp(IrCollectionOp.ListGet, list, target, index)), types.Of(stepped)), stepped);
        var one = new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 1.0));
        var next = new IrBinary(step.Operator == Operator.Increment ? IrBinaryOp.Add : IrBinaryOp.Subtract, current, one);
        this.AccessesElements = true;
        into.Add(new IrExprStmt(ListOp(IrCollectionOp.ListSet, list, target, index, this.To(new Typed(next, JsType.F64), list.Element!, step))));
        return true;
      default:
        return false;
    }
  }

  private void ListChange(CallExpression call, string method, MemberExpression member, IrType list, List<IrStmt> into) {
    var arguments = call.Arguments;
    // push(...a, x): every value the arguments spread, in order, then each pushed (ECMA-262 §13.3.8.1, ArgumentListEvaluation).
    if (method == "push" && arguments.Any(argument => argument is SpreadElement)) {
      this.PushAll(member.Object, list, [.. arguments], into);
      return;
    }

    // splice(start, count, ...items): the items put in where the removed elements were (#2808).
    if (method == "splice" && arguments.Count >= 3 && arguments.Take(2).All(argument => argument is not SpreadElement)
        && (arguments.Count > 3 || arguments[2] is SpreadElement || arguments[1] is not NumericLiteral { Value: 0 })) {
      this.SpliceItems(call, list, member, into);
      return;
    }

    if (arguments.Any(argument => argument is SpreadElement))
      throw this.Unsupported(call, "a spread argument");

    switch (method) {
      case "push" when arguments.Count > 0:
        var pushed = arguments.Select(argument => this.Value(argument, list.Element!)).ToList();
        var target = this.Once(this.Expression(member.Object), into);
        foreach (var value in pushed)
          into.Add(new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, target, value)));

        break;
      case "pop" when arguments.Count == 0 && IrCollections.Absent(list.Element!) is not null:
        into.Add(new IrExprStmt(ListOp(IrCollectionOp.ListRemoveLast, list, this.Expression(member.Object))));
        break;
      case "pop" when arguments.Count == 0:
        // pop of an empty list does nothing; of a list of strings, which no optional value holds, it is the removal of the last one.
        var popped = this.Once(this.Expression(member.Object), into);
        var count = ListOp(IrCollectionOp.ListCount, list, popped);
        var last = new IrBinary(IrBinaryOp.Subtract, count, I32(1));
        into.Add(new IrIf(new IrBinary(IrBinaryOp.Greater, count, I32(0)), new IrBlock([new IrExprStmt(ListOp(IrCollectionOp.ListRemoveAt, list, popped, last))]), null));
        break;
      case "splice" when arguments is [_, NumericLiteral { Value: 1 }]:
        into.Add(new IrExprStmt(ListOp(IrCollectionOp.ListRemoveAt, list, this.Expression(member.Object), this.ListIndex(arguments[0]))));
        break;
      case "splice" when arguments is [_, NumericLiteral { Value: 0 }, _]:
        var inserted = this.Expression(member.Object);
        var at = this.ListIndex(arguments[0]);
        into.Add(new IrExprStmt(ListOp(IrCollectionOp.ListInsert, list, inserted, at, this.Value(arguments[2], list.Element!))));
        break;
      // reverse and splice that remove change the list as their values do, which the statement drops (#2488).
      case "reverse" when arguments.Count == 0:
        into.Add(new IrExprStmt(this.Reversed(list, this.Expression(member.Object))));
        break;
      case "splice" when arguments.Count is 1 or 2:
        into.Add(new IrExprStmt(this.Spliced(call, list, this.Expression(member.Object))));
        break;
      // unshift(a, b) puts a and b in front, in that order (§23.1.3.37): the receiver, then every value, each once (#2488).
      case "unshift" when arguments.Count > 0:
        var front = this.Once(this.Expression(member.Object), into);
        var values = arguments.Select(argument => this.Once(this.Value(argument, list.Element!), into)).ToList();
        for (var index = 0; index < values.Count; ++index)
          into.Add(new IrExprStmt(ListOp(IrCollectionOp.ListInsert, list, front, I32(index), values[index])));

        break;
      // shift of an empty list does nothing, of any other it removes the first element, of whatever type (#2488).
      case "shift" when arguments.Count == 0:
        var shifted = this.Once(this.Expression(member.Object), into);
        into.Add(new IrIf(new IrBinary(IrBinaryOp.Greater, ListOp(IrCollectionOp.ListCount, list, shifted), I32(0)), new IrBlock([new IrExprStmt(ListOp(IrCollectionOp.ListRemoveAt, list, shifted, I32(0)))]), null));
        break;
      // fill(v) stores v at every index below the length (ECMA-262 §23.1.3.7): the receiver, then the value, each once (#2423).
      case "fill" when arguments.Count == 1:
        var filled = this.Once(this.Expression(member.Object), into);
        var stored = this.Once(this.Value(arguments[0], list.Element!), into);
        var position = new IrLocal($"$t{this._locals.Count}", IrType.I32);
        this._locals.Add(position);
        into.Add(new IrDeclare(position, I32(0)));
        into.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(position), ListOp(IrCollectionOp.ListCount, list, filled)), new IrBlock([
          new IrExprStmt(ListOp(IrCollectionOp.ListSet, list, filled, new IrLocalRef(position), stored)),
          new IrAssign(position, new IrBinary(IrBinaryOp.Add, new IrLocalRef(position), I32(1)))
        ])));
        break;
      default:
        throw this.Unsupported(call, $"{types.Text(call)} on a list");
    }
  }

  /// <summary>
  /// A write of an element of a list: at <c>a.length</c> an append - spelled so, or an index equal to the
  /// length when it runs - anywhere else a write that traps outside the list - JavaScript would leave
  /// holes - read once for a compound assignment.
  /// </summary>
  private void ListStore(AssignmentExpression assignment, MemberExpression element, IrType list, List<IrStmt> into) {
    var target = this.Expression(element.Object);
    var type = list.Element!;
    var compound = Binder.Compound(assignment.Operator);
    if (compound is null && assignment.Operator != Operator.Assignment)
      throw this.Unsupported(assignment, types.Text(assignment));

    // A list a typed array may be stores what both keep alike, at an index inside it: a typed array grows no more than it wraps (#2688).
    var wrapped = types.Of(element.Object).Wrapped is not null;
    this.Unwrapped(element.Object, assignment, types.Of(compound is null ? assignment.Right : assignment));
    if (element.Property is MemberExpression { Computed: false, Object: Identifier measured, Property: Identifier { Name: "length" } } && element.Object is Identifier held
        && measured.Name == held.Name && compound is null) {
      this.Unwrapped(element.Object, assignment, null);
      into.Add(new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, target, this.Value(assignment.Right, type))));
      return;
    }

    var index = this.ListIndex(element.Property);
    this.AccessesElements = true;
    if (compound is { } combining) {
      target = this.Once(target, into);
      index = this.Once(index, into);
      this._substitutes[element] = Read(ListOp(IrCollectionOp.ListGet, list, target, index));
      var combined = this.Binary(combining, element, assignment.Right, Coercion.None, assignment);
      this._substitutes.Remove(element);
      into.Add(new IrExprStmt(ListOp(IrCollectionOp.ListSet, list, target, index, this.To(combined, type, assignment))));
      return;
    }

    // At the length of the list a write appends, as JavaScript grows the Array (#1365); anywhere else it is a write that traps outside.
    target = this.Once(target, into);
    index = this.Once(index, into);
    var stored = this.Once(this.Value(assignment.Right, type), into);
    if (wrapped) {
      into.Add(new IrExprStmt(ListOp(IrCollectionOp.ListSet, list, target, index, stored)));
      return;
    }

    // A store past the length leaves holes before it, which read undefined (#2732).
    if (types.Holes(assignment) && type.IsOptional)
      into.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, ListOp(IrCollectionOp.ListCount, list, target), index),
        new IrBlock([new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, target, None(type, true)))])));

    // A store past the length of a list of objects grows it, and its holes read as the null reference (#3372); so does one of a list of
    // arrays the inference finds may leave holes (#3952), a list filled in order keeps its arrays. An element read of a hole traps, as
    // JavaScript throws reading an element of undefined. Where the module tells undefined from null at an element of the list, the
    // store keeps the trap past the end (caveat js-oob-read).
    if ((type.IsObject || (type.IsArray && types.Holes(assignment))) && !types.ToldHolder(element.Object)) {
      into.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, ListOp(IrCollectionOp.ListCount, list, target), index),
        new IrBlock([new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, target, new IrNull(type)))])));
    }

    IrStmt set = new IrExprStmt(ListOp(IrCollectionOp.ListSet, list, target, index, stored));
    // A store no proof keeps inside an Array made with elements throws past the length, where JavaScript would leave a hole (#2732).
    if (types.PastEnd(assignment))
      set = new IrIf(new IrBinary(IrBinaryOp.Greater, index, ListOp(IrCollectionOp.ListCount, list, target)),
        new IrBlock([new IrThrow(new IrNew(IrType.Object(IrExceptionClass.ArithmeticException), IrExceptionClass.Constructor(IrExceptionClass.ArithmeticException, 1),
          [new IrStrConst(PastEndMessage)]))]),
        new IrBlock([set]));

    into.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, index, ListOp(IrCollectionOp.ListCount, list, target)),
      new IrBlock([new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, target, stored))]),
      new IrBlock([set])));
  }

  /// <summary>The message of the <c>RangeError</c> a checked store throws past the length of its list (#2732).</summary>
  public const string PastEndMessage = "store past the end leaves a hole";

  /// <summary>
  /// <c>for (const x of a)</c> over a list - a live loop, which sees what the body adds - or over an
  /// array, a loop by index over its length. <see langword="null"/> for a loop over anything else.
  /// </summary>
  private IrStmt? ListForOf(ForOfStatement loop) {
    if (types.Of(loop.Right) is not { Kind: JsKind.Array, IsView: false } iterated)
      return null;

    if (loop.Left is not VariableDeclaration { Declarations: [{ Id: Identifier { Name: var name } id }] } || this._model.Bindings.GetValueOrDefault(id) is not Variable variable)
      throw this.Unsupported(loop.Left, "a for...of that does not declare one variable");

    var statements = new List<IrStmt>();
    var collection = this.Once(this.Expression(loop.Right), statements);
    var element = collection.Type.Element!;
    var local = new IrLocal(LocalName(variable), this.Storable(variable.Type, id));
    variable.Local = local;
    this._locals.Add(local);
    var item = local.Type == element ? local : new IrLocal($"$t{this._locals.Count}", element);
    if (item != local)
      this._locals.Add(item);

    var before = this._assigned;
    var body = this.Body(loop.Body).Statements;
    this._assigned = before;
    if (item != local)
      body = [new IrDeclare(local, this.To(new Typed(Read(new IrLocalRef(item)), JsType.Of(element)), local.Type, id)), .. body];

    if (iterated.IsGrowable) {
      statements.Add(new IrForEachCollection(collection, EnumerationMode.Live, item, null, new IrBlock(body)));
      return new IrBlock(statements);
    }

    // An array keeps its length: the loop walks it by index; the position moves on before the body, so that a continue goes on with the next element.
    var at = new IrLocal($"$t{this._locals.Count}", IrType.I32);
    this._locals.Add(at);
    statements.Add(new IrDeclare(at, I32(0)));
    IrStmt[] pass = [
      new IrDeclare(item, new IrArrayLoad(collection, new IrLocalRef(at))),
      new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), I32(1)))
    ];
    this.AccessesElements = true;
    statements.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), new IrArrayLength(collection)), new IrBlock([.. pass, .. body])));
    return new IrBlock(statements);
  }

}
