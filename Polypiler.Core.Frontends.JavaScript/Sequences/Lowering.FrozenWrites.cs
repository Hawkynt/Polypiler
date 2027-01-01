using System.Collections.Generic;
using System.Linq;
using Acornima;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// A write to an Array <c>Object.freeze</c> may have frozen (#3477). Where the Array is frozen on every path, the write evaluates its
/// operands in order and throws the <c>TypeError</c> node throws, with node's message: a store of an element that exists or of
/// <c>length</c> cannot assign a read-only property, a store past the end or a push cannot add one, a pop or a shift of the last element
/// cannot delete it (ECMA-262 §10.1.9.2, §23.1.3.18, §23.1.3.20, §23.1.3.25, §23.1.3.33). A splice, fill, sort, reverse or copyWithin,
/// whose throw depends on the length and the range, a delete, and a store outside strict code, which JavaScript ignores, are refused by
/// name. Where the Array is only possibly frozen the write is refused by name; an Array no freeze reaches keeps its code.
/// </summary>
internal sealed partial class Lowering {

  private static readonly HashSet<string> _mutating = ["push", "pop", "shift", "unshift", "splice", "fill", "sort", "reverse", "copyWithin"];

  private const string ReadOnlyMessage = "Cannot assign to read only property '";
  private const string ReadOnlyTail = "' of object '[object Array]'";

  private readonly Dictionary<IrType, string> _frozenErrors = [];

  /// <summary>The Array a write writes and what the write is called, or <see langword="null"/> for anything but a write to an Array.</summary>
  private (Node Array, string Write)? FrozenTarget(Node node) {
    switch (node) {
      case AssignmentExpression { Left: MemberExpression { Computed: true } element } when this.IsPlainArray(element.Object):
        return (element.Object, "a store into an element");
      case AssignmentExpression { Left: MemberExpression { Computed: false, Property: Identifier { Name: "length" } } measured } when this.IsPlainArray(measured.Object):
        return (measured.Object, "a store of length");
      case AssignmentExpression { Left: ArrayPattern or ObjectPattern } destructuring when Pattern(destructuring.Left).FirstOrDefault(this.IsPlainArray) is { } held:
        return (held, "a store into an element");
      case UpdateExpression { Argument: MemberExpression { Computed: true } element } when this.IsPlainArray(element.Object):
        return (element.Object, "a step of an element");
      case UnaryExpression { Operator: Operator.Delete, Argument: MemberExpression element } when this.IsPlainArray(element.Object):
        return (element.Object, "delete of an element");
      case CallExpression applied when Binder.PushApply(applied) is { Receiver: var receiver } && this.IsPlainArray(receiver):
        return (receiver, "push");
      case CallExpression { Callee: MemberExpression { Computed: false, Property: Identifier { Name: var method } } called } when _mutating.Contains(method) && this.IsPlainArray(called.Object):
        return (called.Object, method);
      default:
        return null;
    }
  }

  /// <summary>The objects of the members a destructuring assigns to.</summary>
  private static IEnumerable<Node> Pattern(Node target) => target switch {
    MemberExpression member => [member.Object],
    ArrayPattern pattern => pattern.Elements.OfType<Node>().SelectMany(Pattern),
    ObjectPattern pattern => pattern.Properties.SelectMany(property => property switch {
      AssignmentProperty { Value: { } value } => Pattern(value),
      RestElement rest => Pattern(rest.Argument),
      _ => []
    }),
    AssignmentPattern defaulted => Pattern(defaulted.Left),
    RestElement rest => Pattern(rest.Argument),
    _ => []
  };

  /// <summary>
  /// Whether a value may be an Array: a typed array, which no freeze reaches, is told apart by the places, and so is an array an
  /// exported function states, which a caller may pass as either.
  /// </summary>
  private bool IsPlainArray(Node node) => types.Of(node) is { Kind: JsKind.Array, IsView: false };

