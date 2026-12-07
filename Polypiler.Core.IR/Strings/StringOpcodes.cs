using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR.Strings;

/// <summary>
/// The operations of the encoded strings <c>string&lt;enc&gt;</c> (#379) and their typing rules: which
/// types of result and arguments each takes. An index unit, a slice boundary and a validation policy
/// are constant <c>i32</c> arguments, never defaults; <see cref="StringRules"/> checks them and
/// everything else beyond the types, <see cref="StringEvaluators"/> says what the operations mean.
/// <c>StrConcat</c> is shared with the UTF-16 <c>str</c>: a node of it whose type is an encoded string
/// is one of these.
/// </summary>
public static class StringOpcodes {

  /// <summary>The operations only encoded strings have.</summary>
  public static IReadOnlyCollection<IrIntrinsicOp> Operations { get; } = [
    IrIntrinsicOp.StrLen, IrIntrinsicOp.StrAt, IrIntrinsicOp.StrSlice, IrIntrinsicOp.StrEq, IrIntrinsicOp.StrCmp,
    IrIntrinsicOp.StrFromUnits, IrIntrinsicOp.StrUnits, IrIntrinsicOp.StrFromScalar, IrIntrinsicOp.StrLiteral
  ];

  /// <summary>The types a length may have: the integers of 32 and 64 bits, signed or not, where the source has <c>uptr</c>.</summary>
  public static IReadOnlyList<IrType> LengthTypes { get; } = [IrType.I32, IrType.U32, IrType.I64, IrType.U64];

  /// <summary>Whether a node is an operation of the encoded strings: one of <see cref="Operations"/>, or a concatenation whose type is an encoded string.</summary>
  /// <param name="intrinsic">The node.</param>
  /// <returns><see langword="true"/> for a node <see cref="StringEvaluators"/> evaluates.</returns>
  public static bool Handles(IrIntrinsic intrinsic) {
    ArgumentNullException.ThrowIfNull(intrinsic);
    return Operations.Contains(intrinsic.Op) || (intrinsic.Op == IrIntrinsicOp.StrConcat && intrinsic.Type.IsEncodedString);
  }

  /// <summary>Whether an operation takes the types, or <see langword="null"/> when the node is not one of the encoded strings.</summary>
  internal static bool? Accepts(IrIntrinsicOp op, IrType result, IReadOnlyList<IrType> arguments) {
    if (op == IrIntrinsicOp.StrConcat)
      return result.IsEncodedString ? arguments.Count >= 2 && arguments.All(argument => argument.IsEncodedString) : null;
    if (!Operations.Contains(op))
      return null;

    bool Shape(params Func<IrType, bool>[] tests) => arguments.Count == tests.Length && tests.Select((test, index) => test(arguments[index])).All(passed => passed);
    static bool Text(IrType type) => type.IsEncodedString;
    static bool Integer(IrType type) => type.IsInteger;
    static bool Constant(IrType type) => type == IrType.I32;
    return op switch {
      IrIntrinsicOp.StrLen => LengthTypes.Contains(result) && Shape(Text, Constant),
      IrIntrinsicOp.StrAt => result is { Kind: IrTypeKind.U8 or IrTypeKind.U16 or IrTypeKind.U32, IsEnum: false } && Shape(Text, Integer, Constant),
      IrIntrinsicOp.StrSlice => result.IsEncodedString && Shape(Text, Integer, Integer, Constant, Constant),
      IrIntrinsicOp.StrEq => result == IrType.Bool && Shape(Text, Text),
      IrIntrinsicOp.StrCmp => result == IrType.I32 && Shape(Text, Text),
      IrIntrinsicOp.StrFromUnits => result.IsEncodedString && Shape(type => type == IrType.Array(TextEncodings.CodeUnit(result.Encoding!.Value)), Constant),
      IrIntrinsicOp.StrUnits => arguments is [{ IsEncodedString: true } text] && result == IrType.Array(TextEncodings.CodeUnit(text.Encoding!.Value)),
      IrIntrinsicOp.StrFromScalar => result.IsEncodedString && Shape(Integer),
      _ => result.IsEncodedString && arguments.All(argument => argument == IrType.U16)
    };
  }

  /// <summary>The constant argument that names an index unit.</summary>
  /// <param name="unit">The unit.</param>
  /// <returns>The <c>i32</c> constant.</returns>
  public static IrConst Unit(IndexUnit unit) => new(IrType.I32, (long)unit);

  /// <summary>The constant argument that names what a slice does at a cut inside a scalar.</summary>
  /// <param name="boundary">The rule.</param>
  /// <returns>The <c>i32</c> constant.</returns>
  public static IrConst Boundary(SliceBoundary boundary) => new(IrType.I32, (long)boundary);

  /// <summary>The constant argument that names how code units are checked.</summary>
  /// <param name="policy">The policy.</param>
  /// <returns>The <c>i32</c> constant.</returns>
  public static IrConst Policy(UnitsPolicy policy) => new(IrType.I32, (long)policy);

  /// <summary>The type of what <c>StrAt</c> gives: the encoding's code unit, or <c>u32</c> for a scalar.</summary>
  /// <param name="text">An encoded string type.</param>
  /// <param name="unit">The unit.</param>
  /// <returns>The type.</returns>
  public static IrType ElementType(IrType text, IndexUnit unit) {
    ArgumentNullException.ThrowIfNull(text);
    return unit == IndexUnit.Scalar ? IrType.U32 : TextEncodings.CodeUnit(text.Encoding ?? throw new ArgumentException($"{text} is no encoded string.", nameof(text)));
  }

  /// <summary>
  /// The type of a slice: the type of the string, but <c>[unvalidated]</c> when a cut in code units may
  /// fall inside a scalar and is allowed to.
  /// </summary>
  /// <param name="text">An encoded string type.</param>
  /// <param name="unit">The unit of start and length.</param>
  /// <param name="boundary">What a cut inside a scalar does.</param>
  /// <returns>The type.</returns>
  public static IrType SliceType(IrType text, IndexUnit unit, SliceBoundary boundary) {
    ArgumentNullException.ThrowIfNull(text);
    var encoding = text.Encoding ?? throw new ArgumentException($"{text} is no encoded string.", nameof(text));
    return IrType.EncodedString(encoding, text.Validated && (unit == IndexUnit.Scalar || boundary == SliceBoundary.Trap));
  }

  /// <summary>The constant string of code units.</summary>
  /// <param name="type">An encoded string type.</param>
  /// <param name="units">The code units, in the encoding's unit.</param>
  /// <returns>The node.</returns>
  public static IrIntrinsic Literal(IrType type, IEnumerable<ushort> units)
    => new(IrIntrinsicOp.StrLiteral, type, [.. units.Select(unit => (IrExpr)new IrConst(IrType.U16, unit))]);

  /// <summary>The constant string a literal of the IR writes: <c>string&lt;utf8&gt;("n\u{E9}")</c> is <c>Literal(string&lt;utf8&gt;, "n\u{E9}")</c>.</summary>
  /// <param name="type">An encoded string type.</param>
  /// <param name="body">The text between the quotes, with its escapes (<see cref="StringLiterals.Parse"/>).</param>
  /// <returns>The node.</returns>
  public static IrIntrinsic Literal(IrType type, string body) {
    ArgumentNullException.ThrowIfNull(type);
    return Literal(type, StringLiterals.Parse(type.Encoding ?? throw new ArgumentException($"{type} is no encoded string.", nameof(type)), body));
  }

}
