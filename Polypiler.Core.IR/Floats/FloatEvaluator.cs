using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Types;
using Polypiler.Core.Types.ReducedPrecision;
using Polypiler.Core.Types.SoftFloat;

namespace Polypiler.Core.IR.Floats;

/// <summary>A value of a float operation: the canonical spelling of its type and its bits; an integer in two's complement at its width, a truth value 0 or 1.</summary>
/// <param name="Type">The type, such as <c>f16</c>, <c>i32</c> or <c>bool</c>.</param>
/// <param name="Bits">The bits.</param>
public readonly record struct FloatValue(string Type, UInt128 Bits) {

  /// <summary>A truth value.</summary>
  /// <param name="truth">The truth.</param>
  /// <returns>The value of type <c>bool</c>.</returns>
  public static FloatValue Of(bool truth) => new("bool", truth ? UInt128.One : UInt128.Zero);

  /// <summary>An integer of an integer type, wrapped to its width.</summary>
  /// <param name="type">The type, such as <c>i32</c>.</param>
  /// <param name="value">The value.</param>
  /// <returns>The value.</returns>
  public static FloatValue OfInteger(string type, BigInteger value) {
    var width = FloatEvaluator.IntegerWidth(type) ?? throw new ArgumentException($"'{type}' is no integer type", nameof(type));
    var modulus = BigInteger.One << width;
    return new(type, (UInt128)(((value % modulus) + modulus) % modulus));
  }

  /// <summary>The value of an integer type as a number, signed by its type.</summary>
  /// <returns>The number.</returns>
  public BigInteger Integer() {
    var width = FloatEvaluator.IntegerWidth(this.Type) ?? throw new InvalidOperationException($"'{this.Type}' is no integer type");
    var value = (BigInteger)this.Bits;
    return this.Type[0] == 'i' && width > 0 && !(value >> (width - 1)).IsZero ? value - (BigInteger.One << width) : value;
  }

}

/// <summary>What a float operation gave: its results, the exceptions it raised, or the trap it raised instead.</summary>
/// <param name="Values">The results; empty when it trapped.</param>
/// <param name="Flags">The exceptions raised.</param>
/// <param name="Trap">The label of the trap, or <see langword="null"/>.</param>
public sealed record FloatOutcome(IReadOnlyList<FloatValue> Values, FloatFlags Flags, string? Trap) {

  /// <summary>The single result.</summary>
  public FloatValue Value => this.Values.Count == 1 ? this.Values[0] : throw new InvalidOperationException(this.Trap is null ? $"{this.Values.Count} results" : $"the trap {this.Trap}");

  /// <summary>An outcome of results.</summary>
  /// <param name="flags">The exceptions raised.</param>
  /// <param name="values">The results.</param>
  /// <returns>The outcome.</returns>
  public static FloatOutcome Of(FloatFlags flags, params IReadOnlyList<FloatValue> values) => new(values, flags, null);

  /// <summary>An outcome that trapped.</summary>
  /// <param name="label">The trap.</param>
  /// <param name="flags">The exceptions raised.</param>
  /// <returns>The outcome.</returns>
  public static FloatOutcome Trapped(string label, FloatFlags flags = FloatFlags.None) => new([], flags, label);

}

/// <summary>An opcode a numeric family adds to the float operations, such as <c>Quantize</c> of the decimal formats.</summary>
public interface IFloatOperationExtension {

  /// <summary>The opcodes it evaluates.</summary>
  IReadOnlyList<string> Opcodes { get; }

  /// <summary>Checks an operation of one of its opcodes against the types of its operands.</summary>
  /// <param name="operation">The operation.</param>
  /// <param name="operandTypes">The operand types.</param>
  /// <returns>The diagnostic, or <see langword="null"/>.</returns>
  Diagnostic? Verify(FloatOperation operation, IReadOnlyList<string> operandTypes);

  /// <summary>Evaluates an operation of one of its opcodes.</summary>
  /// <param name="operation">The operation.</param>
  /// <param name="operands">The operands.</param>
  /// <param name="nan">The NaN policy of the module.</param>
  /// <returns>The outcome.</returns>
  FloatOutcome Evaluate(FloatOperation operation, IReadOnlyList<FloatValue> operands, NanPolicy nan);

}

/// <summary>The diagnostics of the float operations (#116, #117).</summary>
public static class FloatDiagnostics {

