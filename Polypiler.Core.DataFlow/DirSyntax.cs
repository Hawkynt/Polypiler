using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.DataFlow;

/// <summary>
/// The names the text form and the bytes of DIR give to types and operations, shared by
/// <see cref="DirText"/> and <see cref="DirFormat"/> so that both write and read the same names.
/// </summary>
public static class DirSyntax {

  private static readonly Dictionary<IrBinaryOp, string> _binary = new() {
    [IrBinaryOp.Add] = "add", [IrBinaryOp.Subtract] = "sub", [IrBinaryOp.Multiply] = "mul",
    [IrBinaryOp.AddChecked] = "add_checked", [IrBinaryOp.SubtractChecked] = "sub_checked", [IrBinaryOp.MultiplyChecked] = "mul_checked",
    [IrBinaryOp.Divide] = "div", [IrBinaryOp.Remainder] = "rem",
    [IrBinaryOp.And] = "and", [IrBinaryOp.Or] = "or", [IrBinaryOp.Xor] = "xor",
    [IrBinaryOp.ShiftLeft] = "shl", [IrBinaryOp.ShiftRight] = "shr", [IrBinaryOp.ShiftRightLogical] = "shr_logical",
    [IrBinaryOp.Equal] = "eq", [IrBinaryOp.NotEqual] = "ne", [IrBinaryOp.Less] = "lt", [IrBinaryOp.LessOrEqual] = "le",
    [IrBinaryOp.Greater] = "gt", [IrBinaryOp.GreaterOrEqual] = "ge",
    [IrBinaryOp.LogicalAnd] = "logical_and", [IrBinaryOp.LogicalOr] = "logical_or"
  };

  private static readonly Dictionary<IrUnaryOp, string> _unary = new() {
    [IrUnaryOp.Negate] = "neg", [IrUnaryOp.NegateChecked] = "neg_checked", [IrUnaryOp.BitNot] = "not", [IrUnaryOp.LogicalNot] = "logical_not"
  };

  private static readonly Dictionary<IrConversion, string> _conversion = new() {
    [IrConversion.Wrap] = "convert_wrap", [IrConversion.Trap] = "convert_trap", [IrConversion.Saturate] = "convert_saturate"
  };

  /// <summary>The name of the call, followed by <c>@</c> and the name of the function called.</summary>
  public const string Call = "call";

  private static readonly Lazy<Dictionary<string, DirOperation>> _operations = new(() => {
    var operations = new Dictionary<string, DirOperation>(StringComparer.Ordinal) {
      ["load_element"] = DirLoadElement.Instance,
      ["store_element"] = DirStoreElement.Instance,
      ["array_length"] = DirArrayLength.Instance,
      ["new_array"] = DirNewArray.Instance
    };
    foreach (var (op, name) in _binary)
      operations.Add(name, new DirBinary(op));
    foreach (var (op, name) in _unary)
      operations.Add(name, new DirUnary(op));
    foreach (var (mode, name) in _conversion)
      operations.Add(name, new DirConvert(mode));
    foreach (var op in Enum.GetValues<IrIntrinsicOp>())
      operations.Add(op.ToString().ToLowerInvariant(), new DirIntrinsic(op));
    foreach (var op in Enum.GetValues<IrHostOp>().Where(op => op != IrHostOp.Open))
      operations.Add("host_" + op.ToString().ToLowerInvariant(), new DirHost(op));
    return operations;
  });

  /// <summary>The words that are no names of values: the literals and the keywords of terminators.</summary>
  public static IReadOnlySet<string> Keywords { get; } = new HashSet<string>(StringComparer.Ordinal) {
    "true", "false", "inf", "fn", "jump", "branch", "switch", "indirect_jump", "return", "trap", "default", "unresolved", Call
  };

  /// <summary>Every operation that has a name, by its name: all but calls, which name their function.</summary>
  public static IReadOnlyDictionary<string, DirOperation> Operations => _operations.Value;

  /// <summary>The name of an operation, as the text writes it before the type.</summary>
  /// <param name="operation">The operation.</param>
  /// <returns>The name, for example <c>add</c>, <c>popcount</c>, <c>convert_wrap</c> or <c>host_writeoutput</c>.</returns>
  /// <exception cref="ArgumentException">The operation has no text form: <see cref="IrHostOp.Open"/>.</exception>
  public static string NameOf(DirOperation operation) => operation switch {
    DirBinary binary => _binary[binary.Op],
    DirUnary unary => _unary[unary.Op],
    DirConvert convert => _conversion[convert.Mode],
    DirIntrinsic intrinsic => intrinsic.Op.ToString().ToLowerInvariant(),
    DirCall => Call,
    DirLoadElement => "load_element",
    DirStoreElement => "store_element",
    DirArrayLength => "array_length",
    DirNewArray => "new_array",
    DirHost { Op: not IrHostOp.Open } host => "host_" + host.Op.ToString().ToLowerInvariant(),
    _ => throw new ArgumentException($"The operation {operation} has no DIR text form yet.", nameof(operation))
  };

