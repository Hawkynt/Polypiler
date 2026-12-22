using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// A field of a <c>UNION</c>, or of a record or union inside one: the bytes at an offset of the string
/// that holds the union, read as the field's type and written back into it.
/// </summary>
internal sealed class PbOverlayPlace(PbType type, IrExpr load, System.Func<IrExpr, IrStmt> store) : PbPlace(type) {

  public override IrExpr Expression => load;

  public override IrStmt Store(IrExpr value) => store(value);

}

/// <summary>
/// <c>UNION</c> (#2358): fields that share their bytes. A union is held as a fixed-length string of its
/// bytes - as many as its largest field takes, NULs at first - so that a copy, <c>LEN</c>, <c>SIZEOF</c>,
/// <c>GET</c> and <c>PUT</c> and a field of a <c>TYPE</c> treat it as PowerBASIC lays it out; a field is
/// read from the bytes at its offset and written by replacing them, as a record lays the value out.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>Gives a union the offsets of its fields - 0, or the place of an element of an array field - and the type that holds its bytes.</summary>
  private void Overlay(PbRecord union) {
    foreach (var (name, type) in union.Ordered)
      union.Offsets[name] = 0;
    foreach (var array in union.Arrays.Values) {
      var size = SizeOfField(array.Element);
      for (var index = 0; index < array.Elements.Count; ++index)
        union.Offsets[array.Elements[index]] = index * size;
    }

    var length = union.Ordered.Max(field => union.Offsets[field.Name] + SizeOfField(field.Type));
    union.Union = PbType.Fixed(length) with { Overlaid = union };
  }

  /// <summary>The field of a union, or of a record or union laid in one, at an offset of the bytes of a place.</summary>
  private PbPlace Overlaid(PbPlace bytes, IrExpr offset, PbType type) {
    if (type.Record is { } record) {
      var fields = new Dictionary<string, PbPlace>(System.StringComparer.OrdinalIgnoreCase);
      var at = 0;
      foreach (var (name, field) in record.Ordered) {
        fields[name] = this.Overlaid(bytes, Add(offset, Int32(at)), field);
        at += SizeOfField(field);
      }

      return new PbRecordPlace(type, fields);
    }

    var size = SizeOfStored(type);
    var value = this.FromBytes(Intrinsic(IrIntrinsicOp.StrSubstring, IrType.String, bytes.Load(), offset, Int32(size)), 0, type);
    return new PbOverlayPlace(type, this.Converted(value, type, default),
      stored => bytes.Store(this.CallHelper("PlyOverlay", new PbValue(bytes.Load(), PbType.String), new PbValue(offset, PbType.Long), new PbValue(this.Bytes(new PbValue(stored, type)), PbType.String)).Expr));
  }

  /// <summary>A field of a union a place holds, by name.</summary>
  private PbPlace UnionField(PbPlace union, PbRecord overlaid, PbMember member) {
    if (overlaid.Arrays.ContainsKey(member.Name))
      throw this.Unresolved(member.At, $"the array field '{member.Name}' takes subscripts");
    return overlaid.Fields.TryGetValue(member.Name, out var type)
      ? this.Overlaid(union, Int32(overlaid.Offsets[member.Name]), type)
      : throw this.Unresolved(member.At, $"the UNION {overlaid.Name} has no field '{member.Name}'");
  }

  /// <summary>An element of an array field of a union: its offset from its subscripts, the first subscript fastest.</summary>
  private PbPlace UnionElement(PbPlace union, PbArrayField array, IReadOnlyList<PbExpr> subscripts, PbAt at) {
    if (subscripts.Count != array.Bounds.Count)
      throw this.Unresolved(at, $"the array field has {array.Bounds.Count} dimension(s), not {subscripts.Count}");
    IrExpr flat = Int32(0);
    var stride = 1;
    foreach (var (subscript, (lower, upper)) in subscripts.Zip(array.Bounds)) {
      flat = Add(flat, Multiply(Subtract(this.Index(subscript), Int32((int)lower)), Int32(stride)));
      stride *= (int)(upper - lower + 1);
    }

    return this.Overlaid(union, Multiply(flat, Int32(SizeOfField(array.Element))), array.Element);
  }

}
