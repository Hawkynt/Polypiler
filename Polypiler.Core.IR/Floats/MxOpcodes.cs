using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Types;
using Polypiler.Core.Types.ReducedPrecision;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Core.IR.Floats;

/// <summary>
/// The opcodes of the OCP microscaling blocks (#889), on an <c>mxfp4&lt;N&gt;</c> block of <c>N</c>
/// <c>e2m1</c> elements and one <c>e8m0</c> scale:
/// <list type="bullet">
/// <item><c>MxDecode.mxfp4&lt;N&gt;[mode]</c> takes the scale and the <c>N</c> elements and gives <c>N</c>
/// <c>f32</c> values <c>element × 2^(scale − 127)</c>, each rounded once (only the extremes of the scale
/// leave <c>f32</c>'s range); a NaN scale makes every value NaN.</item>
/// <item><c>MxEncode.mxfp4&lt;N&gt;[mode]</c> takes <c>N</c> values of one float format and gives the scale and
/// the <c>N</c> elements, as the OCP Microscaling Formats (MX) specification v1.0 quantizes: the scale is
/// <c>2^(⌊log₂ amax⌋ − 2)</c>, 2 being the exponent of <c>e2m1</c>'s largest value, within <c>e8m0</c>'s
/// range, <c>2^0</c> for a block of zeros, NaN for a block holding a NaN or an infinity; each element is
/// the value divided by the scale, rounded in the mode (<c>rne</c> when none is written) and saturated
/// to ±6.</item>
/// </list>
/// Any other operation on a block, such as <c>FloatConvert</c> of it, is refused with <c>PLY0215</c>.
/// </summary>
public sealed class MxOpcodes : IFloatOperationExtension {

  /// <summary>The extension.</summary>
  public static MxOpcodes Instance { get; } = new();

  private MxOpcodes() { }

  /// <summary>The exponent of the largest <c>e2m1</c> value, 6 = 1.5 · 2².</summary>
  private const int ElementMaxExponent = 2;

  /// <inheritdoc />
  public IReadOnlyList<string> Opcodes { get; } = ["MxDecode", "MxEncode"];

  /// <summary>
  /// <c>PLY0215</c> for an operation other than <c>MxDecode</c> and <c>MxEncode</c> that names an
  /// <c>mxfp4&lt;N&gt;</c> block as its type or an operand's, otherwise <see langword="null"/>.
  /// </summary>
  /// <param name="operation">The operation.</param>
  /// <param name="operandTypes">The operand types.</param>
  /// <returns>The diagnostic.</returns>
  public static Diagnostic? Misuse(FloatOperation operation, IReadOnlyList<string> operandTypes) {
    ArgumentNullException.ThrowIfNull(operation);
    ArgumentNullException.ThrowIfNull(operandTypes);
    foreach (var type in operandTypes.Prepend(operation.Type))
      if (MxBlockDescriptor.CheckCount(type) is { } count)
        return count;
      else if (MxBlockDescriptor.Parse(type) is not null)
        return Diagnostic.Create(ReducedPrecisionDiagnostics.BlockScale, null, $"'{operation}' needs a block scale: use MxDecode/MxEncode on {type}");
    return null;
  }

  /// <inheritdoc />
  public Diagnostic? Verify(FloatOperation operation, IReadOnlyList<string> operandTypes) {
    ArgumentNullException.ThrowIfNull(operation);
    ArgumentNullException.ThrowIfNull(operandTypes);
    if (MxBlockDescriptor.CheckCount(operation.Type) is { } count)
      return count;
    if (MxBlockDescriptor.Parse(operation.Type) is not { } block)
      return Diagnostic.Create(TypeDiagnostics.Unknown, null, operation.Type);

    if (operation.Opcode == "MxDecode") {
      if (operandTypes.Count != block.Count + 1)
        return Contract($"'{operation}' takes the scale and {block.Count} elements, not {operandTypes.Count} operands");
      if (operandTypes[0] != block.Scale.Spelling)
        return Diagnostic.Create(FloatDiagnostics.MixedFormats, null, operation.ToString(), block.Scale.Spelling, operandTypes[0]);
      return operandTypes.Skip(1).FirstOrDefault(type => type != block.Element.Spelling) is { } element
        ? Diagnostic.Create(FloatDiagnostics.MixedFormats, null, operation.ToString(), block.Element.Spelling, element)
        : null;
    }

    if (operandTypes.Count != block.Count)
      return Contract($"'{operation}' takes {block.Count} values, not {operandTypes.Count} operands");
    if (FloatFormats.Find(operandTypes[0]) is null)
      return Diagnostic.Create(TypeDiagnostics.Unknown, null, operandTypes[0]);
    return operandTypes.FirstOrDefault(type => type != operandTypes[0]) is { } other
      ? Diagnostic.Create(FloatDiagnostics.MixedFormats, null, operation.ToString(), operandTypes[0], other)
      : null;
  }