  /// <summary><c>PLY0138</c>: an operation whose operands are of different float formats, or of another format than its own.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor MixedFormats = new("PLY0138", DiagnosticSeverity.Error, ExitCode.InternalError, "'{0}' mixes float formats {1} and {2}", "ir.float.format-identity");

  /// <summary><c>PLY0141</c>: a conversion without the contract it needs: a rounding mode, a range policy, equal widths.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor MissingContract = new("PLY0141", DiagnosticSeverity.Error, ExitCode.InternalError, "{0}", "ir.float.conversion-contract");

}

/// <summary>
/// The meaning of the float operations of #116 and #117 over every registered float format
/// (<see cref="FloatFormats"/>): verification against the types of the operands and evaluation on their
/// bits, each through the format's own software model.
/// </summary>
public static class FloatEvaluator {

  /// <summary>The opcodes the numeric families add, one line each.</summary>
  private static readonly IReadOnlyList<IFloatOperationExtension> _extensions = [
    MxOpcodes.Instance
  ];

  private static readonly Dictionary<string, IFloatOperationExtension> _byOpcode = _extensions
    .SelectMany(extension => extension.Opcodes.Select(opcode => (opcode, extension)))
    .ToDictionary(pair => pair.opcode, pair => pair.extension, StringComparer.Ordinal);

  /// <summary>The width of an integer type <c>i&lt;N&gt;</c> or <c>u&lt;N&gt;</c>, or <see langword="null"/> for another spelling.</summary>
  /// <param name="type">The spelling.</param>
  /// <returns>The width.</returns>
  public static int? IntegerWidth(string type)
    => IntegerFamily.Instance.Parse(type) is { } descriptor ? descriptor.StorageBits : null;

  /// <summary>Checks an operation against the types of its operands.</summary>
  /// <param name="operation">The operation.</param>
  /// <param name="operandTypes">The type of each operand, in order.</param>
  /// <returns>
  /// <c>PLY0138</c> for an operand of another format, <c>PLY0141</c> for a conversion without its
  /// contract, <c>PLY0203</c> for arithmetic on a storage-only format, <c>PLY0200</c> for an unknown
  /// format, <c>PLY0215</c> for an <c>mxfp4&lt;N&gt;</c> block outside <c>MxDecode</c> and <c>MxEncode</c>; <see langword="null"/> when the operation is well formed.
  /// </returns>
  public static Diagnostic? Verify(FloatOperation operation, IReadOnlyList<string> operandTypes) {
    ArgumentNullException.ThrowIfNull(operation);
    ArgumentNullException.ThrowIfNull(operandTypes);
    if (_byOpcode.TryGetValue(operation.Opcode, out var extension))
      return extension.Verify(operation, operandTypes);
    if (MxOpcodes.Misuse(operation, operandTypes) is { } block)
      return block;

    switch (operation.Opcode) {
      case "FloatToInt":
        return operation.Mode is null && operation.IntegerRange == IntegerRangeKind.None
          ? Contract("'FloatToInt' requires a contract: a rounding mode, a range policy (trap, sat, wrap, sentinel, undefined) or both")
          : Known(operandTypes[0]);
      case "IntToFloat" or "FloatConvert":
        if (operation.Mode is null)
          return Contract($"'{operation.Opcode}' requires a rounding mode");
        return FloatFormats.Find(operation.Type) is SmallFloatFormat && !operation.Attributes.Any(IsRangePolicy)
          ? Contract($"'{operation}' encodes into {operation.Type}, which requires a range policy (sat, ieee, clamp or trap)")
          : Known(operation.Type);
      case "FloatBits" or "BitsToFloat": {
        var (bits, format) = operation.Opcode == "FloatBits" ? (operation.Type, operandTypes[0]) : (operandTypes[0], operation.Type);
        if (FloatFormats.Find(format) is not { } model)
          return Diagnostic.Create(TypeDiagnostics.Unknown, null, format);
        return IntegerWidth(bits) == model.StorageBits ? null : Contract($"'{operation.Opcode}': {IntegerWidth(bits)} bits cannot hold the {model.StorageBits}-bit format {format}");
      }
    }

    if (FloatFormats.Find(operation.Type) is not { } own)
      return Diagnostic.Create(TypeDiagnostics.Unknown, null, operation.Type);
    if (operandTypes.FirstOrDefault(type => type != operation.Type) is { } other)
      return Diagnostic.Create(FloatDiagnostics.MixedFormats, null, operation.ToString(), operation.Type, other);
    return own.Descriptor.Compute == ComputeClass.Arithmetic ? null : Diagnostic.Create(TypeDiagnostics.NoConversion, null, operation.Type, $"an arithmetic format for '{operation.Opcode}'");
  }

