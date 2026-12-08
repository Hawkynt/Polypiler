namespace Polypiler.Core.Frontends.X86;

/// <summary>A decoded operand of a protected32 instruction.</summary>
public abstract record X86Operand {

  private X86Operand() { }

  /// <summary>A named register and its width in bits.</summary>
  public sealed record Register(string Name, int Bits) : X86Operand;

  /// <summary>An effective address and the width accessed through it.</summary>
  public sealed record Memory(string? Base, string? Index, int Scale, long Displacement, string? Segment, int Bits) : X86Operand;

  /// <summary>An immediate, using its effective width after sign extension.</summary>
  public sealed record Immediate(ulong Value, int Bits) : X86Operand;

  /// <summary>A direct control-flow target.</summary>
  public sealed record Relative(ulong Target) : X86Operand;

  /// <summary>A far pointer with a segment selector and an offset.</summary>
  public sealed record FarPointer(ushort Selector, uint Offset, int Bits) : X86Operand;

}
