using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Core.IR.Floats;

/// <summary>What <c>FloatToInt</c> does with a value outside the destination, after rounding (#117, ADR 0002).</summary>
public enum IntegerRangeKind {

  /// <summary>No policy was written.</summary>
  None,

  /// <summary><c>sat</c>: clamp to the destination's minimum or maximum.</summary>
  Saturate,

  /// <summary><c>wrap</c>: the truncated value modulo <c>2^N</c>; NaN and ±∞ give 0.</summary>
  Wrap,

  /// <summary><c>trap &lt;label&gt;</c>: NaN, ±∞ and every value outside raise the trap.</summary>
  Trap,

  /// <summary><c>sentinel &lt;value&gt;</c>: NaN, ±∞ and every value outside give the value.</summary>
  Sentinel,

  /// <summary><c>undefined</c>: the outcome is undefined behaviour.</summary>
  Undefined

}

/// <summary>
/// A float operation as the IR text writes it (#116, #117): <c>FAdd.f16[rne]</c>,
/// <c>FCmp.oeq.f80</c>, <c>FloatConvert.e4m3[rne, sat]</c>, <c>FloatToInt.i32[rtz, sat, nan=0]</c>,
/// <c>FDiv.netdec[rne, trap DivideByZero]</c>. The opcode is the first dotted part, the predicate of
/// <c>FCmp</c> the second, the type - the format of the operands, or the destination of a conversion -
/// the rest; the attributes are the bracketed list.
/// </summary>
/// <param name="Opcode">The opcode, such as <c>FAdd</c>.</param>
/// <param name="Type">The canonical spelling of the type suffix.</param>
/// <param name="Predicate">The predicate of <c>FCmp</c>; otherwise <see langword="null"/>.</param>
/// <param name="Mode">The rounding mode; <see langword="null"/> when none is written.</param>
/// <param name="Range">The range policy of an encoding conversion.</param>
/// <param name="IntegerRange">The range policy of <c>FloatToInt</c>.</param>
/// <param name="Label">The trap label of <c>trap</c>; <see langword="null"/> without one.</param>
/// <param name="NanLabel">The label of <c>nan=trap &lt;label&gt;</c>; <see langword="null"/> without one.</param>
/// <param name="NanToZero">Whether <c>nan=0</c> was written.</param>
/// <param name="Sentinel">The value of <c>sentinel</c>.</param>
/// <param name="Attributes">Every attribute as written.</param>
public sealed record FloatOperation(
  string Opcode,
  string Type,
  string? Predicate,
  RoundingMode? Mode,
  RangePolicy Range,
  IntegerRangeKind IntegerRange,
  string? Label,
  string? NanLabel,
  bool NanToZero,
  long Sentinel,
  IReadOnlyList<string> Attributes) {

  /// <summary>The binary arithmetic opcodes, rounded in a mode.</summary>
  public static IReadOnlyList<string> Arithmetic { get; } = ["FAdd", "FSub", "FMul", "FDiv", "FRem"];

  /// <summary>The bit operations, which take no rounding mode.</summary>
  public static IReadOnlyList<string> BitOperations { get; } = ["FNeg", "FAbs"];

  /// <summary>The predicates of <c>FCmp</c>.</summary>
  public static IReadOnlyList<string> Predicates { get; } = ["oeq", "one", "olt", "ole", "ogt", "oge", "ord", "ueq", "une", "ult", "ule", "ugt", "uge", "uno"];

  /// <summary>The rounding mode, <c>rne</c> when none is written (the text alias of #116).</summary>
  public RoundingMode EffectiveMode => this.Mode ?? RoundingMode.NearestEven;

  /// <summary>The context of an operation of a format: its mode, a NaN policy and its range policy.</summary>
  /// <param name="nan">The NaN policy of the module.</param>
  /// <returns>The context.</returns>
  public FloatContext Context(NanPolicy nan = NanPolicy.Propagate) => new(this.EffectiveMode, nan, this.Range);

  /// <summary>Parses an operation.</summary>
  /// <param name="text">The text, such as <c>FDiv.f128[rne]</c>.</param>
  /// <returns>The operation.</returns>
  /// <exception cref="FormatException">The text is no operation: no type, an unknown predicate or attribute.</exception>
  public static FloatOperation Parse(string text) {
    ArgumentNullException.ThrowIfNull(text);
    text = text.Trim();
    var open = text.IndexOf('[', StringComparison.Ordinal);
    var name = open < 0 ? text : text[..open];
    var attributes = open < 0 ? [] : Split(text[(open + 1)..text.LastIndexOf(']')]);
    var dot = name.IndexOf('.', StringComparison.Ordinal);
    if (dot <= 0 || dot == name.Length - 1)
      throw new FormatException($"'{text}' names no type");

    var opcode = name[..dot];
    var type = name[(dot + 1)..];
    string? predicate = null;
    if (opcode == "FCmp") {
      var second = type.IndexOf('.', StringComparison.Ordinal);
      if (second <= 0 || !Predicates.Contains(type[..second]))
        throw new FormatException($"'{text}' has no known predicate");
      predicate = type[..second];
      type = type[(second + 1)..];
    }

    RoundingMode? mode = null;
    var range = RangePolicy.Ieee;
    var integerRange = IntegerRangeKind.None;
    string? label = null;
    string? nanLabel = null;
    var nanToZero = false;
    long sentinel = 0;
    foreach (var attribute in attributes) {
      if (RoundingModes.TryParse(attribute, out var parsed)) {
        mode = parsed;
        continue;
      }

      switch (attribute) {
        case "sat" or "saturate":
          range = RangePolicy.Saturate;
          integerRange = IntegerRangeKind.Saturate;
          continue;
        case "ieee":
          range = RangePolicy.Ieee;
          continue;
        case "clamp":
          range = new(RangePolicyKind.Clamp);
          continue;
        case "wrap" or "modular":
          integerRange = IntegerRangeKind.Wrap;
          continue;
        case "undefined":
          integerRange = IntegerRangeKind.Undefined;
          continue;
        case "nan=0" or "nan→0":
          nanToZero = true;
          continue;
        case "trap":
          label = "Overflow";
          range = RangePolicy.TrapWith(label);
          integerRange = IntegerRangeKind.Trap;
          continue;
      }

      if (attribute.StartsWith("nan=trap ", StringComparison.Ordinal))
        nanLabel = attribute["nan=trap ".Length..].Trim();
      else if (attribute.StartsWith("trap ", StringComparison.Ordinal)) {
        label = attribute["trap ".Length..].Trim();
        range = RangePolicy.TrapWith(label);
        integerRange = IntegerRangeKind.Trap;
      } else if (attribute.StartsWith("sentinel ", StringComparison.Ordinal)) {
        sentinel = long.Parse(attribute["sentinel ".Length..].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        integerRange = IntegerRangeKind.Sentinel;
      } else
        throw new FormatException($"'{text}': unknown attribute '{attribute}'");
    }

    return new(opcode, type, predicate, mode, range, integerRange, label, nanLabel, nanToZero, sentinel, attributes);
  }

  /// <summary>The attributes of a bracketed list, split at the commas outside angle brackets.</summary>
  private static List<string> Split(string list) {
    var parts = new List<string>();
    var depth = 0;
    var start = 0;
    for (var index = 0; index < list.Length; ++index)
      switch (list[index]) {
        case '<':
          ++depth;
          break;
        case '>':
          --depth;
          break;
        case ',' when depth == 0:
          parts.Add(list[start..index].Trim());
          start = index + 1;
          break;
      }

    if (list[start..].Trim() is { Length: > 0 } last)
      parts.Add(last);
    return parts;
  }

  /// <inheritdoc />
  public override string ToString() {
    var name = this.Predicate is null ? $"{this.Opcode}.{this.Type}" : $"{this.Opcode}.{this.Predicate}.{this.Type}";
    return this.Attributes.Count == 0 ? name : $"{name}[{string.Join(", ", this.Attributes)}]";
  }

}
