using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The views of typed arrays (#1325): <c>subarray</c>, which shares the memory of its source, and the
/// methods that copy and fill through views - <c>slice</c>, <c>set</c>, <c>fill</c>. ECMA-262 clamps every
/// position of <c>subarray</c>, <c>slice</c> and <c>fill</c> into the source and counts a negative one from
/// its end (§23.2.3.29, §23.2.3.27, §23.2.3.9); that arithmetic is written out with <c>Min</c> and
/// <c>Max</c>, so that the exact slice of the IR never traps where JavaScript does not. <c>set</c> throws a
/// <c>RangeError</c> for a source that does not fit, which is the trap of a copy.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>A call of a method of the views on a typed array or a view; <see langword="null"/> for any other call.</summary>
  private IrExpr? ViewMethod(CallExpression call) {
    if (call.Callee is not MemberExpression { Computed: false, Property: Identifier { Name: "subarray" or "slice" or "set" or "fill" or "reverse" } property } member)
      return null;

    var method = property.Name;
    var receiver = types.Of(member.Object);
    if (receiver.Kind != JsKind.Array)
      return null;

    // reverse() of an Array whose length never changes or of a typed array swaps its elements in place and is the array itself
    // (§23.1.3.26, §23.2.3.25, #2639); a list's never comes here, as the list's own does (#2488), and a view's is no method of the IR.
    if (method == "reverse")
      return receiver.IsView || call.Arguments.Count != 0 ? null : this.ReversedArray(this.Expression(member.Object));

    // An Array whose length never changes is an array of the IR as a typed array is: slice copies, fill stores, without a conversion either way.
    if (receiver.IsPlain && (receiver.IsGrowable || method is "subarray" or "set"))
      throw this.Unsupported(call, $"{method} on a plain Array");

    // fill yields the array it fills, of the type the value makes it, which a call that stands as a statement drops.
    if (method == "fill" && call != this._statement)
      return this.FillValue(call, types.Of(call).Ir);

    // A typed array that may be null is the view of the memory it holds, which traps where it holds none, as a method of null throws a
    // TypeError (#3842, #4792).
    var held = this.Expression(member.Object);
    var source = Spanned(held);
    var element = source.Type.Element!;
    // No view is made of arbitrary-precision integers: slice() copies the whole array (#2383), slice with positions copies the
    // part as a list does (#2453), fill of the whole array stores element by element as fill as a value does (#2428, #2485), and the
    // rest is refused. An Array of strings, objects or arrays, of which no view is made either, is copied the same way (#2636).
    if (element.IsBigInt || !element.IsNumeric) {
      if (method == "fill" && call.Arguments.Count == 1)
        return new IrCall(this.Filled(source.Type), source.Type, [source, this.Value(call.Arguments[0], element)]);

      if (method != "slice" || call.Arguments.Count > 2)
        throw this.Unsupported(call, $"{method} on {receiver.Describe()}");

      // An array of references has no element a new array could start with: it is copied through a list.
      var list = IrType.List(element);
      return call.Arguments.Count == 0 && element.IsBigInt ? this.Copy(source)
        : call.Arguments.Count == 0 ? ListOp(IrCollectionOp.ListCopyToArray, list, ListOp(IrCollectionOp.ListFromArray, list, source))
        : ListOp(IrCollectionOp.ListCopyToArray, list, this.Sliced(call, list, ListOp(IrCollectionOp.ListFromArray, list, source)));
    }

    var arguments = call.Arguments;
    var steps = new List<IrStmt>();
    // A method of null throws before its arguments run, and where it would copy or fill nothing (#4897); the view of an array
    // that is null has no elements in some targets, and no error. The positions of a part are clamped to its length, which is that
    // error where no argument acts before it.
    var measures = arguments.Count > (method == "fill" ? 1 : 0) && method != "set" && !arguments.Any(Acts);
    if (method != "subarray" && !measures)
      source = this.Measured(source, receiver, steps);

    var view = AsView(source);
    switch (method) {
      case "set":
        if (arguments.Count is not (1 or 2))
          throw this.Unsupported(call, $"set with {arguments.Count} arguments");

        // A method of null throws before its arguments run, so a view that may be null is unwrapped in front of them (#4792).
        view = AsView(this.HeldBefore(source, arguments, steps));
        if (held.Type.IsOptional)
          view = this.Once(view, steps);

        // An Array whose elements are of the typed array's element type gives them as they are (ECMA-262 §23.2.3.26.1), a list
        // through a copy of them (#2653).
        var copied = Spanned(this.Expression(arguments[0]));
        if (copied.Type is { IsList: true } listed && listed.Element == element)
          copied = ListOp(IrCollectionOp.ListCopyToArray, listed, copied);
        if (copied.Type.Element != element || !(copied.Type.IsSequence || copied.Type.IsMemory))
          throw this.Unsupported(arguments[0], $"set of {types.Of(arguments[0]).Describe()} into {receiver.Describe()}");

        var offset = arguments.Count == 1 ? null : Word(this.Position(arguments[1]));
        // set of null throws once its arguments have run, where the view of null would copy nothing (#4897).
        if (types.Of(arguments[0]).IsAbsent && copied.Type.IsArray) {
          copied = this.Once(copied, steps);
          offset = offset is null ? null : this.Once(offset, steps);
          copied = this.Measured(copied, types.Of(arguments[0]), steps);
        }

        IrExpr target = offset is null ? view : new IrIntrinsic(IrIntrinsicOp.Slice, view.Type, [view, offset]);
        var written = new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [AsView(copied), target]);
        return Behind(steps, written);
      case "fill":
        if (arguments.Count is < 1 or > 3)
          throw this.Unsupported(call, $"fill with {arguments.Count} arguments");

        // The value is evaluated before the positions, which may read what it writes (#4965).
        if (arguments.Count > 1)
          view = AsView(this.HeldBefore(source, arguments, steps));

        var value = this.FilledWith(arguments[0], receiver, element);
        if (arguments.Count > 1 && !Repeatable(value))
          value = this.Once(value, steps);

        var filled = arguments.Count == 1 ? view : this.Clamped(call, view, arguments[1], arguments.Count == 3 ? arguments[2] : null);
        return Behind(steps, new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [filled, value]));
      default:
        if (arguments.Count > 2)
          throw this.Unsupported(call, $"{method} with {arguments.Count} arguments");

        if (method == "subarray" || arguments.Count == 0) {
          // The whole of an array that is null is measured, which traps.
          var whole = method == "subarray" && receiver.IsAbsent && source.Type.IsArray && Repeatable(source)
            ? new IrIntrinsic(IrIntrinsicOp.ViewOf, view.Type, [source, Zero, new IrArrayLength(source)])
            : view;
          var part = arguments.Count == 0 ? whole : this.Clamped(call, view, arguments[0], arguments.Count == 2 ? arguments[1] : null);
          return method == "subarray" ? part : Behind(steps, new IrIntrinsic(IrIntrinsicOp.ViewToArray, IrType.Array(element), [part]));
        }

        var copy = new IrIntrinsic(IrIntrinsicOp.ViewToArray, IrType.Array(element), [this.Clamped(call, view, arguments[0], arguments.Count == 2 ? arguments[1] : null, steps)]);
        return Behind(steps, copy);
    }
  }

  /// <summary>A value behind the statements that run before it is computed.</summary>
  private static IrExpr Behind(List<IrStmt> steps, IrExpr value) => steps.Count == 0 ? value : new IrBlockValue(new IrBlock(steps), value);

  /// <summary>
  /// An array whose method runs next, evaluated once and measured where it may be null or undefined, which traps on none as
  /// JavaScript throws a TypeError (#4897); any other value as it is.
  /// </summary>
  private IrExpr Measured(IrExpr array, JsType type, List<IrStmt> steps) {
    if (!type.IsAbsent || !array.Type.IsArray)
      return array;

    var held = this.Once(array, steps);
    steps.Add(new IrExprStmt(new IrArrayLength(held)));
    return held;
  }

  /// <summary>
  /// The value <c>fill</c> puts into every element: converted once by a typed array as a store of an element converts it, modulo the
  /// width of its integers or rounded to binary32 (#4965, §23.2.3.9); as it is by an Array, or by a <c>T[]</c> that may be one.
  /// </summary>
  private IrExpr FilledWith(Node value, JsType array, IrType element) {
    if (array.IsPlain || array.IsStated)
      return this.Value(value, element);

    var coercion = element.IsInteger && !element.IsLong ? Coercion.Int32 : Coercion.None;
    return this.Stored(this.Element(value, coercion) ?? this.Evaluate(value, coercion), element, false, value);
  }

  /// <summary>
  /// <c>b ** e</c> of two <c>BigInt</c>s (ECMA-262 §6.1.6.2.3, BigInt::exponentiate): a negative exponent raises a <c>RangeError</c>,
  /// the IR's <see cref="IrExceptionClass.ArithmeticException"/> as the frontend models it, and any other is the exact power, by
  /// squaring and multiplying; <c>0n ** 0n</c> is <c>1n</c>.
  /// </summary>
  private IrBlockValue Power(IrExpr power, IrExpr exponent) {
    var into = new List<IrStmt>();
    IrLocal Declared(IrExpr value) {
      var local = new IrLocal($"$t{this._locals.Count}", IrType.BigInt);
      this._locals.Add(local);
      into.Add(new IrDeclare(local, value));
      return local;
    }

    var squared = Declared(power);
    var left = Declared(exponent);
    var result = Declared(new IrBigConst(1));
    IrExpr Ref(IrLocal local) => new IrLocalRef(local);
    IrExpr Positive() => new IrBinary(IrBinaryOp.Greater, Ref(left), new IrBigConst(0));
    into.Add(new IrIf(new IrBinary(IrBinaryOp.Less, Ref(left), new IrBigConst(0)), new IrBlock([new IrThrow(new IrNew(IrType.Object(IrExceptionClass.ArithmeticException),
      IrExceptionClass.Constructor(IrExceptionClass.ArithmeticException, 1), [new IrStrConst("a negative exponent of a BigInt")]))]), null));
    into.Add(new IrWhile(Positive(), new IrBlock([
      new IrIf(new IrBinary(IrBinaryOp.NotEqual, new IrBinary(IrBinaryOp.And, Ref(left), new IrBigConst(1)), new IrBigConst(0)),
        new IrBlock([new IrAssign(result, new IrBinary(IrBinaryOp.Multiply, Ref(result), Ref(squared)))]), null),
      new IrAssign(left, new IrBinary(IrBinaryOp.ShiftRight, Ref(left), I32(1))),
      new IrIf(Positive(), new IrBlock([new IrAssign(squared, new IrBinary(IrBinaryOp.Multiply, Ref(squared), Ref(squared)))]), null)
    ])));
    return new IrBlockValue(new IrBlock(into), Ref(result));
  }

  private readonly Dictionary<IrType, string> _arrayReverses = [];

  /// <summary>
  /// <c>reverse()</c> of an array (§23.1.3.26, §23.2.3.25, #2639): the elements swapped in place from both ends inwards, by a
  /// function of the module per array type; the array is the value.
  /// </summary>
  private IrCall ReversedArray(IrExpr source) {
    var array = source.Type;
    if (!this._arrayReverses.TryGetValue(array, out var name)) {
      name = this._arrayReverses[array] = $"$reverseArray{this._arrayReverses.Count}";
      var (items, low, high, held) = (new IrLocal("a", array), new IrLocal("i", IrType.I32), new IrLocal("j", IrType.I32), new IrLocal("t", array.Element!));
      this.Callbacks.Add(new IrFunction(name, false, array, [items], [low, high, held], new IrBlock([
        new IrDeclare(low, I32(0)),
        new IrDeclare(high, new IrBinary(IrBinaryOp.Subtract, new IrArrayLength(new IrLocalRef(items)), I32(1))),
        new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(low), new IrLocalRef(high)), new IrBlock([
          new IrDeclare(held, new IrArrayLoad(new IrLocalRef(items), new IrLocalRef(low))),
          new IrStore(new IrLocalRef(items), new IrLocalRef(low), new IrArrayLoad(new IrLocalRef(items), new IrLocalRef(high))),
          new IrStore(new IrLocalRef(items), new IrLocalRef(high), new IrLocalRef(held)),
          new IrAssign(low, new IrBinary(IrBinaryOp.Add, new IrLocalRef(low), I32(1))),
          new IrAssign(high, new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(high), I32(1)))
        ])),
        new IrReturn(new IrLocalRef(items))
      ])));
    }

    return new IrCall(name, array, [source]);
  }

  /// <summary>A new array of the elements of an array, which it copies whole.</summary>
  private IrBlockValue Copy(IrExpr source) => this.Copy(source, source.Type, element => element);

  /// <summary>A new array of a type of the elements of an array, each converted, which it copies whole.</summary>
  private IrBlockValue Copy(IrExpr source, IrType type, System.Func<IrExpr, IrExpr> convert) {
    var into = new List<IrStmt>();
    var from = this.Once(source, into);
    var copy = new IrLocal($"$t{this._locals.Count}", type);
    this._locals.Add(copy);
    into.Add(new IrDeclare(copy, new IrNewArray(type, new IrArrayLength(from))));
    var at = new IrLocal($"$t{this._locals.Count}", IrType.I32);
    this._locals.Add(at);
    into.Add(new IrDeclare(at, I32(0)));
    into.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), new IrArrayLength(from)), new IrBlock([
      new IrStore(new IrLocalRef(copy), new IrLocalRef(at), convert(new IrArrayLoad(from, new IrLocalRef(at)))),
      new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), I32(1)))
    ])));
    return new IrBlockValue(new IrBlock(into), new IrLocalRef(copy));
  }

  /// <summary>A new list of the elements of an array, each converted (#2732): the elements of a list no array holds, optional numbers.</summary>
  private IrBlockValue ListCopy(IrExpr source, IrType list, System.Func<IrExpr, IrExpr> convert) {
    var into = new List<IrStmt>();
    var from = this.Once(source, into);
    var copy = new IrLocal($"$t{this._locals.Count}", list);
    this._locals.Add(copy);
    into.Add(new IrDeclare(copy, ListOp(IrCollectionOp.ListNew, list)));
    var at = new IrLocal($"$t{this._locals.Count}", IrType.I32);
    this._locals.Add(at);
    into.Add(new IrDeclare(at, I32(0)));
    into.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), new IrArrayLength(from)), new IrBlock([
      new IrExprStmt(ListOp(IrCollectionOp.ListAdd, list, new IrLocalRef(copy), convert(new IrArrayLoad(from, new IrLocalRef(at))))),
      new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), I32(1)))
    ])));
    return new IrBlockValue(new IrBlock(into), new IrLocalRef(copy));
  }

  /// <summary>
  /// <c>a.fill(v)</c> as a value, an array of the type of the place it goes to - the type the value
  /// makes it where the place has none: the array, filled whole, which a function of the module yields.
  /// </summary>
  private IrExpr FillValue(CallExpression call, IrType? type) {
    if (call.Arguments.Count != 1 || type is not { IsArray: true })
      throw this.Unsupported(call, "fill of a part of an array as a value");

    var filled = ((MemberExpression)call.Callee).Object;
    var holder = types.Of(filled);
    var steps = new List<IrStmt>();
    var array = this.Measured(this.Value(filled, type), holder, steps);
    return Behind(steps, new IrCall(this.Filled(type), type, [array, this.FilledWith(call.Arguments[0], holder, type.Element!)]));
  }

  /// <summary>
  /// <c>for (const x of v)</c> over a typed array or a view: a loop over its elements by their index. The
  /// index moves on before the body runs, so that a <c>continue</c> goes on with the next element; the
  /// length of a typed array never changes, so it is read again at every step as JavaScript's iterator does.
  /// </summary>
  private IrBlock ElementsOf(ForOfStatement loop, string name, Variable variable) {
    var statements = new List<IrStmt>();
    var sequence = this.Once(this.Array(loop.Right), statements);
    var at = new IrLocal($"$t{this._locals.Count}", IrType.I32);
    this._locals.Add(at);
    statements.Add(new IrDeclare(at, Zero));
    var local = new IrLocal(name, this.Storable(variable.Type, loop.Left));
    variable.Local = local;
    this._locals.Add(local);
    var element = new Typed(Read(new IrArrayLoad(sequence, new IrLocalRef(at))), types.Of(loop));
    this.AccessesElements = true;
    IrStmt[] pass = [
      new IrDeclare(local, this.To(element, local.Type, loop.Right)),
      new IrAssign(at, new IrBinary(IrBinaryOp.Add, new IrLocalRef(at), new IrConst(IrType.I32, 1)))
    ];
    var before = this._assigned;
    var body = this.Body(loop.Body);
    this._assigned = before;
    IrExpr length = sequence.Type.IsView ? new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [sequence]) : new IrArrayLength(sequence);
    statements.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(at), length), new IrBlock([.. pass, .. body.Statements])));
    return new IrBlock(statements);
  }

  /// <summary>
  /// <c>crypto.getRandomValues(bytes)</c> of a Uint8Array or a view of one (#2687): the view filled with as many bytes of the host's
  /// secure source, the array given back as the call gives it. As Web Crypto does, more than 65536 bytes throws a
  /// QuotaExceededError before anything is filled (W3C Web Cryptography API, 10.1.1).
  /// </summary>
  private IrExpr RandomValues(CallExpression call) {
    var given = this.Expression(call.Arguments[0]);
    if (given.Type.Element != IrType.U8 || !(given.Type.IsArray || given.Type.IsView || given.Type.IsMemory))
      throw this.Unsupported(call.Arguments[0], $"crypto.getRandomValues of {types.Of(call.Arguments[0]).Describe()}");

    var steps = new List<IrStmt>();
    var held = this.Once(given, steps);
    var view = this.Once(AsView(held), steps);
    var length = new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [view]);
    this.NoCounterpart("the QuotaExceededError of crypto.getRandomValues");
    var quota = new IrThrow(new IrNew(IrExceptionClass.Reference, IrExceptionClass.Constructor(IrExceptionClass.Exception, 1),
      [new IrStrConst("QuotaExceededError: getRandomValues fills at most 65536 bytes")]));
    steps.Add(new IrIf(new IrBinary(IrBinaryOp.Greater, length, new IrConst(IrType.I32, 65536L)), new IrBlock([quota]), null));
    var filled = new IrIntrinsic(IrIntrinsicOp.ViewCopy, IrType.Void, [new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [new IrHost(IrHostOp.SecureRandomBytes, IrType.Array(IrType.U8), [length])]), view]);
    // A view given is no value a variable holds: the call stands for its effect.
    if (held.Type.IsView)
      return new IrBlockValue(new IrBlock(steps), filled);

    steps.Add(new IrExprStmt(filled));
    return new IrBlockValue(new IrBlock(steps), held);
  }

  /// <summary>An array, a view or a memory as a writable view: the view itself, or a view of the whole array or memory.</summary>
  private static IrExpr AsView(IrExpr sequence)
    => sequence.Type.IsView ? sequence : new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(sequence.Type.Element!), [sequence]);

  /// <summary>
  /// A memory as the span of its elements, through which they are read and written; one that may be null the span of the memory it
  /// holds, which traps where it holds none, as JavaScript throws a TypeError (#2848); anything else as it is.
  /// </summary>
  private static IrExpr Spanned(IrExpr value)
    => value.Type.IsMemory ? AsView(value) : value.Type is { IsOptional: true, Underlying.IsMemory: true } ? AsView(new IrUnwrap(value)) : value;

  /// <summary>
  /// A view as the memory a field keeps (#1325): the view of a typed array, or of a memory, or a part of
  /// such a view, made again as a memory of the same elements. A memory read as a span is that memory. A
  /// view that is not made where it is stored - a parameter - is refused: it could be of the stack.
  /// </summary>
  private IrExpr Memoried(IrExpr view, IrType memory, Node node) {
    // The source of a view of the frontend is an array, a memory or another view.
    if (view is IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice, Arguments: [var source, ..] } part) {
      var origin = source.Type.IsView ? this.Memoried(source, memory, node) : source;
      var rest = part.Arguments.Skip(1).ToList();
      return rest.Count == 0 && origin.Type == memory ? origin : new IrIntrinsic(origin.Type.IsArray ? IrIntrinsicOp.ViewOf : IrIntrinsicOp.Slice, memory, [origin, .. rest]);
    }

    throw this.Unsupported(node, $"{types.Text(node)} kept in a field, which is a view not made of a typed array here");
  }

  /// <summary>
  /// A position as ECMA-262's <c>ToIntegerOrInfinity</c> makes it: a proven 32-bit integer as it is, any
  /// other number without its fraction as a double, a NaN becoming 0 where it is clamped.
  /// </summary>
  private IrExpr Position(Node node) {
    var position = this.Evaluate(node);
    if (position.Type.IsWord && position.Type.Within(IrType.I32))
      return Convert(position.Expr, IrType.I32);

    if (position.Type.Kind != JsKind.Number)
      throw this.Unsupported(node, $"a position of {position.Type.Describe()}");

    return new IrIntrinsic(IrIntrinsicOp.Truncate, IrType.F64, [this.Float(position, node)]);
  }

  /// <summary>A position as an <c>i32</c>: a double outside the range becomes its nearest end, a NaN 0.</summary>
  private static IrExpr Word(IrExpr position)
    => position.Type == IrType.I32 ? position : new IrConvert(IrType.I32, position, IrConversion.Saturate);

  /// <summary>
  /// The part of a view from <c>begin</c> to <c>end</c> with the positions of ECMA-262: a negative one counts
  /// from the end, both are clamped into the view, and an end before the begin leaves nothing. The view and
  /// the positions are read more than once, so each has to be a variable, a constant or arithmetic of them.
  /// </summary>
  private IrIntrinsic Clamped(CallExpression call, IrExpr view, Node begin, Node? end, List<IrStmt>? into = null) {
    var first = this.Position(begin);
    var last = end is null ? null : this.Position(end);
    // A copy of the part reads the array and the positions once, each into a local where it is more than that, in the order
    // JavaScript evaluates them: the array, then the positions (#2480). A view of the part or a fill, which are no value a block
    // computes, still need them repeatable.
    if (into is not null && !(Repeatable(view) && Repeatable(first) && (last is null || Repeatable(last))) && view is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [{ Type.IsArray: true } source] }) {
      view = new IrIntrinsic(IrIntrinsicOp.ViewOf, view.Type, [source is IrConst ? source : this.Once(source, into)]);
      first = this.Once(first, into);
      last = last is null ? null : this.Once(last, into);
    }

    if (!Repeatable(view) || !Repeatable(first) || (last is not null && !Repeatable(last)))
      throw this.Unsupported(call, "a part of a typed array whose array or positions are more than variables, constants and arithmetic of them");

    // A part of a whole array is the view of that part of it, and its length is the array's.
    var array = view is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [{ Type.IsArray: true } whole] } ? whole : null;
    IrExpr length = array is null ? new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [view]) : new IrArrayLength(array);
    var op = array is null ? IrIntrinsicOp.Slice : IrIntrinsicOp.ViewOf;
    var start = Word(Clamp(first, length));
    if (last is null)
      return new IrIntrinsic(op, view.Type, [array ?? view, start]);

    var count = new IrIntrinsic(IrIntrinsicOp.Max, IrType.I32, [new IrBinary(IrBinaryOp.Subtract, Word(Clamp(last, length)), start), Zero]);
    return new IrIntrinsic(op, view.Type, [array ?? view, start, count]);
  }

  private static readonly IrConst Zero = new(IrType.I32, 0);

  /// <summary>
  /// <c>position &lt; 0 ? Max(length + position, 0) : Min(position, length)</c>, in the type of the position: in
  /// doubles a NaN is neither below 0 nor a minimum, and stays a NaN that the conversion to <c>i32</c> makes 0.
  /// </summary>
  private static IrExpr Clamp(IrExpr position, IrExpr length) {
    // A constant has its sign: only its side of the choice is left.
    if (position is IrConst { Type.Kind: IrTypeKind.I32, Value: var constant })
      return constant < 0
        ? new IrIntrinsic(IrIntrinsicOp.Max, IrType.I32, [new IrBinary(IrBinaryOp.Add, length, position), Zero])
        : new IrIntrinsic(IrIntrinsicOp.Min, IrType.I32, [position, length]);

    var type = position.Type;
    IrExpr zero = type == IrType.I32 ? Zero : new IrConst(IrType.F64, 0);
    var measured = type == IrType.I32 ? length : new IrConvert(IrType.F64, length);
    return new IrConditional(
      new IrBinary(IrBinaryOp.Less, position, zero),
      new IrIntrinsic(IrIntrinsicOp.Max, type, [new IrBinary(IrBinaryOp.Add, measured, position), zero]),
      new IrIntrinsic(IrIntrinsicOp.Min, type, [position, measured]));
  }

  /// <summary>
  /// Whether evaluating an expression again gives the same value and has no effect, beyond a trap of its first evaluation: a
  /// variable, a field of one, an element of one, a constant, wrapping arithmetic and comparisons of them, a view of one.
  /// </summary>
  private static bool Repeatable(IrExpr expression) => expression switch {
    IrLocalRef or IrConst or IrConstRef or IrGlobalRef { Type.IsArray: true } => true,
    // A field of an object in a variable, which nothing between the reads writes.
    IrFieldLoad { Target: IrLocalRef } => true,
    // The value of one that may be null, which traps at its first read or never (#3842).
    IrUnwrap { Value: var held } => Repeatable(held),
    // An element of such an array or list at such a position, which nothing between the reads stores (#2829): a read again reads the same one.
    IrArrayLoad { Array: var array, Index: var index } => Repeatable(array) && Repeatable(index),
    IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListCount } element => element.Arguments.All(Repeatable),
    // The guard of an element JavaScript reads as undefined past the end: the length or count, a comparison with it and the choice.
    IrArrayLength { Array: var measured } => Repeatable(measured),
    IrBinary { Op: IrBinaryOp.Equal or IrBinaryOp.NotEqual or IrBinaryOp.Less or IrBinaryOp.LessOrEqual or IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual } compared
      => Repeatable(compared.Left) && Repeatable(compared.Right),
    IrConditional choice => Repeatable(choice.Condition) && Repeatable(choice.WhenTrue) && Repeatable(choice.WhenFalse),
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor } binary => Repeatable(binary.Left) && Repeatable(binary.Right),
    IrBinary { Op: IrBinaryOp.Divide or IrBinaryOp.Remainder, Type.IsFloat: true } quotient => Repeatable(quotient.Left) && Repeatable(quotient.Right),
    // A conversion, which may trap: it traps at the first read, before any repeat, so the order JavaScript evaluates in holds (#2829).
    IrConvert conversion => Repeatable(conversion.Operand),
    IrIntrinsic { Op: IrIntrinsicOp.Truncate, Arguments: [var number] } => Repeatable(number),
    // Math.min and Math.max of such positions, which read nothing but them (#2687).
    IrIntrinsic { Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max } bound => bound.Arguments.All(Repeatable),
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var whole] } => Repeatable(whole),
    _ => false
  };

}
