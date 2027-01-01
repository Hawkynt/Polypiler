using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// An element of an array laid over memory with <c>DIM ... AT</c>: its bytes in the first megabyte, read
/// and written through the helpers.
/// </summary>
internal sealed class PbMemoryPlace(PbType type, IrExpr load, Func<IrExpr, IrStmt> store) : PbPlace(type) {

  /// <summary>The segment of the bytes, which <c>VARSEG</c> gives.</summary>
  public IrExpr? Segment { get; init; }

  /// <summary>The offset of the bytes, which <c>VARPTR</c> gives.</summary>
  public IrExpr? Offset { get; init; }

  public override IrExpr Expression => load;

  public override IrStmt Store(IrExpr value) => store(value);

}

/// <summary>
/// Memory by segment and offset (#2358): <c>DEF SEG</c>, <c>PEEK</c>, <c>PEEKI</c>, <c>PEEKL</c>,
/// <c>PEEK$</c>, <c>POKE</c>, <c>POKE$</c> and arrays laid over memory with <c>DIM ... AT</c>. A program
/// translated for a host reaches no absolute memory, so it gets a megabyte of its own standing in for
/// DOS's, as PB-Compiler's hosted builds do (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e,
/// Ir/Passes/FarPointerFlattening.cs and Runtime/Portable/PortableRuntime.cs; LGPL-3.0-or-later): the byte
/// at segment * 16 + offset, wrapped to twenty address lines, zero at the start and 0 the segment before
/// the first <c>DEF SEG</c>. Whatever one route writes there every other route to the same segment and
/// offset reads back, which is all a program can observe of it. An array laid over memory keeps its
/// elements there, first subscript fastest, as PowerBASIC lays them out; <c>ERASE</c> only unmaps it.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>The functions that read memory.</summary>
  private static readonly HashSet<string> _memoryFunctions = new(StringComparer.OrdinalIgnoreCase) { "PEEK", "PEEKI", "PEEKL", "PEEK$" };

  /// <summary>The segment of <c>DEF SEG</c>, which the helpers read as <c>PLYGSEG&amp;</c>.</summary>
  private PbSlot Segment => this.HelperGlobal("PLYGSEG", "&");

  /// <summary>The first megabyte, which the helpers name <c>PLYMEM?</c>.</summary>
  private PbArray Memory {
    get {
      if (this._memory is { } memory)
        return memory;
      var global = new IrGlobal(this.ModuleName("PlyMemory"), IrType.Array(PbType.Byte.Ir), new IrNewArray(IrType.Array(PbType.Byte.Ir), Int32(1 << 20)));
      this._globals.Add(global);
      return this._memory = new PbArray(new PbSlot(PbType.Byte, null, global), PbType.Byte, 1, [(Int32(0), Int32((1 << 20) - 1))], null);
    }
  }

  private PbArray? _memory;

  /// <summary>The arrays <c>DIM VIRTUAL</c> puts in expanded memory, the bytes of which <c>FRE(-11)</c> counts.</summary>
  private readonly HashSet<PbArray> _virtualArrays = [];

  /// <summary>A helper that takes or gives back the expanded memory of a <c>VIRTUAL</c> array as its bounds are now.</summary>
  private IrStmt Expanded(string helper, PbArray array) {
    var size = array.Element.Kind == PbKind.String ? 2 : SizeOfField(array.Element);
    var length = array.Bounds.Select(pair => Length(pair.Lower, pair.Upper)).Aggregate(Multiply);
    return new IrExprStmt(this.CallHelper(helper, new PbValue(Multiply(length, Int32(size)), PbType.Long)).Expr);
  }

  /// <summary><c>DEF SEG = segment</c>, and <c>DEF SEG</c> alone for segment 0.</summary>
  private void DefSeg(PbDefSeg statement, List<IrStmt> into) {
    var segment = statement.Segment is { } value ? this.Converted(this.Expression(value), PbType.Long, statement.At) : Int32(0);
    into.AddRange(this.TakePending());
    into.Add(this.Segment.Store(segment));
  }

  /// <summary>A function that reads memory, or <see langword="null"/> for a name that is none.</summary>
  private PbValue? MemoryFunction(string full, IReadOnlyList<PbExpr> arguments, PbAt at) {
    if (!_memoryFunctions.Contains(full))
      return null;
    var counts = full == "PEEK$" ? 2 : 1;
    if (arguments.Count != counts)
      throw this.Unresolved(at, $"{full} takes {counts} argument(s), not {arguments.Count}");
    var offset = new PbValue(this.Index(arguments[0]), PbType.Long);
    var segment = new PbValue(this.Segment.Load(), PbType.Long);
    return full switch {
      "PEEK" => this.CallHelper("PlyPeek", offset),
      "PEEKI" => this.Peeked(segment, offset, PbType.Integer, at),
      "PEEKL" => this.Peeked(segment, offset, PbType.Long, at),
      _ => this.CallHelper("PlyPeekAt", segment, offset, new PbValue(this.Index(arguments[1]), PbType.Long))
    };
  }

  /// <summary>The value of a type whose bytes stand at a segment and offset.</summary>
  private PbValue Peeked(PbValue segment, PbValue offset, PbType type, PbAt at)
    => new(this.Converted(this.FromBytes(this.CallHelper("PlyPeekAt", segment, offset, new PbValue(Int32(SizeOf(type)), PbType.Long)).Expr, 0, type), type, at), type);

  /// <summary><c>POKE offset, value</c> and <c>POKE$ offset, text</c>; <see langword="false"/> for another statement.</summary>
  private bool Poke(PbCallStatement call, List<IrStmt> into) {
    var full = call.Name.ToUpperInvariant() + call.Suffix;
    if (full is not ("POKE" or "POKE$"))
      return false;
    if (call.Arguments.Count != 2)
      throw this.Unresolved(call.At, $"{full} takes 2 argument(s), not {call.Arguments.Count}");
    var offset = new PbValue(this.Index(call.Arguments[0]), PbType.Long);
    if (full == "POKE") {
      this.Helper(into, "PlyPoke", offset, new PbValue(this.Index(call.Arguments[1]), PbType.Long));
      return true;
    }

    var text = this.Expression(call.Arguments[1]);
    if (!text.Type.IsString)
      throw this.Unresolved(call.Arguments[1].At, $"type mismatch: POKE$ takes a string, not a {text.Type}");
    this.Helper(into, "PlyPokeAt", new PbValue(this.Segment.Load(), PbType.Long), offset, text);
    return true;
  }

}