  /// <summary>
  /// The type an operand is expected to have where it stands, so that a constant there is written
  /// without its type: both operands of a binary operator have the type its name carries (a shift count
  /// is an <c>i32</c>), the operand of a unary operator its type, the index of an element access is an
  /// <c>i32</c>, and so is the length of a new array.
  /// </summary>
  /// <param name="operation">The operation.</param>
  /// <param name="named">The type the name of the operation carries: the operand type of a binary operator, else the result type.</param>
  /// <param name="position">The position of the operand.</param>
  /// <returns>The type, or <see langword="null"/> where the operation does not fix it.</returns>
  public static IrType? ExpectedOperand(DirOperation operation, IrType named, int position) => operation switch {
    DirBinary binary => position == 1 && binary.IsShift ? IrType.I32 : named,
    DirUnary => named,
    DirLoadElement or DirStoreElement when position == 1 => IrType.I32,
    DirNewArray => IrType.I32,
    _ => null
  };

  /// <summary>The type of the result of an operation whose name carries a type.</summary>
  /// <param name="operation">The operation.</param>
  /// <param name="named">The type its name carries.</param>
  /// <returns>The type of the result: <c>bool</c> for a comparison or a logical operator, else the named type.</returns>
  public static IrType ResultOf(DirOperation operation, IrType named) => operation is DirBinary { IsTruthValued: true } ? IrType.Bool : named;

  /// <summary>Whether the type of a binary or a unary operator must be named, because the result does not say it.</summary>
  /// <param name="operation">The operation.</param>
  /// <returns><see langword="true"/> for the operators.</returns>
  public static bool NamesItsOperands(DirOperation operation) => operation is DirBinary or DirUnary;

  /// <summary>Whether a type has a text form and bytes in DIR.</summary>
  /// <param name="type">The type.</param>
  /// <returns>
  /// <see langword="true"/> for <c>void</c>, <c>bool</c>, the numbers, <c>bigint</c>, <c>variant</c>,
  /// <c>str</c>, and pointers, arrays, spans, memories and optionals of those; declared, tagged and
  /// qualified types arrive with the conversions of the tree, which bring the module's declarations (#2208).
  /// </returns>
  public static bool IsWritable(IrType type) {
    ArgumentNullException.ThrowIfNull(type);
    if (type.IsVolatile || type.Logical is not null || type.Declaration is not null || type.Signature is not null || type.UnionType is not null || type.Encoding is not null)
      return false;
    if (type.Underlying is { } underlying)
      return type.Missing == IrMissing.Null && underlying != IrType.Void && IsWritable(underlying);
    if (type.Element is { } element)
      return (element != IrType.Void || type.Kind == IrTypeKind.Pointer)
        && type.Kind is IrTypeKind.Array or IrTypeKind.Pointer or IrTypeKind.Span or IrTypeKind.Memory && IsWritable(element);
    return type.Kind is IrTypeKind.Void or IrTypeKind.Bool or (>= IrTypeKind.I8 and <= IrTypeKind.F64) or IrTypeKind.BigInt or IrTypeKind.Variant or IrTypeKind.String;
  }

  /// <summary>The name of a type, as the IR writes it (<see cref="IrType.ToString"/>).</summary>
  /// <param name="type">The type.</param>
  /// <returns>The name, for example <c>i32</c>, <c>u8[]</c>, <c>i32*</c>, <c>span&lt;u8&gt;</c> or <c>f64?</c>.</returns>
  /// <exception cref="ArgumentException">The type has no text form in DIR (<see cref="IsWritable"/>).</exception>
  public static string TypeName(IrType type)
    => IsWritable(type) ? type.ToString() : throw new ArgumentException($"The type {type} has no DIR text form yet.", nameof(type));

  /// <summary>The type of a name that <see cref="TypeName"/> wrote.</summary>
  /// <param name="name">The name.</param>
  /// <returns>The type, or <see langword="null"/> when the name is none.</returns>
  public static IrType? ParseType(string name) {
    ArgumentNullException.ThrowIfNull(name);
    var position = 0;
    var type = ParseType(name, ref position);
    return position == name.Length ? type : null;
  }

  /// <summary>Reads a type at a position of a text, as far as it goes.</summary>
  /// <param name="text">The text.</param>
  /// <param name="position">Where the type starts; after it on return.</param>
  /// <returns>The type, or <see langword="null"/> when there is none.</returns>
  internal static IrType? ParseType(string text, ref int position) {
    var start = position;
    while (position < text.Length && (char.IsAsciiLetterOrDigit(text[position]) || text[position] == '_'))
      ++position;
    var word = text[start..position];
    IrType? type = word switch {
      "void" => IrType.Void,
      "bool" => IrType.Bool,
      "i8" => IrType.I8,
      "u8" => IrType.U8,
      "i16" => IrType.I16,
      "u16" => IrType.U16,
      "i32" => IrType.I32,
      "u32" => IrType.U32,
      "i64" => IrType.I64,
      "u64" => IrType.U64,
      "f32" => IrType.F32,
      "f64" => IrType.F64,
      "bigint" => IrType.BigInt,
      "variant" => IrType.Variant,
      "str" => IrType.String,
      _ => null
    };
    if (type is null && word is "span" or "memory" && position < text.Length && text[position] == '<') {
      ++position;
      if (ParseType(text, ref position) is not { } element || position >= text.Length || text[position] != '>')
        return null;
      ++position;
      type = word == "span" ? IrType.Span(element) : IrType.Memory(element);
    }
    if (type is null)
      return null;

    while (position < text.Length) {
      if (text[position] == '*')
        type = IrType.Pointer(type);
      else if (text[position] == '?')
        type = IrType.Optional(type);
      else if (text[position] == '[' && position + 1 < text.Length && text[position + 1] == ']') {
        type = IrType.Array(type);
        ++position;
      } else
        break;
      ++position;
    }
    return IsWritable(type) ? type : null;
  }