  /// <inheritdoc />
  public FloatOutcome Evaluate(FloatOperation operation, IReadOnlyList<FloatValue> operands, NanPolicy nan) {
    ArgumentNullException.ThrowIfNull(operation);
    ArgumentNullException.ThrowIfNull(operands);
    var block = MxBlockDescriptor.Parse(operation.Type)!;
    var context = new FloatContext(operation.EffectiveMode, nan, RangePolicy.Ieee);
    return operation.Opcode == "MxDecode" ? Decode(block, operands, context) : Encode(block, operands, context);
  }

  private static FloatOutcome Decode(MxBlockDescriptor block, IReadOnlyList<FloatValue> operands, FloatContext context) {
    var f32 = FloatFormats.Require("f32");
    var scale = ReducedPrecisionFamily.E8M0.Decode(operands[0].Bits);
    var flags = FloatFlags.None;
    var values = new FloatValue[block.Count];
    for (var index = 0; index < block.Count; ++index) {
      var element = ReducedPrecisionFamily.E2M1.Decode(operands[index + 1].Bits);
      var scaled = scale.IsNaN ? ExactFloat.NaN() : ExactFloat.Of(element.Negative, element.Coefficient * scale.Coefficient, element.Exponent + scale.Exponent);
      var result = f32.Encode(scaled, context);
      flags |= result.Flags;
      values[index] = new("f32", result.Bits);
    }

    return FloatOutcome.Of(flags, values);
  }

  private static FloatOutcome Encode(MxBlockDescriptor block, IReadOnlyList<FloatValue> operands, FloatContext context) {
    var format = FloatFormats.Require(operands[0].Type);
    var decoded = operands.Select(operand => format.Decode(operand.Bits)).ToList();
    var e8m0 = ReducedPrecisionFamily.E8M0;
    var e2m1 = ReducedPrecisionFamily.E2M1;
    var results = new FloatValue[block.Count + 1];
    if (decoded.Any(value => !value.IsFinite)) {
      results[0] = new(block.Scale.Spelling, e8m0.CanonicalNaN!.Value);
      for (var index = 0; index < block.Count; ++index)
        results[index + 1] = new(block.Element.Spelling, UInt128.Zero);
      return FloatOutcome.Of(FloatFlags.Invalid, results);
    }

    var nonZero = decoded.Where(value => value.Kind == FloatKind.Finite).ToList();
    var exponent = nonZero.Count == 0 ? 0 : nonZero.Max(Leading) - ElementMaxExponent;
    exponent = Math.Clamp(exponent, -e8m0.Bias, e8m0.Bias);
    results[0] = new(block.Scale.Spelling, (UInt128)(uint)(exponent + e8m0.Bias));

    var flags = FloatFlags.None;
    var elementContext = context with { Range = RangePolicy.Saturate };
    for (var index = 0; index < block.Count; ++index) {
      var value = decoded[index];
      FloatResult result;
      if (value.Kind == FloatKind.Zero)
        result = e2m1.Encode(value, elementContext);
      else {
        var (numerator, denominator) = value.Fraction();
        result = exponent >= 0
          ? e2m1.Round(value.Negative, numerator, denominator << exponent, elementContext)
          : e2m1.Round(value.Negative, numerator << -exponent, denominator, elementContext);
      }

      flags |= result.Flags;
      results[index + 1] = new(block.Element.Spelling, result.Bits);
    }

    return FloatOutcome.Of(flags, results);
  }

  /// <summary>⌊log₂ |value|⌋ of a finite non-zero value.</summary>
  private static int Leading(ExactFloat value) {
    var (numerator, denominator) = value.Fraction();
    return ExactRounding.LeadingExponent(numerator, denominator, 2);
  }

  private static Diagnostic Contract(string message) => Diagnostic.Create(FloatDiagnostics.MissingContract, null, message);

}
