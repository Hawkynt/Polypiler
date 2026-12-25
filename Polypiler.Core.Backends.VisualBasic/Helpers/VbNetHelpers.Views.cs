using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Backends.VisualBasic.Net;

/// <summary>
/// The helpers of the views (#3267): the element of an <c>ArraySegment(Of T)</c>, whose own indexer throws
/// another exception than an array's, and for the frameworks without spans every operation, with the bounds
/// and the exceptions of a span.
/// </summary>
public static partial class VbNetHelpers {

  /// <summary><c>PlySlice(view, start, length)</c>: a part of a view, an <c>ArgumentOutOfRangeException</c> outside it.</summary>
  public const string Slice = "PlySlice";

  /// <summary><c>PlySliceFrom(view, start)</c>: the rest of a view from an element on.</summary>
  public const string SliceFrom = "PlySliceFrom";

  /// <summary><c>PlyViewIndex(view, index)</c>: the index in its array of an element of a view, an <c>IndexOutOfRangeException</c> outside it.</summary>
  public const string ViewIndex = "PlyViewIndex";

  /// <summary><c>PlyViewGet(view, index)</c>: an element of a view.</summary>
  public const string ViewGet = "PlyViewGet";

  /// <summary><c>PlyViewSet(view, index, value)</c>: an element of a view written.</summary>
  public const string ViewSet = "PlyViewSet";

  /// <summary><c>PlyViewCopy(source, target)</c>: the elements copied as memmove copies them, an <c>ArgumentException</c> for a shorter target.</summary>
  public const string ViewCopy = "PlyViewCopy";

  /// <summary><c>PlyViewTryCopy(source, target)</c>: the same where the target is long enough, otherwise <c>False</c>.</summary>
  public const string ViewTryCopy = "PlyViewTryCopy";

  /// <summary><c>PlyViewFill(view, value)</c>: every element the value.</summary>
  public const string ViewFill = "PlyViewFill";

  /// <summary><c>PlyViewEqual(a, b)</c>: whether two views hold equal elements, a NaN equal to a NaN.</summary>
  public const string ViewEqual = "PlyViewEqual";

  /// <summary><c>PlyViewToArray(view)</c>: the elements as a new array.</summary>
  public const string ViewToArray = "PlyViewToArray";

  /// <summary><c>PlyViewCast(Of TFrom, TTo)(view, fromSize, toSize)</c>: the bytes of a view copied into elements of another type, as many whole ones as they hold.</summary>
  public const string ViewCast = "PlyViewCast";

  /// <summary><c>PlyLoadView(view, index, size, little)</c>: the number of a run of bytes.</summary>
  public const string LoadView = "PlyLoadView";

  /// <summary><c>PlyStoreView(view, index, value, size, little)</c>: the lowest bytes of a number written.</summary>
  public const string StoreView = "PlyStoreView";

  /// <summary>The name of the segment of a type of elements.</summary>
  /// <param name="element">The name of the type of the elements.</param>
  /// <returns><c>System.ArraySegment(Of T)</c>.</returns>
  public static string SegmentOf(string element) => $"System.ArraySegment(Of {element})";

  /// <summary>What <c>BinaryPrimitives</c> calls an integer of more than one byte in a byte order: <c>UInt32LittleEndian</c>.</summary>
  /// <param name="isSigned">Whether the integer is signed.</param>
  /// <param name="bits">16, 32 or 64.</param>
  /// <param name="little">Whether the lowest byte comes first.</param>
  /// <returns>The name after <c>Read</c> or <c>Write</c>.</returns>
  public static string WordName(bool isSigned, int bits, bool little) => (isSigned ? "Int" : "UInt") + bits.ToString(System.Globalization.CultureInfo.InvariantCulture) + (little ? "LittleEndian" : "BigEndian");

  /// <summary>The key of <c>PlyWrite…(view, index, value)</c>: <c>BinaryPrimitives.Write…</c> with the value evaluated before the place is checked.</summary>
  /// <param name="word">The name <see cref="WordName"/> gives.</param>
  /// <returns>The key.</returns>
  public static string WordWriter(string word) => "PlyWrite" + word;

