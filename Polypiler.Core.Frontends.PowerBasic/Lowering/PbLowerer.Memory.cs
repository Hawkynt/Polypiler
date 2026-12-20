using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// An element of an array laid over memory with <c>DIM ... AT</c>: its bytes in the first megabyte, read
/// and written through the helpers.
/// </summary>
internal sealed class PbMemoryPlace(PbType type, IrExpr load, Func<IrExpr, IrStmt> store) : PbPlace(type) {

  public override IrExpr Expression => load;

  public override IrStmt Store(IrExpr value) => store(value);

}

/// <summary>
/// Memory by segment and offset (#2358): <c>DEF SEG</c>, <c>PEEK</c>, <c>PEEKI</c>, <c>PEEKL</c>,
/// <c>PEEK$</c>, <c>POKE</c>, <c>POKE$</c> and arrays laid over memory with <c>DIM ... AT</c>. A program
/// translated for a host reaches no absolute memory, so it gets a megabyte of its own standing in for
/// DOS's, as PB-Compiler's hosted builds do (Hawkynt/PB-Compiler@0d73acbea185a2597357d53f7ce9acb44758ba76,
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

  /// <summary>The element of an array laid over memory that its subscripts name, the first subscript fastest.</summary>
  private PbPlace MemoryElement(PbArray array, PbSlot segment, IReadOnlyList<PbExpr> subscripts) {
    var relative = new IrExpr[array.Rank];
    for (var dimension = 0; dimension < array.Rank; ++dimension)
      relative[dimension] = Subtract(this.Index(subscripts[dimension]), array.Bounds[dimension].Lower);
    var flat = relative[^1];
    for (var dimension = array.Rank - 2; dimension >= 0; --dimension)
      flat = Add(Multiply(flat, Length(array.Bounds[dimension].Lower, array.Bounds[dimension].Upper)), relative[dimension]);
    var type = array.Element;
    var at = new PbValue(segment.Load(), PbType.Long);
    var offset = new PbValue(Multiply(flat, Int32(SizeOf(type))), PbType.Long);
    return new PbMemoryPlace(type, this.Peeked(at, offset, type, default).Expr,
      value => new IrExprStmt(this.CallHelper("PlyPokeAt", at, offset, new PbValue(this.Bytes(new PbValue(value, type)), PbType.String)).Expr));
  }

}
