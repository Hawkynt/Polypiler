using System;
using System.Globalization;

namespace Polypiler.Core.Backends.Mos6502.Assembly;

/// <summary>Which byte of a value an operand stands for.</summary>
public enum OperandPart {

  /// <summary>The whole value: <c>label</c>, <c>$C000</c>.</summary>
  Whole,

  /// <summary>Its low byte: <c>&lt;label</c>.</summary>
  Low,

  /// <summary>Its high byte: <c>&gt;label</c>.</summary>
  High

}

/// <summary>
/// The operand of an assembly item (#1019): a number when <see cref="Label"/> is <see langword="null"/>, otherwise a label
/// plus <see cref="Offset"/>; <see cref="Part"/> selects its low or high byte. No other expressions exist.
/// </summary>
/// <param name="Label">The label, or <see langword="null"/> for a plain number.</param>
/// <param name="Offset">The number, or the displacement added to the label.</param>
/// <param name="Part">The byte selected.</param>
public readonly record struct Operand(string? Label, int Offset, OperandPart Part = OperandPart.Whole) {

  /// <summary>A plain number.</summary>
  /// <param name="value">The value.</param>
  /// <returns>The operand.</returns>
  public static Operand Number(int value) => new(null, value);

  /// <summary>A label plus a displacement.</summary>
  /// <param name="label">The label.</param>
  /// <param name="offset">The displacement.</param>
  /// <returns>The operand.</returns>
  public static Operand Of(string label, int offset = 0) => new(label, offset);

  /// <summary>The low byte of this operand: <c>&lt;label</c>.</summary>
  public Operand Low => this with { Part = OperandPart.Low };

  /// <summary>The high byte of this operand: <c>&gt;label</c>.</summary>
  public Operand High => this with { Part = OperandPart.High };

  /// <summary>The ca65 text: <c>$10</c>, <c>$C000</c>, <c>label+5</c>, <c>&lt;label</c>, <c>&gt;(label-2)</c>; a number in <paramref name="digits"/> hex digits.</summary>
  /// <param name="digits">2 or 4.</param>
  /// <returns>The text.</returns>
  public string Text(int digits) {
    var value = this.Label is null
      ? (this.Offset < 0 ? "-$" : "$") + Math.Abs((long)this.Offset).ToString(digits == 2 ? "X2" : "X4", CultureInfo.InvariantCulture)
      : this.Offset switch { 0 => this.Label, > 0 => $"{this.Label}+{this.Offset}", _ => $"{this.Label}-{-(long)this.Offset}" };
    // ca65 binds < and > tighter than + and -, so a displaced label is parenthesised.
    var selected = this.Label is not null && this.Offset != 0 ? $"({value})" : value;
    return this.Part switch { OperandPart.Low => "<" + selected, OperandPart.High => ">" + selected, _ => value };
  }

  /// <inheritdoc/>
  public override string ToString() => this.Text(this.Label is null && this.Offset is >= 0 and <= 0xFF ? 2 : 4);

}