  /// <summary>The keys of <see cref="WordWriter"/> of every integer type of more than one byte.</summary>
  public static IReadOnlyList<string> WordWriters => Writers.Names;

  /// <summary>A class of its own, so that <see cref="Order"/> finds the names whichever part of this class is initialized first.</summary>
  private static class Writers {

    public static readonly string[] Names = [
      .. from little in new[] { true, false } from bits in new[] { 16, 32, 64 } from isSigned in new[] { true, false } select WordWriter(WordName(isSigned, bits, little))
    ];

  }

  private static VnMember M(string target, string member) => new(N(target), member);

  private static VnIf Unless(VnExpression outside, string exception, params VnExpression[] arguments) => new(outside, [new VnThrow(new VnNew("System." + exception, arguments))], null);

  private static VnBinary Outside(string value, VnExpression most) => B(B(N(value), "<", L("0")), "OrElse", B(N(value), ">", most));

  /// <summary><c>PlyWrite…</c>: one call of <c>BinaryPrimitives</c>.</summary>
  private static VnMethod WriterDeclaration(string name) {
    var word = name["PlyWrite".Length..];
    var type = (word.StartsWith('U') ? "U" : "") + (word.Contains("16", System.StringComparison.Ordinal) ? "Short" : word.Contains("32", System.StringComparison.Ordinal) ? "Integer" : "Long");
    return new("Private", name, [new("view", SegmentOf("Byte")), new("index", "Integer"), new("value", type)], null, [
      new VnCallStatement(Call("System.Buffers.Binary.BinaryPrimitives.Write" + word, Call("System.MemoryExtensions.AsSpan", N("view"), N("index")), N("value")))
    ]);
  }

