using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// What JavaScript does at an index outside an array, where the imported code can do the same at the
/// cost of a test (#1367). An element read outside the array is <c>undefined</c>, which <c>ToInt32</c>
/// and <c>ToUint32</c> make 0 and <c>ToNumber</c> a NaN: a read whose value meets one of them directly
/// yields that value outside the array. A write outside a typed array is ignored: such a store is made
/// only inside the array. Nothing is tested where the program proves the index inside the array - an
/// index into a constant table that the inference bounds below its length, or the variable of a
/// <c>for</c> loop that runs from a non-negative constant up to the length of the array it indexes. Everything else keeps the trap, and
/// the caveat <c>js-oob-read</c> announces it.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The loop variables of the loops being lowered, each with the array whose length bounds it.</summary>
  private readonly List<(object Index, object Array)> _inRange = [];

  /// <summary>The element reads lowered with a trap outside the array, which the caveat <c>js-oob-read</c> announces.</summary>
  private readonly HashSet<IrArrayLoad> _trappingReads = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// An element read whose value is taken as a 32-bit integer or as a double, with the value
  /// JavaScript's <c>undefined</c> becomes outside the array; <see langword="null"/> where the node is
  /// no element read of an array.
  /// </summary>
  /// <param name="node">The expression.</param>
  /// <param name="coercion"><see cref="Coercion.Int32"/> or <see cref="Coercion.Uint32"/> for an integer, <see cref="Coercion.None"/> for a double.</param>
  private Typed? Element(Node node, Coercion coercion) {
    if (node is not MemberExpression { Computed: true } member || this._substitutes.ContainsKey(node) || types.Of(member.Object).Kind != JsKind.Array
        || types.Of(node, coercion).Kind != JsKind.Number)
      return null;

    var value = this.Evaluate(node, coercion);
    var load = value.Expr switch {
      IrArrayLoad direct => direct,
      IrConvert { Operand: IrArrayLoad widened, Type.Kind: IrTypeKind.F64 } => widened,
      _ => null
    };
    // A read the program proves inside, or one of another kind, is as it is.
    if (load is null || load.Type.IsLong || load.Type == IrType.Bool || !this._trappingReads.Remove(load))
      return value;

    // undefined is 0 under ToInt32 and ToUint32, and a NaN as a number: the element is a double then.
    var integer = coercion != Coercion.None && load.Type.IsInteger;
    var (inside, element) = this.Guard(load.Array, load.Index);
    IrExpr read = integer || element.Type == IrType.F64 ? element : new IrConvert(IrType.F64, element);
    IrExpr outside = integer ? new IrConst(element.Type, 0) : new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, double.NaN));
    return value with { Expr = new IrConditional(inside, read, outside) };
  }

  /// <summary>
  /// Whether an index names an element of an array, the array and the index each evaluated once and
  /// in that order, and the load of that element from what they evaluated to. An index that is a
  /// double names an element where it is the integer of one: JavaScript reads <c>undefined</c> at a
  /// fraction, at a NaN and at -1 alike.
  /// </summary>
  private (IrExpr Inside, IrArrayLoad Element) Guard(IrExpr array, IrExpr index) {
    IrExpr Length(IrExpr of) => of.Type.IsView ? new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [of]) : new IrArrayLength(of);
    var (inside, again, at) = this.Guarded(array, index, Length);
    return (inside, new IrArrayLoad(again, at));
  }

  /// <summary>
  /// <see cref="Guard"/> of a list (#2803): whether an index names one of its elements, the list and the index each evaluated
  /// once and in that order, and the read of that element.
  /// </summary>
  private (IrExpr Inside, IrExpr Element) ListGuard(IrType list, IrExpr items, IrExpr index) {
    var (inside, again, at) = this.Guarded(items, index, of => ListOp(IrCollectionOp.ListCount, list, of));
    return (inside, ListOp(IrCollectionOp.ListGet, list, again, at));
  }

  /// <summary>The test of <see cref="Guard"/> against the length <paramref name="length"/> measures, the holder to read from and the index to read at.</summary>
  private (IrExpr Inside, IrExpr Holder, IrExpr Index) Guarded(IrExpr holder, IrExpr index, System.Func<IrExpr, IrExpr> length) {
    // A total index is computed again rather than bound to a temporary: the access stays one expression without an effect.
    // An array read without an effect - a field, an element of a list - is read again rather than bound when
    // the index has no effect either: nothing can change it in between, and a read that traps traps the first time.
    var reread = Fixed(holder) || (Steady(holder) && Steady(index is IrConvert { Contract: IrConversion.Trap, Operand: var operand } ? operand : index));
    var (first, again) = reread ? (holder, holder) : this.Bound(holder);
    IrExpr Length(IrExpr of) => new IrConvert(IrType.U32, length(of));
    if (index is IrConvert { Contract: IrConversion.Trap, Operand: { Type.Kind: IrTypeKind.F64 } number }) {
      var (tested, held) = Total(number) ? (number, number) : this.Bound(number);
      IrExpr Whole(IrExpr of) => new IrConvert(IrType.I32, of, IrConversion.Saturate);
      var inside = new IrBinary(IrBinaryOp.LogicalAnd,
        new IrBinary(IrBinaryOp.Greater, Length(first), new IrConvert(IrType.U32, Whole(tested))),
        new IrBinary(IrBinaryOp.Equal, new IrConvert(IrType.F64, Whole(held)), held));
      return (inside, again, Whole(held));
    }

    var (at, atAgain) = Total(index) ? (index, index) : this.Bound(index);
    // The length is compared first: the array is evaluated before the index.
    return (new IrBinary(IrBinaryOp.Greater, Length(first), at.Type == IrType.U32 ? at : new IrConvert(IrType.U32, at)), again, atAgain);
  }

  /// <summary>
  /// The truth of an element read of an Array whose index nothing proves inside it (#2803): false outside, where JavaScript
  /// reads <c>undefined</c>, else the truth of the element - <c>if (grid[row][col])</c> skips the cells a short row lacks.
  /// <see langword="null"/> where the node is no such read.
  /// </summary>
  private IrExpr? ElementTruth(Node node) {
    if (node is not MemberExpression { Computed: true } member || this._substitutes.ContainsKey(node) || types.Of(member.Object).Kind != JsKind.Array
        || types.Of(node).IsAbsent)
      return null;

    var value = this.Evaluate(node);
    var (read, widened) = value.Expr switch {
      IrConvert { Operand: var inner, Type.Kind: IrTypeKind.F64 } when inner is IrArrayLoad or IrCollection { Op: IrCollectionOp.ListGet } => (inner, true),
      _ => (value.Expr, false)
    };
    (IrExpr Inside, IrExpr Element)? guarded = read switch {
      IrArrayLoad load when this._trappingReads.Remove(load) => this.Guard(load.Array, load.Index),
      IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var items, var index] } get when !get.Type.IsOptional => this.ListGuard(items.Type, items, index),
      _ => null
    };
    if (guarded is not { } found)
      return this.Truth(value, node);

    var (inside, element) = found;
    var held = widened ? new IrConvert(IrType.F64, element) : element;
    // An object, a record, an array or a function that is never null counts as true wherever it is; so does a list, a map or a set
    // that nothing absent reaches, which the IR never holds as null.
    if (value.Type.Kind is JsKind.Object or JsKind.Record or JsKind.Array or JsKind.Function or JsKind.Map or JsKind.Set
        && (!held.Type.IsNullable || held.Type.IsCollection && !value.Type.IsAbsent))
      return inside;

    return new IrBinary(IrBinaryOp.LogicalAnd, inside, this.Truth(value with { Expr = held }, node));
  }

  /// <summary>
  /// Whether an expression has no effect and a value for every operand: variables, constants, wrapping
  /// conversions of integers, the integer operators that never trap, and <c>+ - *</c> of doubles.
  /// </summary>
  private static bool Total(IrExpr value) => value switch {
    IrLocalRef or IrConst => true,
    IrConvert { Contract: IrConversion.Wrap, Operand: var operand } => operand.Type.IsInteger && Total(operand),
    IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } binary when binary.Type == IrType.F64 => Total(binary.Left) && Total(binary.Right),
    IrBinary {
      Op: IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor or IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical
      or IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply
    } binary => binary.Type.IsInteger && Total(binary.Left) && Total(binary.Right),
    _ => false
  };

  /// <summary>
  /// Whether an expression has no effect, though it may trap: variables, constants, fields, the elements of
  /// arrays and lists, their lengths, conversions and the operators of the IR over such operands.
  /// </summary>
  private static bool Steady(IrExpr value) => value switch {
    IrLocalRef or IrConst or IrConstRef or IrGlobalRef => true,
    IrFieldLoad load => Steady(load.Target),
    IrArrayLoad load => Steady(load.Array) && Steady(load.Index),
    IrArrayLength length => Steady(length.Array),
    IrCollection { Op: IrCollectionOp.ListGet or IrCollectionOp.ListCount } read => read.Arguments.All(Steady),
    IrConvert conversion => Steady(conversion.Operand),
    IrBinary binary => Steady(binary.Left) && Steady(binary.Right),
    IrUnary unary => Steady(unary.Operand),
    _ => false
  };

  /// <summary>Whether an array expression is the same array wherever it is read: a variable, a constant table or an array of the module no statement replaces.</summary>
  private bool Fixed(IrExpr array) => array is IrLocalRef or IrConstRef || this.IsOneArray(array);

  /// <summary>
  /// Whether the program proves an element access inside the array: an index into a constant table
  /// whose every value the inference bounds below its length - a constant, <c>x &amp; 255</c> into a
  /// table of 256 -, or a loop variable at the array whose length bounds it.
  /// </summary>
  private bool Inside(MemberExpression member, IrArrayLoad load) {
    if (load.Array is IrConstRef { Constant: var table } && types.Of(member.Property) is { IsWord: true } bounded && bounded.Low >= 0 && bounded.High < table.Values.Count)
      return true;

    return member is { Object: Identifier array, Property: Identifier index }
      && this._model.Bindings.GetValueOrDefault(array) is { } arrayBinding && this._model.Bindings.GetValueOrDefault(index) is { } indexBinding
      && this._inRange.Contains((indexBinding, arrayBinding));
  }

  /// <summary>
  /// The loop variable and the array of a <c>for (let i = c; i &lt; a.length; i++)</c> with a
  /// non-negative integer <c>c</c>, where nothing in the function but the update writes <c>i</c> and
  /// nothing writes <c>a</c>, whose length the IR never changes; <see langword="null"/> for any other loop.
  /// </summary>
  private (object Index, object Array)? Bounding(ForStatement loop) {
    if (loop is not {
      Init: VariableDeclaration { Kind: VariableDeclarationKind.Let, Declarations: [{ Id: Identifier declared, Init: NumericLiteral { Value: >= 0 and var start } }] },
      Test: BinaryExpression { Operator: Operator.LessThan, Left: Identifier tested, Right: MemberExpression { Computed: false, Object: Identifier array, Property: Identifier { Name: "length" } } },
      Update: UpdateExpression { Operator: Operator.Increment, Argument: Identifier stepped } update
    } || start != System.Math.Floor(start) || types.Of(array).Kind != JsKind.Array)
      return null;

    var bindings = this._model.Bindings;
    if (bindings.GetValueOrDefault(tested) is not Variable index || index.Declaration != declared || bindings.GetValueOrDefault(stepped) != index
        || bindings.GetValueOrDefault(array) is not { } arrayBinding)
      return null;

    // A function the body calls may replace an array variable of the module by a shorter one (#3938).
    if (arrayBinding is Variable { IsGlobal: true } shared && types.IsReassigned(shared))
      return null;

    // An element store writes neither the array nor its index. A write in a nested function has no
    // binding of this function: there it is told by its name.
    bool Writes(Node target, Identifier name, object binding)
      => target is not MemberExpression
        && Contains(target, node => node is Identifier written && written.Name == name.Name && (bindings.GetValueOrDefault(written) ?? binding) == binding);

    var body = this._model.Candidate.Function.Body;
    var written = Contains(body, node => node != update && node switch {
      AssignmentExpression assignment => Writes(assignment.Left, declared, index) || Writes(assignment.Left, array, arrayBinding),
      UpdateExpression step => Writes(step.Argument, declared, index) || Writes(step.Argument, array, arrayBinding),
      _ => false
    });
    return written ? null : (index, arrayBinding);
  }

  /// <summary>
  /// A store into an element of a typed array the program does not prove inside it, made only inside
  /// the array as JavaScript ignores one outside: the array, the index and the value are evaluated in
  /// that order first.
  /// </summary>
  private void TypedStore(IrExpr array, IrExpr index, IrExpr value, List<IrStmt> into) {
    array = Fixed(array) ? array : this.Once(array, into);
    index = this.Once(index is IrConvert { Contract: IrConversion.Trap, Operand.Type.Kind: IrTypeKind.F64 } number ? number.Operand : index, into);
    // A value that can neither trap nor have an effect is computed where it is stored: whether it is
    // computed before the test or after it is the same, and the store reads as JavaScript wrote it.
    value = Total(value) ? value : this.Once(value, into);
    // The array and the index are variables now, which the guard reads again without a temporary of their own.
    var (inside, store) = this.Guard(array, index.Type == IrType.F64 ? new IrConvert(IrType.I32, index, IrConversion.Trap) : index);
    into.Add(new IrIf(inside, new IrBlock([new IrStore(store.Array, store.Index, value)]), null));
  }

}
