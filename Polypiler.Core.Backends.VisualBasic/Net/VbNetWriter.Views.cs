using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

/// <summary>
/// The views of the IR (#3267). Visual Basic refuses a variable of a <c>Span(Of T)</c> but lets one stand
/// inside an expression, so a view and a memory are the structure <c>ArraySegment(Of T)</c>, which shares
/// the array, and an operation the segment lacks goes through <c>MemoryExtensions.AsSpan</c> where the
/// framework has it, through a helper below. <c>docs/reference/views.md</c> states the operations.
/// </summary>
internal sealed partial class VbNetWriter {

  private const string AsSpan = "System.MemoryExtensions.AsSpan";

  private const string Primitives = "System.Buffers.Binary.BinaryPrimitives.";

  /// <summary>Whether the framework slices a segment itself and has spans to work on one.</summary>
  private bool Spans => this.Has(VbNetCapabilities.SpanExpressions);

  /// <summary>The segment of an array, which is evaluated once.</summary>
  private VnNew Segment(IrType type, VnExpression array) => new(this.TypeName(type), [array]);

  /// <summary>The view nothing was stored into: a segment of an empty array, as the default segment has no array and throws where an empty view does not.</summary>
  private VnNew EmptyView(IrType type) => this.Segment(type, new VnNewArray(this.TypeName(type.Element!), null, []));

  /// <summary>The first value of a field of a memory type; <see langword="null"/> for any other type, whose default is the IR's.</summary>
  private VnNew? EmptyMemory(IrType type) => type.IsMemory ? this.EmptyView(type) : null;

  /// <summary>
  /// The place a step changes. An element of a view is one of the array behind it, at the index
  /// <c>PlyViewIndex</c> checked; the view is written twice, so it may only read.
  /// </summary>
  private VnExpression StepPlace(IrExpr target) {
    if (target is not IrArrayLoad { Array: { Type.IsView: true } view } load)
      return this.Expression(target);
    if (!IrTree.Nodes(view).All(node => node is IrFieldLoad || IrPurity.IsSideEffectFreeNode(node)))
      return this.Inexpressible("a step of an element of a computed view");

    return new VnInvoke(new VnMember(this.Expression(view), "Array"), [new VnInvoke(this.Helper(VbNetHelpers.ViewIndex), [this.Expression(view), this.Index(load.Index)])]);
  }

  /// <summary>An operation of <see cref="IrViews.Operations"/>.</summary>
  private VnExpression ViewOperation(IrIntrinsic intrinsic) {
    var first = intrinsic.Arguments[0];
    VnExpression Second() => this.Expression(intrinsic.Arguments[1]);
    VnInvoke Helped(string helper, params VnExpression[] arguments) => new(this.Helper(helper), arguments);
    switch (intrinsic.Op) {
      case IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice:
        var whole = first.Type.IsArray ? this.Segment(intrinsic.Type, this.Expression(first)) : this.Expression(first);
        var part = intrinsic.Arguments.Skip(1).Select(this.Index).ToArray();
        return part.Length == 0 ? whole
          : this.Spans ? Method(whole, "Slice", part)
          : Helped(part.Length == 1 ? VbNetHelpers.SliceFrom : VbNetHelpers.Slice, [whole, .. part]);
      case IrIntrinsicOp.ViewLength:
        return new VnMember(this.Expression(first), "Count");
      case IrIntrinsicOp.StackAlloc:
        return this.Segment(intrinsic.Type, this.Expression(new IrNewArray(IrType.Array(intrinsic.Type.Element!), first)));
      case IrIntrinsicOp.ViewCopy:
        return this.Spans ? Method(this.Expression(first), "CopyTo", Second()) : Helped(VbNetHelpers.ViewCopy, this.Expression(first), Second());
      case IrIntrinsicOp.ViewTryCopy:
        return this.Spans ? Method(this.SpanOf(first), "TryCopyTo", this.SpanOf(intrinsic.Arguments[1])) : Helped(VbNetHelpers.ViewTryCopy, this.Expression(first), Second());
      case IrIntrinsicOp.ViewFill:
        return this.Spans ? Method(this.SpanOf(first), "Fill", Second()) : Helped(VbNetHelpers.ViewFill, this.Expression(first), Second());
      case IrIntrinsicOp.ViewEqual:
        return this.Spans
          ? Call($"System.MemoryExtensions.SequenceEqual(Of {this.TypeName(first.Type.Element!)})", this.SpanOf(first), this.SpanOf(intrinsic.Arguments[1]))
          : Helped(VbNetHelpers.ViewEqual, this.Expression(first), Second());
      case IrIntrinsicOp.ViewToArray:
        return this.Spans ? Method(this.Expression(first), "ToArray") : Helped(VbNetHelpers.ViewToArray, this.Expression(first));
      default:
        // The elements of another type are a copy, which a write would not carry back.
        if (intrinsic.Type.Kind != IrTypeKind.ReadOnlySpan)
          return this.Inexpressible($"{intrinsic.Op} of {first.Type} as {intrinsic.Type}");

        var (from, to) = (first.Type.Element!, intrinsic.Type.Element!);
        return new VnInvoke(new VnName($"{this.HelperName(VbNetHelpers.ViewCast)}(Of {this.TypeName(from)}, {this.TypeName(to)})"),
          [this.Expression(first), Literal(IrType.I32, from.Size), Literal(IrType.I32, to.Size)]);
    }
  }

