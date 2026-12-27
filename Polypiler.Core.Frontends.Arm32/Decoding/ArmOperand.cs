using System;
using System.Collections.Immutable;
using System.Linq;

namespace Polypiler.Core.Frontends.Arm32.Decoding;

/// <summary>The shift of a register operand; <see cref="Rrx"/> is a rotate right by one through the carry.</summary>
public enum ArmShift {

  /// <summary>Logical shift left.</summary>
  Lsl,

  /// <summary>Logical shift right.</summary>
  Lsr,

  /// <summary>Arithmetic shift right.</summary>
  Asr,

  /// <summary>Rotate right.</summary>
  Ror,

  /// <summary>Rotate right with extend.</summary>
  Rrx

}

/// <summary>An operand of an A32 instruction.</summary>
public abstract record ArmOperand {

  private ArmOperand() { }

  /// <summary>The operand as <c>llvm-mc</c> writes it: <c>r0</c>, <c>#4</c>, <c>r1, lsl #2</c>, <c>[r1, #-4]!</c>, <c>{r4, lr}</c>.</summary>
  /// <returns>The text.</returns>
  public abstract string Format();

  /// <summary>A register: <c>r0</c>–<c>r12</c>, <c>sp</c>, <c>lr</c>, <c>pc</c>.</summary>
  /// <param name="Name">Its name.</param>
  public sealed record Register(string Name) : ArmOperand {

    /// <inheritdoc/>
    public override string Format() => this.Name;

  }

  /// <summary>An immediate, after rotation where the encoding rotates it.</summary>
  /// <param name="Value">Its value.</param>
  public sealed record Immediate(uint Value) : ArmOperand {

    /// <inheritdoc/>
    public override string Format() => A32Tables.Decimal(this.Value);

  }

  /// <summary>A register shifted by a constant (<paramref name="Amount"/>) or by the bottom byte of another register (<paramref name="Rs"/>).</summary>
  /// <param name="Rm">The shifted register.</param>
  /// <param name="Kind">The shift; an encoded <c>LSR</c>/<c>ASR</c> of 0 is 32, an encoded <c>ROR</c> of 0 is <see cref="ArmShift.Rrx"/>.</param>
  /// <param name="Amount">The constant amount, or <see langword="null"/> for a register amount and for <see cref="ArmShift.Rrx"/>.</param>
  /// <param name="Rs">The register holding the amount, or <see langword="null"/>.</param>
  public sealed record ShiftedRegister(string Rm, ArmShift Kind, int? Amount, string? Rs) : ArmOperand {

    /// <inheritdoc/>
    public override string Format() => this.Kind == ArmShift.Rrx
      ? $"{this.Rm}, rrx"
      : $"{this.Rm}, {A32Tables.Shift(this.Kind)} {this.Rs ?? A32Tables.Decimal(this.Amount ?? 0)}";

  }

  /// <summary>A memory operand: base register, offset, its sign and the indexing.</summary>
  /// <param name="Rn">The base register.</param>
  /// <param name="Offset">An <see cref="Immediate"/>, <see cref="Register"/> or <see cref="ShiftedRegister"/>, or <see langword="null"/> for none.</param>
  /// <param name="Add">Whether the offset is added (<see langword="false"/>: subtracted).</param>
  /// <param name="PreIndexed">Whether the address is base plus offset (<see langword="false"/>: post-indexed, the base itself).</param>
  /// <param name="WriteBack">Whether the base register is updated.</param>
  public sealed record Memory(string Rn, ArmOperand? Offset, bool Add, bool PreIndexed, bool WriteBack) : ArmOperand {

    /// <inheritdoc/>
    /// <remarks>An immediate offset of +0 at offset addressing is left out, as <c>llvm-mc</c> leaves it out: <c>[r1]</c>, but <c>[r1, #-0]</c> and <c>[r1, #0]!</c>.</remarks>
    public override string Format() {
      var offset = this.Offset switch {
        null or Immediate { Value: 0 } when this.Add && this.PreIndexed && !this.WriteBack => null,
        null => "#0",
        Immediate immediate => "#" + (this.Add ? "" : "-") + immediate.Value,
        var other => (this.Add ? "" : "-") + other.Format()
      };
      var suffix = this.WriteBack ? "!" : "";
      if (!this.PreIndexed)
        return $"[{this.Rn}], {offset}";
      return offset is null ? $"[{this.Rn}]{suffix}" : $"[{this.Rn}, {offset}]{suffix}";
    }

  }

  /// <summary>The register list of a load or store multiple, in ascending order.</summary>
  /// <param name="Registers">The registers.</param>
  public sealed record RegisterList(ImmutableArray<string> Registers) : ArmOperand {

    /// <inheritdoc/>
    public override string Format() => "{" + string.Join(", ", this.Registers) + "}";

    /// <inheritdoc/>
    public bool Equals(RegisterList? other) => other is not null && this.Registers.SequenceEqual(other.Registers);

    /// <inheritdoc/>
    public override int GetHashCode() => this.Registers.Aggregate(17, (hash, name) => HashCode.Combine(hash, name));

  }

  /// <summary>A branch target.</summary>
  /// <param name="Target">The address, address + 8 + offset.</param>
  public sealed record Label(ulong Target) : ArmOperand {

    /// <inheritdoc/>
    public override string Format() => $"0x{this.Target:x}";

  }

}
