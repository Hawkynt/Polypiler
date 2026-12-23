using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Polypiler.Core.MachineSemantics.Ports;

namespace Polypiler.Core.Frontends.X86;

/// <summary>A decoded x86 instruction mnemonic, including mnemonics preserved as opaque.</summary>
public readonly record struct X86Mnemonic(string Name) {

  /// <inheritdoc/>
  public override string ToString() => this.Name;

}

/// <summary>The instruction's ordered legacy prefix bytes.</summary>
public sealed record X86Prefixes(ImmutableArray<byte> Bytes) {

  /// <summary>Whether the instruction has a LOCK prefix.</summary>
  public bool Locked { get; init; }

  /// <summary>The applied repetition prefix, when present.</summary>
  public string? Repeat { get; init; }

  /// <summary>
  /// Whether an <c>F3</c> byte is in <see cref="Bytes"/> but ignored: <c>F3 0F BD</c>/<c>F3 0F BC</c> on a CPU without
  /// <c>LZCNT</c>/<c>BMI1</c> are <c>BSR</c>/<c>BSF</c> (#933).
  /// </summary>
  public bool RepeatIgnored { get; init; }

  /// <inheritdoc/>
  public bool Equals(X86Prefixes? other)
    => other is not null && this.Locked == other.Locked && this.Repeat == other.Repeat && this.RepeatIgnored == other.RepeatIgnored
      && this.Bytes.SequenceEqual(other.Bytes);

  /// <inheritdoc/>
  public override int GetHashCode() => HashCode.Combine(this.Bytes.Length, this.Locked, this.Repeat);

}

/// <summary>One instruction with its original encoding, exact operands and control flow.</summary>
public sealed record X86Instruction(ulong Address, int Length, X86Mnemonic Mnemonic, ImmutableArray<X86Operand> Operands,
  X86Prefixes Prefixes, int OperandBits, int AddressBits, FlowKind Flow, ulong? Target, string Group, ImmutableArray<byte> Bytes) {

  /// <summary>The repeat prefix of a string instruction (#933); <see cref="RepeatPrefix.None"/> for every other instruction.</summary>
  public RepeatPrefix Repeat { get; init; }

  /// <summary>The CPU feature that enabled this decoding (#933), or <see cref="X86Features.None"/>.</summary>
  public X86Features RequiredFeature { get; init; }

  /// <inheritdoc/>
  public override string ToString() {
    var repeat = this.Group is "string" or "io-string"
      ? this.Repeat switch { RepeatPrefix.Rep => "rep ", RepeatPrefix.RepE => "repe ", RepeatPrefix.RepNE => "repne ", _ => "" }
      : this.Prefixes.Repeat is { } text ? text + " " : "";
    var prefix = (this.Prefixes.Locked ? "lock " : "") + repeat;
    var operands = this.Operands.IsEmpty || this.HasImplicitStringOperands ? "" : " " + string.Join(", ", this.Operands.Select(this.FormatOperand));
    return prefix + this.Mnemonic + operands;
  }

  // A string instruction on ESI/EDI without a segment override reads as its bare mnemonic, as in `rep movsb`.
  private bool HasImplicitStringOperands => this.Group is "string" or "io-string" && this.AddressBits == 32
    && this.Operands.All(operand => operand is X86Operand.Register or X86Operand.Memory { Segment: null, Base: "esi" } or X86Operand.Memory { Segment: "es", Base: "edi" });

  private string FormatOperand(X86Operand operand) => operand switch {
    X86Operand.Register(var name, _) => name,
    X86Operand.Immediate(var value, var bits) => "0x" + value.ToString("X" + ((bits + 3) / 4), CultureInfo.InvariantCulture),
    X86Operand.Relative(var address) => X86Decoder.Number(address),
    X86Operand.FarPointer(var selector, var address, _) => X86Decoder.Number(selector) + ":" + X86Decoder.Number(address),
    _ => this.FormatMemory((X86Operand.Memory)operand)
  };

  private string FormatMemory(X86Operand.Memory memory) {
    var size = this.Mnemonic.Name == "lea" ? "" : memory.Bits switch {
      8 => "byte ",
      16 => "word ",
      32 => "dword ",
      48 => "fword ",
      64 => "qword ",
      80 => "tword ",
      128 => "oword ",
      256 => "yword ",
      512 => "zword ",
      _ => ""
    };
    var expression = memory.Base ?? "";
    if (memory.Index is { } index)
      expression += (expression.Length == 0 ? "" : "+") + index + (memory.Scale == 1 ? "" : "*" + memory.Scale);
    if (memory.Displacement != 0 || expression.Length == 0) {
      var sign = memory.Displacement < 0 ? "-" : expression.Length == 0 ? "" : "+";
      expression += sign + X86Decoder.Number((ulong)Math.Abs(memory.Displacement));
    }
    return size + "[" + (memory.Segment is { } segment ? segment + ":" : "") + expression + "]";
  }

  /// <inheritdoc/>
  public bool Equals(X86Instruction? other) => other is not null && this.Address == other.Address && this.Length == other.Length
    && this.Mnemonic == other.Mnemonic && this.Operands.SequenceEqual(other.Operands) && this.Prefixes.Equals(other.Prefixes)
    && this.OperandBits == other.OperandBits && this.AddressBits == other.AddressBits && this.Flow == other.Flow
    && this.Target == other.Target && this.Group == other.Group && this.Bytes.SequenceEqual(other.Bytes)
    && this.Repeat == other.Repeat && this.RequiredFeature == other.RequiredFeature;

  /// <inheritdoc/>
  public override int GetHashCode() => HashCode.Combine(this.Address, this.Length, this.Mnemonic, this.Flow, this.Target, this.Group);

}

/// <summary>The explicit x86 decoding mode.</summary>
public enum X86Mode {
  /// <summary>32-bit protected mode.</summary>
  Protected32,

  /// <summary>64-bit long mode, diagnosed by this decoder.</summary>
  Long64
}

/// <summary>A decoded instruction and its diagnostics. Errors have no instruction.</summary>
public sealed record X86DecodeResult(X86Instruction? Instruction, ImmutableArray<Diagnostic> Diagnostics);