  /// <summary>Whether a type can be the type of a constant: <c>bool</c>, an integer or a floating-point number.</summary>
  /// <param name="type">The type.</param>
  /// <returns><see langword="true"/> when it can.</returns>
  public static bool IsConstantType(IrType type)
    => type.Logical is null && type.Declaration is null && !type.IsVolatile && type.Kind is IrTypeKind.Bool or (>= IrTypeKind.I8 and <= IrTypeKind.F64);

  /// <summary>A constant as the text writes it.</summary>
  /// <param name="type">Its type (<see cref="IsConstantType"/>).</param>
  /// <param name="bits">Its bits, as <see cref="IrConst.Value"/> carries them.</param>
  /// <returns>
  /// <c>true</c> or <c>false</c>; an integer in decimal; a floating-point number in the shortest decimal
  /// that reads back to it, <c>inf</c> or <c>-inf</c>, and a NaN as its bits in hexadecimal.
  /// </returns>
  public static string Literal(IrType type, long bits) => type.Kind switch {
    IrTypeKind.Bool => bits != 0 ? "true" : "false",
    IrTypeKind.U64 => ((ulong)bits).ToString(CultureInfo.InvariantCulture),
    IrTypeKind.F64 => Float(BitConverter.Int64BitsToDouble(bits), bits, 16),
    IrTypeKind.F32 => Float(BitConverter.Int32BitsToSingle((int)bits), (uint)(int)bits, 8),
    _ => bits.ToString(CultureInfo.InvariantCulture)
  };

  private static string Float(double value, long bits, int digits)
    => double.IsNaN(value) ? "0x" + ((ulong)bits).ToString("X" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
      : double.IsPositiveInfinity(value) ? "inf"
      : double.IsNegativeInfinity(value) ? "-inf"
      : digits == 8 ? ((float)value).ToString("R", CultureInfo.InvariantCulture)
      : value.ToString("R", CultureInfo.InvariantCulture);

  /// <summary>The bits of a constant that <see cref="Literal"/> wrote.</summary>
  /// <param name="type">Its type.</param>
  /// <param name="text">The literal.</param>
  /// <returns>The bits, or <see langword="null"/> when the literal is no value of the type.</returns>
  public static long? ParseLiteral(IrType type, string text) {
    ArgumentNullException.ThrowIfNull(type);
    ArgumentNullException.ThrowIfNull(text);
    switch (type.Kind) {
      case IrTypeKind.Bool:
        return text switch { "true" => 1, "false" => 0, _ => null };
      case IrTypeKind.F64:
      case IrTypeKind.F32:
        var single = type.Kind == IrTypeKind.F32;
        if (text.StartsWith("0x", StringComparison.Ordinal))
          return ulong.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var raw) && (!single || raw <= uint.MaxValue) && text.Length > 2
            ? single ? (int)(uint)raw : (long)raw : null;
        if (text is "inf" or "-inf") {
          var infinity = text == "inf" ? double.PositiveInfinity : double.NegativeInfinity;
          return single ? BitConverter.SingleToInt32Bits((float)infinity) : BitConverter.DoubleToInt64Bits(infinity);
        }
        if (text.Length == 0 || !(char.IsAsciiDigit(text[0]) || text[0] == '-'))
          return null;
        if (single)
          return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f) ? BitConverter.SingleToInt32Bits(f) : null;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? BitConverter.DoubleToInt64Bits(d) : null;
      case IrTypeKind.U64:
        return ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var unsigned) ? (long)unsigned : null;
      default:
        if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
          return null;
        (long min, long max) = type.Kind switch {
          IrTypeKind.I8 => (sbyte.MinValue, sbyte.MaxValue),
          IrTypeKind.U8 => (byte.MinValue, byte.MaxValue),
          IrTypeKind.I16 => (short.MinValue, short.MaxValue),
          IrTypeKind.U16 => (ushort.MinValue, ushort.MaxValue),
          IrTypeKind.I32 => (int.MinValue, int.MaxValue),
          IrTypeKind.U32 => ((long)uint.MinValue, (long)uint.MaxValue),
          _ => (long.MinValue, long.MaxValue)
        };
        return value >= min && value <= max && text[0] != '+' ? value : null;
    }
  }

}