  /// <summary>
  /// The write as it is where the Array it writes may be frozen: the throw of node's TypeError where it is frozen there, a refusal by name
  /// where it may be, <see langword="null"/> where it is not, which lowers as any other write.
  /// </summary>
  private IrExpr? FrozenWrite(Node node) {
    if (this.FrozenTarget(node) is not var (array, write))
      return null;

    switch (types.FreezingOf(this._model, array, node)) {
      case Freezing.Never:
        return null;
      case Freezing.Possible:
        throw this.Unsupported(node, $"{write} of an Array that may be frozen");
      case Freezing.Boundary:
        this.BoundaryWrite(node, array, write);
        return null;
    }

    var stores = write is "a store into an element" or "a store of length" or "a step of an element" or "delete of an element";
    if (stores && !types.IsStrict(node))
      throw this.Unsupported(node, $"{write} of a frozen Array outside strict code");

    return this.FrozenThrow(node, array) ?? throw this.Unsupported(node, $"{write} of a frozen Array");
  }

  /// <summary>Refuses a chain of assignments, <c>a = b[0] = c</c>, one of whose stores writes an Array that may be frozen.</summary>
  private void FrozenChain(AssignmentExpression chain) {
    for (Expression link = chain; link is AssignmentExpression assignment; link = assignment.Right)
      if (this.FrozenTarget(assignment) is var (array, write))
        switch (types.FreezingOf(this._model, array, assignment)) {
          case Freezing.Boundary:
            this.BoundaryWrite(assignment, array, write);
            break;
          case Freezing.Known or Freezing.Possible:
            throw this.Unsupported(assignment, $"{write} of an Array that may be frozen");
        }
  }

  /// <summary>
  /// A write only an Array outside code passed back may make throw (#3753): made as written, as it is on a target that does not type the
  /// boundary read-only. Such a target reports the warning, which names the Array written; the refusal is kept for a module whose marks
  /// the IR cannot hold, which is refused as before the mark existed.
  /// </summary>
  private void BoundaryWrite(Node node, Node array, string write) {
    var warning = types.Diagnose(node, JavaScriptFrontend.UnenforcedFreezeDescriptor,
      $"{write} of '{types.Text(array)}', into which outside code may pass a frozen Array: the frozen case is not enforced on this target");
    if (types.BoundaryWrites.Contains(warning))
      return;

    types.BoundaryWrites.Add(warning);
    types.BoundaryRefusals.Add(types.Diagnose(node, JavaScriptFrontend.UnsupportedDescriptor, $"'{write} of an Array that may be frozen' is not supported yet"));
  }

  private IrExpr? FrozenThrow(Node node, Node array) {
    var type = types.Of(node).Ir is { } value && value != IrType.Void ? value : IrType.F64;
    var into = new List<IrStmt>();
    void Evaluated(Node operand) => Discarded(this.Expression(operand));
    // The throw leaves no use of the value: of an Array literal only the elements run, and what has no effect is not written.
    void Discarded(IrExpr done) {
      if (done is IrIntrinsic { Op: IrIntrinsicOp.ArrayOf, Arguments: var elements })
        foreach (var element in elements)
          Discarded(element);
      else if (done is not IrGlobalRef && !IrPurity.IsPure(done))
        into.Add(new IrExprStmt(done));
    }

    IrExpr Length() {
      var held = this.Expression(array);
      return held.Type.IsList ? ListOp(IrCollectionOp.ListCount, held.Type, held) : new IrArrayLength(held);
    }

    var lengthMessage = new IrStrConst(ReadOnlyMessage + "length" + ReadOnlyTail);

    IrExpr message;
    switch (node) {
      case AssignmentExpression { Operator: Operator.LogicalAndAssignment or Operator.LogicalOrAssignment or Operator.NullishCoalescingAssignment }:
        return null;
      case AssignmentExpression { Left: MemberExpression { Computed: false } } measured:
        Evaluated(measured.Right);
        message = lengthMessage;
        break;
      case AssignmentExpression { Left: MemberExpression { Computed: true } element } stored:
        if (this.Element(element, into) is not { } at)
          return null;

        Evaluated(stored.Right);
        message = ElementMessage(at, Length());
        break;
      case UpdateExpression { Argument: MemberExpression element }:
        if (this.Element(element, into) is not { } stepped)
          return null;

        message = ElementMessage(stepped, Length());
        break;
      case CallExpression { Callee: MemberExpression { Property: Identifier { Name: "push" or "unshift" } } } grown:
        if (grown.Arguments.Any(argument => argument is SpreadElement))
          return null;

        foreach (var argument in grown.Arguments)
          Evaluated(argument);

        message = grown.Arguments.Count == 0 ? lengthMessage : Added(Length());
        break;
      case CallExpression { Arguments.Count: 0, Callee: MemberExpression { Property: Identifier { Name: "pop" } } }:
        message = new IrConditional(new IrBinary(IrBinaryOp.Equal, Length(), new IrConst(IrType.I32, 0)), lengthMessage,
          Joined(new IrStrConst("Cannot delete property '"), Text(new IrBinary(IrBinaryOp.Subtract, Length(), new IrConst(IrType.I32, 1))), new IrStrConst("' of [object Array]")));
        break;
      case CallExpression { Arguments.Count: 0, Callee: MemberExpression { Property: Identifier { Name: "shift" } } }:
        message = new IrConditional(new IrBinary(IrBinaryOp.Equal, Length(), new IrConst(IrType.I32, 0)), lengthMessage,
          new IrConditional(new IrBinary(IrBinaryOp.Equal, Length(), new IrConst(IrType.I32, 1)), new IrStrConst("Cannot delete property '0' of [object Array]"),
            new IrStrConst(ReadOnlyMessage + "0" + ReadOnlyTail)));
        break;
      default:
        return null;
    }

    return new IrBlockValue(new IrBlock(into), this.FrozenError(type, message));
  }