  /// <summary>Checks a constant of a float format: <c>PLY0208</c> for a <c>vaxf</c> reserved operand.</summary>
  /// <param name="constant">The constant.</param>
  /// <returns>The diagnostic, or <see langword="null"/> for a value.</returns>
  public static Diagnostic? VerifyConstant(FloatValue constant)
    => FloatFormats.Find(constant.Type) is ICheckedFloatFormat format ? format.CheckConstant(constant.Bits) : null;

  /// <summary>The trap of the first operand whose encoding is no value of its format, such as a VAX reserved operand.</summary>
  private static string? OperandTrap(IReadOnlyList<FloatValue> operands) {
    foreach (var operand in operands)
      if (FloatFormats.Find(operand.Type) is ICheckedFloatFormat format && format.OperandTrap(operand.Bits) is { } trap)
        return trap;
    return null;
  }

  /// <summary>Whether an attribute states what happens above the largest finite value.</summary>
  private static bool IsRangePolicy(string attribute)
    => attribute is "sat" or "saturate" or "ieee" or "clamp" or "trap" || attribute.StartsWith("trap ", StringComparison.Ordinal);

  private static Diagnostic Contract(string message) => Diagnostic.Create(FloatDiagnostics.MissingContract, null, message);

  private static Diagnostic? Known(string type) => FloatFormats.Find(type) is null && IntegerWidth(type) is null ? Diagnostic.Create(TypeDiagnostics.Unknown, null, type) : null;

  /// <summary>Evaluates an operation on values.</summary>
  /// <param name="operation">The operation, which <see cref="Verify"/> accepts for the operands' types.</param>
  /// <param name="operands">The operands.</param>
  /// <param name="nan">The NaN policy of the module.</param>
  /// <returns>The outcome.</returns>
  /// <exception cref="InvalidOperationException">The operation does not verify.</exception>
  public static FloatOutcome Evaluate(FloatOperation operation, IReadOnlyList<FloatValue> operands, NanPolicy nan = NanPolicy.Propagate) {
    ArgumentNullException.ThrowIfNull(operation);
    ArgumentNullException.ThrowIfNull(operands);
    if (Verify(operation, [.. operands.Select(operand => operand.Type)]) is { } problem)
      throw new InvalidOperationException($"{problem.Code}: {problem.Message}");
    if (_byOpcode.TryGetValue(operation.Opcode, out var extension))
      return extension.Evaluate(operation, operands, nan);
    if (operation.Opcode != "FloatBits" && OperandTrap(operands) is { } trap)
      return FloatOutcome.Trapped(trap, FloatFlags.Invalid);

    switch (operation.Opcode) {
      case "FloatConvert":
        return Result(operation, operation.Type, FloatConversions.Convert(FloatFormats.Require(operands[0].Type), operands[0].Bits, FloatFormats.Require(operation.Type), operation.Context(nan)));
      case "IntToFloat":
        return Result(operation, operation.Type, FloatFormats.Require(operation.Type).Encode(ExactFloat.OfInteger(operands[0].Integer()), operation.Context(nan)));
      case "FloatToInt":
        return ToInteger(operation, operands[0]);
      case "FloatBits":
        return FloatOutcome.Of(FloatFlags.None, new FloatValue(operation.Type, operands[0].Bits));
      case "BitsToFloat":
        return FloatOutcome.Of(FloatFlags.None, new FloatValue(operation.Type, operands[0].Bits));
    }

    var format = (IArithmeticFloatFormat)FloatFormats.Require(operation.Type);
    var context = new FloatContext(operation.EffectiveMode, nan, RangePolicy.Ieee);
    var (a, b) = (operands[0].Bits, operands.Count > 1 ? operands[1].Bits : UInt128.Zero);
    return operation.Opcode switch {
      "FAdd" => Result(operation, operation.Type, format.Add(a, b, context)),
      "FSub" => Result(operation, operation.Type, format.Subtract(a, b, context)),
      "FMul" => Result(operation, operation.Type, format.Multiply(a, b, context)),
      "FDiv" => Result(operation, operation.Type, format.Divide(a, b, context)),
      "FRem" => Result(operation, operation.Type, format.Remainder(a, b, context)),
      "FNeg" => FloatOutcome.Of(FloatFlags.None, new FloatValue(operation.Type, format.Negate(a))),
      "FAbs" => FloatOutcome.Of(FloatFlags.None, new FloatValue(operation.Type, format.Abs(a))),
      "FCmp" => Compare(operation, format, a, b),
      _ => throw new InvalidOperationException($"unknown float opcode '{operation.Opcode}'")
    };
  }