  /// <summary>A view as a span inside an expression: that of the array itself where the view is made of one, with the positions given after it.</summary>
  private VnInvoke SpanOf(IrExpr view, params VnExpression[] position)
    => view is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [{ Type.IsArray: true } array, ..] arguments } && (arguments.Count == 1 || position.Length == 0)
      ? Call(AsSpan, [this.Expression(array), .. arguments.Skip(1).Select(this.Index), .. position])
      : Call(AsSpan, [this.Expression(view), .. position]);

  /// <summary>
  /// A number read from or written to a view of bytes: <c>BinaryPrimitives</c> on the span from the index
  /// on, a helper byte by byte below. A floating-point number goes by its bits. A value that may trap or
  /// has an effect is written through <c>PlyWrite…</c>, whose arguments are evaluated before the place is checked.
  /// </summary>
  private VnExpression EndianOnView(IrIntrinsic intrinsic) {
    var isStore = intrinsic.Op is IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig;
    var little = intrinsic.Op is IrIntrinsicOp.LoadLittle or IrIntrinsicOp.StoreLittle;
    var (view, index) = (intrinsic.Arguments[0], intrinsic.Arguments[1]);
    var type = isStore ? intrinsic.Arguments[2].Type : intrinsic.Type;
    if (type.IsFloat) {
      var bits = Signed(8 * type.Size);
      return isStore
        ? this.EndianOnView(new IrIntrinsic(intrinsic.Op, intrinsic.Type, [view, index, new IrIntrinsic(IrIntrinsicOp.FloatBits, bits, [intrinsic.Arguments[2]])]))
        : this.Expression(new IrIntrinsic(IrIntrinsicOp.BitsFloat, type, [new IrIntrinsic(intrinsic.Op, bits, [view, index])]));
    }

    var size = Literal(IrType.I32, type.Size);
    var order = new VnLiteral(little ? "True" : "False");
    var member = VbNetHelpers.WordName(type.IsSigned, type.Bits, little);
    if (!isStore)
      return this.Spans ? Call(Primitives + "Read" + member, this.SpanOf(view, this.Index(index)))
        : this.Convert(IrType.U64, type, new VnInvoke(this.Helper(VbNetHelpers.LoadView), [this.Expression(view), this.Index(index), size, order]), IrConversion.Wrap);

    var value = intrinsic.Arguments[2];
    if (!this.Spans)
      return new VnInvoke(this.Helper(VbNetHelpers.StoreView), [this.Expression(view), this.Index(index), this.Convert(type, IrType.U64, this.Expression(value), IrConversion.Wrap), size, order]);

    return IrPurity.IsPure(value)
      ? Call(Primitives + "Write" + member, this.SpanOf(view, this.Index(index)), this.Expression(value))
      : new VnInvoke(this.Helper(VbNetHelpers.WordWriter(member)), [this.Expression(view), this.Index(index), this.Expression(value)]);
  }

}