  /// <summary>The index a store or a step of an element writes, evaluated once, or <see langword="null"/> for one that is no integer.</summary>
  private IrExpr? Element(MemberExpression element, List<IrStmt> into) {
    if (element.Object is not Identifier || types.Of(element.Property) is not { Kind: JsKind.Number, IsAbsent: false } index)
      return null;

    var at = this.Expression(element.Property);
    return this.Once(index.IsWord || at.Type.IsInteger ? at : this.Float(new Typed(at, index), element.Property), into);
  }

  /// <summary>
  /// node's message for a store of an element: one that exists is read-only, one past the end cannot be added.
  /// A Number is an element there only where it is an integer: <c>1.5</c> and NaN are keys of their own, which a write would add.
  /// </summary>
  private static IrExpr ElementMessage(IrExpr at, IrExpr length) {
    IrExpr inside = at.Type.IsFloat
      ? new IrBinary(IrBinaryOp.LogicalAnd,
        new IrBinary(IrBinaryOp.LogicalAnd,
          new IrBinary(IrBinaryOp.GreaterOrEqual, at, new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, 0.0))),
          new IrBinary(IrBinaryOp.Less, at, new IrConvert(IrType.F64, length))),
        new IrBinary(IrBinaryOp.Equal, new IrIntrinsic(IrIntrinsicOp.Floor, IrType.F64, [at]), at))
      : new IrBinary(IrBinaryOp.LogicalAnd,
        new IrBinary(IrBinaryOp.GreaterOrEqual, Wide(at), new IrConst(IrType.I64, 0)),
        new IrBinary(IrBinaryOp.Less, Wide(at), Wide(length)));
    return new IrConditional(inside, Joined(new IrStrConst(ReadOnlyMessage), Text(at), new IrStrConst(ReadOnlyTail)), Added(at));
  }

  /// <summary>node's message for an element a write would add to a frozen Array.</summary>
  private static IrExpr Added(IrExpr at) => Joined(new IrStrConst("Cannot add property "), Text(at), new IrStrConst(", object is not extensible"));

  private static IrExpr Text(IrExpr number) => new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [number]);

  private static IrExpr Joined(params IrExpr[] parts) => parts.Aggregate((left, right) => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [left, right]));

  private static IrExpr Wide(IrExpr number) => number.Type == IrType.I64 ? number : new IrConvert(IrType.I64, number);

  /// <summary>A call of the function of the module that throws a TypeError of the message it is given where a value of a type is expected.</summary>
  private IrCall FrozenError(IrType type, IrExpr message) {
    if (!this._frozenErrors.TryGetValue(type, out var name)) {
      name = $"$frozen{this._frozenErrors.Count}";
      this._frozenErrors[type] = name;
      var parameter = new IrLocal("message", IrType.String);
      this.Callbacks.Add(new IrFunction(name, false, type, [parameter], [], new IrBlock([
        new IrThrow(new IrNew(IrType.Object(IrExceptionClass.NullReferenceException), IrExceptionClass.Constructor(IrExceptionClass.NullReferenceException, 1), [new IrLocalRef(parameter)]))])));
    }

    return new IrCall(name, type, [message]);
  }
}