  /// <summary>
  /// The outcome of a result of a format: the trap the format raised, the operation's <c>trap</c>
  /// label for a division by zero or an invalid operation, otherwise the value.
  /// </summary>
  private static FloatOutcome Result(FloatOperation operation, string type, FloatResult result) {
    if (result.Trapped)
      return FloatOutcome.Trapped(operation.Label ?? result.Trap!, result.Flags);
    if (operation.Label is { } label && operation.Opcode is not ("FloatConvert" or "IntToFloat") && (result.Flags & (FloatFlags.DivideByZero | FloatFlags.Invalid)) != 0)
      return FloatOutcome.Trapped(label, result.Flags);
    return FloatOutcome.Of(result.Flags, new FloatValue(type, result.Bits));
  }

  private static FloatOutcome Compare(FloatOperation operation, IArithmeticFloatFormat format, UInt128 a, UInt128 b) {
    var ordering = format.Compare(a, b, out var flags);
    var unordered = ordering == FloatOrdering.Unordered;
    var truth = operation.Predicate switch {
      "oeq" => ordering == FloatOrdering.Equal,
      "one" => ordering is FloatOrdering.Less or FloatOrdering.Greater,
      "olt" => ordering == FloatOrdering.Less,
      "ole" => ordering is FloatOrdering.Less or FloatOrdering.Equal,
      "ogt" => ordering == FloatOrdering.Greater,
      "oge" => ordering is FloatOrdering.Greater or FloatOrdering.Equal,
      "ord" => !unordered,
      "ueq" => unordered || ordering == FloatOrdering.Equal,
      "une" => ordering != FloatOrdering.Equal,
      "ult" => unordered || ordering == FloatOrdering.Less,
      "ule" => unordered || ordering is FloatOrdering.Less or FloatOrdering.Equal,
      "ugt" => unordered || ordering == FloatOrdering.Greater,
      "uge" => unordered || ordering is FloatOrdering.Greater or FloatOrdering.Equal,
      _ => unordered
    };
    return FloatOutcome.Of(flags, FloatValue.Of(truth));
  }

  /// <summary><c>FloatToInt</c>: the value rounded once, then the range policy on the rounded integer (#117).</summary>
  private static FloatOutcome ToInteger(FloatOperation operation, FloatValue operand) {
    var type = operation.Type;
    var width = IntegerWidth(type)!.Value;
    var signed = type[0] == 'i';
    var (min, max) = signed ? (-(BigInteger.One << (width - 1)), (BigInteger.One << (width - 1)) - 1) : (BigInteger.Zero, (BigInteger.One << width) - 1);
    var value = FloatFormats.Require(operand.Type).Decode(operand.Bits);
    var mode = operation.Mode ?? RoundingMode.TowardZero;
    var policy = operation.IntegerRange == IntegerRangeKind.None ? IntegerRangeKind.Sentinel : operation.IntegerRange;
    var sentinel = operation.IntegerRange == IntegerRangeKind.None ? min : operation.Sentinel;
    var rounded = FloatConversions.ToInteger(value, mode, out var flags);

    if (rounded is null || rounded < min || rounded > max) {
      flags = FloatFlags.Invalid;
      if (value.IsNaN && operation.NanLabel is { } nanLabel)
        return FloatOutcome.Trapped(nanLabel, flags);
      switch (policy) {
        case IntegerRangeKind.Trap:
          return FloatOutcome.Trapped(operation.Label!, flags);
        case IntegerRangeKind.Undefined:
          return FloatOutcome.Trapped("UndefinedBehaviourReached", flags);
        case IntegerRangeKind.Sentinel:
          return FloatOutcome.Of(flags, FloatValue.OfInteger(type, sentinel));
        case IntegerRangeKind.Wrap:
          var truncated = value.IsFinite ? FloatConversions.ToInteger(value, RoundingMode.TowardZero, out _)!.Value : BigInteger.Zero;
          return FloatOutcome.Of(flags, FloatValue.OfInteger(type, truncated));
        default:
          return FloatOutcome.Of(flags, FloatValue.OfInteger(type, value.IsNaN ? BigInteger.Zero : value.Negative ? min : max));
      }
    }

    return FloatOutcome.Of(flags, FloatValue.OfInteger(type, rounded.Value));
  }

}
