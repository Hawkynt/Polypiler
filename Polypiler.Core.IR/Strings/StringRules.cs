using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR.Strings;

/// <summary>
/// What the verifier checks of a well-typed node of the encoded strings beyond its types (#379): the
/// constants that name a unit, a boundary and a policy; the type of a result that follows from them;
/// that strings of different encodings do not meet (<c>PLY0172</c>) and that a constant of a validated
/// type is well formed (<c>PLY0173</c>).
/// </summary>
public static class StringRules {

  /// <summary><c>PLY0172</c>: an operation takes strings of two encodings, which only a transcoding may join.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Mixed = new("PLY0172", DiagnosticSeverity.Error, ExitCode.InternalError,
    "'{0}' mixes strings of {1} and {2}; transcode first", "ir.string.mixed");

  /// <summary><c>PLY0173</c>: a constant of a validated string type is not well formed in its encoding.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor Malformed = new("PLY0173", DiagnosticSeverity.Error, ExitCode.InternalError,
    "string constant is not well-formed {0} at code unit {1}", "ir.string.malformed");

  /// <summary>The diagnostics of their own a node gives: <see cref="Mixed"/> and <see cref="Malformed"/>.</summary>
  /// <param name="intrinsic">A node whose types the typing rule accepts.</param>
  /// <returns>The diagnostics, none for a node that is not one of the encoded strings.</returns>
  public static IEnumerable<Diagnostic> Diagnostics(IrIntrinsic intrinsic) {
    if (intrinsic.Op is IrIntrinsicOp.StrConcat or IrIntrinsicOp.StrEq or IrIntrinsicOp.StrCmp
        && intrinsic.Arguments.Select(argument => argument.Type.Encoding).OfType<TextEncoding>().Distinct().ToList() is [var first, var second, ..])
      yield return Diagnostic.Create(Mixed, null, intrinsic.Op.ToString(), TextEncodings.Name(first), TextEncodings.Name(second));

    if (intrinsic is { Op: IrIntrinsicOp.StrLiteral, Type: { Validated: true, Encoding: { } encoding } } && Units(intrinsic, Width(encoding)) is { } units
        && Utf.FirstMalformed(encoding, units) is var at and >= 0)
      yield return Diagnostic.Create(Malformed, null, TextEncodings.Name(encoding), at);
  }

  /// <summary>What else is wrong with a node whose types the typing rule accepts, each a reason of the verifier's <c>PLY0100</c>.</summary>
  /// <param name="intrinsic">The node.</param>
  /// <returns>The problems, none for a node that is not one of the encoded strings or whose types the typing rule refuses.</returns>
  public static IEnumerable<string> Problems(IrIntrinsic intrinsic) {
    if (!StringOpcodes.Handles(intrinsic) || StringOpcodes.Accepts(intrinsic.Op, intrinsic.Type, [.. intrinsic.Arguments.Select(argument => argument.Type)]) is not true)
      yield break;

    var type = intrinsic.Type;
    var op = intrinsic.Op;
    switch (op) {
      case IrIntrinsicOp.StrLen:
        if (Named<IndexUnit>(intrinsic, 1) is null)
          yield return Unnamed(op, "unit", 1, IndexUnit.CodeUnit, IndexUnit.Scalar);
        break;
      case IrIntrinsicOp.StrAt:
        if (Named<IndexUnit>(intrinsic, 2) is not { } unit)
          yield return Unnamed(op, "unit", 2, IndexUnit.CodeUnit, IndexUnit.Scalar);
        else if (StringOpcodes.ElementType(intrinsic.Arguments[0].Type, unit) is var element && element != type)
          yield return $"{op} of {intrinsic.Arguments[0].Type} in {unit} gives {element}, not {type}";
        break;
      case IrIntrinsicOp.StrSlice:
        var sliced = Named<IndexUnit>(intrinsic, 3);
        var boundary = Named<SliceBoundary>(intrinsic, 4);
        if (sliced is null)
          yield return Unnamed(op, "unit", 3, IndexUnit.CodeUnit, IndexUnit.Scalar);
        if (boundary is null)
          yield return Unnamed(op, "boundary", 4, SliceBoundary.Trap, SliceBoundary.Allow);
        if (sliced is { } by && boundary is { } rule && StringOpcodes.SliceType(intrinsic.Arguments[0].Type, by, rule) is var slice && slice != type)
          yield return $"{op} of {intrinsic.Arguments[0].Type} in {by} with the boundary {rule} gives {slice}, not {type}";
        break;
      case IrIntrinsicOp.StrConcat:
        var encodings = intrinsic.Arguments.Select(argument => argument.Type.Encoding).Distinct().ToList();
        var joined = IrType.EncodedString(encodings[0]!.Value, intrinsic.Arguments.All(argument => argument.Type.Validated));
        if (encodings.Count == 1 && joined != type)
          yield return $"{op} of ({string.Join(", ", intrinsic.Arguments.Select(argument => argument.Type))}) gives {joined}, not {type}";
        break;
      case IrIntrinsicOp.StrFromUnits:
        if (Named<UnitsPolicy>(intrinsic, 1) is not { } policy)
          yield return Unnamed(op, "policy", 1, UnitsPolicy.Validate, UnitsPolicy.Lossy, UnitsPolicy.Unvalidated);
        else if (policy == UnitsPolicy.Lossy && !TextEncodings.IsUnicode(type.Encoding!.Value))
          yield return $"{op} of {type} replaces with U+FFFD, which {TextEncodings.Name(type.Encoding.Value)} cannot hold";
        else if (type.Validated == (policy == UnitsPolicy.Unvalidated))
          yield return $"{op} with the policy {policy} gives a string {(type.Validated ? "whose units are not checked" : "of checked units")}, not {type}";
        break;
      case IrIntrinsicOp.StrFromScalar:
        if (!type.Validated)
          yield return $"{op} gives a well-formed string, not {type}";
        break;
      case IrIntrinsicOp.StrLiteral:
        var width = Width(type.Encoding!.Value);
        if (Units(intrinsic, width) is null)
          yield return $"a code unit of the constant {type} is no constant of 0 to 0x{width:X}";
        break;
    }
  }

  /// <summary>The greatest code unit of an encoding.</summary>
  private static int Width(TextEncoding encoding) => encoding == TextEncoding.Utf16Le ? 0xFFFF : 0xFF;

  /// <summary>The code units of a constant, or <see langword="null"/> when an argument is no constant code unit of 0 to the width.</summary>
  private static ushort[]? Units(IrIntrinsic literal, int width)
    => literal.Arguments.All(argument => argument is IrConst { Value: >= 0 } unit && unit.Value <= width) ? [.. literal.Arguments.Select(argument => (ushort)((IrConst)argument).Value)] : null;

  /// <summary>The member of an enumeration a constant argument names, or <see langword="null"/> when it names none.</summary>
  private static TEnum? Named<TEnum>(IrIntrinsic intrinsic, int index) where TEnum : struct, System.Enum
    => intrinsic.Arguments[index] is IrConst { Value: >= 0 and <= int.MaxValue } constant && System.Enum.IsDefined(typeof(TEnum), (int)constant.Value)
      ? (TEnum)(object)(int)constant.Value
      : null;

  private static string Unnamed<TEnum>(IrIntrinsicOp op, string what, int index, params TEnum[] members) where TEnum : struct, System.Enum
    => $"the {what} of {op}, argument {index}, is not the constant {string.Join(", ", members.Select(member => $"{System.Convert.ToInt32(member, System.Globalization.CultureInfo.InvariantCulture)} ({member})"))}";

}