  /// <summary>The declaration of a helper on a segment.</summary>
  private static VnMethod ViewDeclaration(string name) {
    var segment = SegmentOf("T");
    VnParameter view = new("view", segment), index = new("index", "Integer"), start = new("start", "Integer"), value = new("value", "T");
    VnParameter[] pair = [new("source", segment), new("target", segment)];
    VnParameter[] bytes = [new("view", SegmentOf("Byte")), index];
    VnExpression At(string target, VnExpression offset) => new VnInvoke(M(target, "Array"), [B(M(target, "Offset"), "+", offset)]);
    VnCallStatement Copy(VnExpression target, VnExpression to, string source = "source") => new(Call("System.Array.Copy", M(source, "Array"), M(source, "Offset"), target, to, M(source, "Count")));
    VnStatement[] Each(string counter, VnExpression count, params VnStatement[] body) => [
      new VnDim(counter, "Integer", L("0")),
      new VnDo(B(N(counter), "<", count), false, [.. body, new VnAssign(N(counter), "+=", L("1"))])
    ];
    var inside = Unless(B(B(N("index"), "<", L("0")), "OrElse", B(N("index"), ">=", M("view", "Count"))), "IndexOutOfRangeException");
    var whole = Unless(Outside("index", B(M("view", "Count"), "-", N("size"))), "ArgumentOutOfRangeException");
    VnMethod Of(VnParameter[] parameters, string? returns, VnStatement[] body, string? generic = "T") => new("Private", name, parameters, returns, body) { TypeParameter = generic };
    // The place of the byte that is the offset-th from the lowest on.
    VnExpression Byte(VnExpression first, VnExpression last) => At("view", B(N("index"), "+", new VnTernary(N("little"), first, last)));
    var mirrored = B(B(N("size"), "-", L("1")), "-", N("offset"));
    switch (name) {
      case Slice:
        return Of([view, start, new("length", "Integer")], segment, [
          Unless(B(Outside("start", M("view", "Count")), "OrElse", Outside("length", B(M("view", "Count"), "-", N("start")))), "ArgumentOutOfRangeException"),
          new VnReturn(new VnNew(segment, [M("view", "Array"), B(M("view", "Offset"), "+", N("start")), N("length")]))]);
      case SliceFrom:
        return Of([view, start], segment, [
          Unless(Outside("start", M("view", "Count")), "ArgumentOutOfRangeException"),
          new VnReturn(new VnNew(segment, [M("view", "Array"), B(M("view", "Offset"), "+", N("start")), B(M("view", "Count"), "-", N("start"))]))]);
      case ViewIndex:
        return Of([view, index], "Integer", [inside, new VnReturn(B(M("view", "Offset"), "+", N("index")))]);
      case ViewGet:
        return Of([view, index], "T", [inside, new VnReturn(At("view", N("index")))]);
      case ViewSet:
        return Of([view, index, value], null, [inside, new VnAssign(At("view", N("index")), "=", N("value"))]);
      case ViewCopy:
        return Of(pair, null, [
          Unless(B(M("source", "Count"), ">", M("target", "Count")), "ArgumentException", new VnString("Destination is too short."), new VnString("destination")),
          Copy(M("target", "Array"), M("target", "Offset"))]);
      case ViewTryCopy:
        return Of(pair, "Boolean", [
          new VnIf(B(M("source", "Count"), ">", M("target", "Count")), [new VnReturn(L("False"))], null),
          Copy(M("target", "Array"), M("target", "Offset")),
          new VnReturn(L("True"))]);
      case ViewFill:
        return Of([view, value], null, Each("i", M("view", "Count"), new VnAssign(At("view", N("i")), "=", N("value"))));
      case ViewEqual:
        return Of([new("a", segment), new("b", segment)], "Boolean", [
          new VnIf(B(M("a", "Count"), "<>", M("b", "Count")), [new VnReturn(L("False"))], null),
          .. Each("i", M("a", "Count"), new VnIf(
            new VnUnary("Not", Call("System.Collections.Generic.EqualityComparer(Of T).Default.Equals", At("a", N("i")), At("b", N("i")))), [new VnReturn(L("False"))], null)),
          new VnReturn(L("True"))]);
      case ViewToArray:
        return Of([view], "T()", [
          new VnDim("copy", "T()", new VnNewArray("T", B(M("view", "Count"), "-", L("1")), [])),
          Copy(N("copy"), L("0"), "view"),
          new VnReturn(N("copy"))]);
      case ViewCast:
        return Of([new("view", SegmentOf("TFrom")), new("fromSize", "Integer"), new("toSize", "Integer")], SegmentOf("TTo"), [
          new VnDim("count", "Integer", Call("CInt", B(B(Call("CLng", M("view", "Count")), "*", N("fromSize")), "\\", N("toSize")))),
          new VnDim("copy", "TTo()", new VnNewArray("TTo", B(N("count"), "-", L("1")), [])),
          new VnCallStatement(Call("System.Buffer.BlockCopy", M("view", "Array"), B(M("view", "Offset"), "*", N("fromSize")), N("copy"), L("0"), B(N("count"), "*", N("toSize")))),
          new VnReturn(new VnNew(SegmentOf("TTo"), [N("copy")]))], "TFrom, TTo");
      case LoadView:
        return Of([.. bytes, new("size", "Integer"), new("little", "Boolean")], "ULong", [
          whole,
          new VnDim("value", "ULong", L("0UL")),
          .. Each("offset", N("size"), new VnAssign(N("value"), "=", B(B(N("value"), "<<", L("8")), "Or", Byte(mirrored, N("offset"))))),
          new VnReturn(N("value"))], null);
      default:
        return Of([.. bytes, new("value", "ULong"), new("size", "Integer"), new("little", "Boolean")], null, [
          whole,
          .. Each("offset", N("size"), new VnAssign(Byte(N("offset"), mirrored), "=", Call("CByte", B(B(N("value"), ">>", B(L("8"), "*", N("offset"))), "And", L("255UL")))))], null);
    }
  }

}
